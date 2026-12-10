using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace PictureMobver.App.UI;

/// <summary>
/// Renders a neutral checkerboard behind images so transparent and semi-transparent
/// pixels remain visible without modifying the decoded image.
/// </summary>
public sealed class TransparencyCheckerboard : Control
{
    private const double CellSize = 14;

    private static readonly IBrush BaseBrush = new SolidColorBrush(Color.Parse("#202329"));
    private static readonly IBrush LightBrush = new SolidColorBrush(Color.Parse("#343941"));
    private static readonly IBrush DarkBrush = new SolidColorBrush(Color.Parse("#292E35"));

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        var bounds = new Rect(Bounds.Size);
        context.FillRectangle(BaseBrush, bounds);

        var columns = (int)Math.Ceiling(Bounds.Width / CellSize);
        var rows = (int)Math.Ceiling(Bounds.Height / CellSize);

        for (var row = 0; row < rows; row++)
        {
            for (var column = 0; column < columns; column++)
            {
                if (((row + column) & 1) == 0)
                    continue;

                context.FillRectangle(
                    LightBrush,
                    new Rect(column * CellSize, row * CellSize, CellSize, CellSize));
            }
        }
    }
}
