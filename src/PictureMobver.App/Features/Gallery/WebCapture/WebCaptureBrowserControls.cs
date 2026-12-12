using Avalonia.Controls;
using Avalonia.Platform;

namespace PictureMobver.App.Features.Gallery;

/// <summary>Named controls of one WebView capture tab.</summary>
internal sealed record WebCaptureBrowserControls(
    TextBox AddressBox,
    Button OpenButton,
    Button CaptureButton,
    Button DestinationButton,
    TextBlock StatusLabel,
    Button StartButton,
    Button StopButton,
    TextBlock DestinationLabel,
    TextBlock StatsLabel,
    Slider ScrollSpeedSlider,
    TextBlock ScrollSpeedLabel,
    NativeWebView WebView);
