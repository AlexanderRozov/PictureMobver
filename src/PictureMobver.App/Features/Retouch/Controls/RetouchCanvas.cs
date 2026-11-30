using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using PictureMobver.Core.Retouch.Models;

namespace PictureMobver.App.Features.Retouch.Controls;

/// <summary>
/// Displays an image and an editable freehand retouch mask.
/// Stroke coordinates and brush diameters are stored in source-image pixels.
/// </summary>
public sealed class RetouchCanvas : Control
{
    private sealed record MaskStroke(List<Point> Points, double BrushSize);

    private readonly List<MaskStroke> _strokes = [];
    private List<Point>? _activeStroke;
    private double _activeBrushSize;
    private Bitmap? _image;
    private Bitmap? _previewImage;
    private bool _showPreview;
    private Rect _imageRect;
    private double _brushSize = 28;

    public RetouchCanvas()
    {
        ClipToBounds = true;
        Focusable = true;
    }

    public event EventHandler? MaskChanged;

    public bool HasImage => _image is not null;
    public bool HasMask => _strokes.Count > 0 || _activeStroke is { Count: > 0 };
    public int StrokeCount => _strokes.Count + (_activeStroke is null ? 0 : 1);
    public PixelSize ImagePixelSize => _image?.PixelSize ?? default;

    public double BrushSize
    {
        get => _brushSize;
        set
        {
            _brushSize = Math.Clamp(value, 1, 250);
            InvalidateVisual();
        }
    }

    public IReadOnlyList<RetouchStroke> GetRetouchStrokes()
    {
        var result = _strokes
            .Select(stroke => new RetouchStroke(
                stroke.Points.Select(ToRetouchPoint).ToArray(),
                stroke.BrushSize))
            .ToList();

        if (_activeStroke is { Count: > 0 })
        {
            result.Add(new RetouchStroke(
                _activeStroke.Select(ToRetouchPoint).ToArray(),
                _activeBrushSize));
        }

        return result;
    }

    public void LoadImage(string path)
    {
        var next = new Bitmap(path);
        _image?.Dispose();
        _previewImage?.Dispose();
        _previewImage = null;
        _showPreview = false;
        _image = next;
        _strokes.Clear();
        _activeStroke = null;
        InvalidateMeasure();
        InvalidateVisual();
    }

    public void SetPreviewImage(string path)
    {
        var next = new Bitmap(path);
        _previewImage?.Dispose();
        _previewImage = next;
        _showPreview = true;
        InvalidateVisual();
    }

    public void ShowOriginal()
    {
        _showPreview = false;
        InvalidateVisual();
    }

    public void ShowResult()
    {
        if (_previewImage is not null)
        {
            _showPreview = true;
            InvalidateVisual();
        }
    }

    public void UndoStroke()
    {
        if (_activeStroke is not null)
            _activeStroke = null;
        else if (_strokes.Count > 0)
            _strokes.RemoveAt(_strokes.Count - 1);

        InvalidateVisual();
        MaskChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ClearMask()
    {
        _strokes.Clear();
        _activeStroke = null;
        InvalidateVisual();
        MaskChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override Size MeasureOverride(Size availableSize) =>
        new(double.IsFinite(availableSize.Width) ? availableSize.Width : 800,
            double.IsFinite(availableSize.Height) ? availableSize.Height : 600);

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        context.FillRectangle(new SolidColorBrush(Color.Parse("#0D0F12")), Bounds);

        if (_image is null)
            return;
        

        var displayImage = _showPreview && _previewImage is not null ? _previewImage : _image;
        var pixelSize = _image.PixelSize;
        if (pixelSize.Width <= 0 || pixelSize.Height <= 0 || Bounds.Width <= 0 || Bounds.Height <= 0)
            return;

        var scale = Math.Min(Bounds.Width / pixelSize.Width, Bounds.Height / pixelSize.Height);
        var width = pixelSize.Width * scale;
        var height = pixelSize.Height * scale;
        _imageRect = new Rect((Bounds.Width - width) / 2, (Bounds.Height - height) / 2, width, height);

        context.DrawImage(displayImage, new Rect(0, 0, pixelSize.Width, pixelSize.Height), _imageRect);

        using (context.PushClip(_imageRect))
        {
            var maskBrush = new SolidColorBrush(Color.FromArgb(115, 255, 55, 75));
            var outlinePen = new Pen(new SolidColorBrush(Color.FromArgb(220, 255, 115, 125)), Math.Max(1, scale));

            DrawStroke(context, _strokes, scale, maskBrush, outlinePen);
            if (_activeStroke is not null)
                DrawStroke(context, [new MaskStroke(_activeStroke, _activeBrushSize)], scale, maskBrush, outlinePen);
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_image is null || !_imageRect.Contains(e.GetPosition(this)))
            return;

        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            _activeStroke = [ToImagePoint(e.GetPosition(this))];
            _activeBrushSize = BrushSize;
            e.Pointer.Capture(this);
            e.Handled = true;
            InvalidateVisual();
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_activeStroke is null || _image is null)
            return;

        var position = e.GetPosition(this);
        if (!_imageRect.Contains(position))
            position = new Point(
                Math.Clamp(position.X, _imageRect.Left, _imageRect.Right),
                Math.Clamp(position.Y, _imageRect.Top, _imageRect.Bottom));

        var point = ToImagePoint(position);
        if (_activeStroke.Count == 0 || Distance(_activeStroke[^1], point) >= 1.5)
        {
            _activeStroke.Add(point);
            InvalidateVisual();
        }

        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_activeStroke is null)
            return;

        if (_activeStroke.Count > 0)
            _strokes.Add(new MaskStroke(_activeStroke, _activeBrushSize));

        _activeStroke = null;
        e.Pointer.Capture(null);
        InvalidateVisual();
        MaskChanged?.Invoke(this, EventArgs.Empty);
        e.Handled = true;
    }

    private Point ToImagePoint(Point controlPoint)
    {
        if (_image is null || _imageRect.Width <= 0 || _imageRect.Height <= 0)
            return default;

        return new Point(
            Math.Clamp((controlPoint.X - _imageRect.X) / _imageRect.Width * _image.PixelSize.Width, 0, _image.PixelSize.Width - 1),
            Math.Clamp((controlPoint.Y - _imageRect.Y) / _imageRect.Height * _image.PixelSize.Height, 0, _image.PixelSize.Height - 1));
    }

    private static RetouchPoint ToRetouchPoint(Point point) => new(point.X, point.Y);

    private void DrawStroke(
        DrawingContext context,
        IEnumerable<MaskStroke> strokes,
        double scale,
        IBrush fill,
        IPen outline)
    {
        foreach (var stroke in strokes)
        {
            if (stroke.Points.Count == 0)
                continue;

            var radius = stroke.BrushSize * scale / 2;
            if (stroke.Points.Count == 1)
            {
                var point = ToControlPoint(stroke.Points[0], scale);
                context.DrawEllipse(fill, outline, point, radius, radius);
                continue;
            }

            var pen = new Pen(fill, Math.Max(1, stroke.BrushSize * scale),
                lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);

            for (var index = 1; index < stroke.Points.Count; index++)
            {
                var from = ToControlPoint(stroke.Points[index - 1], scale);
                var to = ToControlPoint(stroke.Points[index], scale);
                context.DrawLine(pen, from, to);
                context.DrawEllipse(fill, null, to, radius, radius);
            }
        }
    }

    private Point ToControlPoint(Point imagePoint, double scale) =>
        new(_imageRect.X + imagePoint.X * scale, _imageRect.Y + imagePoint.Y * scale);

    private static double Distance(Point left, Point right)
    {
        var dx = left.X - right.X;
        var dy = left.Y - right.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _image?.Dispose();
        _previewImage?.Dispose();
        _image = null;
        _previewImage = null;
        base.OnDetachedFromVisualTree(e);
    }
}
