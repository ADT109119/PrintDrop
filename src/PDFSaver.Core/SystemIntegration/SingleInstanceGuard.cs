using System.IO.Pipes;
using System.Security.Principal;

namespace PDFSaver.Core.SystemIntegration;

/// <summary>
/// Ensures a single interactive instance via Local\ Mutex and wakes the active window over a per-user named pipe.
/// </summary>
public sealed class SingleInstanceGuard : IDisposable
{
    private const string MutexName = @"Local\PrintDrop.SingleInstance";
    private readonly Mutex _mutex;
    private readonly string _pipeName;
    private CancellationTokenSource? _cts;
    private Task? _listenTask;

    public bool IsPrimaryInstance { get; }

    public event Action? ActivationRequested;

    public SingleInstanceGuard()
    {
        var sid = WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName;
        _pipeName = $"PrintDrop.Activate.{sid}";
        _mutex = new Mutex(initiallyOwned: true, MutexName, out bool createdNew);
        IsPrimaryInstance = createdNew;
    }

    public void StartActivationServer()
    {
        if (!IsPrimaryInstance || _cts != null)
            return;

        _cts = new CancellationTokenSource();
        _listenTask = Task.Run(() => PipeLoopAsync(_cts.Token));
    }

    public void SignalExistingInstance()
    {
        try
        {
            using var client = new NamedPipeClientStream(".", _pipeName, PipeDirection.Out);
            client.Connect(1500);
            client.WriteByte(1);
            client.Flush();
        }
        catch
        {
            // Ignore if existing instance is still starting or shutting down
        }
    }

    private async Task PipeLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(
                    _pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                await server.WaitForConnectionAsync(ct);
                _ = server.ReadByte();
                ActivationRequested?.Invoke();
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // Continue listening on transient pipe error
            }
        }
    }

    public void Dispose()
    {
        if (_cts != null)
        {
            _cts.Cancel();
            try { _listenTask?.Wait(1000); } catch { }
            _cts.Dispose();
            _cts = null;
        }

        if (IsPrimaryInstance)
        {
            try { _mutex.ReleaseMutex(); } catch { }
        }
        _mutex.Dispose();
    }
}
