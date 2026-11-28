using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Kestrel.Core.Models;
using SkiaSharp;

namespace Kestrel.App.Controls;

public sealed class InteractiveImageCanvas : FrameworkElement
{
    private static readonly Brush BackgroundBrush = new SolidColorBrush(Color.FromRgb(0xE4, 0xE8, 0xEF));
    private static readonly Pen GridPen = new(new SolidColorBrush(Color.FromRgb(0xD8, 0xDF, 0xE9)), 1.0);
    private static readonly Brush PaperShadowBrush = new SolidColorBrush(Color.FromArgb(26, 15, 23, 42));
    private static readonly Pen PaperBorderPen = new(new SolidColorBrush(Color.FromRgb(0xB0, 0xBA, 0xC9)), 1.0);

    private static readonly Pen OcrBoxPen = new(new SolidColorBrush(Color.FromArgb(195, 29, 78, 216)), 1.2);
    private static readonly Brush OcrBoxFill = new SolidColorBrush(Color.FromArgb(20, 29, 78, 216));
    private static readonly Pen TableCellPen = new(new SolidColorBrush(Color.FromArgb(200, 13, 148, 136)), 1.2);
    private static readonly Pen TableLowConfPen = new(new SolidColorBrush(Color.FromArgb(240, 217, 119, 6)), 2.0);
    private static readonly Pen SelectionPen = new(new SolidColorBrush(Color.FromRgb(0x1D, 0x4E, 0xD8)), 2.0) { DashStyle = DashStyles.Dash };
    private static readonly Brush SelectionFill = new SolidColorBrush(Color.FromArgb(32, 29, 78, 216));
    private static readonly Color[] RegionPalette =
    [
        Color.FromRgb(0x1D, 0x4E, 0xD8),
        Color.FromRgb(0x0F, 0x76, 0x6E),
        Color.FromRgb(0x7C, 0x3A, 0xED),
        Color.FromRgb(0xC2, 0x41, 0x0C)
    ];

    private BitmapSource? _bitmapSource;
    private double _zoom = 1.0;
    private double _panX;
    private double _panY;
    private bool _hasInitialFit;

    private bool _isPanning;
    private Point _lastMousePos;
    private bool _isDrawingBox;
    private Point _drawStartImagePos;
    private Point _drawCurrentImagePos;

    private BoundingBox? _highlightBox;
    private int _highlightPulseRemaining;
    private readonly DispatcherTimer _highlightTimer;

    private readonly List<(Guid RegionId, Rect RemoveButtonScreenRect)> _removeHitTargets = [];

    public static readonly DependencyProperty IsBoxSelectionModeProperty =
        DependencyProperty.Register(
            nameof(IsBoxSelectionMode),
            typeof(bool),
            typeof(InteractiveImageCanvas),
            new PropertyMetadata(false, (d, _) => ((InteractiveImageCanvas)d).OnSelectionModeChanged()));

    public bool IsBoxSelectionMode
    {
        get => (bool)GetValue(IsBoxSelectionModeProperty);
        set => SetValue(IsBoxSelectionModeProperty, value);
    }

    public IReadOnlyList<OcrTextBlock> OcrBlocks { get; private set; } = [];
    public IReadOnlyList<InvoiceRegion> Regions { get; private set; } = [];
    public TableGrid? TableGrid { get; private set; }
    public float LowConfidenceThreshold { get; set; } = 0.85f;

    public event Action<BoundingBox>? RegionDrawn;
    public event Action<Guid>? RegionRemoved;

    public InteractiveImageCanvas()
    {
        ClipToBounds = true;
        Focusable = true;

        _highlightTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        _highlightTimer.Tick += (_, _) =>
        {
            _highlightPulseRemaining--;
            if (_highlightPulseRemaining <= 0)
            {
                _highlightTimer.Stop();
            }

            InvalidateVisual();
        };
    }

    public void SetImage(SKBitmap? bitmap)
    {
        if (bitmap is null)
        {
            _bitmapSource = null;
            _hasInitialFit = false;
            InvalidateVisual();
            return;
        }

        using var bgra = bitmap.ColorType == SKColorType.Bgra8888
            ? null
            : bitmap.Copy(SKColorType.Bgra8888);

        var src = bgra ?? bitmap;
        var wb = new WriteableBitmap(src.Width, src.Height, 96, 96, PixelFormats.Bgra32, null);
        wb.WritePixels(
            new Int32Rect(0, 0, src.Width, src.Height),
            src.GetPixels(),
            src.RowBytes * src.Height,
            src.RowBytes);
        wb.Freeze();

        _bitmapSource = wb;
        _hasInitialFit = false;
        ResetView();
    }

    public void SetOverlays(
        IReadOnlyList<OcrTextBlock>? ocrBlocks,
        IReadOnlyList<InvoiceRegion>? regions,
        TableGrid? tableGrid,
        float lowConfidenceThreshold)
    {
        OcrBlocks = ocrBlocks ?? [];
        Regions = regions ?? [];
        TableGrid = tableGrid;
        LowConfidenceThreshold = lowConfidenceThreshold;
        InvalidateVisual();
    }

    public void ResetView()
    {
        if (_bitmapSource is null || ActualWidth <= 10 || ActualHeight <= 10)
        {
            _zoom = 1.0;
            _panX = 0;
            _panY = 0;
            InvalidateVisual();
            return;
        }

        var scaleX = (ActualWidth - 40) / _bitmapSource.PixelWidth;
        var scaleY = (ActualHeight - 40) / _bitmapSource.PixelHeight;
        _zoom = Math.Clamp(Math.Min(scaleX, scaleY), 0.1, 4.0);
        _panX = (ActualWidth - (_bitmapSource.PixelWidth * _zoom)) / 2.0;
        _panY = (ActualHeight - (_bitmapSource.PixelHeight * _zoom)) / 2.0;
        _hasInitialFit = true;
        InvalidateVisual();
    }

    public void HighlightBounds(BoundingBox bounds)
    {
        if (bounds.IsEmpty) return;

        _highlightBox = bounds;
        _highlightPulseRemaining = 6;
        _highlightTimer.Start();

        // Center viewport smoothly on highlighted region if image loaded
        if (_bitmapSource is not null && ActualWidth > 20 && ActualHeight > 20)
        {
            var centerScreenX = _panX + (bounds.CenterX * _zoom);
            var centerScreenY = _panY + (bounds.CenterY * _zoom);
            if (centerScreenX < 40 || centerScreenX > ActualWidth - 40 ||
                centerScreenY < 40 || centerScreenY > ActualHeight - 40)
            {
                _panX = (ActualWidth / 2.0) - (bounds.CenterX * _zoom);
                _panY = (ActualHeight / 2.0) - (bounds.CenterY * _zoom);
            }
        }

        InvalidateVisual();
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        if (!_hasInitialFit && _bitmapSource is not null)
        {
            ResetView();
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        dc.DrawRectangle(BackgroundBrush, null, new Rect(0, 0, ActualWidth, ActualHeight));
        DrawDraftingGrid(dc);
        _removeHitTargets.Clear();

        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        if (_bitmapSource is null)
        {
            DrawEmptyViewport(dc, dpi);
            return;
        }

        dc.PushTransform(new TranslateTransform(_panX, _panY));
        dc.PushTransform(new ScaleTransform(_zoom, _zoom));

        var docRect = new Rect(0, 0, _bitmapSource.PixelWidth, _bitmapSource.PixelHeight);
        var shadowOffset = 4.0 / _zoom;
        dc.DrawRectangle(PaperShadowBrush, null, new Rect(shadowOffset, shadowOffset, docRect.Width, docRect.Height));
        dc.DrawImage(_bitmapSource, docRect);
        dc.DrawRectangle(null, new Pen(PaperBorderPen.Brush, 1.0 / _zoom), docRect);

        // 1. OCR blocks
        foreach (var blk in OcrBlocks)
        {
            if (blk.Bounds.IsEmpty) continue;
            dc.DrawRectangle(
                OcrBoxFill,
                OcrBoxPen,
                new Rect(blk.Bounds.X, blk.Bounds.Y, blk.Bounds.Width, blk.Bounds.Height));
        }

        // 2. Table cells
        if (TableGrid is not null)
        {
            foreach (var cell in TableGrid.Cells)
            {
                if (cell.SourceBounds is null || cell.SourceBounds.IsEmpty) continue;
                var pen = cell.Confidence < LowConfidenceThreshold ? TableLowConfPen : TableCellPen;
                dc.DrawRectangle(
                    null,
                    pen,
                    new Rect(cell.SourceBounds.X, cell.SourceBounds.Y, cell.SourceBounds.Width, cell.SourceBounds.Height));
            }
        }

        // 3. Multi-invoice regions
        for (var i = 0; i < Regions.Count; i++)
        {
            var region = Regions[i];
            if (region.Bounds.IsEmpty) continue;

            var color = RegionPalette[i % RegionPalette.Length];
            var pen = new Pen(new SolidColorBrush(color), Math.Max(1.8, 2.4 / _zoom));
            var rect = new Rect(region.Bounds.X, region.Bounds.Y, region.Bounds.Width, region.Bounds.Height);
            dc.DrawRectangle(null, pen, rect);

            var labelText = string.IsNullOrWhiteSpace(region.Label) ? $"区域 #{i + 1}" : region.Label;
            var ft = new FormattedText(
                labelText,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Microsoft YaHei UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
                Math.Max(11, 12.5 / _zoom),
                Brushes.White,
                dpi);

            var pillRect = new Rect(rect.X, Math.Max(0, rect.Y - ft.Height - (4 / _zoom)), ft.Width + (14 / _zoom), ft.Height + (4 / _zoom));
            dc.DrawRectangle(new SolidColorBrush(color), null, pillRect);
            dc.DrawText(ft, new Point(pillRect.X + (6 / _zoom), pillRect.Y + (2 / _zoom)));

            if (Regions.Count > 1 || region.IsManual)
            {
                var closeSize = Math.Max(16, 18 / _zoom);
                var closeImgRect = new Rect(pillRect.Right + (2 / _zoom), pillRect.Y, closeSize, pillRect.Height);
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0xDC, 0x26, 0x26)), null, closeImgRect);
                var xFt = new FormattedText("×", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    new Typeface("Microsoft YaHei UI"), Math.Max(11, 13 / _zoom), Brushes.White, dpi);
                dc.DrawText(xFt, new Point(closeImgRect.X + (4 / _zoom), closeImgRect.Y + (1 / _zoom)));

                var screenCloseRect = new Rect(
                    _panX + (closeImgRect.X * _zoom),
                    _panY + (closeImgRect.Y * _zoom),
                    closeImgRect.Width * _zoom,
                    closeImgRect.Height * _zoom);
                _removeHitTargets.Add((region.Id, screenCloseRect));
            }
        }

        // 4. Active rubber-band selection box
        if (_isDrawingBox)
        {
            var selRect = NormalizeRect(_drawStartImagePos, _drawCurrentImagePos);
            dc.DrawRectangle(SelectionFill, SelectionPen, selRect);
        }

        // 5. Highlight pulse flash
        if (_highlightBox is not null && !_highlightBox.IsEmpty && _highlightPulseRemaining > 0 && _highlightPulseRemaining % 2 == 0)
        {
            var hlBrush = new SolidColorBrush(Color.FromArgb(72, 245, 158, 11));
            var hlPen = new Pen(new SolidColorBrush(Color.FromRgb(0xD9, 0x77, 0x06)), Math.Max(2.5, 3.5 / _zoom));
            dc.DrawRectangle(hlBrush, hlPen, new Rect(_highlightBox.X, _highlightBox.Y, _highlightBox.Width, _highlightBox.Height));
        }

        dc.Pop();
        dc.Pop();

        DrawViewportHud(dc, dpi);
    }

    private void DrawDraftingGrid(DrawingContext dc)
    {
        const double step = 28.0;
        for (var x = step; x < ActualWidth; x += step)
        {
            dc.DrawLine(GridPen, new Point(x, 0), new Point(x, ActualHeight));
        }

        for (var y = step; y < ActualHeight; y += step)
        {
            dc.DrawLine(GridPen, new Point(0, y), new Point(ActualWidth, y));
        }
    }

    private void DrawEmptyViewport(DrawingContext dc, double dpi)
    {
        var boxW = Math.Min(420, Math.Max(240, ActualWidth - 80));
        var boxH = 156.0;
        var boxRect = new Rect(
            Math.Max(16, (ActualWidth - boxW) / 2.0),
            Math.Max(16, (ActualHeight - boxH) / 2.0),
            boxW,
            boxH);

        var cardBg = new SolidColorBrush(Color.FromRgb(0xF8, 0xF9, 0xFB));
        var cardPen = new Pen(new SolidColorBrush(Color.FromRgb(0xC6, 0xCD, 0xD8)), 1.0);
        dc.DrawRectangle(cardBg, cardPen, boxRect);

        var innerPen = new Pen(new SolidColorBrush(Color.FromRgb(0xD4, 0xD9, 0xE2)), 1.0) { DashStyle = DashStyles.Dash };
        dc.DrawRectangle(null, innerPen, new Rect(boxRect.X + 8, boxRect.Y + 8, boxRect.Width - 16, boxRect.Height - 16));

        var titleText = new FormattedText(
            "原图检视视口",
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Microsoft YaHei UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
            15,
            new SolidColorBrush(Color.FromRgb(0x11, 0x18, 0x27)),
            dpi);

        var subText = new FormattedText(
            "请从左侧队列选择或导入发票 / 表格图片、PDF 文档",
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface("Microsoft YaHei UI"),
            12.5,
            new SolidColorBrush(Color.FromRgb(0x4B, 0x55, 0x63)),
            dpi);

        var hintText = new FormattedText(
            "支持滚轮缩放 · 拖拽平移 · 框选局部区域重识",
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface("Microsoft YaHei UI"),
            11.5,
            new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80)),
            dpi);

        dc.DrawText(titleText, new Point(boxRect.X + ((boxRect.Width - titleText.Width) / 2.0), boxRect.Y + 38));
        dc.DrawText(subText, new Point(boxRect.X + ((boxRect.Width - subText.Width) / 2.0), boxRect.Y + 68));
        dc.DrawText(hintText, new Point(boxRect.X + ((boxRect.Width - hintText.Width) / 2.0), boxRect.Y + 96));
    }

    private void DrawViewportHud(DrawingContext dc, double dpi)
    {
        if (ActualWidth < 180 || ActualHeight < 80 || _bitmapSource is null) return;

        var modeHint = IsBoxSelectionMode ? "框选模式 · 拖拽绘制区域" : "滚轮缩放 · 拖拽平移";
        var label = $"{modeHint}   |   {_bitmapSource.PixelWidth}×{_bitmapSource.PixelHeight}   |   {_zoom * 100:0}%";
        var ft = new FormattedText(
            label,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface("Cascadia Mono, Consolas, Microsoft YaHei UI"),
            11.5,
            new SolidColorBrush(Color.FromRgb(0x37, 0x41, 0x51)),
            dpi);

        var hudWidth = ft.Width + 18;
        var hudHeight = ft.Height + 10;
        var hudRect = new Rect(ActualWidth - hudWidth - 12, ActualHeight - hudHeight - 12, hudWidth, hudHeight);
        dc.DrawRectangle(
            new SolidColorBrush(Color.FromArgb(238, 248, 249, 251)),
            new Pen(new SolidColorBrush(Color.FromRgb(0xC6, 0xCD, 0xD8)), 1.0),
            hudRect);
        dc.DrawText(ft, new Point(hudRect.X + 9, hudRect.Y + 5));
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (_bitmapSource is null) return;

        var pos = e.GetPosition(this);
        var zoomFactor = e.Delta > 0 ? 1.15 : 1.0 / 1.15;
        var newZoom = Math.Clamp(_zoom * zoomFactor, 0.1, 8.0);
        var actualFactor = newZoom / _zoom;

        _panX = pos.X - ((pos.X - _panX) * actualFactor);
        _panY = pos.Y - ((pos.Y - _panY) * actualFactor);
        _zoom = newZoom;
        InvalidateVisual();
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        var pos = e.GetPosition(this);

        // Check if user clicked a region [×] remove badge
        if (e.ChangedButton == MouseButton.Left)
        {
            foreach (var (regionId, hitRect) in _removeHitTargets)
            {
                if (hitRect.Contains(pos))
                {
                    RegionRemoved?.Invoke(regionId);
                    e.Handled = true;
                    return;
                }
            }
        }

        if (_bitmapSource is null) return;

        if (IsBoxSelectionMode && e.ChangedButton == MouseButton.Left)
        {
            _isDrawingBox = true;
            _drawStartImagePos = ScreenToImage(pos);
            _drawCurrentImagePos = _drawStartImagePos;
            CaptureMouse();
            e.Handled = true;
            return;
        }

        if (e.ChangedButton is MouseButton.Left or MouseButton.Right or MouseButton.Middle)
        {
            _isPanning = true;
            _lastMousePos = pos;
            CaptureMouse();
            Cursor = Cursors.SizeAll;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var pos = e.GetPosition(this);

        if (_isDrawingBox)
        {
            _drawCurrentImagePos = ScreenToImage(pos);
            InvalidateVisual();
            return;
        }

        if (_isPanning)
        {
            _panX += pos.X - _lastMousePos.X;
            _panY += pos.Y - _lastMousePos.Y;
            _lastMousePos = pos;
            InvalidateVisual();
        }
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);

        if (_isDrawingBox)
        {
            _isDrawingBox = false;
            ReleaseMouseCapture();

            var rect = NormalizeRect(_drawStartImagePos, _drawCurrentImagePos);
            if (_bitmapSource is not null && rect.Width >= 10 && rect.Height >= 10)
            {
                var x = (float)Math.Clamp(rect.X, 0, _bitmapSource.PixelWidth);
                var y = (float)Math.Clamp(rect.Y, 0, _bitmapSource.PixelHeight);
                var r = (float)Math.Clamp(rect.Right, x, _bitmapSource.PixelWidth);
                var b = (float)Math.Clamp(rect.Bottom, y, _bitmapSource.PixelHeight);
                if (r - x >= 10 && b - y >= 10)
                {
                    RegionDrawn?.Invoke(new BoundingBox(x, y, r - x, b - y));
                }
            }

            InvalidateVisual();
            return;
        }

        if (_isPanning)
        {
            _isPanning = false;
            ReleaseMouseCapture();
            OnSelectionModeChanged();
        }
    }

    private Point ScreenToImage(Point screen) =>
        new((screen.X - _panX) / _zoom, (screen.Y - _panY) / _zoom);

    private static Rect NormalizeRect(Point a, Point b) =>
        new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));

    private void OnSelectionModeChanged()
    {
        Cursor = IsBoxSelectionMode ? Cursors.Cross : Cursors.Arrow;
        InvalidateVisual();
    }
}
