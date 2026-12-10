# Zerochan and Rule34 WebView sources

PictureMobver exposes Zerochan and Rule34.xxx in separate embedded WebView2 tabs.

## Usage

1. Open **Zerochan Browser** or **Rule34 Browser**.
2. Sign in or complete the site's normal age/consent flow inside the browser if the site requires it.
3. Navigate to a search results page, feed, or individual image post.
4. Select a download folder.
5. Use **Capture visible images** for the currently loaded page, or **Start automatic collection** to capture and scroll through the page.
6. Captured media is sent to the existing persistent download queue. Queue status is shown in the browser tab.

Each site has a separate WebView2 user-data folder under:

- `%LOCALAPPDATA%/PictureMobver/zerochanWebView2`
- `%LOCALAPPDATA%/PictureMobver/rule34WebView2`

This keeps login sessions isolated from each other and from the Pinterest and X browser profiles.

## Architecture

- `SiteWebViewGalleryProvider` is a reusable provider for DOM-captured image posts.
- `SiteWebViewProfile` defines a source ID, display name, site host, and allowed media-host suffixes.
- The Zerochan and Rule34 profiles are registered as `zerochan-webview` and `rule34-webview`; their existing API providers remain separate.
- Captured posts use stable IDs and media keys, are deduplicated, and are queued through the shared gallery download queue.
- Automatic collection uses batch backpressure: the page waits for PictureMobver to process a batch before scrolling again.

## Security and limitations

- WebView2 handles navigation and authentication. PictureMobver does not read, export, or copy browser cookies, session tokens, or authorization headers.
- Media downloads are separate HTTP requests and are restricted to HTTPS hosts under the configured site's domain. Browser credentials are never forwarded to media hosts.
- Only image URLs with supported extensions (JPG/JPEG, PNG, WebP, GIF, AVIF) are accepted.
- DOM selectors are best-effort and can change when a site updates its layout. If a site exposes only a thumbnail URL in the visible DOM, that is the available capture; the provider does not guess private API endpoints or rewrite image paths.
- Automatic scrolling stops after repeated checks at the bottom of the currently loaded page. Infinite feeds may load more content dynamically.
- WebView capture only imports content exposed by pages the user can open normally. It does not bypass access controls, age gates, or site restrictions.

## Adding another site

Create a `SiteWebViewProfile` with a unique source ID and narrowly scoped site/media host suffixes, register a `SiteWebViewGalleryProvider`, and add a small DOM extraction profile in the browser capture script. Keep site-specific selectors separate from the provider's shared validation, deduplication, viewer, and download behavior.
