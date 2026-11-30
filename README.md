# PictureMobver

A dark, cross-platform image triage and sorting desktop application built with C# / .NET 10, Avalonia UI and SkiaSharp. The architecture is provider-based so local folders are only the first source implementation.

## Current capabilities

### Gallery Browser
- Separate Gallery Browser tab; Local Browser remains isolated.
- Gallery providers: Danbooru, Gelbooru, e621, yande.re, Rule34 and E-Hentai.
- Multi-source search with provider selection, tag autocomplete, page navigation and a separate per-source statistics panel (current page, total pages and image count; approximate values are explicitly marked).
- e621 exact post totals are retrieved from its dedicated count endpoint and cached briefly; Gelbooru/Rule34 totals use API counts or explicitly approximate HTML pagination.
- Thumbnail grid with multi-selection and a dedicated preview details/error panel (source, post ID, dimensions, format, reported and actual response size, tags).
- Download-list review dialog before queue insertion: unique posts, already queued entries, new candidates and per-source breakdown; SHA-256 cross-source duplicates remain verified after file transfer.
- Gelbooru supports JSON/XML DAPI with an HTML listing fallback; HTML totals are marked approximate.
- Provider-aware thumbnail and preview requests; HTML challenge/error pages are detected instead of being decoded as images.
- Build download list scans selected sources before enqueueing. Start page and maximum unique image count are configurable; a limit of 0 means all available results.
- SQLite-backed download queue with WAL, indexed source/status lookups, per-item crash recovery and automatic migration from the previous JSON queue (the original file is retained as `.migrated`).
- Persistent SHA-256 deduplication index, including directory-based gallery downloads.
- Per-source adaptive concurrency. Gelbooru, Danbooru and other providers have separate limits; HTTP 429 and transient network/5xx failures reduce concurrency and trigger cooldown. Successful requests gradually restore the limit.
- Preview, thumbnail and download traffic share the same per-provider concurrency budget.

- Windows, Linux and macOS desktop target.
- Streaming recursive folder enumeration in batches; the UI can show the first image before the entire folder has been scanned.
- PNG, JPG/JPEG, GIF and WebP discovery and preview.
- User-configured destination folders with one-click sort buttons.
- Configurable Move / Copy operation with collision-safe destination names.
- Previous / Skip navigation and one-step Undo.
- Preview decode bounded to 2560x1600 instead of decoding the full original into the UI bitmap.
- At most two concurrent decodes, byte-budgeted 128 MiB LRU preview cache and adjacent-image prefetch.
- Core file operations covered by xUnit tests.

GIF preview currently displays a decoded frame; animated playback is not implemented. The current UI is an incremental migration step: the source provider and preview services are separated, but the window still owns some orchestration. The thumbnail grid is currently bounded by the page-size setting; a fully virtualized, masonry-style grid remains a future performance milestone.

## Architecture
- `PictureMobver.Core`: provider contracts, provider-neutral image metadata, sorting primitives and paging.
- `PictureMobver.Application`: provider registry and image-catalog use case.
- `PictureMobver.Infrastructure`: local-folder and remote gallery providers, SQLite download queue and content-hash index, adaptive per-source request gates, SkiaSharp preview decoder and byte-bounded LRU cache.
- `PictureMobver.App`: Avalonia presentation layer.
- `tests/PictureMobver.Core.Tests`: file sorting and streaming-page tests.
- `tests/PictureMobver.Infrastructure.Tests`: local source discovery and LRU cache tests.
- `docs/Architecture.md`: dependency rules, performance strategy and external-source extension points.

## Add a source provider
Implement `IImageSourceProvider` for local/image catalogs or `IGallerySourceProvider` for remote gallery search. A gallery provider exposes a stable source ID, searches pages, suggests tags, opens preview/original streams and downloads posts. Authentication, pagination, rate limits, retries and media URL handling stay inside Infrastructure; the UI and Core should not know provider-specific APIs.

## Build
Requires the .NET 10 SDK and native AOT toolchain for the target OS. For IDE support, use **Visual Studio 2026 (18.0 or newer)** with the **.NET desktop development** workload. Visual Studio 2022 does not officially support targeting `net10.0`; a successful `dotnet build` from the CLI does not make an older Visual Studio/MSBuild version compatible with the target framework. See [Microsoft compatibility documentation](https://learn.microsoft.com/en-us/dotnet/core/install/windows#net-versions-and-visual-studio).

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
- Persist large download queues and deduplication hashes in SQLite; avoid rewriting a large JSON manifest on every state transition.
- Apply source-specific adaptive request limits across preview, thumbnail and download traffic.

## Roadmap
1. Complete MVVM + Application use-case layer; remove orchestration from MainWindow.
2. Virtualized thumbnail grid backed by a bounded producer/consumer pipeline.
3. Persistent settings, operation journal and multi-step undo.
4. Provider-specific authentication/settings UI and richer tag metadata (category and usage count).
5. Animated GIF/WebP playback, metadata, EXIF orientation and color management.
6. Add further source adapters: Konachan, Pixiv, Twitter/X, Reddit and DeviantArt.
7. Performance benchmarks with 10k, 50k and 100k item synthetic catalogs.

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
