using System.Globalization;
using System.Text;
using PDFSaver.Core.Storage;

namespace PDFSaver.Services;

/// <summary>
/// Thread-safe rolling daily logger writing to %ProgramData%\PrintDrop\logs.
/// </summary>
public sealed class AppLogger
{
    private readonly string _logsDir;
    private readonly object _sync = new();
    private DateTime _lastPruneDate = DateTime.MinValue;

    public AppLogger(AppPaths paths)
    {
        _logsDir = paths.LogsDir;
    }

    public void Info(string message) => Write("INFO", message);
    public void Warn(string message) => Write("WARN", message);
    public void Error(string message, Exception? ex = null)
        => Write("ERROR", ex == null ? message : $"{message} | {ex}");

    private void Write(string level, string message)
    {
        try
        {
            var now = DateTime.Now;
            var line = $"{now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)} [{level}] {message}{Environment.NewLine}";
            lock (_sync)
            {
                Directory.CreateDirectory(_logsDir);
                var path = Path.Combine(_logsDir, $"printdrop-{now:yyyy-MM-dd}.log");
                File.AppendAllText(path, line, Encoding.UTF8);

                if (_lastPruneDate.Date != now.Date)
                {
                    _lastPruneDate = now.Date;
                    PruneOldLogs(now.Date.AddDays(-14));
                }
            }
        }
        catch
        {
            // Logging must never crash the application
        }
    }

    private void PruneOldLogs(DateTime cutoffDate)
    {
        foreach (var file in Directory.GetFiles(_logsDir, "printdrop-*.log"))
        {
            try
            {
                if (File.GetLastWriteTime(file).Date < cutoffDate)
                    File.Delete(file);
            }
            catch { }
        }
    }
}
