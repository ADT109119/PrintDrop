using System.Globalization;
using System.Text;

namespace PDFSaver.Core.Ipp;

public sealed class PayloadTooLargeException : IOException
{
    public PayloadTooLargeException(string message) : base(message) { }
}

public sealed record HttpRequestHeader(
    string Method,
    string Path,
    string HttpVersion,
    long? ContentLength,
    bool IsChunked,
    bool ExpectContinue,
    bool CloseConnection);

/// <summary>
/// Minimal, bounded-memory HTTP/1.1 framing helper over a NetworkStream so no http.sys urlacl is needed.
/// </summary>
public static class Http11Framing
{
    public const int MaxHeaderBytes = 16 * 1024;

    public sealed class BufferedReader
    {
        private readonly Stream _inner;
        private readonly byte[] _buf = new byte[16384];
        private int _pos;
        private int _len;

        public BufferedReader(Stream inner)
        {
            _inner = inner;
        }

        public async ValueTask<int> ReadAsync(Memory<byte> dest, CancellationToken ct)
        {
            if (_pos < _len)
            {
                int take = Math.Min(dest.Length, _len - _pos);
                _buf.AsSpan(_pos, take).CopyTo(dest.Span);
                _pos += take;
                return take;
            }

            if (dest.Length >= _buf.Length)
                return await _inner.ReadAsync(dest, ct);

            _pos = 0;
            _len = await _inner.ReadAsync(_buf, ct);
            if (_len == 0)
                return 0;

            int n = Math.Min(dest.Length, _len);
            _buf.AsSpan(0, n).CopyTo(dest.Span);
            _pos += n;
            return n;
        }

        public async Task<string?> ReadLineAsync(int maxLineBytes, CancellationToken ct)
        {
            using var ms = new MemoryStream();
            var single = new byte[1];
            bool anyRead = false;

            while (true)
            {
                if (_pos >= _len)
                {
                    _pos = 0;
                    _len = await _inner.ReadAsync(_buf, ct);
                    if (_len == 0)
                    {
                        if (!anyRead) return null;
                        throw new EndOfStreamException("Unexpected EOF while reading HTTP header line.");
                    }
                }

                anyRead = true;
                byte b = _buf[_pos++];
                if (b == (byte)'\n')
                    break;

                if (b != (byte)'\r')
                {
                    if (ms.Length >= maxLineBytes)
                        throw new InvalidDataException("HTTP header line exceeds limit.");
                    ms.WriteByte(b);
                }
                else
                {
                    // Peek/consume optional LF right after CR if available or next byte
                    if (_pos >= _len)
                    {
                        _pos = 0;
                        _len = await _inner.ReadAsync(_buf, ct);
                    }
                    if (_pos < _len && _buf[_pos] == (byte)'\n')
                        _pos++;
                    break;
                }
            }

            return Encoding.ASCII.GetString(ms.ToArray());
        }
    }

    public static async Task<HttpRequestHeader?> ReadHeaderAsync(BufferedReader reader, CancellationToken ct)
    {
        var requestLine = await reader.ReadLineAsync(4096, ct);
        if (requestLine == null)
            return null;

        while (requestLine.Length == 0)
        {
            requestLine = await reader.ReadLineAsync(4096, ct);
            if (requestLine == null) return null;
        }

        var parts = requestLine.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 3)
            throw new InvalidDataException($"Malformed HTTP request line: {requestLine}");

        string method = parts[0].ToUpperInvariant();
        string rawTarget = parts[1];
        string path = System.Uri.TryCreate(rawTarget, UriKind.Absolute, out var abs) ? abs.AbsolutePath : rawTarget;
        string version = parts[2].ToUpperInvariant();

        long? contentLength = null;
        bool isChunked = false;
        bool expectContinue = false;
        bool? explicitClose = null;
        int totalHeaderBytes = requestLine.Length;

        while (true)
        {
            var line = await reader.ReadLineAsync(4096, ct)
                ?? throw new EndOfStreamException("Unexpected EOF inside HTTP headers.");
            totalHeaderBytes += line.Length + 2;
            if (totalHeaderBytes > MaxHeaderBytes)
                throw new InvalidDataException("HTTP headers exceed maximum size.");

            if (line.Length == 0)
                break;

            int colon = line.IndexOf(':');
            if (colon <= 0) continue;

            string key = line[..colon].Trim();
            string val = line[(colon + 1)..].Trim();

            if (key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) &&
                long.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var cl))
            {
                contentLength = cl;
            }
            else if (key.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase) &&
                     val.Contains("chunked", StringComparison.OrdinalIgnoreCase))
            {
                isChunked = true;
            }
            else if (key.Equals("Expect", StringComparison.OrdinalIgnoreCase) &&
                     val.Contains("100-continue", StringComparison.OrdinalIgnoreCase))
            {
                expectContinue = true;
            }
            else if (key.Equals("Connection", StringComparison.OrdinalIgnoreCase))
            {
                if (val.Contains("close", StringComparison.OrdinalIgnoreCase)) explicitClose = true;
                else if (val.Contains("keep-alive", StringComparison.OrdinalIgnoreCase)) explicitClose = false;
            }
        }

        bool closeConnection = explicitClose ?? (version == "HTTP/1.0");
        return new HttpRequestHeader(method, path, version, contentLength, isChunked, expectContinue, closeConnection);
    }

    public static Stream CreateBodyStream(BufferedReader reader, HttpRequestHeader header, long maxBytes)
    {
        if (header.IsChunked)
            return new ChunkedBodyStream(reader, maxBytes);

        long length = header.ContentLength ?? 0;
        if (length > maxBytes)
            throw new PayloadTooLargeException($"Content-Length {length} exceeds maximum allowed {maxBytes} bytes.");

        return new FixedLengthBodyStream(reader, length, maxBytes);
    }

    public static async Task WriteContinueAsync(Stream stream, CancellationToken ct)
    {
        var bytes = "HTTP/1.1 100 Continue\r\n\r\n"u8.ToArray();
        await stream.WriteAsync(bytes, ct);
        await stream.FlushAsync(ct);
    }

    public static async Task WriteResponseAsync(
        Stream stream,
        int statusCode,
        string reasonPhrase,
        string? contentType,
        byte[]? body,
        bool closeConnection,
        CancellationToken ct)
    {
        body ??= Array.Empty<byte>();
        var sb = new StringBuilder();
        sb.Append($"HTTP/1.1 {statusCode} {reasonPhrase}\r\n");
        if (!string.IsNullOrEmpty(contentType))
            sb.Append($"Content-Type: {contentType}\r\n");
        sb.Append($"Content-Length: {body.Length.ToString(CultureInfo.InvariantCulture)}\r\n");
        sb.Append($"Connection: {(closeConnection ? "close" : "keep-alive")}\r\n\r\n");

        var headerBytes = Encoding.ASCII.GetBytes(sb.ToString());
        await stream.WriteAsync(headerBytes, ct);
        if (body.Length > 0)
            await stream.WriteAsync(body, ct);
        await stream.FlushAsync(ct);
    }

    private sealed class FixedLengthBodyStream : Stream
    {
        private readonly BufferedReader _reader;
        private readonly long _totalLength;
        private readonly long _maxBytes;
        private long _readSoFar;

        public FixedLengthBodyStream(BufferedReader reader, long totalLength, long maxBytes)
        {
            _reader = reader;
            _totalLength = totalLength;
            _maxBytes = maxBytes;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _totalLength;
        public override long Position { get => _readSoFar; set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            long remaining = _totalLength - _readSoFar;
            if (remaining <= 0)
                return 0;

            int toRead = (int)Math.Min(buffer.Length, remaining);
            int n = await _reader.ReadAsync(buffer[..toRead], cancellationToken);
            if (n == 0)
                throw new EndOfStreamException("Unexpected EOF inside fixed-length HTTP body.");

            _readSoFar += n;
            if (_readSoFar > _maxBytes)
                throw new PayloadTooLargeException($"Body exceeded limit of {_maxBytes} bytes.");

            return n;
        }

        public override int Read(byte[] buffer, int offset, int count)
            => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class ChunkedBodyStream : Stream
    {
        private readonly BufferedReader _reader;
        private readonly long _maxBytes;
        private long _totalRead;
        private long _chunkRemaining;
        private bool _needChunkCrlf;
        private bool _eof;

        public ChunkedBodyStream(BufferedReader reader, long maxBytes)
        {
            _reader = reader;
            _maxBytes = maxBytes;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _totalRead; set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_eof || buffer.IsEmpty)
                return 0;

            while (_chunkRemaining == 0)
            {
                if (_needChunkCrlf)
                {
                    _ = await _reader.ReadLineAsync(64, cancellationToken)
                        ?? throw new EndOfStreamException("Expected CRLF after chunk payload.");
                    _needChunkCrlf = false;
                }

                var sizeLine = await _reader.ReadLineAsync(128, cancellationToken)
                    ?? throw new EndOfStreamException("Unexpected EOF while reading chunk size.");
                int semi = sizeLine.IndexOf(';');
                if (semi >= 0) sizeLine = sizeLine[..semi];
                if (!long.TryParse(sizeLine.Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out long chunkSize) || chunkSize < 0)
                    throw new InvalidDataException($"Invalid chunk size: '{sizeLine}'.");

                if (chunkSize == 0)
                {
                    // Drain optional trailer headers until blank line
                    while (true)
                    {
                        var trailer = await _reader.ReadLineAsync(4096, cancellationToken)
                            ?? throw new EndOfStreamException("Unexpected EOF inside chunked trailers.");
                        if (trailer.Length == 0)
                            break;
                    }
                    _eof = true;
                    return 0;
                }

                _chunkRemaining = chunkSize;
                _needChunkCrlf = true;
            }

            int toRead = (int)Math.Min(buffer.Length, _chunkRemaining);
            int n = await _reader.ReadAsync(buffer[..toRead], cancellationToken);
            if (n == 0)
                throw new EndOfStreamException("Unexpected EOF inside chunk payload.");

            _chunkRemaining -= n;
            _totalRead += n;
            if (_totalRead > _maxBytes)
                throw new PayloadTooLargeException($"Chunked body exceeded limit of {_maxBytes} bytes.");

            return n;
        }

        public override int Read(byte[] buffer, int offset, int count)
            => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
