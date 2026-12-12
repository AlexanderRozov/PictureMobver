namespace PictureMobver.App.Features.Gallery;

/// <summary>
/// Immutable site profile for the shared WebView capture presenter. Everything that differs
/// between X, Pinterest, Zerochan and Rule34 is expressed here; the capture/enqueue loop is
/// implemented once in <see cref="WebCaptureBrowserController"/>.
/// </summary>
internal sealed record WebCaptureBrowserProfile(
    string SourceId,
    string DisplayName,
    string WebViewProfileName,
    string UserDataFolderName,
    string? InitialAddress,
    string HostDescription,
    Func<string, bool> IsAllowedHost,
    bool EnableDevTools,
    string CaptureScript,
    Func<int, string> BuildStartScript,
    string ContinueScript,
    string StopScript,
    string ItemLabel,
    string? SecondaryCountLabel,
    string NavigatedMessage,
    string FailedMessage,
    string FinishedMessage,
    string CaptureStatusMessage,
    Func<int, string> BuildRunningMessage);
