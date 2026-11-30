using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Reflection;
using System.Windows.Forms;
using PDFSaver.Core.Models;
using PDFSaver.Core.Processing;
using PDFSaver.Services;

namespace PDFSaver.UI;

/// <summary>
/// Tabbed configuration window for Profile management, General/Installer settings, and About information.
/// </summary>
public sealed class SettingsForm : Form
{
    private readonly AppRuntime _runtime;
    private readonly ListBox _profileList = new();
    private readonly TextBox _txtProfName = new();
    private readonly ComboBox _cboPaper = new();
    private readonly NumericUpDown _numCustomWidth = new();
    private readonly NumericUpDown _numCustomHeight = new();
    private readonly ComboBox _cboResizeMode = new();
    private readonly NumericUpDown _numOffsetX = new();
    private readonly NumericUpDown _numOffsetY = new();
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
    private Image? _aboutLogo;
    private Font? _aboutTitleFont;

    private string? _editingProfileId;
    private bool _suppressListChange;
    private bool _suppressRetModeConfirm;

    public SettingsForm(AppRuntime runtime)
    {
        _runtime = runtime;

        Text = "PrintDrop — 設定";
        Icon = AppIcons.CreateNormalIcon();
        Size = new Size(980, 740);
        MinimumSize = new Size(900, 640);
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.Sizable;

        var tabs = new TabControl { Dock = DockStyle.Fill };
        var tabProfiles = new TabPage("Profile 設定");
        var tabGeneral = new TabPage("一般與安裝");
        var tabAbout = new TabPage("關於");

        BuildProfilesTab(tabProfiles);
        BuildGeneralTab(tabGeneral);
        BuildAboutTab(tabAbout);

        tabs.TabPages.Add(tabProfiles);
        tabs.TabPages.Add(tabGeneral);
        tabs.TabPages.Add(tabAbout);
        Controls.Add(tabs);

        Disposed += (_, _) =>
        {
            _aboutLogo?.Dispose();
            _aboutTitleFont?.Dispose();
        };

        LoadProfileList();
        LoadGeneralSettings();
        RefreshPrinterStatus();
    }

    private static Button CreateButton(string text, int minWidth = 96, int minHeight = 32) => new()
    {
        Text = text,
        AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink,
        MinimumSize = new Size(minWidth, minHeight),
        Padding = new Padding(10, 4, 10, 4),
        Margin = new Padding(0, 0, 8, 6),
    };

    private void BuildProfilesTab(TabPage page)
    {
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 260));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        page.Controls.Add(layout);

        // Left: profile list + buttons
        var leftPanel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8), Margin = new Padding(0) };
        _profileList.Dock = DockStyle.Fill;
        _profileList.SelectedIndexChanged += (_, _) => OnSelectedProfileChanged();

        var leftButtons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            Padding = new Padding(0, 6, 0, 0)
        };
        var btnAdd = CreateButton("新增", 68, 30);
        var btnDup = CreateButton("複製", 68, 30);
        var btnDel = CreateButton("刪除", 68, 30);
        var btnSetActive = CreateButton("設為目前使用", 218, 32);
        btnAdd.Click += (_, _) => AddNewProfile();
        btnDup.Click += (_, _) => DuplicateSelectedProfile();
        btnDel.Click += (_, _) => DeleteSelectedProfile();
        btnSetActive.Click += (_, _) => SetSelectedProfileActive();
        leftButtons.Controls.AddRange(new Control[] { btnAdd, btnDup, btnDel, btnSetActive });

        leftPanel.Controls.Add(_profileList);
        leftPanel.Controls.Add(leftButtons);
        layout.Controls.Add(leftPanel, 0, 0);

        // Right: scrollable editor
        var rightScroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(12), Margin = new Padding(0) };
        var table = new TableLayoutPanel
        {
            AutoSize = true,
            Dock = DockStyle.Top,
            ColumnCount = 3,
            Padding = new Padding(4, 4, 16, 12),
        };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        int r = 0;
        void AddRow(string label, Control ctrl, Control? extra = null)
        {
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            table.Controls.Add(new Label
            {
                Text = label,
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0, 7, 10, 7)
            }, 0, r);
            ctrl.Dock = DockStyle.Fill;
            ctrl.Margin = new Padding(0, 4, 8, 4);
            if (extra == null)
            {
                table.Controls.Add(ctrl, 1, r);
                table.SetColumnSpan(ctrl, 2);
            }
            else
            {
                table.Controls.Add(ctrl, 1, r);
                extra.Anchor = AnchorStyles.Left;
                extra.Margin = new Padding(0, 2, 0, 2);
                table.Controls.Add(extra, 2, r);
            }
            r++;
        }

        AddRow("Profile 名稱：", _txtProfName);

        _cboPaper.DropDownStyle = ComboBoxStyle.DropDownList;
        _cboPaper.Items.AddRange(PaperPresets.SelectableNames.ToArray<object>());
        _cboPaper.SelectedIndexChanged += (_, _) => UpdateCustomPaperInputsState();
        AddRow("預設紙張 (IPP)：", _cboPaper);

        var customPanel = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true,
            MaximumSize = new Size(420, 0),
        };
        _numCustomWidth.DecimalPlaces = 1;
        _numCustomWidth.Increment = 1m;
        _numCustomWidth.Minimum = (decimal)PaperPresets.MinDimensionMm;
        _numCustomWidth.Maximum = (decimal)PaperPresets.MaxDimensionMm;
        _numCustomWidth.Width = 84;
        _numCustomHeight.DecimalPlaces = 1;
        _numCustomHeight.Increment = 1m;
        _numCustomHeight.Minimum = (decimal)PaperPresets.MinDimensionMm;
        _numCustomHeight.Maximum = (decimal)PaperPresets.MaxDimensionMm;
        _numCustomHeight.Width = 84;
        customPanel.Controls.Add(new Label { Text = "寬:", AutoSize = true, Margin = new Padding(0, 7, 4, 0) });
        customPanel.Controls.Add(_numCustomWidth);
        customPanel.Controls.Add(new Label { Text = "× 高:", AutoSize = true, Margin = new Padding(8, 7, 4, 0) });
        customPanel.Controls.Add(_numCustomHeight);
        customPanel.Controls.Add(new Label { Text = "mm（選 Custom 啟用）", AutoSize = true, ForeColor = Color.DimGray, Margin = new Padding(6, 7, 0, 0) });
        AddRow("自訂尺寸 (mm)：", customPanel);

        _cboResizeMode.DropDownStyle = ComboBoxStyle.DropDownList;
        _cboResizeMode.Items.AddRange(new object[]
        {
            new ResizeModeItem(PageLayoutOptions.ResizeModePreserve, "1:1 原比例對位（不縮放，適合套表／標籤）"),
            new ResizeModeItem(PageLayoutOptions.ResizeModeFit, "等比縮放貼合目標尺寸")
        });
        AddRow("尺寸調整模式：", _cboResizeMode);

        var offsetPanel = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true,
            MaximumSize = new Size(420, 0),
        };
        _numOffsetX.DecimalPlaces = 1;
        _numOffsetX.Increment = 0.5m;
        _numOffsetX.Minimum = -500m;
        _numOffsetX.Maximum = 500m;
        _numOffsetX.Width = 78;
        _numOffsetY.DecimalPlaces = 1;
        _numOffsetY.Increment = 0.5m;
        _numOffsetY.Minimum = -500m;
        _numOffsetY.Maximum = 500m;
        _numOffsetY.Width = 78;
        offsetPanel.Controls.Add(new Label { Text = "水平 X (+右/-左):", AutoSize = true, Margin = new Padding(0, 7, 4, 0) });
        offsetPanel.Controls.Add(_numOffsetX);
        offsetPanel.Controls.Add(new Label { Text = "垂直 Y (+下/-上):", AutoSize = true, Margin = new Padding(8, 7, 4, 0) });
        offsetPanel.Controls.Add(_numOffsetY);
        offsetPanel.Controls.Add(new Label { Text = "mm", AutoSize = true, ForeColor = Color.DimGray, Margin = new Padding(4, 7, 0, 0) });
        AddRow("列印位置偏移：", offsetPanel);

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
            Text = "說明：規格會宣告給 Windows IPP 驅動；若選擇 Custom 或設定列印位置偏移 (X/Y)，存檔前會自動套用 PDF 頁面尺寸與座標平移。",
            ForeColor = Color.DimGray,
            AutoSize = true,
            MaximumSize = new Size(420, 0),
            Margin = new Padding(0, 2, 0, 8)
        };
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.Controls.Add(lblIppNote, 1, r);
        table.SetColumnSpan(lblIppNote, 2);
        r++;

        var btnBrowse = CreateButton("瀏覽...", 88, 28);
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
            MaximumSize = new Size(420, 0),
        };
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.Controls.Add(lblTokens, 1, r);
        table.SetColumnSpan(lblTokens, 2);
        r++;

        _lblPreview.ForeColor = Color.FromArgb(20, 90, 160);
        _lblPreview.AutoSize = true;
        _lblPreview.MaximumSize = new Size(420, 0);
        AddRow("檔名預覽：", _lblPreview);

        _cboCollision.DropDownStyle = ComboBoxStyle.DropDownList;
        _cboCollision.Items.AddRange(new object[] { "append", "overwrite", "fail" });
        AddRow("檔名碰撞處理：", _cboCollision);

        _numMaxPath.Minimum = 60;
        _numMaxPath.Maximum = 250;
        _numMaxPath.Value = 200;
        AddRow("最大路徑字元：", _numMaxPath);

        _chkRetEnabled.Text = "啟用保留策略（僅修剪本程式歷史紀錄之檔案，絕不觸碰外部檔案）";
        _chkRetEnabled.AutoSize = true;
        _chkRetEnabled.MaximumSize = new Size(420, 0);
        _chkRetEnabled.Margin = new Padding(0, 6, 0, 6);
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

        var btnSaveProfile = CreateButton("儲存此 Profile", 160, 34);
        btnSaveProfile.Margin = new Padding(0, 12, 0, 6);
        btnSaveProfile.Click += (_, _) => SaveCurrentProfile();
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.Controls.Add(btnSaveProfile, 1, r);

        rightScroll.Controls.Add(table);
        layout.Controls.Add(rightScroll, 1, 0);
    }

    private void BuildGeneralTab(TabPage page)
    {
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(14) };
        var panel = new TableLayoutPanel
        {
            AutoSize = true,
            Dock = DockStyle.Top,
            ColumnCount = 2,
            Padding = new Padding(4, 4, 16, 12)
        };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        int r = 0;
        void AddRow(string label, Control ctrl)
        {
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            panel.Controls.Add(new Label
            {
                Text = label,
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0, 7, 12, 7)
            }, 0, r);
            ctrl.Margin = new Padding(0, 4, 0, 4);
            if (ctrl is TextBox) ctrl.Width = 300;
            panel.Controls.Add(ctrl, 1, r);
            r++;
        }

        _chkAutostart.Text = "登入 Windows 時自動啟動（HKCU Run）";
        _chkAutostart.AutoSize = true;
        _chkAutostart.Margin = new Padding(0, 5, 0, 5);
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.Controls.Add(_chkAutostart, 1, r++);

        _chkBalloon.Text = "列印完成／失敗時顯示系統托盤通知";
        _chkBalloon.AutoSize = true;
        _chkBalloon.Margin = new Padding(0, 5, 0, 5);
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.Controls.Add(_chkBalloon, 1, r++);

        _numPort.Minimum = 1;
        _numPort.Maximum = 65535;
        _numPort.Width = 110;
        AddRow("本機 IPP 監聽埠號：", _numPort);
        AddRow("虛擬印表機名稱：", _txtPrinterName);

        _numMaxJobMb.Minimum = 1;
        _numMaxJobMb.Maximum = 2048;
        _numMaxJobMb.Width = 110;
        AddRow("單工作大小上限 (MB)：", _numMaxJobMb);

        _numFailedDays.Minimum = 0;
        _numFailedDays.Maximum = 3650;
        _numFailedDays.Width = 110;
        AddRow("失敗 PDF 留存天數：", _numFailedDays);

        _numFailedMax.Minimum = 1;
        _numFailedMax.Maximum = 5000;
        _numFailedMax.Width = 110;
        AddRow("失敗 PDF 留存上限：", _numFailedMax);

        var failedActions = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            MaximumSize = new Size(640, 0)
        };
        var btnClearFailed = CreateButton("立即清除失敗留存", 145, 32);
        btnClearFailed.Click += (_, _) => ClearFailedFiles();
        var lblSensitive = new Label
        {
            Text = "安全提示：failed\\ 內含未加密的列印文件內容，請視需求定期清除。",
            ForeColor = Color.Firebrick,
            AutoSize = true,
            MaximumSize = new Size(560, 0),
            Margin = new Padding(4, 7, 0, 4)
        };
        failedActions.Controls.AddRange(new Control[] { btnClearFailed, lblSensitive });
        AddRow("失敗留存管理：", failedActions);

        _chkFallbackEnabled.Text = "對已刪除 Profile 之歷史檔案套用全域保留回退";
        _chkFallbackEnabled.AutoSize = true;
        _chkFallbackEnabled.MaximumSize = new Size(620, 0);
        _chkFallbackEnabled.Margin = new Padding(0, 6, 0, 6);
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.Controls.Add(_chkFallbackEnabled, 1, r++);

        var fbPanel = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true
        };
        _numFallbackFiles.Maximum = 100000;
        _numFallbackFiles.Width = 90;
        _numFallbackDays.Maximum = 3650;
        _numFallbackDays.Width = 90;
        _cboFallbackMode.DropDownStyle = ComboBoxStyle.DropDownList;
        _cboFallbackMode.Width = 110;
        _cboFallbackMode.Items.AddRange(new object[] { "recycle", "delete" });
        _cboFallbackMode.SelectedIndexChanged += (_, _) => ConfirmPermanentDeleteIfSelected(_cboFallbackMode);
        fbPanel.Controls.Add(new Label { Text = "最大檔數:", AutoSize = true, Margin = new Padding(0, 7, 4, 0) });
        fbPanel.Controls.Add(_numFallbackFiles);
        fbPanel.Controls.Add(new Label { Text = "天數:", AutoSize = true, Margin = new Padding(10, 7, 4, 0) });
        fbPanel.Controls.Add(_numFallbackDays);
        fbPanel.Controls.Add(new Label { Text = "方式:", AutoSize = true, Margin = new Padding(10, 7, 4, 0) });
        fbPanel.Controls.Add(_cboFallbackMode);
        AddRow("全域回退規則：", fbPanel);

        var btnSaveGeneral = CreateButton("儲存一般設定", 150, 34);
        btnSaveGeneral.Margin = new Padding(0, 8, 0, 14);
        btnSaveGeneral.Click += async (_, _) => await SaveGeneralSettingsAsync();
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.Controls.Add(btnSaveGeneral, 1, r++);

        // Printer installer box
        var grpInstall = new GroupBox
        {
            Text = "虛擬印表機安裝與修復（UAC 提權）",
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(12)
        };
        var instFlow = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 1
        };
        _lblPrinterStatus.AutoSize = true;
        _lblPrinterStatus.MaximumSize = new Size(680, 0);
        _lblPrinterStatus.Margin = new Padding(0, 4, 0, 10);

        var instBtns = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true
        };
        var btnInstall = CreateButton("安裝印表機", 115, 32);
        var btnRepair = CreateButton("修復印表機", 115, 32);
        var btnUninstall = CreateButton("移除印表機", 115, 32);
        var btnTestPrint = CreateButton("送出測試頁", 115, 32);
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
        var bundleBtns = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true,
            Margin = new Padding(0, 12, 0, 6)
        };
        var btnExport = CreateButton("匯出設定...", 115, 32);
        var btnImport = CreateButton("匯入設定...", 115, 32);
        var btnReset = CreateButton("重設預設值", 115, 32);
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

    private void BuildAboutTab(TabPage page)
    {
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(14) };
        var root = new TableLayoutPanel
        {
            AutoSize = true,
            Dock = DockStyle.Top,
            ColumnCount = 1,
            Padding = new Padding(4, 4, 16, 16)
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        // 1. Header: App icon, name, version & tagline
        var header = new TableLayoutPanel
        {
            AutoSize = true,
            Dock = DockStyle.Top,
            ColumnCount = 2,
            Margin = new Padding(0, 0, 0, 12)
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 88));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        _aboutLogo = LoadAboutLogo();
        var picLogo = new PictureBox
        {
            Size = new Size(72, 72),
            SizeMode = PictureBoxSizeMode.Zoom,
            Image = _aboutLogo,
            Margin = new Padding(0, 4, 12, 4)
        };
        header.Controls.Add(picLogo, 0, 0);

        var metaPanel = new TableLayoutPanel
        {
            AutoSize = true,
            Dock = DockStyle.Top,
            ColumnCount = 1,
            Margin = new Padding(0)
        };
        metaPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        _aboutTitleFont = new Font(Font.FontFamily, 15f, FontStyle.Bold, GraphicsUnit.Point);
        var lblTitle = new Label
        {
            Text = "PrintDrop",
            Font = _aboutTitleFont,
            AutoSize = true,
            MaximumSize = new Size(560, 0),
            Margin = new Padding(0, 0, 0, 2)
        };
        var lblVersion = new Label
        {
            Text = $"版本 {GetDisplayVersion()}（Pure IPP 2.0 rev4 架構） · .NET {Environment.Version.Major}.{Environment.Version.Minor}",
            ForeColor = Color.FromArgb(24, 90, 157),
            AutoSize = true,
            MaximumSize = new Size(560, 0),
            Margin = new Padding(0, 0, 0, 4)
        };
        var lblDesc = new Label
        {
            Text = "一印即存、免「另存新檔」對話框的 Windows 原生 IPP 2.0 虛擬 PDF 印表機工具（原開發代號：PDF-Saver）。",
            AutoSize = true,
            MaximumSize = new Size(560, 0),
            Margin = new Padding(0, 0, 0, 4)
        };
        var lblCopyright = new Label
        {
            Text = "Copyright (c) 2026 ADT109119 · 以 MIT License 授權釋出（零 GPL / AGPL 相依元件）",
            ForeColor = Color.DimGray,
            AutoSize = true,
            MaximumSize = new Size(560, 0),
            Margin = new Padding(0)
        };

        metaPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        metaPanel.Controls.Add(lblTitle, 0, 0);
        metaPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        metaPanel.Controls.Add(lblVersion, 0, 1);
        metaPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        metaPanel.Controls.Add(lblDesc, 0, 2);
        metaPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        metaPanel.Controls.Add(lblCopyright, 0, 3);
        header.Controls.Add(metaPanel, 1, 0);

        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.Controls.Add(header, 0, 0);

        static GroupBox CreateSectionBox(string title) => new()
        {
            Text = title,
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(12, 8, 12, 10),
            Margin = new Padding(0, 0, 0, 10)
        };

        // 2. Local data & logs shortcuts
        var grpPaths = CreateSectionBox("本機設定、工作區與日誌目錄");
        var pathsTable = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 3,
            Padding = new Padding(2)
        };
        pathsTable.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        pathsTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        pathsTable.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        int pr = 0;
        void AddPathRow(string label, string dirPath, bool createIfMissing)
        {
            pathsTable.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            pathsTable.Controls.Add(new Label
            {
                Text = label,
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0, 6, 10, 6)
            }, 0, pr);

            var txtPath = new TextBox
            {
                Text = dirPath,
                ReadOnly = true,
                Dock = DockStyle.Fill,
                Margin = new Padding(0, 4, 8, 4)
            };
            pathsTable.Controls.Add(txtPath, 1, pr);

            var btnOpen = CreateButton("開啟資料夾", 104, 28);
            btnOpen.Margin = new Padding(0, 2, 0, 4);
            btnOpen.Click += (_, _) => OpenDirectoryInExplorer(dirPath, createIfMissing);
            pathsTable.Controls.Add(btnOpen, 2, pr);
            pr++;
        }

        AddPathRow("設定與歷史資料庫：", _runtime.Paths.ConfigRoot, createIfMissing: true);
        AddPathRow("每日執行日誌：", _runtime.Paths.LogsDir, createIfMissing: false);
        AddPathRow("系統暫存與失敗留存：", _runtime.Paths.WorkRoot, createIfMissing: false);
        AddPathRow("受保護安裝目錄：", _runtime.Paths.InstallRoot, createIfMissing: false);

        grpPaths.Controls.Add(pathsTable);
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.Controls.Add(grpPaths, 0, 1);

        void AddTextSection(string title, string body, int rowIndex)
        {
            var box = CreateSectionBox(title);
            var inner = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                ColumnCount = 1,
                Margin = new Padding(0)
            };
            inner.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            inner.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            inner.Controls.Add(new Label
            {
                Text = body,
                AutoSize = true,
                MaximumSize = new Size(680, 0),
                Margin = new Padding(0, 2, 0, 2)
            }, 0, 0);
            box.Controls.Add(inner);
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.Controls.Add(box, 0, rowIndex);
        }

        // 3. Quick Look & workflow shortcuts
        AddTextSection(
            "操作與 Quick Look 內建預覽快捷鍵速查",
            "• 空白鍵 / 雙擊歷史項目：立即開啟或關閉內建 Quick Look PDF 瀏覽器\n" +
            "• ↑ / ↓ 方向鍵：在預覽開啟時切換歷史紀錄項目並即時更新預覽\n" +
            "• Ctrl + 滑鼠滾輪 / 縮放下拉：以游標為中心縮放（20%–500%）；左鍵拖曳平移頁面\n" +
            "• ← / → 或 PgUp / PgDn：切換上一頁 / 下一頁；Esc：關閉預覽視窗",
            rowIndex: 2);

        // 4. Tech stack & open-source credits
        AddTextSection(
            "核心架構與開源元件致謝",
            "• Microsoft IPP Class Driver + RFC 8010/8011：Windows 10/11 原生 IPP 2.0 虛擬印表機與 WPP 相容接收\n" +
            "• Windows.Data.Pdf（Direct2D WinRT）：內建瀏覽器高解析度、免檔案鎖定分頁渲染\n" +
            "• PdfPig（v0.1.16 · Apache-2.0）：PDF 結構驗證、精準頁數與無損 Custom 尺寸 / X·Y 偏移轉換\n" +
            "• Microsoft.Data.Sqlite（v9.0.23 · MIT）：SQLite WAL 狀態追蹤與原子每日流水號計數\n" +
            "• System.Management / System.Drawing.Common（.NET 9 · MIT）：WMI 印表機管理與系統圖示繪製",
            rowIndex: 3);

        // 5. MIT License notice
        var grpLicense = CreateSectionBox("MIT License 授權條款與免責聲明");
        var txtLicense = new TextBox
        {
            Text =
                "MIT License\r\n\r\n" +
                "Copyright (c) 2026 ADT109119\r\n\r\n" +
                "Permission is hereby granted, free of charge, to any person obtaining a copy " +
                "of this software and associated documentation files (the \"Software\"), to deal " +
                "in the Software without restriction, including without limitation the rights " +
                "to use, copy, modify, merge, publish, distribute, sublicense, and/or sell " +
                "copies of the Software, and to permit persons to whom the Software is " +
                "furnished to do so, subject to the following conditions:\r\n\r\n" +
                "The above copyright notice and this permission notice shall be included in all " +
                "copies or substantial portions of the Software.\r\n\r\n" +
                "THE SOFTWARE IS PROVIDED \"AS IS\", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR " +
                "IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, " +
                "FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE " +
                "AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER " +
                "LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, " +
                "OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.",
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            Dock = DockStyle.Top,
            Height = 136,
            BackColor = SystemColors.Window
        };
        grpLicense.Controls.Add(txtLicense);
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.Controls.Add(grpLicense, 0, 4);

        scroll.Controls.Add(root);
        page.Controls.Add(scroll);
    }

    private static string GetDisplayVersion()
    {
        var asm = typeof(SettingsForm).Assembly;
        var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info))
        {
            int plusIdx = info.IndexOf('+');
            string clean = plusIdx >= 0 ? info[..plusIdx] : info;
            return $"v{clean}";
        }

        var ver = asm.GetName().Version;
        return ver is not null ? $"v{ver.ToString(3)}" : "v1.0.0";
    }

    private static Image LoadAboutLogo()
    {
        try
        {
            using var stream = typeof(SettingsForm).Assembly.GetManifestResourceStream("PrintDrop.icon.png");
            if (stream is not null)
            {
                using var raw = Image.FromStream(stream);
                return new Bitmap(raw);
            }
        }
        catch
        {
            // Fall back to programmatically generated app icon if embedded PNG cannot be decoded.
        }

        using var icon = AppIcons.CreateNormalIcon();
        return icon.ToBitmap();
    }

    private void OpenDirectoryInExplorer(string path, bool createIfMissing)
    {
        try
        {
            if (createIfMissing && !Directory.Exists(path))
                Directory.CreateDirectory(path);

            if (!Directory.Exists(path))
            {
                MessageBox.Show(this, $"目錄尚未建立：\n{path}", "PrintDrop",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"無法開啟目錄：{ex.Message}", "PrintDrop",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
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
        _cboPaper.SelectedItem = PaperPresets.IsCustom(p.IppDefaults.PaperPreset)
            ? PaperPresets.CustomName
            : (PaperPresets.All.ContainsKey(p.IppDefaults.PaperPreset) ? p.IppDefaults.PaperPreset : "A4");
        _numCustomWidth.Value = (decimal)PaperPresets.ClampMm(p.IppDefaults.CustomWidthMm, 210.0);
        _numCustomHeight.Value = (decimal)PaperPresets.ClampMm(p.IppDefaults.CustomHeightMm, 297.0);

        string targetMode = string.Equals(p.Layout?.ResizeMode, PageLayoutOptions.ResizeModeFit, StringComparison.OrdinalIgnoreCase)
            ? PageLayoutOptions.ResizeModeFit
            : PageLayoutOptions.ResizeModePreserve;
        _cboResizeMode.SelectedItem = _cboResizeMode.Items.OfType<ResizeModeItem>().FirstOrDefault(m => m.Mode == targetMode)
            ?? _cboResizeMode.Items[0];
        _numOffsetX.Value = Math.Clamp((decimal)(p.Layout?.OffsetXMm ?? 0.0), -500m, 500m);
        _numOffsetY.Value = Math.Clamp((decimal)(p.Layout?.OffsetYMm ?? 0.0), -500m, 500m);
        UpdateCustomPaperInputsState();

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
            MessageBox.Show(this, "請指定輸出資料夾。", "PrintDrop", MessageBoxButtons.OK, MessageBoxIcon.Warning);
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
                    MessageBox.Show(this, $"建立失敗：{ex.Message}", "PrintDrop", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }
            }
        }

        existing.Name = string.IsNullOrWhiteSpace(_txtProfName.Text) ? "未命名 Profile" : _txtProfName.Text.Trim();
        existing.IppDefaults.PaperPreset = _cboPaper.SelectedItem?.ToString() ?? "A4";
        existing.IppDefaults.CustomWidthMm = (double)_numCustomWidth.Value;
        existing.IppDefaults.CustomHeightMm = (double)_numCustomHeight.Value;
        existing.Layout ??= new PageLayoutOptions();
        existing.Layout.ResizeMode = (_cboResizeMode.SelectedItem as ResizeModeItem)?.Mode ?? PageLayoutOptions.ResizeModePreserve;
        existing.Layout.OffsetXMm = (double)_numOffsetX.Value;
        existing.Layout.OffsetYMm = (double)_numOffsetY.Value;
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
        MessageBox.Show(this, $"已儲存 Profile「{existing.Name}」。", "PrintDrop", MessageBoxButtons.OK, MessageBoxIcon.Information);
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
            MessageBox.Show(this, "至少須保留一個 Profile，無法刪除最後一筆。", "PrintDrop",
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
        string printerName = string.IsNullOrWhiteSpace(_txtPrinterName.Text) ? "PrintDrop" : _txtPrinterName.Text.Trim();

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
            MessageBox.Show(this, $"寫入開機自啟失敗：{ex.Message}", "PrintDrop", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        if (oldSettings.ListenPort != newPort)
            await _runtime.RestartListenerAsync();

        RefreshPrinterStatus();
        MessageBox.Show(this, "已儲存一般設定。", "PrintDrop", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private void ClearFailedFiles()
    {
        if (!Directory.Exists(_runtime.Paths.FailedDir)) return;
        var files = Directory.GetFiles(_runtime.Paths.FailedDir, "*.pdf");
        if (files.Length == 0)
        {
            MessageBox.Show(this, "目前沒有失敗留存的 PDF 檔案。", "PrintDrop", MessageBoxButtons.OK, MessageBoxIcon.Information);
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
        MessageBox.Show(this, $"已清除 {deleted} 個檔案。", "PrintDrop", MessageBoxButtons.OK, MessageBoxIcon.Information);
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
                res.ExitCode == 0 ? "PrintDrop 安裝精靈" : "PrintDrop 安裝失敗",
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
            _runtime.PrinterService.SendSelfTestPage(printer, "PrintDrop Test Page");
            MessageBox.Show(this, $"已送出測試頁至「{printer}」，請稍候查看托盤通知或歷史清單。", "PrintDrop",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"送出測試頁失敗：{ex.Message}", "PrintDrop", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void ExportSettingsBundle()
    {
        using var dlg = new SaveFileDialog { Filter = "JSON (*.json)|*.json", FileName = "printdrop-settings.json" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        _runtime.ProfileManager.ExportBundle(dlg.FileName);
        MessageBox.Show(this, "設定匯出完成。", "PrintDrop", MessageBoxButtons.OK, MessageBoxIcon.Information);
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
            MessageBox.Show(this, "設定匯入完成。", "PrintDrop", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"匯入失敗：{ex.Message}", "PrintDrop", MessageBoxButtons.OK, MessageBoxIcon.Error);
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
        MessageBox.Show(this, "已重設為預設值。", "PrintDrop", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private void UpdateCustomPaperInputsState()
    {
        bool isCustom = PaperPresets.IsCustom(_cboPaper.SelectedItem?.ToString());
        _numCustomWidth.Enabled = isCustom;
        _numCustomHeight.Enabled = isCustom;
        _cboResizeMode.Enabled = isCustom;
    }

    private sealed record ProfileListItem(string Id, string Display)
    {
        public override string ToString() => Display;
    }

    private sealed record ResizeModeItem(string Mode, string Display)
    {
        public override string ToString() => Display;
    }
}
