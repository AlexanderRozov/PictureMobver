# PictureMobver

A dark, cross-platform image triage and sorting desktop application built with C# / .NET 10, Avalonia UI and SkiaSharp. The architecture is provider-based so local folders are only the first source implementation.

## Current capabilities

### Gallery Browser (initial MVP)
- Separate Gallery Browser tab; Local Browser remains isolated.
- Initial Danbooru API provider with tag search, page navigation and post metadata.
- Selected-post preview, original downloads and persistent local queue.
- Queue recovery after restart, pause/resume and retry of failed items.
- Provider contracts are separate from UI so other gallery engines can be added independently.

This is the first provider integration, not full Grabber source parity. Gelbooru, e621, yande.re, Konachan, Pixiv, E-Hentai, Twitter/X, Reddit and DeviantArt require dedicated adapters and source-specific authentication/pagination work.

- Windows, Linux and macOS desktop target.
- Streaming recursive folder enumeration in batches; the UI can show the first image before the entire folder has been scanned.
- PNG, JPG/JPEG, GIF and WebP discovery and preview.
- User-configured destination folders with one-click sort buttons.
- Configurable Move / Copy operation with collision-safe destination names.
- Previous / Skip navigation and one-step Undo.
- Preview decode bounded to 2560x1600 instead of decoding the full original into the UI bitmap.
- At most two concurrent decodes, byte-budgeted 128 MiB LRU preview cache and adjacent-image prefetch.
- Core file operations covered by xUnit tests.

GIF preview currently displays a decoded frame; animated playback is not implemented. The current UI is an incremental migration step: the source provider and preview services are separated, but the window still owns some orchestration. The next architecture milestone is a complete MVVM/Application-layer split and a bounded thumbnail-grid pipeline.

## Architecture
- `PictureMobver.Core`: provider contracts, provider-neutral image metadata, sorting primitives and paging.
- `PictureMobver.Application`: provider registry and image-catalog use case.
- `PictureMobver.Infrastructure`: local-folder and remote gallery providers, persistent download queue, SkiaSharp preview decoder and byte-bounded LRU cache.
- `PictureMobver.App`: Avalonia presentation layer.
- `tests/PictureMobver.Core.Tests`: file sorting and streaming-page tests.
- `tests/PictureMobver.Infrastructure.Tests`: local source discovery and LRU cache tests.
- `docs/Architecture.md`: dependency rules, performance strategy and external-source extension points.

## Add a source provider
Implement `IImageSourceProvider` in Infrastructure. A provider exposes stable IDs, streams image assets with cancellation, and opens image bytes. Future Gelbooru, Twitter/X, Pixiv, local archive, NAS or other gallery providers can implement the same contract. Authentication, rate limits, API cursors, retries and download caching stay inside the provider/infrastructure layer; the UI and Core should not know provider-specific APIs.

## Build
Requires the .NET 10 SDK and native AOT toolchain for the target OS.

```sh
dotnet restore PictureMobver.sln
dotnet build PictureMobver.sln -c Release
dotnet run --project src/PictureMobver.App
dotnet test PictureMobver.sln -c Release
```

## Native AOT publish
Publish separately on each target OS:
```sh
dotnet publish src/PictureMobver.App -c Release -r win-x64
dotnet publish src/PictureMobver.App -c Release -r linux-x64
dotnet publish src/PictureMobver.App -c Release -r osx-arm64
```
Use `osx-x64` for Intel Macs. AOT compilation must be performed with the target platform's native toolchain.

## Performance design
- Stream directory enumeration; do not sort/materialize the full directory before first paint.
- Batch UI collection updates (128 entries per batch).
- Virtualize large lists/grids.
- Bound decode concurrency and decoded-memory usage.
- Decode to viewport-sized previews; never retain full-resolution originals for navigation.
- Prefetch only adjacent items and cancel stale work on selection changes.
- Key caches by asset identity, size, modification time and preview dimensions.
- Keep remote API concerns out of Core and Presentation.

## Roadmap
1. Complete MVVM + Application use-case layer; remove orchestration from MainWindow.
2. Virtualized thumbnail grid backed by a bounded producer/consumer pipeline.
3. Persistent settings, operation journal and multi-step undo.
4. Animated GIF/WebP playback, metadata, EXIF orientation and color management.
5. Add source adapters: Gelbooru/e621/yande.re/Konachan, then Pixiv/E-Hentai/Twitter/X/Reddit/DeviantArt with source-specific authentication and pagination.
6. Performance benchmarks with 10k, 50k and 100k item synthetic catalogs.

Review Avalonia, SkiaSharp and native dependency licenses before redistribution.


### Live gallery integration tests

The real-network Danbooru tests are opt-in so ordinary unit-test runs stay deterministic.

PowerShell:
```powershell
$env:PICTUREMOBVER_RUN_LIVE_GALLERY_TESTS = "1"
dotnet test tests/PictureMobver.Infrastructure.Tests/PictureMobver.Infrastructure.Tests.csproj --filter "FullyQualifiedName~DanbooruLiveIntegrationTests"
```

Bash:
```bash
PICTUREMOBVER_RUN_LIVE_GALLERY_TESTS=1 dotnet test tests/PictureMobver.Infrastructure.Tests/PictureMobver.Infrastructure.Tests.csproj --filter "FullyQualifiedName~DanbooruLiveIntegrationTests"
```

The suite checks live HTTPS/API connectivity, a real `blue_hair` tag search, returned post IDs and tag metadata, tag autocomplete, preview image bytes/signature, and downloading an original file into a temporary directory. Without the environment variable, xUnit reports these tests as skipped. A failure is meaningful only when the host has outbound DNS/HTTPS access to Danbooru and its media CDN.
