using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using PDFSaver.Core.Models;
using PDFSaver.Services;

namespace PDFSaver.UI;

/// <summary>
/// Main history window listing PDF jobs processed by PrintDrop with filtering, opening, and failure retry actions.
/// </summary>
public sealed class MainWindow : Form
{
    private sealed class DoubleBufferedListView : ListView
    {
        public DoubleBufferedListView() => DoubleBuffered = true;
    }

    private readonly AppRuntime _runtime;
    private readonly Action _openSettings;

    private readonly DoubleBufferedListView _listView;
    private readonly ToolStripComboBox _profileCombo;
    private readonly ToolStripLabel _statusLabel;
    private readonly TextBox _searchBox;
    private readonly ComboBox _statusFilter;
    private readonly ContextMenuStrip _itemMenu;

    private readonly ToolStripMenuItem _miPreviewPdf;
    private readonly ToolStripMenuItem _miOpenPdf;
    private readonly ToolStripMenuItem _miOpenFolder;
    private readonly ToolStripMenuItem _miRevealExplorer;
    private readonly ToolStripMenuItem _miCopyPath;
    private readonly ToolStripMenuItem _miRetry;
    private readonly ToolStripMenuItem _miRetryChangeFolder;
    private readonly ToolStripMenuItem _miDelete;

    private PdfPreviewForm? _previewForm;
    private bool _suppressProfileChange;
    private bool _allowClose;

    public MainWindow(AppRuntime runtime, Action openSettings)
    {
        _runtime = runtime;
        _openSettings = openSettings;

        Text = "PrintDrop — 列印歷史紀錄";
        Icon = AppIcons.CreateNormalIcon();
        Size = new Size(980, 560);
        MinimumSize = new Size(760, 420);
        StartPosition = FormStartPosition.CenterScreen;

        // Top ToolStrip
        var toolStrip = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden, RenderMode = ToolStripRenderMode.System };
        var btnRefresh = new ToolStripButton("重新整理") { DisplayStyle = ToolStripItemDisplayStyle.Text };
        var btnOpenOut = new ToolStripButton("開啟輸出資料夾") { DisplayStyle = ToolStripItemDisplayStyle.Text };
        var lblProfile = new ToolStripLabel("目前 Profile：");
        _profileCombo = new ToolStripComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AutoSize = false, Width = 200 };
        var btnSettings = new ToolStripButton("設定") { DisplayStyle = ToolStripItemDisplayStyle.Text };
        _statusLabel = new ToolStripLabel("狀態：初始化中") { Alignment = ToolStripItemAlignment.Right };

        toolStrip.Items.AddRange(new ToolStripItem[]
        {
            btnRefresh,
            btnOpenOut,
            new ToolStripSeparator(),
            lblProfile,
            _profileCombo,
            new ToolStripSeparator(),
            btnSettings,
            _statusLabel
        });

        // Filter bar
        var filterPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true,
            Padding = new Padding(8, 6, 8, 6)
        };
        var lblSearch = new Label { Text = "搜尋：", AutoSize = true, Margin = new Padding(0, 6, 4, 0) };
        _searchBox = new TextBox { PlaceholderText = "檔名、來源文件、印表機、Profile、路徑...", Width = 300, Margin = new Padding(0, 3, 16, 3) };
        var lblStatus = new Label { Text = "狀態：", AutoSize = true, Margin = new Padding(0, 6, 4, 0) };
        _statusFilter = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 160, Margin = new Padding(0, 3, 0, 3) };
        _statusFilter.Items.AddRange(new object[] { "全部", "Saved", "Failed", "Cancelled", "Purged", "PurgedExternal" });
        _statusFilter.SelectedIndex = 0;
        var lblPreviewHint = new Label
        {
            Text = "提示：空白鍵 / 雙擊以內建瀏覽器預覽",
            AutoSize = true,
            ForeColor = Color.DimGray,
            Margin = new Padding(16, 6, 0, 0)
        };
        filterPanel.Controls.AddRange(new Control[] { lblSearch, _searchBox, lblStatus, _statusFilter, lblPreviewHint });

        // History ListView
        _listView = new DoubleBufferedListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            GridLines = true,
            MultiSelect = false,
            HideSelection = false,
        };
        _listView.Columns.Add("名稱", 230);
        _listView.Columns.Add("時間", 140);
        _listView.Columns.Add("大小", 85, HorizontalAlignment.Right);
        _listView.Columns.Add("頁數", 55, HorizontalAlignment.Right);
        _listView.Columns.Add("來源文件", 160);
        _listView.Columns.Add("印表機", 120);
        _listView.Columns.Add("Profile", 130);
        _listView.Columns.Add("狀態 / 備註", 150);

        // Context Menu
        _itemMenu = new ContextMenuStrip();
        _miPreviewPdf = new ToolStripMenuItem("內建瀏覽器預覽 (Space)", null, (_, _) => OpenPreviewSelectedPdf());
        _miPreviewPdf.Font = new Font(_miPreviewPdf.Font, FontStyle.Bold);
        _miOpenPdf = new ToolStripMenuItem("以系統預設程式開啟", null, (_, _) => OpenSelectedPdfExternal());
        _miOpenFolder = new ToolStripMenuItem("開啟所在資料夾", null, (_, _) => OpenSelectedContainingFolder());
        _miRevealExplorer = new ToolStripMenuItem("在檔案總管中顯示", null, (_, _) => RevealSelectedInExplorer());
        _miCopyPath = new ToolStripMenuItem("複製路徑", null, (_, _) => CopySelectedPath());
        _miRetry = new ToolStripMenuItem("重試", null, async (_, _) => await RetrySelectedAsync(changeFolder: false));
        _miRetryChangeFolder = new ToolStripMenuItem("改選資料夾重試...", null, async (_, _) => await RetrySelectedAsync(changeFolder: true));
        _miDelete = new ToolStripMenuItem("刪除紀錄...", null, (_, _) => DeleteSelectedHistory());

        _itemMenu.Items.AddRange(new ToolStripItem[]
        {
            _miPreviewPdf,
            _miOpenPdf,
            _miOpenFolder,
            _miRevealExplorer,
            _miCopyPath,
            new ToolStripSeparator(),
            _miRetry,
            _miRetryChangeFolder,
            new ToolStripSeparator(),
            _miDelete
        });
        _itemMenu.Opening += (_, e) => UpdateContextMenuState(e);
        _listView.ContextMenuStrip = _itemMenu;

        Controls.Add(_listView);
        Controls.Add(filterPanel);
        Controls.Add(toolStrip);

        // Wire events
        btnRefresh.Click += (_, _) => RefreshWithReconcile();
        btnOpenOut.Click += (_, _) => OpenActiveOutputFolder();
        btnSettings.Click += (_, _) => _openSettings();
        _profileCombo.SelectedIndexChanged += (_, _) => OnProfileComboChanged();
        _searchBox.TextChanged += (_, _) => ReloadList();
        _statusFilter.SelectedIndexChanged += (_, _) => ReloadList();
        _listView.DoubleClick += (_, _) => OpenPreviewSelectedPdf();
        _listView.KeyDown += OnListViewKeyDown;
        _listView.SelectedIndexChanged += (_, _) => OnListViewSelectionChanged();
        FormClosing += OnFormClosing;

        LoadProfilesCombo();
        UpdateStatusDisplay();
        ReloadList();
    }

    public void PrepareForExit() => _allowClose = true;

    public void RefreshProfilesAndStatus()
    {
        LoadProfilesCombo();
        UpdateStatusDisplay();
    }

    public void RefreshWithReconcile()
    {
        _runtime.HistoryStore.ReconcileExternalDeletes();
        ReloadList();
        UpdateStatusDisplay();
    }

    public void ReloadList()
    {
        JobStatus? filterStatus = null;
        if (_statusFilter.SelectedItem is string s && Enum.TryParse<JobStatus>(s, out var parsed))
            filterStatus = parsed;

        var rows = _runtime.HistoryStore.QueryHistory(_searchBox.Text, filterStatus);
        _listView.BeginUpdate();
        try
        {
            _listView.Items.Clear();
            foreach (var row in rows)
            {
                var item = new ListViewItem(row.FileName) { Tag = row };
                item.SubItems.Add(row.CreatedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
                item.SubItems.Add(FormatSize(row.FileSizeBytes));
                item.SubItems.Add(row.PageCount > 0 ? row.PageCount.ToString(CultureInfo.InvariantCulture) : "-");
                item.SubItems.Add(row.DocumentTitle);
                item.SubItems.Add(string.IsNullOrWhiteSpace(row.PrinterName) ? "-" : row.PrinterName);
                item.SubItems.Add(row.ProfileNameDisplay);
                string statusText = string.IsNullOrWhiteSpace(row.ErrorReason)
                    ? row.Status.ToString()
                    : $"{row.Status} ({row.ErrorReason})";
                item.SubItems.Add(statusText);

                if (row.Status == JobStatus.Failed)
                    item.ForeColor = Color.Firebrick;
                else if (row.Status is JobStatus.Purged or JobStatus.PurgedExternal)
                    item.ForeColor = Color.DimGray;

                _listView.Items.Add(item);
            }
        }
        finally
        {
            _listView.EndUpdate();
        }
    }

    public void UpdateStatusDisplay()
    {
        _statusLabel.Text = $"狀態：{_runtime.ListenerStatusText}";
        _statusLabel.ForeColor = _runtime.HasWarning ? Color.DarkOrange : Color.DarkGreen;
    }

    private void LoadProfilesCombo()
    {
        _suppressProfileChange = true;
        try
        {
            _profileCombo.Items.Clear();
            var profiles = _runtime.ProfileManager.GetProfiles();
            var activeId = _runtime.ProfileManager.GetSettings().ActiveProfileId;
            int activeIdx = 0;
            for (int i = 0; i < profiles.Count; i++)
            {
                _profileCombo.Items.Add(new ProfileComboItem(profiles[i].Id, profiles[i].Name));
                if (profiles[i].Id == activeId)
                    activeIdx = i;
            }
            if (_profileCombo.Items.Count > 0)
                _profileCombo.SelectedIndex = activeIdx;
        }
        finally
        {
            _suppressProfileChange = false;
        }
    }

    private void OnProfileComboChanged()
    {
        if (_suppressProfileChange) return;
        if (_profileCombo.SelectedItem is ProfileComboItem item)
            _runtime.ProfileManager.SetActiveProfile(item.Id);
    }

    private HistoryEntry? GetSelectedEntry()
        => _listView.SelectedItems.Count > 0 ? _listView.SelectedItems[0].Tag as HistoryEntry : null;

    private void UpdateContextMenuState(System.ComponentModel.CancelEventArgs e)
    {
        var entry = GetSelectedEntry();
        if (entry == null)
        {
            e.Cancel = true;
            return;
        }

        bool fileExists = !string.IsNullOrWhiteSpace(entry.OutputPath) && File.Exists(entry.OutputPath);
        bool canPreview = entry.Status == JobStatus.Saved && fileExists;
        _miPreviewPdf.Enabled = canPreview;
        _miOpenPdf.Enabled = canPreview;
        _miOpenFolder.Enabled = !string.IsNullOrWhiteSpace(entry.OutputPath);
        _miRevealExplorer.Enabled = fileExists;
        _miCopyPath.Enabled = !string.IsNullOrWhiteSpace(entry.OutputPath);
        _miRetry.Enabled = entry.Status == JobStatus.Failed;
        _miRetryChangeFolder.Enabled = entry.Status == JobStatus.Failed;
    }

    public bool IsQuickPreviewOpen
        => _previewForm != null && !_previewForm.IsDisposed && _previewForm.Visible;

    public void ToggleQuickPreviewSelectedPdf()
    {
        if (IsQuickPreviewOpen)
        {
            _previewForm!.Close();
            return;
        }
        OpenPreviewSelectedPdf(activatePreview: true);
    }

    public void OpenPreviewSelectedPdf(bool activatePreview = true)
    {
        var entry = GetSelectedEntry();
        if (entry == null) return;

        if (entry.Status != JobStatus.Saved)
        {
            if (IsQuickPreviewOpen)
                _previewForm!.ShowUnavailableState(entry.FileName, $"此紀錄狀態為 {entry.Status}，無法預覽 PDF。");
            return;
        }

        if (string.IsNullOrWhiteSpace(entry.OutputPath) || !File.Exists(entry.OutputPath))
        {
            if (IsQuickPreviewOpen)
            {
                _previewForm!.ShowUnavailableState(entry.FileName, "找不到該 PDF 檔案，可能已被外部移動或刪除。");
            }
            else
            {
                MessageBox.Show(this, "找不到該 PDF 檔案，可能已被外部移動或刪除。", "PrintDrop",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                RefreshWithReconcile();
            }
            return;
        }

        EnsurePreviewForm();
        if (activatePreview)
        {
            if (!_previewForm!.Visible)
                _previewForm.Show(this);
            if (_previewForm.WindowState == FormWindowState.Minimized)
                _previewForm.WindowState = FormWindowState.Normal;
            _previewForm.Activate();
        }
        else if (!_previewForm!.Visible)
        {
            return;
        }

        _ = _previewForm!.LoadFileAsync(entry.OutputPath, entry.FileName);
    }

    private void EnsurePreviewForm()
    {
        if (_previewForm != null && !_previewForm.IsDisposed)
            return;

        _previewForm = new PdfPreviewForm();
        _previewForm.FormClosed += (_, _) =>
        {
            _previewForm = null;
            if (!_allowClose && Visible && !IsDisposed)
                _listView.Focus();
        };
    }

    private void OnListViewKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Space && e.Modifiers == Keys.None)
        {
            e.Handled = true;
            e.SuppressKeyPress = true;
            ToggleQuickPreviewSelectedPdf();
        }
    }

    private void OnListViewSelectionChanged()
    {
        if (!IsQuickPreviewOpen)
            return;

        OpenPreviewSelectedPdf(activatePreview: false);
    }

    private void OpenSelectedPdfExternal()
    {
        var entry = GetSelectedEntry();
        if (entry == null || entry.Status != JobStatus.Saved) return;
        if (string.IsNullOrWhiteSpace(entry.OutputPath) || !File.Exists(entry.OutputPath))
        {
            MessageBox.Show(this, "找不到該 PDF 檔案，可能已被外部移動或刪除。", "PrintDrop",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            RefreshWithReconcile();
            return;
        }

        Process.Start(new ProcessStartInfo(entry.OutputPath) { UseShellExecute = true });
    }

    private void OpenSelectedContainingFolder()
    {
        var entry = GetSelectedEntry();
        if (entry == null || string.IsNullOrWhiteSpace(entry.OutputPath)) return;
        var dir = Path.GetDirectoryName(entry.OutputPath);
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
        {
            MessageBox.Show(this, "輸出資料夾不存在。", "PrintDrop", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
    }

    private void RevealSelectedInExplorer()
    {
        var entry = GetSelectedEntry();
        if (entry == null || string.IsNullOrWhiteSpace(entry.OutputPath) || !File.Exists(entry.OutputPath)) return;
        Process.Start("explorer.exe", $"/select,\"{entry.OutputPath}\"");
    }

    private void CopySelectedPath()
    {
        var entry = GetSelectedEntry();
        if (entry == null || string.IsNullOrWhiteSpace(entry.OutputPath)) return;
        Clipboard.SetText(entry.OutputPath);
    }

    private async Task RetrySelectedAsync(bool changeFolder)
    {
        var entry = GetSelectedEntry();
        if (entry == null || entry.Status != JobStatus.Failed) return;

        string? overrideFolder = null;
        if (changeFolder)
        {
            using var dlg = new FolderBrowserDialog { Description = "選擇新的 PDF 輸出資料夾" };
            if (dlg.ShowDialog(this) != DialogResult.OK || string.IsNullOrWhiteSpace(dlg.SelectedPath))
                return;
            overrideFolder = dlg.SelectedPath;
        }

        try
        {
            var result = await _runtime.Pipeline.RetryJobAsync(entry.JobId, overrideFolder);
            ReloadList();
            if (result?.Status == JobStatus.Saved)
            {
                MessageBox.Show(this, $"重試成功：\n{result.OutputPath}", "PrintDrop",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            else
            {
                MessageBox.Show(this, $"重試仍失敗：{result?.ErrorReason ?? "未知錯誤"}", "PrintDrop",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"無法重試：{ex.Message}", "PrintDrop", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void DeleteSelectedHistory()
    {
        var entry = GetSelectedEntry();
        if (entry == null) return;

        bool hasSavedFile = entry.Status == JobStatus.Saved
            && !string.IsNullOrWhiteSpace(entry.OutputPath)
            && File.Exists(entry.OutputPath);

        if (hasSavedFile)
        {
            var dr = MessageBox.Show(
                this,
                $"要同時把硬碟中的 PDF 檔案移至資源回收筒嗎？\n\n{entry.OutputPath}\n\n[是] 移除紀錄並回收檔案\n[否] 僅從歷史清單移除\n[取消] 不動作",
                "刪除紀錄",
                MessageBoxButtons.YesNoCancel,
                MessageBoxIcon.Question);
            if (dr == DialogResult.Cancel) return;
            if (dr == DialogResult.Yes)
            {
                try { new Core.Processing.WindowsFileDeleter().Delete(entry.OutputPath, recycle: true); }
                catch (Exception ex)
                {
                    MessageBox.Show(this, $"刪除檔案失敗：{ex.Message}", "PrintDrop", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }
            }
        }
        else
        {
            var dr = MessageBox.Show(this, $"確定要從歷史清單移除「{entry.FileName}」？", "刪除紀錄",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (dr != DialogResult.Yes) return;
        }

        _runtime.HistoryStore.DeleteHistoryRow(entry.Id);
        ReloadList();
    }

    private void OpenActiveOutputFolder()
    {
        var folder = _runtime.ProfileManager.GetActiveProfileSnapshot().Output.Folder;
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            MessageBox.Show(this, $"目前輸出資料夾不存在：\n{folder}", "PrintDrop", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
    }

    private void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        if (_previewForm != null && !_previewForm.IsDisposed)
            _previewForm.Close();

        if (!_allowClose && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
        }
    }

    private static string FormatSize(long bytes)
    {
        if (bytes <= 0) return "-";
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        return $"{bytes / (1024.0 * 1024.0):F2} MB";
    }

    private sealed record ProfileComboItem(string Id, string Name)
    {
        public override string ToString() => Name;
    }
}
