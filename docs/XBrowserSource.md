# X / Twitter source

PictureMobver can scan an X profile through a separately launched Chrome or Opera window. It does not embed a WebView and does not ask for an X password.

## First use

1. Open **Gallery Browser**.
2. Enable the **X / Twitter** source checkbox and disable the booru sources for this search.
3. Paste a profile URL such as `https://x.com/username/media` into **Advanced query**, or enter `@username`.
4. Press **Search**.
5. PictureMobver starts Chrome or Opera with a dedicated profile at:

   `%LOCALAPPDATA%\PictureMobver\XBrowserProfile`

6. Sign in to X manually in that browser window if prompted. Do not enter credentials into PictureMobver.
7. Keep the browser open while the scan is running. The scanner reads visible post cards, scrolls the feed, and collects image URLs.
8. The resulting images appear in the existing Gallery Browser. Select images and use the normal download queue.

The dedicated browser profile persists between runs, so the X login normally remains available. The profile is separate from the user's normal Chrome/Opera profile.

## Browser discovery

The first implementation checks common Windows installation paths for Google Chrome, Opera, and Opera GX. It uses a random local Chrome DevTools Protocol port and binds the browser to its dedicated user-data directory. It does not read, export, or store browser cookies or passwords.

## What is collected

- X status ID and status URL
- Author handle and post text
- Images hosted on `pbs.twimg.com/media/`
- Multiple images from one status
- A stable media identity so repeated scans do not create duplicate gallery entries

The media preview uses the `small` rendition and downloads use `large`. The provider intentionally does not force `name=orig`: X can return 404 for `orig` even when `large` is available.

All discovered media is passed through PictureMobver's existing gallery model, duplicate checks, and download queue. The X provider does not introduce a separate downloader or queue.

## Current limits

- The scanner reads the timeline rendered by X in the browser; it is not an API archive and cannot guarantee that every historical post is available.
- The current scan is capped at 1,000 unique statuses per search and stops after repeated scrolls without new posts.
- X can change its page structure, lazy-loading behavior, access rules, or rate limits. A page change may require an update to the DOM scanner.
- Protected, suspended, age-gated, or otherwise inaccessible profiles may not be available to the scanner.
- The current downloader requests the public X media CDN directly. Some private or restricted media may require browser-authenticated transfer and may fail.
- Video files and video-only posts are not collected in this first iteration. The scope is still images and image attachments.

## Troubleshooting

- **No X posts were found:** check that the browser is signed in and that the profile is accessible; retry after the profile page finishes loading.
- **Chrome/Opera was not found:** install one of the supported browsers in a standard installation location.
- **Browser is already using the profile:** close the dedicated PictureMobver X browser window and retry. Do not delete the profile directory unless you are willing to sign in again.
- **Some downloads fail:** check the gallery item's error tooltip. X CDN renditions can vary; the current provider uses `large` rather than assuming `orig` is valid.

This integration is an initial browser-backed source. It should be tested against the user's actual X account and browser before being treated as production-stable.
