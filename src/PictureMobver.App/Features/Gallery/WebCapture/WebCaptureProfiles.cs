namespace PictureMobver.App.Features.Gallery;

/// <summary>Built-in WebView capture profiles.</summary>
internal static class WebCaptureProfiles
{
    public static WebCaptureBrowserProfile X { get; } = new(
        SourceId: "x",
        DisplayName: "X / Twitter",
        WebViewProfileName: "PictureMobverX",
        UserDataFolderName: "XWebView2",
        InitialAddress: null,
        HostDescription: "x.com or twitter.com",
        IsAllowedHost: host =>
            IsHostOrSubdomain(host, "x.com") || IsHostOrSubdomain(host, "twitter.com"),
        EnableDevTools: true,
        CaptureScript: WebCaptureScripts.XCapture,
        BuildStartScript: WebCaptureScripts.BuildXStartScript,
        ContinueScript: "window.__pictureMobverContinue?.();",
        StopScript: "window.__pictureMobverStop?.();",
        ItemLabel: "Posts",
        SecondaryCountLabel: "Posts with images",
        NavigatedMessage: "X page loaded. Sign in if needed, scroll the feed, then capture visible posts.",
        FailedMessage: "X page navigation failed. Check the WebView2 Runtime and network connection.",
        FinishedMessage: "Reached the end of the currently available X timeline.",
        CaptureStatusMessage: "Collecting newly visible posts…",
        BuildRunningMessage: interval =>
            $"Automatic collection running · batches of 10 posts · downloads finish before the next batch · {interval / 1000d:0.0}s scroll interval.");

    public static WebCaptureBrowserProfile Pinterest { get; } = new(
        SourceId: "pinterest-webview",
        DisplayName: "Pinterest",
        WebViewProfileName: "PictureMobverPinterest",
        UserDataFolderName: "PinterestWebView2",
        InitialAddress: null,
        HostDescription: "pinterest.com",
        IsAllowedHost: host => IsHostOrSubdomain(host, "pinterest.com"),
        EnableDevTools: false,
        CaptureScript: WebCaptureScripts.PinterestCapture,
        BuildStartScript: WebCaptureScripts.BuildPinterestStartScript,
        ContinueScript: "window.__pictureMobverPinterestContinue?.();",
        StopScript: "window.__pictureMobverPinterestStop?.();",
        ItemLabel: "Pins",
        SecondaryCountLabel: null,
        NavigatedMessage: "Pinterest page loaded. Sign in if needed, open a board or feed, then capture Pins.",
        FailedMessage: "Pinterest navigation failed. Check the WebView2 Runtime and network connection.",
        FinishedMessage: "Reached the end of the currently loaded Pinterest feed.",
        CaptureStatusMessage: "Scanning visible Pins…",
        BuildRunningMessage: _ => "Automatically collecting Pins while scrolling…");

    public static WebCaptureBrowserProfile Zerochan { get; } = CreateSite(
        sourceId: "zerochan-webview",
        displayName: "Zerochan",
        profileKey: "zerochan",
        webViewProfileName: "PictureMobverZerochan",
        userDataFolderName: "zerochanWebView2",
        initialAddress: "https://www.zerochan.net/",
        siteHost: "zerochan.net");

    public static WebCaptureBrowserProfile Rule34 { get; } = CreateSite(
        sourceId: "rule34-webview",
        displayName: "Rule34.xxx",
        profileKey: "rule34",
        webViewProfileName: "PictureMobverRule34",
        userDataFolderName: "rule34WebView2",
        initialAddress: "https://rule34.xxx/index.php?page=post&s=list",
        siteHost: "rule34.xxx");

    private static WebCaptureBrowserProfile CreateSite(
        string sourceId,
        string displayName,
        string profileKey,
        string webViewProfileName,
        string userDataFolderName,
        string initialAddress,
        string siteHost) =>
        new(
            SourceId: sourceId,
            DisplayName: displayName,
            WebViewProfileName: webViewProfileName,
            UserDataFolderName: userDataFolderName,
            InitialAddress: initialAddress,
            HostDescription: siteHost,
            IsAllowedHost: host => IsHostOrSubdomain(host, siteHost),
            EnableDevTools: false,
            CaptureScript: WebCaptureScripts.BuildSiteCaptureScript(profileKey),
            BuildStartScript: interval => WebCaptureScripts.BuildSiteStartScript(profileKey, interval),
            ContinueScript: "window.__pictureMobverSiteContinue?.();",
            StopScript: "window.__pictureMobverSiteStop?.();",
            ItemLabel: "Posts",
            SecondaryCountLabel: null,
            NavigatedMessage: $"{displayName} page loaded. Browse normally, then capture visible images.",
            FailedMessage: $"{displayName} navigation failed. Check the WebView2 Runtime and network connection.",
            FinishedMessage: $"{displayName}: reached the end of the loaded page.",
            CaptureStatusMessage: $"Scanning visible {displayName} images…",
            BuildRunningMessage: _ => $"Automatically collecting {displayName} images while scrolling…");

    private static bool IsHostOrSubdomain(string host, string root) =>
        host.Equals(root, StringComparison.OrdinalIgnoreCase) ||
        host.EndsWith("." + root, StringComparison.OrdinalIgnoreCase);
}
