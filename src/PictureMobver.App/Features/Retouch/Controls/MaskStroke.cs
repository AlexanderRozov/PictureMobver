using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using PictureMobver.Core.Retouch.Models;

using Avalonia;

namespace PictureMobver.App.Features.Retouch.Controls;

internal sealed record MaskStroke(List<Point> Points, double BrushSize);
