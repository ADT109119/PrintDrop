using System.Net.Sockets;
using PDFSaver.Core.Ipp;
using PDFSaver.Core.Models;
using PDFSaver.Core.Pipeline;
using PDFSaver.Core.Processing;
using PDFSaver.Core.Storage;
using PDFSaver.Core.SystemIntegration;

namespace PDFSaver.Services;

/// <summary>
/// Composes and manages lifecycle of all PDF-Saver core services and the loopback IPP listener.
/// </summary>
public sealed class AppRuntime : IAsyncDisposable
{
    public AppPaths Paths { get; }
    public AppLogger Logger { get; }
    public ConfigStore ConfigStore { get; }
    public ProfileManager ProfileManager { get; }
    public HistoryStore HistoryStore { get; }
    public PdfValidator Validator { get; }
    public OutputService OutputService { get; }
    public RetentionService RetentionService { get; }
    public JobPipeline Pipeline { get; }
    public StartupRecovery Recovery { get; }
    public PrinterService PrinterService { get; }
    public AutostartService AutostartService { get; }

    private IppListenerService? _listener;
    private readonly object _listenerLock = new();

    public bool IsListening { get; private set; }
    public bool HasWarning { get; private set; }
    public string ListenerStatusText { get; private set; } = "未啟動";
    public int CurrentPort { get; private set; }

    public event Action<JobRecord>? JobProcessed;
    public event Action<string>? NonPdfRejected;
    public event Action? StatusChanged;

    public AppRuntime(AppPaths? pathsOverride = null)
    {
        var basePaths = pathsOverride ?? new AppPaths();
        ConfigStore = new ConfigStore(basePaths);
        ProfileManager = new ProfileManager(ConfigStore);

        var settings = ProfileManager.GetSettings();
        Paths = basePaths.WithWorkRoot(settings.WorkRootOverride);
        Paths.EnsureDirectories();

        Logger = new AppLogger(Paths);
        HistoryStore = new HistoryStore(Paths.HistoryDbPath);
        Validator = new PdfValidator();
        OutputService = new OutputService();
        RetentionService = new RetentionService(HistoryStore);
        Pipeline = new JobPipeline(Paths, HistoryStore, Validator, OutputService, RetentionService);
        Recovery = new StartupRecovery(Paths, ProfileManager, HistoryStore, RetentionService, Pipeline);
        PrinterService = new PrinterService();
        AutostartService = new AutostartService();

        Pipeline.JobProcessed += record =>
        {
            if (record.Status == JobStatus.Saved)
            {
                Logger.Info($"Saved job {record.Id} ({record.PageCount}p) -> {record.OutputPath}");
                HasWarning = !IsListening;
            }
            else if (record.Status == JobStatus.Failed)
            {
                Logger.Warn($"Failed job {record.Id}: {record.ErrorReason}");
                HasWarning = true;
            }
            JobProcessed?.Invoke(record);
            StatusChanged?.Invoke();
        };
    }

    public async Task StartAsync()
    {
        // Ensure default output folder exists if user hasn't customized it away
        var active = ProfileManager.GetActiveProfileSnapshot();
        var defaultDocFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "PrintDrop");
        if (string.Equals(active.Output.Folder, defaultDocFolder, StringComparison.OrdinalIgnoreCase)
            && !Directory.Exists(defaultDocFolder))
        {
            try { Directory.CreateDirectory(defaultDocFolder); } catch { }
        }

        Pipeline.Start();
        var report = await Recovery.RunAsync();
        if (report.RequeuedJobs > 0 || report.MissingTempFailures > 0 || report.ExternalDeletesReconciled > 0 || report.RetentionPurged > 0)
        {
            Logger.Info($"StartupRecovery: requeued={report.RequeuedJobs}, missing={report.MissingTempFailures}, " +
                        $"extReconciled={report.ExternalDeletesReconciled}, retentionPurged={report.RetentionPurged}, failedPurged={report.FailedFilesPurged}");
        }

        StartListener();
    }

    public void StartListener()
    {
        lock (_listenerLock)
        {
            if (_listener != null) return;
            int port = ProfileManager.GetSettings().ListenPort;
            CurrentPort = port;
            try
            {
                var l = new IppListenerService(Paths, ProfileManager, HistoryStore, Pipeline.EnqueueAsync, port);
                l.LogMessage += msg => Logger.Info(msg);
                l.NonPdfRejected += msg =>
                {
                    HasWarning = true;
                    Logger.Warn(msg);
                    NonPdfRejected?.Invoke(msg);
                    StatusChanged?.Invoke();
                };
                l.Start();
                _listener = l;
                IsListening = true;
                HasWarning = false;
                ListenerStatusText = $"監聽中 127.0.0.1:{l.BoundPort}";
            }
            catch (SocketException ex)
            {
                IsListening = false;
                HasWarning = true;
                ListenerStatusText = $"連接埠 {port} 被佔用（{ex.SocketErrorCode}）";
                Logger.Error($"Failed binding IPP port {port}", ex);
            }
            catch (Exception ex)
            {
                IsListening = false;
                HasWarning = true;
                ListenerStatusText = $"監聽失敗：{ex.Message}";
                Logger.Error($"Failed starting IPP listener on port {port}", ex);
            }
        }
        StatusChanged?.Invoke();
    }

    public async Task StopListenerAsync()
    {
        IppListenerService? toStop;
        lock (_listenerLock)
        {
            toStop = _listener;
            _listener = null;
            IsListening = false;
            ListenerStatusText = "已暫停監聽";
        }
        StatusChanged?.Invoke();
        if (toStop != null)
            await toStop.DisposeAsync();
    }

    public async Task RestartListenerAsync()
    {
        await StopListenerAsync();
        StartListener();
    }

    public async Task StopAsync()
    {
        await StopListenerAsync();
        await Pipeline.StopAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
    }
}
