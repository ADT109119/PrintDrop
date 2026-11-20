using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;
using PDFSaver.Services;

namespace PDFSaver.UI;

public enum PreviewZoomMode
{
    FitPage,
    FitWidth,
    Custom
}

/// <summary>
/// Built-in Quick Look PDF viewer supporting Space/Esc toggle, zoom, fit modes, drag panning, page navigation, and rotation.
/// </summary>
public sealed class PdfPreviewForm : Form
{
    private const int PageMarginPx = 20;
    private const float MinZoom = 0.20f;
    private const float MaxZoom = 5.00f;

    private sealed class PreviewCanvas : ScrollableControl
    {
        public PreviewCanvas()
        {
            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw |
                ControlStyles.Selectable,
                true);
            DoubleBuffered = true;
            AutoScroll = true;
            BackColor = Color.FromArgb(52, 56, 62);
        }

        public event MouseEventHandler? CanvasMouseWheel;

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (e is HandledMouseEventArgs hme)
            {
                CanvasMouseWheel?.Invoke(this, e);
                if (hme.Handled)
                    return;
            }
            base.OnMouseWheel(e);
        }
    }

    private readonly PreviewCanvas _canvas;
    private readonly Label _emptyOverlay;
    private readonly ToolStripButton _btnPrev;
    private readonly ToolStripTextBox _txtPage;
    private readonly ToolStripLabel _lblPageCount;
    private readonly ToolStripButton _btnNext;
    private readonly ToolStripButton _btnZoomOut;
    private readonly ToolStripComboBox _cboZoom;
    private readonly ToolStripButton _btnZoomIn;
    private readonly ToolStripButton _btnFitWidth;
    private readonly ToolStripButton _btnFitPage;
    private readonly ToolStripButton _btnRotateLeft;
    private readonly ToolStripButton _btnRotateRight;
    private readonly ToolStripButton _btnOpenExternal;
    private readonly ToolStripButton _btnRevealFolder;
    private readonly ToolStripStatusLabel _lblFileStatus;
    private readonly System.Windows.Forms.Timer _renderDebounceTimer;

    private PdfPreviewRenderer? _renderer;
    private Bitmap? _pageBitmap;
    private CancellationTokenSource? _renderCts;
    private CancellationTokenSource? _openCts;
    private int _renderGeneration;
    private int _openGeneration;

    private string? _currentFilePath;
    private string _displayTitle = "";
    private int _currentPageIndex;
    private int _rotationDegrees;
    private PreviewZoomMode _zoomMode = PreviewZoomMode.FitPage;
    private float _customZoom = 1.0f;

    private bool _isDragging;
    private Point _dragStartClient;
    private Point _dragStartScrollAbs;
    private bool _suppressZoomComboChange;
    private bool _previewDisposed;

    public string? CurrentFilePath => _currentFilePath;
    public int CurrentPageIndex => _currentPageIndex;
    public int PageCount => _renderer?.PageCount ?? 0;
    public PreviewZoomMode ZoomMode => _zoomMode;
    public float EffectiveZoom => ComputeEffectiveZoom();
    public int RotationDegrees => _rotationDegrees;

    public PdfPreviewForm()
    {
        Text = "PDF-Saver — 內建預覽";
        Icon = AppIcons.CreateNormalIcon();
        Size = new Size(1040, 800);
        MinimumSize = new Size(680, 480);
        StartPosition = FormStartPosition.CenterParent;
        KeyPreview = true;

        var toolStrip = new ToolStrip
        {
            GripStyle = ToolStripGripStyle.Hidden,
            RenderMode = ToolStripRenderMode.System,
            AutoSize = true,
            CanOverflow = true,
        };

        _btnPrev = new ToolStripButton("◀ 上一頁") { DisplayStyle = ToolStripItemDisplayStyle.Text };
        _txtPage = new ToolStripTextBox { AutoSize = false, Width = 44, TextBoxTextAlign = HorizontalAlignment.Center, Text = "0" };
        _lblPageCount = new ToolStripLabel("/ 0 頁");
        _btnNext = new ToolStripButton("下一頁 ▶") { DisplayStyle = ToolStripItemDisplayStyle.Text };

        _btnZoomOut = new ToolStripButton("− 縮小") { DisplayStyle = ToolStripItemDisplayStyle.Text };
        _cboZoom = new ToolStripComboBox { AutoSize = false, Width = 78, DropDownStyle = ComboBoxStyle.DropDown };
        _cboZoom.Items.AddRange(new object[] { "25%", "50%", "75%", "100%", "125%", "150%", "200%", "300%", "400%" });
        _btnZoomIn = new ToolStripButton("＋ 放大") { DisplayStyle = ToolStripItemDisplayStyle.Text };
        _btnFitWidth = new ToolStripButton("符合寬度") { DisplayStyle = ToolStripItemDisplayStyle.Text, CheckOnClick = false };
        _btnFitPage = new ToolStripButton("符合整頁") { DisplayStyle = ToolStripItemDisplayStyle.Text, CheckOnClick = false };

        _btnRotateLeft = new ToolStripButton("↺ 逆轉 90°") { DisplayStyle = ToolStripItemDisplayStyle.Text };
        _btnRotateRight = new ToolStripButton("↻ 順轉 90°") { DisplayStyle = ToolStripItemDisplayStyle.Text };

        _btnOpenExternal = new ToolStripButton("以系統程式開啟") { DisplayStyle = ToolStripItemDisplayStyle.Text };
        _btnRevealFolder = new ToolStripButton("開啟資料夾") { DisplayStyle = ToolStripItemDisplayStyle.Text };
        var btnClose = new ToolStripButton("關閉 (Esc)")
        {
            DisplayStyle = ToolStripItemDisplayStyle.Text,
            Alignment = ToolStripItemAlignment.Right
        };

        toolStrip.Items.AddRange(new ToolStripItem[]
        {
            _btnPrev,
            _txtPage,
            _lblPageCount,
            _btnNext,
            new ToolStripSeparator(),
            _btnZoomOut,
            _cboZoom,
            _btnZoomIn,
            _btnFitWidth,
            _btnFitPage,
            new ToolStripSeparator(),
            _btnRotateLeft,
            _btnRotateRight,
            new ToolStripSeparator(),
            _btnOpenExternal,
            _btnRevealFolder,
            btnClose
        });

        var statusStrip = new StatusStrip();
        _lblFileStatus = new ToolStripStatusLabel("尚未載入 PDF") { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
        var lblHint = new ToolStripStatusLabel("空白鍵 / Esc 關閉 | Ctrl+滾輪 縮放 | 左鍵拖曳 平移 | PgUp/PgDn 換頁")
        {
            ForeColor = Color.DimGray
        };
        statusStrip.Items.AddRange(new ToolStripItem[] { _lblFileStatus, lblHint });

        _canvas = new PreviewCanvas { Dock = DockStyle.Fill };
        _emptyOverlay = new Label
        {
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleCenter,
            ForeColor = Color.Gainsboro,
            BackColor = Color.Transparent,
            Font = new Font(Font.FontFamily, 11f),
            Visible = false,
            Text = ""
        };
        _canvas.Controls.Add(_emptyOverlay);

        Controls.Add(_canvas);
        Controls.Add(statusStrip);
        Controls.Add(toolStrip);

        _renderDebounceTimer = new System.Windows.Forms.Timer { Interval = 75 };
        _renderDebounceTimer.Tick += (_, _) =>
        {
            _renderDebounceTimer.Stop();
            _ = RenderCurrentPageAsync();
        };

        // Wire toolbar events
        _btnPrev.Click += (_, _) => GoToPage(_currentPageIndex - 1);
        _btnNext.Click += (_, _) => GoToPage(_currentPageIndex + 1);
        _txtPage.KeyDown += OnPageBoxKeyDown;
        _txtPage.Leave += (_, _) => SyncPageBoxText();

        _btnZoomOut.Click += (_, _) => ZoomByStep(1f / 1.25f);
        _btnZoomIn.Click += (_, _) => ZoomByStep(1.25f);
        _cboZoom.SelectedIndexChanged += (_, _) => ApplyZoomComboSelection();
        _cboZoom.KeyDown += OnZoomComboKeyDown;
        _cboZoom.Leave += (_, _) => SyncZoomControls();
        _btnFitWidth.Click += (_, _) => SetZoomMode(PreviewZoomMode.FitWidth);
        _btnFitPage.Click += (_, _) => SetZoomMode(PreviewZoomMode.FitPage);

        _btnRotateLeft.Click += (_, _) => RotateBy(-90);
        _btnRotateRight.Click += (_, _) => RotateBy(90);

        _btnOpenExternal.Click += (_, _) => OpenCurrentExternal();
        _btnRevealFolder.Click += (_, _) => RevealCurrentInExplorer();
        btnClose.Click += (_, _) => Close();

        // Wire canvas events
        _canvas.Paint += OnCanvasPaint;
        _canvas.Resize += (_, _) => OnViewportResized();
        _canvas.CanvasMouseWheel += OnCanvasMouseWheel;
        _canvas.MouseDown += OnCanvasMouseDown;
        _canvas.MouseMove += OnCanvasMouseMove;
        _canvas.MouseUp += OnCanvasMouseUp;

        UpdateToolbarState();
    }

    public async Task LoadFileAsync(string pdfPath, string? displayTitle = null)
    {
        int gen = Interlocked.Increment(ref _openGeneration);
        _openCts?.Cancel();
        _openCts?.Dispose();
        _openCts = new CancellationTokenSource();
        var ct = _openCts.Token;

        _currentFilePath = pdfPath;
        _displayTitle = string.IsNullOrWhiteSpace(displayTitle) ? Path.GetFileName(pdfPath) : displayTitle;
        Text = $"PDF-Saver 預覽 — {_displayTitle}";
        _emptyOverlay.Text = "正在載入 PDF...";
        _emptyOverlay.Visible = true;
        UpdateToolbarState();

        try
        {
            var nextRenderer = await PdfPreviewRenderer.OpenAsync(pdfPath, ct);
            if (ct.IsCancellationRequested || gen != _openGeneration || IsDisposed)
            {
                nextRenderer.Dispose();
                return;
            }

            SwapRenderer(nextRenderer);
            _currentPageIndex = 0;
            _rotationDegrees = 0;
            _emptyOverlay.Visible = false;
            UpdateScrollBounds();
            UpdateToolbarState();
            await RenderCurrentPageAsync();
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer LoadFileAsync call.
        }
        catch (Exception ex)
        {
            if (gen == _openGeneration && !IsDisposed)
                ShowUnavailableState(_displayTitle, $"無法載入 PDF 預覽：{ex.Message}");
        }
    }

    public void ShowUnavailableState(string title, string message)
    {
        Interlocked.Increment(ref _openGeneration);
        _openCts?.Cancel();
        _renderCts?.Cancel();
        _renderDebounceTimer.Stop();

        SwapRenderer(null);
        _currentFilePath = null;
        _displayTitle = title;
        _currentPageIndex = 0;
        _rotationDegrees = 0;

        Text = string.IsNullOrWhiteSpace(title) ? "PDF-Saver — 內建預覽" : $"PDF-Saver 預覽 — {title}";
        _canvas.AutoScrollMinSize = Size.Empty;
        _emptyOverlay.Text = message;
        _emptyOverlay.Visible = true;
        UpdateToolbarState();
        _canvas.Invalidate();
    }

    public void GoToPage(int pageIndex)
    {
        if (_renderer == null || _renderer.PageCount <= 0) return;
        int clamped = Math.Clamp(pageIndex, 0, _renderer.PageCount - 1);
        if (clamped == _currentPageIndex && _pageBitmap != null) return;

        _currentPageIndex = clamped;
        _canvas.AutoScrollPosition = Point.Empty;
        UpdateScrollBounds();
        UpdateToolbarState();
        _ = RenderCurrentPageAsync();
    }

    public void SetZoomMode(PreviewZoomMode mode)
    {
        _zoomMode = mode;
        UpdateScrollBounds();
        UpdateToolbarState();
        ScheduleDebouncedRender();
    }

    public void SetCustomZoom(float zoomFactor)
    {
        _zoomMode = PreviewZoomMode.Custom;
        _customZoom = Math.Clamp(zoomFactor, MinZoom, MaxZoom);
        UpdateScrollBounds();
        UpdateToolbarState();
        ScheduleDebouncedRender();
    }

    public void ZoomByStep(float multiplier, Point? anchorClientPt = null)
    {
        if (_renderer == null) return;

        var oldRect = GetPageDisplayRectangle();
        float oldZoom = ComputeEffectiveZoom();
        float nextZoom = Math.Clamp(oldZoom * multiplier, MinZoom, MaxZoom);

        float relX = 0.5f;
        float relY = 0.5f;
        if (anchorClientPt.HasValue && oldRect.Width > 0 && oldRect.Height > 0)
        {
            relX = Math.Clamp((anchorClientPt.Value.X - oldRect.X) / (float)oldRect.Width, 0f, 1f);
            relY = Math.Clamp((anchorClientPt.Value.Y - oldRect.Y) / (float)oldRect.Height, 0f, 1f);
        }

        _zoomMode = PreviewZoomMode.Custom;
        _customZoom = nextZoom;
        UpdateScrollBounds();
        UpdateToolbarState();

        if (anchorClientPt.HasValue)
        {
            var newPageSize = GetTargetPagePixelSize();
            int targetX = (int)Math.Round(PageMarginPx + relX * newPageSize.Width - anchorClientPt.Value.X);
            int targetY = (int)Math.Round(PageMarginPx + relY * newPageSize.Height - anchorClientPt.Value.Y);
            _canvas.AutoScrollPosition = new Point(Math.Max(0, targetX), Math.Max(0, targetY));
        }

        _canvas.Invalidate();
        ScheduleDebouncedRender();
    }

    public void RotateBy(int deltaDegrees)
    {
        if (_renderer == null) return;
        _rotationDegrees = PdfPreviewRenderer.NormalizeRotation(_rotationDegrees + deltaDegrees);
        UpdateScrollBounds();
        UpdateToolbarState();
        _ = RenderCurrentPageAsync();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        bool inputFocused = (_txtPage.Control?.ContainsFocus ?? false) || (_cboZoom.Control?.ContainsFocus ?? false);
        if (!inputFocused)
        {
            switch (keyData)
            {
                case Keys.Space:
                case Keys.Escape:
                    Close();
                    return true;
                case Keys.PageUp:
                    GoToPage(_currentPageIndex - 1);
                    return true;
                case Keys.PageDown:
                    GoToPage(_currentPageIndex + 1);
                    return true;
                case Keys.Home:
                    GoToPage(0);
                    return true;
                case Keys.End:
                    if (_renderer != null) GoToPage(_renderer.PageCount - 1);
                    return true;
                case Keys.Oemplus:
                case Keys.Add:
                case Keys.Control | Keys.Oemplus:
                case Keys.Control | Keys.Add:
                    ZoomByStep(1.25f);
                    return true;
                case Keys.OemMinus:
                case Keys.Subtract:
                case Keys.Control | Keys.OemMinus:
                case Keys.Control | Keys.Subtract:
                    ZoomByStep(1f / 1.25f);
                    return true;
                case Keys.D0:
                case Keys.NumPad0:
                case Keys.Control | Keys.D0:
                case Keys.Control | Keys.NumPad0:
                    SetCustomZoom(1.0f);
                    return true;
                case Keys.W:
                    SetZoomMode(PreviewZoomMode.FitWidth);
                    return true;
                case Keys.F:
                    SetZoomMode(PreviewZoomMode.FitPage);
                    return true;
                case Keys.R:
                    RotateBy(90);
                    return true;
                case Keys.Shift | Keys.R:
                    RotateBy(-90);
                    return true;
                case Keys.Left:
                    if (!_canvas.HorizontalScroll.Visible)
                    {
                        GoToPage(_currentPageIndex - 1);
                        return true;
                    }
                    break;
                case Keys.Right:
                    if (!_canvas.HorizontalScroll.Visible)
                    {
                        GoToPage(_currentPageIndex + 1);
                        return true;
                    }
                    break;
            }
        }
        else if (keyData == Keys.Escape)
        {
            _canvas.Focus();
            return true;
        }

        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_previewDisposed)
        {
            _previewDisposed = true;
            _renderDebounceTimer.Stop();
            _renderDebounceTimer.Dispose();
            _openCts?.Cancel();
            _openCts?.Dispose();
            _openCts = null;
            _renderCts?.Cancel();
            _renderCts?.Dispose();
            _renderCts = null;
            SwapRenderer(null);
        }
        base.Dispose(disposing);
    }

    private void SwapRenderer(PdfPreviewRenderer? next)
    {
        _pageBitmap?.Dispose();
        _pageBitmap = null;
        _renderer?.Dispose();
        _renderer = next;
    }

    private void ScheduleDebouncedRender()
    {
        if (_renderer == null) return;
        _canvas.Invalidate();
        _renderDebounceTimer.Stop();
        _renderDebounceTimer.Start();
    }

    private async Task RenderCurrentPageAsync()
    {
        var renderer = _renderer;
        if (renderer == null || IsDisposed) return;

        int gen = Interlocked.Increment(ref _renderGeneration);
        _renderCts?.Cancel();
        _renderCts?.Dispose();
        _renderCts = new CancellationTokenSource();
        var ct = _renderCts.Token;

        var targetPx = GetTargetPagePixelSize();
        int pageIndex = _currentPageIndex;
        int rot = _rotationDegrees;

        try
        {
            var bmp = await renderer.RenderPageAsync(pageIndex, targetPx.Width, targetPx.Height, rot, ct);
            if (ct.IsCancellationRequested || gen != _renderGeneration || !ReferenceEquals(_renderer, renderer) || IsDisposed)
            {
                bmp.Dispose();
                return;
            }

            var old = _pageBitmap;
            _pageBitmap = bmp;
            old?.Dispose();
            _canvas.Invalidate();
        }
        catch (OperationCanceledException)
        {
            // Superseded by newer render request.
        }
        catch (ObjectDisposedException)
        {
            // Form/renderer disposed during close.
        }
    }

    private float ComputeEffectiveZoom()
    {
        if (_renderer == null || _renderer.PageCount == 0)
            return _customZoom;

        var dip = _renderer.GetVisualPageSizeDip(_currentPageIndex, _rotationDegrees);
        float dpiScale = Math.Max(1.0f, DeviceDpi / 96.0f);
        float baseW = Math.Max(1f, dip.Width * dpiScale);
        float baseH = Math.Max(1f, dip.Height * dpiScale);

        if (_zoomMode == PreviewZoomMode.FitPage)
        {
            float availW = Math.Max(40f, _canvas.ClientSize.Width - PageMarginPx * 2f);
            float availH = Math.Max(40f, _canvas.ClientSize.Height - PageMarginPx * 2f);
            return Math.Clamp(Math.Min(availW / baseW, availH / baseH), 0.10f, MaxZoom);
        }

        if (_zoomMode == PreviewZoomMode.FitWidth)
        {
            float availW = Math.Max(40f, _canvas.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - PageMarginPx * 2f);
            return Math.Clamp(availW / baseW, 0.10f, MaxZoom);
        }

        return Math.Clamp(_customZoom, MinZoom, MaxZoom);
    }

    private Size GetTargetPagePixelSize()
    {
        if (_renderer == null || _renderer.PageCount == 0)
            return Size.Empty;

        var dip = _renderer.GetVisualPageSizeDip(_currentPageIndex, _rotationDegrees);
        float dpiScale = Math.Max(1.0f, DeviceDpi / 96.0f);
        float zoom = ComputeEffectiveZoom();
        return new Size(
            Math.Max(1, (int)Math.Round(dip.Width * dpiScale * zoom)),
            Math.Max(1, (int)Math.Round(dip.Height * dpiScale * zoom)));
    }

    private Rectangle GetPageDisplayRectangle()
    {
        var pageSize = GetTargetPagePixelSize();
        if (pageSize.IsEmpty)
            return Rectangle.Empty;

        int clientW = _canvas.ClientSize.Width;
        int clientH = _canvas.ClientSize.Height;
        int scrollX = _canvas.AutoScrollPosition.X;
        int scrollY = _canvas.AutoScrollPosition.Y;

        int x = pageSize.Width + PageMarginPx * 2 <= clientW
            ? (clientW - pageSize.Width) / 2
            : PageMarginPx + scrollX;
        int y = pageSize.Height + PageMarginPx * 2 <= clientH
            ? (clientH - pageSize.Height) / 2
            : PageMarginPx + scrollY;

        return new Rectangle(x, y, pageSize.Width, pageSize.Height);
    }

    private void UpdateScrollBounds()
    {
        if (_renderer == null)
        {
            _canvas.AutoScrollMinSize = Size.Empty;
            return;
        }

        if (_zoomMode == PreviewZoomMode.FitPage)
        {
            _canvas.AutoScrollMinSize = Size.Empty;
            return;
        }

        var pageSize = GetTargetPagePixelSize();
        int minW = _zoomMode == PreviewZoomMode.FitWidth
            ? 0
            : pageSize.Width + PageMarginPx * 2;
        int minH = pageSize.Height + PageMarginPx * 2;
        _canvas.AutoScrollMinSize = new Size(minW, minH);
    }

    private void UpdateToolbarState()
    {
        bool hasDoc = _renderer != null && _renderer.PageCount > 0;
        bool hasPath = !string.IsNullOrWhiteSpace(_currentFilePath) && File.Exists(_currentFilePath);

        _btnPrev.Enabled = hasDoc && _currentPageIndex > 0;
        _btnNext.Enabled = hasDoc && _currentPageIndex < (_renderer!.PageCount - 1);
        _txtPage.Enabled = hasDoc;
        _btnZoomOut.Enabled = hasDoc;
        _cboZoom.Enabled = hasDoc;
        _btnZoomIn.Enabled = hasDoc;
        _btnFitWidth.Enabled = hasDoc;
        _btnFitPage.Enabled = hasDoc;
        _btnRotateLeft.Enabled = hasDoc;
        _btnRotateRight.Enabled = hasDoc;
        _btnOpenExternal.Enabled = hasPath;
        _btnRevealFolder.Enabled = hasPath;

        _btnFitWidth.Checked = hasDoc && _zoomMode == PreviewZoomMode.FitWidth;
        _btnFitPage.Checked = hasDoc && _zoomMode == PreviewZoomMode.FitPage;

        SyncPageBoxText();
        SyncZoomControls();

        if (hasDoc)
        {
            var (wMm, hMm) = _renderer!.GetPageSizeMm(_currentPageIndex, _rotationDegrees);
            int pct = (int)Math.Round(ComputeEffectiveZoom() * 100f);
            _lblFileStatus.Text = $"{_displayTitle}  |  頁面尺寸：{wMm:F1} × {hMm:F1} mm  |  縮放：{pct}%";
        }
        else
        {
            _lblFileStatus.Text = string.IsNullOrWhiteSpace(_displayTitle) ? "尚未載入 PDF" : _displayTitle;
        }
    }

    private void SyncPageBoxText()
    {
        if (_renderer == null || _renderer.PageCount == 0)
        {
            _txtPage.Text = "0";
            _lblPageCount.Text = "/ 0 頁";
            return;
        }
        _txtPage.Text = (_currentPageIndex + 1).ToString(CultureInfo.InvariantCulture);
        _lblPageCount.Text = $"/ {_renderer.PageCount} 頁";
    }

    private void SyncZoomControls()
    {
        _suppressZoomComboChange = true;
        try
        {
            if (_renderer == null)
            {
                _cboZoom.Text = "100%";
                return;
            }
            int pct = (int)Math.Round(ComputeEffectiveZoom() * 100f);
            _cboZoom.Text = $"{pct}%";
        }
        finally
        {
            _suppressZoomComboChange = false;
        }
    }

    private void OnViewportResized()
    {
        if (_renderer == null) return;
        UpdateScrollBounds();
        if (_zoomMode is PreviewZoomMode.FitWidth or PreviewZoomMode.FitPage)
        {
            UpdateToolbarState();
            ScheduleDebouncedRender();
        }
        else
        {
            _canvas.Invalidate();
        }
    }

    private void OnCanvasPaint(object? sender, PaintEventArgs e)
    {
        if (_renderer == null || _pageBitmap == null)
            return;

        var dest = GetPageDisplayRectangle();
        if (dest.Width <= 0 || dest.Height <= 0)
            return;

        var g = e.Graphics;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        using (var shadowBrush = new SolidBrush(Color.FromArgb(80, 0, 0, 0)))
        {
            g.FillRectangle(shadowBrush, dest.X + 4, dest.Y + 4, dest.Width, dest.Height);
        }

        g.FillRectangle(Brushes.White, dest);
        g.DrawImage(_pageBitmap, dest);
        using var borderPen = new Pen(Color.FromArgb(90, 96, 104));
        g.DrawRectangle(borderPen, dest.X, dest.Y, dest.Width, dest.Height);
    }

    private void OnCanvasMouseWheel(object? sender, MouseEventArgs e)
    {
        if (e is HandledMouseEventArgs hme && (ModifierKeys & Keys.Control) == Keys.Control)
        {
            hme.Handled = true;
            ZoomByStep(e.Delta > 0 ? 1.15f : 1f / 1.15f, e.Location);
            return;
        }

        if (e is HandledMouseEventArgs hmeShift && (ModifierKeys & Keys.Shift) == Keys.Shift && _canvas.HorizontalScroll.Visible)
        {
            hmeShift.Handled = true;
            int currentX = -_canvas.AutoScrollPosition.X;
            int currentY = -_canvas.AutoScrollPosition.Y;
            int step = -e.Delta / 2;
            _canvas.AutoScrollPosition = new Point(Math.Max(0, currentX + step), Math.Max(0, currentY));
        }
    }

    private void OnCanvasMouseDown(object? sender, MouseEventArgs e)
    {
        _canvas.Focus();
        if (e.Button != MouseButtons.Left) return;
        if (!_canvas.HorizontalScroll.Visible && !_canvas.VerticalScroll.Visible) return;

        _isDragging = true;
        _dragStartClient = e.Location;
        _dragStartScrollAbs = new Point(-_canvas.AutoScrollPosition.X, -_canvas.AutoScrollPosition.Y);
        _canvas.Cursor = Cursors.SizeAll;
    }

    private void OnCanvasMouseMove(object? sender, MouseEventArgs e)
    {
        if (!_isDragging) return;
        int dx = e.X - _dragStartClient.X;
        int dy = e.Y - _dragStartClient.Y;
        _canvas.AutoScrollPosition = new Point(
            Math.Max(0, _dragStartScrollAbs.X - dx),
            Math.Max(0, _dragStartScrollAbs.Y - dy));
    }

    private void OnCanvasMouseUp(object? sender, MouseEventArgs e)
    {
        if (!_isDragging) return;
        _isDragging = false;
        _canvas.Cursor = Cursors.Default;
    }

    private void OnPageBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode != Keys.Enter) return;
        e.Handled = true;
        e.SuppressKeyPress = true;
        if (_renderer != null && int.TryParse(_txtPage.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int oneBased))
            GoToPage(oneBased - 1);
        else
            SyncPageBoxText();
        _canvas.Focus();
    }

    private void ApplyZoomComboSelection()
    {
        if (_suppressZoomComboChange) return;
        TryApplyZoomText(_cboZoom.SelectedItem?.ToString());
        _canvas.Focus();
    }

    private void OnZoomComboKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode != Keys.Enter) return;
        e.Handled = true;
        e.SuppressKeyPress = true;
        TryApplyZoomText(_cboZoom.Text);
        _canvas.Focus();
    }

    private void TryApplyZoomText(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            SyncZoomControls();
            return;
        }

        string cleaned = raw.Trim().TrimEnd('%').Trim();
        if (float.TryParse(cleaned, NumberStyles.Float, CultureInfo.InvariantCulture, out float pct) && pct > 0)
            SetCustomZoom(pct / 100f);
        else
            SyncZoomControls();
    }

    private void OpenCurrentExternal()
    {
        if (string.IsNullOrWhiteSpace(_currentFilePath) || !File.Exists(_currentFilePath)) return;
        Process.Start(new ProcessStartInfo(_currentFilePath) { UseShellExecute = true });
    }

    private void RevealCurrentInExplorer()
    {
        if (string.IsNullOrWhiteSpace(_currentFilePath) || !File.Exists(_currentFilePath)) return;
        Process.Start("explorer.exe", $"/select,\"{_currentFilePath}\"");
    }
}
