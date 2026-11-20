using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using PDFSaver.Core.Models;
using PDFSaver.Core.SystemIntegration;
using PDFSaver.Services;

namespace PDFSaver.UI;

/// <summary>
/// Manages the system tray icon, context menu, balloon notifications, and MainWindow/SettingsForm lifecycle.
/// </summary>
public sealed class TrayApplicationContext : ApplicationContext
{
    private readonly AppRuntime _runtime;
    private readonly SingleInstanceGuard _guard;
    private readonly SynchronizationContext _uiSync;
    private readonly NotifyIcon _notifyIcon;
    private readonly Icon _normalIcon;
    private readonly Icon _warningIcon;

    private readonly ToolStripMenuItem _miProfiles;
    private readonly ToolStripMenuItem _miStatus;
    private readonly ToolStripMenuItem _miRestartListener;

    private MainWindow? _mainWindow;
    private SettingsForm? _settingsForm;
    private string? _lastBalloonPdfPath;
    private bool _lastBalloonIsFailure;
    private int _rejectStreak;

    public TrayApplicationContext(AppRuntime runtime, SingleInstanceGuard guard, bool startMinimized)
    {
        _runtime = runtime;
        _guard = guard;
        _uiSync = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();

        _normalIcon = AppIcons.CreateNormalIcon();
        _warningIcon = AppIcons.CreateWarningIcon();

        var menu = new ContextMenuStrip();
        var miOpenHistory = new ToolStripMenuItem("開啟歷史視窗", null, (_, _) => ShowMainWindow());
        miOpenHistory.Font = new Font(miOpenHistory.Font, FontStyle.Bold);

        _miProfiles = new ToolStripMenuItem("切換 Profile");
        var miOpenFolder = new ToolStripMenuItem("開啟目前輸出資料夾", null, (_, _) => OpenActiveOutputFolder());
        _miStatus = new ToolStripMenuItem("狀態：啟動中") { Enabled = false };
        _miRestartListener = new ToolStripMenuItem("重新啟動 IPP 監聽", null, async (_, _) => await _runtime.RestartListenerAsync());
        var miSettings = new ToolStripMenuItem("設定...", null, (_, _) => ShowSettingsForm());
        var miExit = new ToolStripMenuItem("結束 PrintDrop", null, async (_, _) => await ExitApplicationAsync());

        menu.Items.AddRange(new ToolStripItem[]
        {
            miOpenHistory,
            _miProfiles,
            miOpenFolder,
            new ToolStripSeparator(),
            _miStatus,
            _miRestartListener,
            miSettings,
            new ToolStripSeparator(),
            miExit
        });
        menu.Opening += (_, _) => RebuildProfileSubmenu();

        _notifyIcon = new NotifyIcon
        {
            Icon = _runtime.HasWarning ? _warningIcon : _normalIcon,
            Text = "PrintDrop",
            Visible = true,
            ContextMenuStrip = menu
        };
        _notifyIcon.DoubleClick += (_, _) => ShowMainWindow();
        _notifyIcon.BalloonTipClicked += (_, _) => OnBalloonClicked();

        _guard.ActivationRequested += () => _uiSync.Post(_ => ShowMainWindow(), null);
        _runtime.ProfileManager.Changed += () => _uiSync.Post(_ =>
        {
            RebuildProfileSubmenu();
            _mainWindow?.RefreshProfilesAndStatus();
        }, null);
        _runtime.StatusChanged += () => _uiSync.Post(_ => UpdateTrayVisualState(), null);
        _runtime.JobProcessed += record => _uiSync.Post(_ => OnJobProcessed(record), null);
        _runtime.NonPdfRejected += msg => _uiSync.Post(_ => OnNonPdfRejected(msg), null);

        UpdateTrayVisualState();
        RebuildProfileSubmenu();

        if (!startMinimized)
            ShowMainWindow();
    }

    public void ShowMainWindow()
    {
        if (_mainWindow == null || _mainWindow.IsDisposed)
            _mainWindow = new MainWindow(_runtime, ShowSettingsForm);

        _mainWindow.RefreshWithReconcile();
        if (!_mainWindow.Visible)
            _mainWindow.Show();
        if (_mainWindow.WindowState == FormWindowState.Minimized)
            _mainWindow.WindowState = FormWindowState.Normal;
        _mainWindow.Activate();
    }

    public void ShowSettingsForm()
    {
        if (_settingsForm != null && !_settingsForm.IsDisposed)
        {
            if (!_settingsForm.Visible)
                _settingsForm.Show();
            if (_settingsForm.WindowState == FormWindowState.Minimized)
                _settingsForm.WindowState = FormWindowState.Normal;
            _settingsForm.Activate();
            return;
        }

        if (_mainWindow != null && _mainWindow.Visible)
        {
            using var dlg = new SettingsForm(_runtime);
            _settingsForm = dlg;
            try
            {
                dlg.ShowDialog(_mainWindow);
            }
            finally
            {
                _settingsForm = null;
            }
        }
        else
        {
            var form = new SettingsForm(_runtime);
            form.FormClosed += (_, _) =>
            {
                if (ReferenceEquals(_settingsForm, form))
                    _settingsForm = null;
            };
            _settingsForm = form;
            form.Show();
        }
    }

    private void RebuildProfileSubmenu()
    {
        _miProfiles.DropDownItems.Clear();
        var activeId = _runtime.ProfileManager.GetSettings().ActiveProfileId;
        foreach (var p in _runtime.ProfileManager.GetProfiles())
        {
            var mi = new ToolStripMenuItem(p.Name) { Checked = p.Id == activeId };
            string pid = p.Id;
            mi.Click += (_, _) => _runtime.ProfileManager.SetActiveProfile(pid);
            _miProfiles.DropDownItems.Add(mi);
        }
    }

    private void UpdateTrayVisualState()
    {
        _notifyIcon.Icon = _runtime.HasWarning ? _warningIcon : _normalIcon;
        string tip = $"PrintDrop ({_runtime.ListenerStatusText})";
        _notifyIcon.Text = tip.Length > 63 ? tip[..63] : tip;
        _miStatus.Text = $"狀態：{_runtime.ListenerStatusText}";
        _mainWindow?.UpdateStatusDisplay();
    }

    private void OnJobProcessed(JobRecord record)
    {
        _rejectStreak = 0;
        _mainWindow?.ReloadList();

        if (!_runtime.ProfileManager.GetSettings().ShowBalloonNotifications)
            return;

        if (record.Status == JobStatus.Saved && !string.IsNullOrWhiteSpace(record.OutputPath))
        {
            _lastBalloonPdfPath = record.OutputPath;
            _lastBalloonIsFailure = false;
            _notifyIcon.ShowBalloonTip(
                4000,
                "PDF 已儲存",
                $"{Path.GetFileName(record.OutputPath)}（{record.PageCount} 頁）",
                ToolTipIcon.Info);
        }
        else if (record.Status == JobStatus.Failed)
        {
            _lastBalloonPdfPath = null;
            _lastBalloonIsFailure = true;
            _notifyIcon.ShowBalloonTip(
                5000,
                "PDF 儲存失敗",
                $"{record.DocumentTitle}：{record.ErrorReason}",
                ToolTipIcon.Error);
        }
    }

    private void OnNonPdfRejected(string message)
    {
        _rejectStreak++;
        if (_rejectStreak >= 3 && _runtime.ProfileManager.GetSettings().ShowBalloonNotifications)
        {
            _lastBalloonPdfPath = null;
            _lastBalloonIsFailure = true;
            _notifyIcon.ShowBalloonTip(
                5000,
                "PrintDrop 警告",
                "本機 IPP 連接埠連續收到非 PDF 連線請求，已自動隔離拒絕。",
                ToolTipIcon.Warning);
        }
    }

    private void OnBalloonClicked()
    {
        if (!_lastBalloonIsFailure && !string.IsNullOrWhiteSpace(_lastBalloonPdfPath) && File.Exists(_lastBalloonPdfPath))
            Process.Start(new ProcessStartInfo(_lastBalloonPdfPath) { UseShellExecute = true });
        else
            ShowMainWindow();
    }

    private void OpenActiveOutputFolder()
    {
        var folder = _runtime.ProfileManager.GetActiveProfileSnapshot().Output.Folder;
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            ShowMainWindow();
            MessageBox.Show(_mainWindow, $"目前輸出資料夾不存在：\n{folder}", "PrintDrop",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
    }

    private async Task ExitApplicationAsync()
    {
        CleanupWindowsAndTray();
        await _runtime.DisposeAsync();
        _guard.Dispose();
        ExitThread();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            CleanupWindowsAndTray();
        base.Dispose(disposing);
    }

    private void CleanupWindowsAndTray()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _normalIcon.Dispose();
        _warningIcon.Dispose();

        if (_settingsForm != null && !_settingsForm.IsDisposed)
            _settingsForm.Close();
        if (_mainWindow != null && !_mainWindow.IsDisposed)
        {
            _mainWindow.PrepareForExit();
            _mainWindow.Close();
        }
    }
}
