# X Browser gallery source

The X source uses the embedded Avalonia NativeWebView control. On Windows the control is backed by Microsoft Edge WebView2.

## First use

1. Open the **X Browser** tab.
2. Press **Open page** and sign in to X normally.
3. Scroll the timeline to the posts you want to collect.
4. Press **Capture visible posts**. Repeat after scrolling to collect more of the timeline.
5. Open **Gallery Browser**, enable **X / Twitter** in the source selectors, and press **Search**.
6. Use the existing selection, filters, duplicate checks and download queue.

The browser profile is stored under:

`%LOCALAPPDATA%\PictureMobver\XWebView2`

The profile is separate from the user's normal Edge profile. Authentication is handled by X in WebView2; the application does not read passwords or browser cookies.

## Current capture scope

- Captures image media from X timeline articles currently present in the page DOM.
- Keeps a de-duplicated in-memory collection for the lifetime of the application.
- Downloads image files from `pbs.twimg.com` through the existing gallery queue.
- Uses the `large` image variant for downloads and `small` for previews.
- Does not currently extract video streams, quoted-post metadata, or media from posts that have not been loaded into the page DOM.
- Captured items are not yet persisted across application restarts.

X changes its page markup frequently. If capture returns no new items, first check that the posts and images are visibly loaded in the WebView, then inspect the current DOM selectors in `MainWindow.axaml.cs`.

## Privacy and network behavior

The X WebView profile contains the X login session and should be treated as private application data. Do not copy it to another user or commit it to source control. The gallery provider only accepts HTTPS image URLs hosted on `pbs.twimg.com`.
