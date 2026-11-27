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
    private static readonly Brush BackgroundBrush = new SolidColorBrush(Color.FromRgb(0x13, 0x15, 0x1A));
    private static readonly Pen OcrBoxPen = new(new SolidColorBrush(Color.FromArgb(180, 47, 116, 218)), 1.2);
    private static readonly Brush OcrBoxFill = new SolidColorBrush(Color.FromArgb(24, 47, 116, 218));
    private static readonly Pen TableCellPen = new(new SolidColorBrush(Color.FromArgb(190, 20, 184, 166)), 1.2);
    private static readonly Pen TableLowConfPen = new(new SolidColorBrush(Color.FromArgb(230, 229, 148, 0)), 2.0);
    private static readonly Pen SelectionPen = new(new SolidColorBrush(Color.FromRgb(0x3E, 0x84, 0xEA)), 2.0) { DashStyle = DashStyles.Dash };
    private static readonly Brush SelectionFill = new SolidColorBrush(Color.FromArgb(40, 47, 116, 218));
    private static readonly Color[] RegionPalette =
    [
        Color.FromRgb(0x1B, 0x5F, 0xD9),
        Color.FromRgb(0x0D, 0x94, 0x88),
        Color.FromRgb(0x93, 0x33, 0xEA),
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

        var scaleX = (ActualWidth - 32) / _bitmapSource.PixelWidth;
        var scaleY = (ActualHeight - 32) / _bitmapSource.PixelHeight;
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
        _removeHitTargets.Clear();

        if (_bitmapSource is null)
        {
            var emptyText = new FormattedText(
                "请从左侧选择或导入发票 / 表格图片或 PDF",
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                new Typeface("Microsoft YaHei UI"),
                15,
                new SolidColorBrush(Color.FromRgb(0x64, 0x74, 0x8B)),
                VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(emptyText, new Point(
                Math.Max(16, (ActualWidth - emptyText.Width) / 2),
                Math.Max(16, (ActualHeight - emptyText.Height) / 2)));
            return;
        }

        dc.PushTransform(new TranslateTransform(_panX, _panY));
        dc.PushTransform(new ScaleTransform(_zoom, _zoom));

        dc.DrawImage(_bitmapSource, new Rect(0, 0, _bitmapSource.PixelWidth, _bitmapSource.PixelHeight));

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
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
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
                Math.Max(11, 13 / _zoom),
                Brushes.White,
                dpi);

            var pillRect = new Rect(rect.X, Math.Max(0, rect.Y - ft.Height - (4 / _zoom)), ft.Width + (14 / _zoom), ft.Height + (4 / _zoom));
            dc.DrawRectangle(new SolidColorBrush(color), null, pillRect);
            dc.DrawText(ft, new Point(pillRect.X + (6 / _zoom), pillRect.Y + (2 / _zoom)));

            if (Regions.Count > 1 || region.IsManual)
            {
                var closeSize = Math.Max(16, 18 / _zoom);
                var closeImgRect = new Rect(pillRect.Right + (3 / _zoom), pillRect.Y, closeSize, pillRect.Height);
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
            var hlBrush = new SolidColorBrush(Color.FromArgb(80, 245, 158, 11));
            var hlPen = new Pen(new SolidColorBrush(Color.FromRgb(0xD9, 0x77, 0x06)), Math.Max(2.5, 3.5 / _zoom));
            dc.DrawRectangle(hlBrush, hlPen, new Rect(_highlightBox.X, _highlightBox.Y, _highlightBox.Width, _highlightBox.Height));
        }

        dc.Pop();
        dc.Pop();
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
    }
}
