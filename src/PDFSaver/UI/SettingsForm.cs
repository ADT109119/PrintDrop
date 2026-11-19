using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using PDFSaver.Core.Models;
using PDFSaver.Core.Processing;
using PDFSaver.Services;

namespace PDFSaver.UI;

/// <summary>
/// Tabbed configuration window for Profile management and General/Installer settings.
/// </summary>
public sealed class SettingsForm : Form
{
    private readonly AppRuntime _runtime;
    private readonly ListBox _profileList = new();
    private readonly TextBox _txtProfName = new();
    private readonly ComboBox _cboPaper = new();
    private readonly ComboBox _cboOrientation = new();
    private readonly ComboBox _cboDpi = new();
    private readonly ComboBox _cboColor = new();
    private readonly TextBox _txtFolder = new();
    private readonly TextBox _txtTemplate = new();
    private readonly Label _lblPreview = new();
    private readonly ComboBox _cboCollision = new();
    private readonly NumericUpDown _numMaxPath = new();
    private readonly CheckBox _chkRetEnabled = new();
    private readonly NumericUpDown _numRetFiles = new();
    private readonly NumericUpDown _numRetDays = new();
    private readonly ComboBox _cboRetMode = new();

    private readonly CheckBox _chkAutostart = new();
    private readonly NumericUpDown _numPort = new();
    private readonly TextBox _txtPrinterName = new();
    private readonly NumericUpDown _numMaxJobMb = new();
    private readonly CheckBox _chkBalloon = new();
    private readonly NumericUpDown _numFailedDays = new();
    private readonly NumericUpDown _numFailedMax = new();
    private readonly CheckBox _chkFallbackEnabled = new();
    private readonly NumericUpDown _numFallbackFiles = new();
    private readonly NumericUpDown _numFallbackDays = new();
    private readonly ComboBox _cboFallbackMode = new();
    private readonly Label _lblPrinterStatus = new();

    private string? _editingProfileId;
    private bool _suppressListChange;
    private bool _suppressRetModeConfirm;

    public SettingsForm(AppRuntime runtime)
    {
        _runtime = runtime;

        Text = "PDF-Saver — 設定";
        Icon = AppIcons.CreateNormalIcon();
        Size = new Size(860, 640);
        MinimumSize = new Size(780, 560);
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.Sizable;

        var tabs = new TabControl { Dock = DockStyle.Fill };
        var tabProfiles = new TabPage("Profile 設定");
        var tabGeneral = new TabPage("一般與安裝");

        BuildProfilesTab(tabProfiles);
        BuildGeneralTab(tabGeneral);

        tabs.TabPages.Add(tabProfiles);
        tabs.TabPages.Add(tabGeneral);
        Controls.Add(tabs);

        LoadProfileList();
        LoadGeneralSettings();
        RefreshPrinterStatus();
    }

    private void BuildProfilesTab(TabPage page)
    {
        var split = new SplitContainer { Dock = DockStyle.Fill, SplitterDistance = 220, FixedPanel = FixedPanel.Panel1 };
        page.Controls.Add(split);

        // Left: profile list + buttons
        var leftPanel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8) };
        _profileList.Dock = DockStyle.Fill;
        _profileList.SelectedIndexChanged += (_, _) => OnSelectedProfileChanged();

        var leftButtons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 72, FlowDirection = FlowDirection.LeftToRight };
        var btnAdd = new Button { Text = "新增", Width = 62 };
        var btnDup = new Button { Text = "複製", Width = 62 };
        var btnDel = new Button { Text = "刪除", Width = 62 };
        var btnSetActive = new Button { Text = "設為目前使用", Width = 194 };
        btnAdd.Click += (_, _) => AddNewProfile();
        btnDup.Click += (_, _) => DuplicateSelectedProfile();
        btnDel.Click += (_, _) => DeleteSelectedProfile();
        btnSetActive.Click += (_, _) => SetSelectedProfileActive();
        leftButtons.Controls.AddRange(new Control[] { btnAdd, btnDup, btnDel, btnSetActive });

        leftPanel.Controls.Add(_profileList);
        leftPanel.Controls.Add(leftButtons);
        split.Panel1.Controls.Add(leftPanel);

        // Right: scrollable editor
        var rightScroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(12) };
        var table = new TableLayoutPanel
        {
            AutoSize = true,
            Dock = DockStyle.Top,
            ColumnCount = 3,
            Padding = new Padding(4),
        };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));

        int r = 0;
        void AddRow(string label, Control ctrl, Control? extra = null)
        {
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            table.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 8, 6) }, 0, r);
            ctrl.Dock = DockStyle.Fill;
            ctrl.Margin = new Padding(0, 3, 6, 3);
            if (extra == null)
            {
                table.Controls.Add(ctrl, 1, r);
                table.SetColumnSpan(ctrl, 2);
            }
            else
            {
                table.Controls.Add(ctrl, 1, r);
                extra.Dock = DockStyle.Fill;
                extra.Margin = new Padding(0, 2, 0, 2);
                table.Controls.Add(extra, 2, r);
            }
            r++;
        }

        AddRow("Profile 名稱：", _txtProfName);

        _cboPaper.DropDownStyle = ComboBoxStyle.DropDownList;
        _cboPaper.Items.AddRange(PaperPresets.All.Keys.ToArray<object>());
        AddRow("預設紙張 (IPP)：", _cboPaper);

        _cboOrientation.DropDownStyle = ComboBoxStyle.DropDownList;
        _cboOrientation.Items.AddRange(new object[] { "auto", "portrait", "landscape" });
        AddRow("預設方向 (IPP)：", _cboOrientation);

        _cboDpi.DropDownStyle = ComboBoxStyle.DropDownList;
        _cboDpi.Items.AddRange(new object[] { "150", "300", "600" });
        AddRow("預設 DPI (IPP)：", _cboDpi);

        _cboColor.DropDownStyle = ComboBoxStyle.DropDownList;
        _cboColor.Items.AddRange(new object[] { "color", "gray" });
        AddRow("色彩模式 (IPP)：", _cboColor);

        var lblIppNote = new Label
        {
            Text = "說明：純 IPP 模式下，上述規格會宣告給 Windows IPP 驅動，實際版面仍以來源程式列印設定為準。",
            ForeColor = Color.DimGray,
            AutoSize = true,
            MaximumSize = new Size(460, 0),
            Margin = new Padding(0, 2, 0, 8)
        };
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.Controls.Add(lblIppNote, 1, r);
        table.SetColumnSpan(lblIppNote, 2);
        r++;

        var btnBrowse = new Button { Text = "瀏覽..." };
        btnBrowse.Click += (_, _) =>
        {
            using var dlg = new FolderBrowserDialog { SelectedPath = _txtFolder.Text };
            if (dlg.ShowDialog(this) == DialogResult.OK)
                _txtFolder.Text = dlg.SelectedPath;
        };
        AddRow("輸出資料夾：", _txtFolder, btnBrowse);

        _txtTemplate.TextChanged += (_, _) => UpdateNamingPreview();
        AddRow("命名模板：", _txtTemplate);

        var lblTokens = new Label
        {
            Text = "可用 Token：{yyyy} {MM} {dd} {HH} {mm} {ss} {yyyy-MM-dd} {HHmmss} {datetime} {seq:000} {doc} {user} {profile} {pages} {n}",
            ForeColor = Color.DimGray,
            AutoSize = true,
            MaximumSize = new Size(460, 0),
        };
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.Controls.Add(lblTokens, 1, r);
        table.SetColumnSpan(lblTokens, 2);
        r++;

        _lblPreview.ForeColor = Color.FromArgb(20, 90, 160);
        _lblPreview.AutoSize = true;
        AddRow("檔名預覽：", _lblPreview);

        _cboCollision.DropDownStyle = ComboBoxStyle.DropDownList;
        _cboCollision.Items.AddRange(new object[] { "append", "overwrite", "fail" });
        AddRow("檔名碰撞處理：", _cboCollision);

        _numMaxPath.Minimum = 60;
        _numMaxPath.Maximum = 250;
        _numMaxPath.Value = 200;
        AddRow("最大路徑字元：", _numMaxPath);

        _chkRetEnabled.Text = "啟用保留策略（僅修剪本程式歷史紀錄之檔案，絕不觸碰外部檔案）";
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.Controls.Add(_chkRetEnabled, 1, r);
        table.SetColumnSpan(_chkRetEnabled, 2);
        r++;

        _numRetFiles.Minimum = 0;
        _numRetFiles.Maximum = 100000;
        AddRow("最多保留檔數：", _numRetFiles);

        _numRetDays.Minimum = 0;
        _numRetDays.Maximum = 3650;
        AddRow("最多保留天數：", _numRetDays);

        _cboRetMode.DropDownStyle = ComboBoxStyle.DropDownList;
        _cboRetMode.Items.AddRange(new object[] { "recycle", "delete" });
        _cboRetMode.SelectedIndexChanged += (_, _) => ConfirmPermanentDeleteIfSelected(_cboRetMode);
        AddRow("清理方式：", _cboRetMode);

        var btnSaveProfile = new Button { Text = "儲存此 Profile", Height = 34, Width = 160, Margin = new Padding(0, 12, 0, 6) };
        btnSaveProfile.Click += (_, _) => SaveCurrentProfile();
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.Controls.Add(btnSaveProfile, 1, r);

        rightScroll.Controls.Add(table);
        split.Panel2.Controls.Add(rightScroll);
    }

    private void BuildGeneralTab(TabPage page)
    {
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(14) };
        var panel = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Top, ColumnCount = 2 };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 180));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        int r = 0;
        void AddRow(string label, Control ctrl)
        {
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            panel.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 8, 6) }, 0, r);
            ctrl.Margin = new Padding(0, 3, 0, 3);
            if (ctrl is TextBox) ctrl.Width = 280;
            panel.Controls.Add(ctrl, 1, r);
            r++;
        }

        _chkAutostart.Text = "登入 Windows 時自動啟動（HKCU Run）";
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.Controls.Add(_chkAutostart, 1, r++);

        _chkBalloon.Text = "列印完成／失敗時顯示系統托盤通知";
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.Controls.Add(_chkBalloon, 1, r++);

        _numPort.Minimum = 1;
        _numPort.Maximum = 65535;
        AddRow("本機 IPP 監聽埠號：", _numPort);
        AddRow("虛擬印表機名稱：", _txtPrinterName);

        _numMaxJobMb.Minimum = 1;
        _numMaxJobMb.Maximum = 2048;
        AddRow("單工作大小上限 (MB)：", _numMaxJobMb);

        _numFailedDays.Minimum = 0;
        _numFailedDays.Maximum = 3650;
        AddRow("失敗 PDF 留存天數：", _numFailedDays);

        _numFailedMax.Minimum = 1;
        _numFailedMax.Maximum = 5000;
        AddRow("失敗 PDF 留存上限：", _numFailedMax);

        var failedActions = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight };
        var btnClearFailed = new Button { Text = "立即清除失敗留存", AutoSize = true };
        btnClearFailed.Click += (_, _) => ClearFailedFiles();
        var lblSensitive = new Label
        {
            Text = "安全提示：failed\\ 內含未加密的列印文件內容，請視需求定期清除。",
            ForeColor = Color.Firebrick,
            AutoSize = true,
            Margin = new Padding(8, 6, 0, 0)
        };
        failedActions.Controls.AddRange(new Control[] { btnClearFailed, lblSensitive });
        AddRow("失敗留存管理：", failedActions);

        _chkFallbackEnabled.Text = "對已刪除 Profile 之歷史檔案套用全域保留回退";
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.Controls.Add(_chkFallbackEnabled, 1, r++);

        var fbPanel = new FlowLayoutPanel { AutoSize = true };
        _numFallbackFiles.Maximum = 100000;
        _numFallbackDays.Maximum = 3650;
        _cboFallbackMode.DropDownStyle = ComboBoxStyle.DropDownList;
        _cboFallbackMode.Items.AddRange(new object[] { "recycle", "delete" });
        _cboFallbackMode.SelectedIndexChanged += (_, _) => ConfirmPermanentDeleteIfSelected(_cboFallbackMode);
        fbPanel.Controls.Add(new Label { Text = "最大檔數:", AutoSize = true, Margin = new Padding(0, 6, 4, 0) });
        fbPanel.Controls.Add(_numFallbackFiles);
        fbPanel.Controls.Add(new Label { Text = "天數:", AutoSize = true, Margin = new Padding(8, 6, 4, 0) });
        fbPanel.Controls.Add(_numFallbackDays);
        fbPanel.Controls.Add(new Label { Text = "方式:", AutoSize = true, Margin = new Padding(8, 6, 4, 0) });
        fbPanel.Controls.Add(_cboFallbackMode);
        AddRow("全域回退規則：", fbPanel);

        var btnSaveGeneral = new Button { Text = "儲存一般設定", Width = 140, Height = 32, Margin = new Padding(0, 8, 0, 12) };
        btnSaveGeneral.Click += async (_, _) => await SaveGeneralSettingsAsync();
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.Controls.Add(btnSaveGeneral, 1, r++);

        // Printer installer box
        var grpInstall = new GroupBox { Text = "虛擬印表機安裝與修復（UAC 提權）", Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(10) };
        var instFlow = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1 };
        _lblPrinterStatus.AutoSize = true;
        _lblPrinterStatus.Margin = new Padding(0, 4, 0, 8);

        var instBtns = new FlowLayoutPanel { AutoSize = true };
        var btnInstall = new Button { Text = "安裝印表機", Width = 100 };
        var btnRepair = new Button { Text = "修復印表機", Width = 100 };
        var btnUninstall = new Button { Text = "移除印表機", Width = 100 };
        var btnTestPrint = new Button { Text = "送出測試頁", Width = 100 };
        btnInstall.Click += async (_, _) => await RunElevatedInstallerAsync("--install");
        btnRepair.Click += async (_, _) => await RunElevatedInstallerAsync("--repair");
        btnUninstall.Click += async (_, _) => await RunElevatedInstallerAsync("--uninstall");
        btnTestPrint.Click += (_, _) => SendSelfTestPage();
        instBtns.Controls.AddRange(new Control[] { btnInstall, btnRepair, btnUninstall, btnTestPrint });

        instFlow.Controls.Add(_lblPrinterStatus);
        instFlow.Controls.Add(instBtns);
        grpInstall.Controls.Add(instFlow);

        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.Controls.Add(grpInstall, 0, r);
        panel.SetColumnSpan(grpInstall, 2);
        r++;

        // Bundle export/import/reset
        var bundleBtns = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 12, 0, 0) };
        var btnExport = new Button { Text = "匯出設定...", Width = 105 };
        var btnImport = new Button { Text = "匯入設定...", Width = 105 };
        var btnReset = new Button { Text = "重設預設值", Width = 105 };
        btnExport.Click += (_, _) => ExportSettingsBundle();
        btnImport.Click += async (_, _) => await ImportSettingsBundleAsync();
        btnReset.Click += async (_, _) => await ResetDefaultsAsync();
        bundleBtns.Controls.AddRange(new Control[] { btnExport, btnImport, btnReset });

        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.Controls.Add(bundleBtns, 0, r);
        panel.SetColumnSpan(bundleBtns, 2);

        scroll.Controls.Add(panel);
        page.Controls.Add(scroll);
    }

    private void LoadProfileList(string? selectId = null)
    {
        _suppressListChange = true;
        try
        {
            _profileList.Items.Clear();
            var profiles = _runtime.ProfileManager.GetProfiles();
            var activeId = _runtime.ProfileManager.GetSettings().ActiveProfileId;
            string targetId = selectId ?? _editingProfileId ?? activeId;
            int selectIdx = 0;

            for (int i = 0; i < profiles.Count; i++)
            {
                var p = profiles[i];
                _profileList.Items.Add(new ProfileListItem(p.Id, p.Id == activeId ? $"{p.Name} [預設]" : p.Name));
                if (p.Id == targetId) selectIdx = i;
            }
            if (_profileList.Items.Count > 0)
                _profileList.SelectedIndex = selectIdx;
        }
        finally
        {
            _suppressListChange = false;
        }
        OnSelectedProfileChanged();
    }

    private void OnSelectedProfileChanged()
    {
        if (_suppressListChange) return;
        if (_profileList.SelectedItem is not ProfileListItem item) return;
        var p = _runtime.ProfileManager.GetProfile(item.Id);
        if (p == null) return;

        _editingProfileId = p.Id;
        _txtProfName.Text = p.Name;
        _cboPaper.SelectedItem = PaperPresets.All.ContainsKey(p.IppDefaults.PaperPreset) ? p.IppDefaults.PaperPreset : "A4";
        _cboOrientation.SelectedItem = _cboOrientation.Items.Contains(p.IppDefaults.Orientation) ? p.IppDefaults.Orientation : "auto";
        _cboDpi.SelectedItem = _cboDpi.Items.Contains(p.IppDefaults.Dpi.ToString(CultureInfo.InvariantCulture))
            ? p.IppDefaults.Dpi.ToString(CultureInfo.InvariantCulture)
            : "300";
        _cboColor.SelectedItem = _cboColor.Items.Contains(p.IppDefaults.ColorMode) ? p.IppDefaults.ColorMode : "color";

        _txtFolder.Text = p.Output.Folder;
        _txtTemplate.Text = p.Naming.Template;
        _cboCollision.SelectedItem = _cboCollision.Items.Contains(p.Naming.Collision) ? p.Naming.Collision : "append";
        _numMaxPath.Value = Math.Clamp(p.Naming.MaxPathChars, 60, 250);

        _chkRetEnabled.Checked = p.Retention.Enabled;
        _numRetFiles.Value = Math.Clamp(p.Retention.MaxFiles, 0, 100000);
        _numRetDays.Value = Math.Clamp(p.Retention.MaxAgeDays, 0, 3650);
        _suppressRetModeConfirm = true;
        _cboRetMode.SelectedItem = _cboRetMode.Items.Contains(p.Retention.Mode) ? p.Retention.Mode : "recycle";
        _suppressRetModeConfirm = false;

        UpdateNamingPreview();
    }

    private void UpdateNamingPreview()
    {
        var tempNaming = new NamingOptions
        {
            Template = _txtTemplate.Text,
            Collision = _cboCollision.SelectedItem?.ToString() ?? "append",
            MaxPathChars = (int)_numMaxPath.Value,
            Sanitize = "strict"
        };
        var tempProfile = new PrintProfile
        {
            Name = string.IsNullOrWhiteSpace(_txtProfName.Text) ? "Profile" : _txtProfName.Text,
            Output = new OutputOptions { Folder = _txtFolder.Text }
        };
        _lblPreview.Text = NamingEngine.RenderPreview(tempNaming, tempProfile);
    }

    private void ConfirmPermanentDeleteIfSelected(ComboBox combo)
    {
        if (_suppressRetModeConfirm) return;
        if (combo.SelectedItem?.ToString() != "delete") return;

        var dr = MessageBox.Show(
            this,
            "「delete」模式將永久刪除超過保留條件的 PDF（不進資源回收筒），確定要使用永久刪除嗎？",
            "確認永久刪除模式",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning);
        if (dr != DialogResult.Yes)
        {
            _suppressRetModeConfirm = true;
            combo.SelectedItem = "recycle";
            _suppressRetModeConfirm = false;
        }
    }

    private void SaveCurrentProfile()
    {
        if (string.IsNullOrWhiteSpace(_editingProfileId)) return;
        var existing = _runtime.ProfileManager.GetProfile(_editingProfileId);
        if (existing == null) return;

        var folder = _txtFolder.Text.Trim();
        if (string.IsNullOrWhiteSpace(folder))
        {
            MessageBox.Show(this, "請指定輸出資料夾。", "PDF-Saver", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (!Directory.Exists(folder))
        {
            var dr = MessageBox.Show(this, $"輸出資料夾不存在：\n{folder}\n\n要立即建立嗎？", "建立資料夾",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (dr == DialogResult.Yes)
            {
                try { Directory.CreateDirectory(folder); }
                catch (Exception ex)
                {
                    MessageBox.Show(this, $"建立失敗：{ex.Message}", "PDF-Saver", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }
            }
        }

        existing.Name = string.IsNullOrWhiteSpace(_txtProfName.Text) ? "未命名 Profile" : _txtProfName.Text.Trim();
        existing.IppDefaults.PaperPreset = _cboPaper.SelectedItem?.ToString() ?? "A4";
        existing.IppDefaults.Orientation = _cboOrientation.SelectedItem?.ToString() ?? "auto";
        existing.IppDefaults.Dpi = int.TryParse(_cboDpi.SelectedItem?.ToString(), out var dpi) ? dpi : 300;
        existing.IppDefaults.ColorMode = _cboColor.SelectedItem?.ToString() ?? "color";
        existing.Output.Folder = folder;
        existing.Naming.Template = _txtTemplate.Text.Trim();
        existing.Naming.Collision = _cboCollision.SelectedItem?.ToString() ?? "append";
        existing.Naming.MaxPathChars = (int)_numMaxPath.Value;
        existing.Retention.Enabled = _chkRetEnabled.Checked;
        existing.Retention.MaxFiles = (int)_numRetFiles.Value;
        existing.Retention.MaxAgeDays = (int)_numRetDays.Value;
        existing.Retention.Mode = _cboRetMode.SelectedItem?.ToString() ?? "recycle";

        _runtime.ProfileManager.UpsertProfile(existing);
        LoadProfileList(existing.Id);
        MessageBox.Show(this, $"已儲存 Profile「{existing.Name}」。", "PDF-Saver", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private void AddNewProfile()
    {
        var p = PrintProfile.CreateDefault(_runtime.ProfileManager.GetActiveProfileSnapshot().Output.Folder);
        p.Name = $"新 Profile {_runtime.ProfileManager.GetProfiles().Count + 1}";
        _runtime.ProfileManager.UpsertProfile(p);
        LoadProfileList(p.Id);
    }

    private void DuplicateSelectedProfile()
    {
        if (string.IsNullOrWhiteSpace(_editingProfileId)) return;
        var src = _runtime.ProfileManager.GetProfile(_editingProfileId);
        if (src == null) return;
        var copy = src.Clone();
        copy.Id = Guid.NewGuid().ToString("D");
        copy.Name = $"{src.Name} (複本)";
        _runtime.ProfileManager.UpsertProfile(copy);
        LoadProfileList(copy.Id);
    }

    private void DeleteSelectedProfile()
    {
        if (string.IsNullOrWhiteSpace(_editingProfileId)) return;
        if (_runtime.ProfileManager.GetProfiles().Count <= 1)
        {
            MessageBox.Show(this, "至少須保留一個 Profile，無法刪除最後一筆。", "PDF-Saver",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        var target = _runtime.ProfileManager.GetProfile(_editingProfileId);
        if (target == null) return;

        var dr = MessageBox.Show(this, $"確定刪除 Profile「{target.Name}」？\n（過往歷史紀錄仍會保留原名稱。）",
            "刪除 Profile", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (dr != DialogResult.Yes) return;

        _runtime.ProfileManager.DeleteProfile(target.Id);
        LoadProfileList();
    }

    private void SetSelectedProfileActive()
    {
        if (string.IsNullOrWhiteSpace(_editingProfileId)) return;
        _runtime.ProfileManager.SetActiveProfile(_editingProfileId);
        LoadProfileList(_editingProfileId);
    }

    private void LoadGeneralSettings()
    {
        var s = _runtime.ProfileManager.GetSettings();
        _chkAutostart.Checked = s.AutostartEnabled;
        _chkBalloon.Checked = s.ShowBalloonNotifications;
        _numPort.Value = Math.Clamp(s.ListenPort, 1, 65535);
        _txtPrinterName.Text = s.PrinterName;
        _numMaxJobMb.Value = Math.Clamp(s.MaxJobSizeMb, 1, 2048);
        _numFailedDays.Value = Math.Clamp(s.FailedRetentionDays, 0, 3650);
        _numFailedMax.Value = Math.Clamp(s.FailedMaxFiles, 1, 5000);

        _chkFallbackEnabled.Checked = s.FallbackRetention.Enabled;
        _numFallbackFiles.Value = Math.Clamp(s.FallbackRetention.MaxFiles, 0, 100000);
        _numFallbackDays.Value = Math.Clamp(s.FallbackRetention.MaxAgeDays, 0, 3650);
        _suppressRetModeConfirm = true;
        _cboFallbackMode.SelectedItem = _cboFallbackMode.Items.Contains(s.FallbackRetention.Mode) ? s.FallbackRetention.Mode : "recycle";
        _suppressRetModeConfirm = false;
    }

    private async Task SaveGeneralSettingsAsync()
    {
        var oldSettings = _runtime.ProfileManager.GetSettings();
        int newPort = (int)_numPort.Value;
        string printerName = string.IsNullOrWhiteSpace(_txtPrinterName.Text) ? "PDF-Saver" : _txtPrinterName.Text.Trim();

        _runtime.ProfileManager.UpdateSettings(s =>
        {
            s.AutostartEnabled = _chkAutostart.Checked;
            s.ShowBalloonNotifications = _chkBalloon.Checked;
            s.ListenPort = newPort;
            s.PrinterName = printerName;
            s.MaxJobSizeMb = (int)_numMaxJobMb.Value;
            s.FailedRetentionDays = (int)_numFailedDays.Value;
            s.FailedMaxFiles = (int)_numFailedMax.Value;
            s.FallbackRetention = new RetentionOptions
            {
                Enabled = _chkFallbackEnabled.Checked,
                MaxFiles = (int)_numFallbackFiles.Value,
                MaxAgeDays = (int)_numFallbackDays.Value,
                Mode = _cboFallbackMode.SelectedItem?.ToString() ?? "recycle",
            };
        });

        try
        {
            var exeTarget = File.Exists(_runtime.Paths.InstalledExePath)
                ? _runtime.Paths.InstalledExePath
                : (Environment.ProcessPath ?? _runtime.Paths.InstalledExePath);
            _runtime.AutostartService.SetEnabled(_chkAutostart.Checked, exeTarget);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"寫入開機自啟失敗：{ex.Message}", "PDF-Saver", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        if (oldSettings.ListenPort != newPort)
            await _runtime.RestartListenerAsync();

        RefreshPrinterStatus();
        MessageBox.Show(this, "已儲存一般設定。", "PDF-Saver", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private void ClearFailedFiles()
    {
        if (!Directory.Exists(_runtime.Paths.FailedDir)) return;
        var files = Directory.GetFiles(_runtime.Paths.FailedDir, "*.pdf");
        if (files.Length == 0)
        {
            MessageBox.Show(this, "目前沒有失敗留存的 PDF 檔案。", "PDF-Saver", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        var dr = MessageBox.Show(this, $"確定永久清除 {files.Length} 個失敗留存的 PDF 檔案？\n清除後對應的歷史列將無法重試。",
            "立即清除失敗留存", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
        if (dr != DialogResult.Yes) return;

        int deleted = 0;
        foreach (var f in files)
        {
            try { File.Delete(f); deleted++; } catch { }
        }
        MessageBox.Show(this, $"已清除 {deleted} 個檔案。", "PDF-Saver", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private void RefreshPrinterStatus()
    {
        var name = string.IsNullOrWhiteSpace(_txtPrinterName.Text)
            ? _runtime.ProfileManager.GetSettings().PrinterName
            : _txtPrinterName.Text.Trim();
        var info = _runtime.PrinterService.GetPrinterInfo(name);
        if (!info.Exists)
        {
            _lblPrinterStatus.Text = $"印表機「{name}」：尚未安裝";
            _lblPrinterStatus.ForeColor = Color.Firebrick;
        }
        else
        {
            _lblPrinterStatus.Text = $"印表機「{info.Name}」：已安裝（驅動：{info.DriverName}，連接埠：{info.PortName}）";
            _lblPrinterStatus.ForeColor = string.Equals(info.DriverName, "Microsoft IPP Class Driver", StringComparison.OrdinalIgnoreCase)
                ? Color.DarkGreen
                : Color.DarkOrange;
        }
    }

    private async Task RunElevatedInstallerAsync(string verb)
    {
        var s = _runtime.ProfileManager.GetSettings();
        int port = (int)_numPort.Value;
        string printer = string.IsNullOrWhiteSpace(_txtPrinterName.Text) ? s.PrinterName : _txtPrinterName.Text.Trim();

        if (verb != "--uninstall")
            await _runtime.StopListenerAsync();

        Enabled = false;
        try
        {
            var res = await InstallerCli.LaunchElevatedAsync(verb, port, printer, s.PrinterUuid);
            if (verb == "--install" && res.ExitCode == 0 && _chkAutostart.Checked)
            {
                var exeTarget = File.Exists(_runtime.Paths.InstalledExePath)
                    ? _runtime.Paths.InstalledExePath
                    : (Environment.ProcessPath ?? _runtime.Paths.InstalledExePath);
                try { _runtime.AutostartService.SetEnabled(true, exeTarget); } catch { }
            }

            MessageBox.Show(
                this,
                res.Message,
                res.ExitCode == 0 ? "PDF-Saver 安裝精靈" : "PDF-Saver 安裝失敗",
                MessageBoxButtons.OK,
                res.ExitCode == 0 ? MessageBoxIcon.Information : MessageBoxIcon.Error);
        }
        finally
        {
            Enabled = true;
            if (verb != "--uninstall")
                _runtime.StartListener();
            RefreshPrinterStatus();
        }
    }

    private void SendSelfTestPage()
    {
        var s = _runtime.ProfileManager.GetSettings();
        string printer = string.IsNullOrWhiteSpace(_txtPrinterName.Text) ? s.PrinterName : _txtPrinterName.Text.Trim();
        try
        {
            _runtime.PrinterService.SendSelfTestPage(printer, "PDF-Saver Test Page");
            MessageBox.Show(this, $"已送出測試頁至「{printer}」，請稍候查看托盤通知或歷史清單。", "PDF-Saver",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"送出測試頁失敗：{ex.Message}", "PDF-Saver", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void ExportSettingsBundle()
    {
        using var dlg = new SaveFileDialog { Filter = "JSON (*.json)|*.json", FileName = "pdfsaver-settings.json" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        _runtime.ProfileManager.ExportBundle(dlg.FileName);
        MessageBox.Show(this, "設定匯出完成。", "PDF-Saver", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private async Task ImportSettingsBundleAsync()
    {
        using var dlg = new OpenFileDialog { Filter = "JSON (*.json)|*.json" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            _runtime.ProfileManager.ImportBundle(dlg.FileName);
            LoadProfileList();
            LoadGeneralSettings();
            await _runtime.RestartListenerAsync();
            MessageBox.Show(this, "設定匯入完成。", "PDF-Saver", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"匯入失敗：{ex.Message}", "PDF-Saver", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private async Task ResetDefaultsAsync()
    {
        var dr = MessageBox.Show(this, "確定將所有 Profile 與一般設定重設為預設值？（歷史紀錄不受影響）", "重設預設值",
            MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
        if (dr != DialogResult.Yes) return;

        _runtime.ProfileManager.ResetToDefaults();
        LoadProfileList();
        LoadGeneralSettings();
        await _runtime.RestartListenerAsync();
        MessageBox.Show(this, "已重設為預設值。", "PDF-Saver", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private sealed record ProfileListItem(string Id, string Display)
    {
        public override string ToString() => Display;
    }
}
