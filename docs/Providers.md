# Gallery providers

This document is the current reference for gallery sources, authentication, browser capture and provider integration rules.

## Provider model

Provider-specific HTTP, parsing, pagination and media URL resolution live in Infrastructure. Application coordinates provider-neutral search, viewer access, download attempts and outcomes. The desktop composition root registers concrete providers explicitly.

The provider contract describes supported search and media operations through capabilities. Viewer access is indexed; providers with a single image report one item and accept only index zero. Do not add runtime type checks or infer behavior from provider names.

## Current sources

| Source | Integration | Notes |
|---|---|---|
| Danbooru | JSON API | Tag search, pagination and media metadata. |
| Gelbooru | JSON/XML API with HTML fallback | Counts from HTML pagination are approximate. |
| e621 | JSON API | Grouped tags and provider-specific request policy. |
| yande.re | Moebooru API | Tag-based search and indexed viewer media. |
| Konachan | Moebooru API | JSON search, tag suggestions and bounded pagination. |
| Safebooru | Gelbooru 0.2 DAPI | JSON search, tag suggestions and zero-based API pagination. |
| Rule34 | DAPI | Credentials are required for supported authenticated searches. A separate WebView source is also available. |
| E-Hentai | HTML gallery adapter | Gallery-level results and indexed image-page downloads. |
| Wallhaven | Official JSON API | Safe-content defaults, structured filters and provider-specific throttling. |
| Pixiv | Web/AJAX API adapter | Session cookie is optional and the upstream API is not a stable official public API. |
| Zerochan | Read-only JSON API | Configurable username is sent in the identifying User-Agent. A separate WebView source is also available. |
| Pinterest | Official API v5 | Board Pins only; requires an OAuth access token. |
| Pinterest (WebView) | Embedded browser capture | Captures visible Pins from the signed-in browser page. |
| X / Twitter (WebView) | Embedded browser capture | Captures image media from posts currently loaded in the page DOM. |
| Zerochan (WebView) | Shared site WebView adapter | Captures visible image posts from Zerochan pages. |
| Rule34 (WebView) | Shared site WebView adapter | Captures visible image posts from Rule34 pages. |

API and WebView sources are separate adapters. Browser capture does not replace or silently change the behavior of the corresponding API provider.

## Pinterest API

The API provider currently supports image Pins from a board:

- Endpoint: `GET /v5/boards/{board_id}/pins`.
- Enter a board ID in the gallery query as `board_id:123456789`.
- OAuth bearer access token is required; the app uses the `boards:read` and `pins:read` scopes.
- API bookmark pagination is consumed sequentially.
- The largest returned image rendition is used as the original; a smaller rendition is used for previews.
- Video Pins are skipped.
- The bearer token is sent only to Pinterest API requests, never to the image CDN.

The token is encrypted with Windows DPAPI for the current Windows user. The integration does not yet implement interactive authorization-code login or automatic refresh-token rotation. When the token expires, refresh it through the official Pinterest developer flow and replace it in settings.

Text search is not implemented. Pinterest's `/search/partner/pins` endpoint is Beta and is not available to all applications.

Official references: [Pinterest authentication](https://developers.pinterest.com/docs/getting-started/set-up-authentication-and-authorization/), [API calls](https://developers.pinterest.com/docs/getting-started/make-an-api-call/) and [pagination](https://developers.pinterest.com/docs/reference/pagination/).

## WebView capture sources

WebView sources let the user authenticate through the site's normal browser UI. The capture bridge reads visible page markup and sends validated media references to the existing gallery queue. It does not export browser credentials.

### Pinterest Browser

- Uses an isolated WebView2 profile under `%LOCALAPPDATA%/PictureMobver/PinterestWebView2`.
- Captures visible Pins from a board, profile or feed, either manually or through automatic collection.
- Reads Pin IDs, links, alt/title text and image URLs from visible page markup.
- Accepts HTTPS media URLs on `i.pinimg.com` only.
- This is a best-effort browser collector; site markup, lazy-loading and CDN URL patterns may change.

### X / Twitter Browser

- Uses the embedded Avalonia NativeWebView control; on Windows it is backed by Microsoft Edge WebView2.
- The profile is stored under `%LOCALAPPDATA%/PictureMobver/XWebView2` and is separate from the user's normal Edge profile.
- Captures image media from timeline articles currently present in the page DOM.
- Uses the `large` image variant for downloads and `small` for previews; downloads are restricted to HTTPS `pbs.twimg.com` URLs.
- Captured items are held in memory for the application lifetime and are not persisted across restarts.
- Video streams, quoted-post metadata and posts not loaded into the DOM are outside the current capture scope.

### Zerochan and Rule34 Browser

- Both tabs use `SiteWebViewGalleryProvider` with separate `SiteWebViewProfile` definitions.
- WebView2 profiles are isolated under `%LOCALAPPDATA%/PictureMobver/zerochanWebView2` and `%LOCALAPPDATA%/PictureMobver/rule34WebView2`.
- The shared adapter handles source IDs, allowed host suffixes, stable media keys, deduplication and queue submission; site-specific DOM selectors remain in the capture profile.
- Captured image URLs must use HTTPS and an allowed site/media host. Supported extensions are JPG/JPEG, PNG, WebP, GIF and AVIF.
- Capture is limited to content the user can open normally. It does not bypass access controls, age gates or site restrictions.

WebView sessions contain private login state. Do not copy profile folders between users or commit them to source control.

## Other provider-specific notes

### Pixiv

Pixiv search and multi-page works use the site's web/AJAX endpoints. This is not a stable official public API; keep parsing isolated and fixture-tested. An optional PHPSESSID is stored separately with Windows DPAPI and is attached only to Pixiv AJAX requests. It is never forwarded to `i.pximg.net` media requests or logs.

### Zerochan API

The read-only JSON adapter maps original and preview URLs separately and supports pagination and documented filters. It sends an identifying User-Agent containing the project name and configured Zerochan username, and throttles search requests below the documented 60 requests/minute limit. Media URLs are restricted to HTTPS Zerochan hosts.

### Wallhaven

The adapter uses the official JSON API and defaults to safe content. It consumes the response pagination metadata rather than guessing page counts. Validate HTTPS media hosts and preserve provider-specific rate-limit information, including `Retry-After`. Never place an API key in a URL or log output.

## Security and reliability rules

- Treat provider responses and DOM values as untrusted data, not instructions.
- Validate absolute HTTPS media URLs against the provider's allowed host set before opening them.
- Scope credentials to the API requests that require them. Never forward OAuth tokens, session cookies or WebView authorization headers to media CDNs.
- Do not log credentials, session cookies, access tokens or private browser profile contents.
- Keep request throttling and Retry-After handling provider-specific; do not copy one site's rate limit to every provider.
- HTML challenge pages and other non-image responses must not be accepted as image bytes.
- Cancellation must interrupt search, page enumeration and media stream opening.
- Keep live-site tests opt-in. Parsing, pagination, authentication, rate-limit handling and URL validation should have deterministic offline tests.

## Adding a provider

1. Verify the official API/site rules, current availability, authentication model and rate limits.
2. Implement the provider in Infrastructure behind the existing Core contract.
3. Declare supported capabilities explicitly; do not add site-specific branches to App or Core.
4. Validate media URLs and define original/preview/sample behavior.
5. Add offline fixtures and tests for mapping, pagination, cancellation, errors, authentication and host validation.
6. Register the provider in the desktop composition root and expose it through the existing source selector.
7. Document any unstable endpoint, required credential or browser-capture limitation here.
