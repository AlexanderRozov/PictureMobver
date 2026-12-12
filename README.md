# PictureMobver

PictureMobver is a desktop app for browsing, previewing, sorting and downloading images.

It started with a simple job: go through a large folder of pictures without waiting for every file to load, decide what to keep, and move or copy images into the right folders. It has since grown a second side: a gallery browser for searching image boards and downloading posts. There is also an early, fully local retouch tool for removing text and watermarks by painting over them.

The project is built with **C#**, **.NET 10**, **Avalonia UI** and **SkiaSharp**. The code is split into Core, Application, Infrastructure and App projects so image handling, providers and UI do not all have to live in one place.

## What it can do today

### Browse and sort local folders

- Open a local folder and browse images in a dark desktop interface.
- Recursively scan folders in the background and stream results to the UI in batches. You do not have to wait for the entire folder to be scanned before the first images appear.
- Preview **PNG, JPG/JPEG, GIF and WebP** images.
- Move or copy selected images into user-configured destination folders.
- Use collision-safe file names so sorting does not silently overwrite an existing file.
- Navigate with Previous / Skip and undo the last sorting operation.
- Decode previews at a bounded size instead of loading every full-resolution original into the UI.
- Cache previews with a byte-limited LRU cache and prefetch nearby images.

The Gallery Viewer supports animated GIF and WebP playback, including frame timing, pause and replay. Original-mode saves preserve the source bytes.

### Search image galleries

The Gallery Browser is a separate part of the app. It does not replace or mix with the local-folder browser.

Current gallery providers:

- Danbooru
- Gelbooru
- e621
- yande.re
- Konachan
- Safebooru
- Rule34
- E-Hentai
- Wallhaven
- Pixiv
- Zerochan
- Pinterest (API and WebView capture)
- X / Twitter (WebView capture)
- Zerochan and Rule34 WebView capture tabs

The Gallery Browser includes:

- Search by tags, provider selection and page navigation.
- Tag suggestions where the provider supports them.
- Positive and negative tag filters. A negative term such as `-watermark` excludes matching posts; filtering is shared across providers, with provider-specific limitations where the source does not expose structured tags.
- A thumbnail grid and a post details panel with source, post ID, dimensions, format, file size and tags.
- A download-list review before adding posts to the download process. It separates new candidates from posts that are already queued and shows a per-source breakdown.
- A configurable starting page and maximum number of unique images to collect. Set the limit to `0` to collect all results available from the selected search.
- Provider-aware requests for thumbnails, previews and original files. HTML challenge pages and other non-image responses are detected instead of being treated as image data.
- Gelbooru JSON/XML API support with an HTML listing fallback. Counts obtained from HTML pagination are marked as approximate.
- Source-specific request limits. Temporary HTTP 429 responses and network/server errors can reduce concurrency and trigger a cooldown; successful requests gradually restore the limit.

Some providers do not expose the same metadata or search features. For example, when a source does not provide structured tags, a negative-tag fallback can only filter the information that is actually available to the app. Search totals may also be approximate when the site does not provide an exact count.

### Download gallery posts

Downloads are designed to be resumable and to avoid quietly accepting broken responses.

- The download queue is stored in SQLite and uses WAL mode.
- Queue items can recover after an interrupted application session.
- Downloads are written to a temporary `.part` file and moved to their final name only after the transfer completes.
- A sequential downloader processes one post at a time, retries failed attempts (five attempts by default), and moves on after the retry limit.
- Existing destination files are skipped, so running the same download again can continue a previous batch.
- Providers can report transfer progress.
- When a provider exposes a reduced-size sample instead of the original, the file name marks it with a `_sample` suffix.
- SHA-256 is used for duplicate checking across gallery sources and directory-based downloads.

The app deliberately keeps provider-specific URL resolution, API differences, HTTP behavior and media validation in Infrastructure rather than spreading that logic through the UI.

### Retouch text and watermarks

The Retouch tool is an early manual inpainting tool. It does **not** use a neural network or generative AI.

1. Open an image in Retouch.
2. Paint over the text, watermark or other small area you want to remove.
3. Undo the last stroke or clear the mask if needed.
4. Choose an inpainting method and radius.
5. Process the mask and inspect the result.
6. Save the result as a separate PNG copy.

Current implementation details:

- Local processing through OpenCvSharp / OpenCV.
- Brush-based mask painting.
- Telea and Navier–Stokes inpainting methods.
- Original image is not overwritten.
- The alpha channel is preserved for supported RGBA images.

Traditional inpainting reconstructs the selected area from nearby pixels. It works best for relatively small marks over simple or repetitive backgrounds; it cannot reliably recreate detailed artwork hidden underneath a large watermark.

## Project layout

The solution is split into four production projects and four test projects:

| Project | Responsibility |
| --- | --- |
| `PictureMobver.Core` | Domain models, provider contracts, image identity, sorting and retouch request models. |
| `PictureMobver.Application` | Use cases, provider registries, catalog paging and sequential gallery downloading. |
| `PictureMobver.Infrastructure` | File system access, gallery HTTP providers, SQLite queue, image decoding, caches and OpenCV retouch engine. |
| `PictureMobver.App` | Avalonia desktop UI, local browser, Gallery Browser and Retouch window. |
| `PictureMobver.Core.Tests` / `Application.Tests` / `Infrastructure.Tests` / `App.Tests` | Unit and integration tests for each layer. |

A few useful places to start:

- `src/PictureMobver.App/UI/MainWindow.axaml` — main application window.
- `src/PictureMobver.App/Features/Retouch/` — Retouch UI and canvas.
- `src/PictureMobver.Core/Abstractions/` — source and gallery provider contracts.
- `src/PictureMobver.Infrastructure/Sources/` — gallery provider implementations.
- `src/PictureMobver.Infrastructure/Downloads/` — persistent gallery download queue.
- `docs/Architecture.md` — dependency direction and performance rules.
- `docs/DownloadArchitecture.md` — download pipeline boundaries, reliability policy and migration order.

## Architecture in a nutshell

The dependency direction is intentional:

```
Avalonia App (presentation)
          |
     Application
          |
        Core
          ^
   Infrastructure
```

- **Core** contains stable models and interfaces. It should not depend on Avalonia, SkiaSharp, HTTP or platform APIs.
- **Application** coordinates operations and chooses providers. It should not contain website-specific HTTP details.
- **Infrastructure** implements file access, image codecs, caches, persistence and remote gallery adapters.
- **App** is the presentation layer. It connects user actions to application services and displays their results.

When adding a new image source, implement the relevant provider interface and register it. Avoid putting provider-specific API logic in the UI or in Core.

## Performance approach

Large image collections are the main reason this app is structured the way it is.

The current implementation follows a few practical rules:

- Stream directory enumeration instead of waiting for a complete scan.
- Send results to the UI in batches.
- Keep image decoding off the UI thread.
- Limit concurrent preview decodes.
- Decode previews close to the size actually displayed.
- Use a byte-budgeted cache instead of keeping every decoded image in memory.
- Prefetch only nearby images.
- Cancel work that is no longer relevant after the user changes selection.
- Keep gallery request limits separate per source, and back off when a provider starts rejecting requests.
- Persist large download queues instead of rewriting a large JSON file for every state change.

There is still work to do here. The main window retains some orchestration, and the thumbnail grid is not yet a fully virtualized, bounded producer/consumer pipeline.

## Build and run

Requirements:

- .NET 10 SDK.
- For IDE development, **Visual Studio 2026 (18.0 or newer)** with the **.NET desktop development** workload.
- A target platform's native toolchain when publishing with Native AOT.

Visual Studio 2022 does not officially support targeting `net10.0`. A successful CLI build with the .NET 10 SDK does not make an older Visual Studio/MSBuild version compatible with the target framework. See [Microsoft's .NET and Visual Studio compatibility notes](https://learn.microsoft.com/en-us/dotnet/core/install/windows#net-versions-and-visual-studio).

Restore, build, run and test:

```sh
dotnet restore PictureMobver.sln
dotnet build PictureMobver.sln -c Release
dotnet run --project src/PictureMobver.App
dotnet test PictureMobver.sln -c Release
```

### Runtime assets and platform selection

The app project supports filtering NuGet runtime assets in **both Debug and Release** configurations. This controls which platform-specific files are copied to the build output's `runtimes` directory. It does not make platform-specific native dependencies portable: choose a RID that matches the machine where the app will run.

The setting is controlled with MSBuild properties:

| Property | Values | Meaning |
| --- | --- | --- |
| `PictureMobverRuntimeMode` | `All` | Default. Keep the current behavior and allow all runtime assets selected by package restore. |
| `PictureMobverRuntimeMode` | `CurrentPlatform` | Select the RID detected by the installed .NET SDK on the build machine. |
| `PictureMobverRuntimeMode` | `Custom` | Select one explicitly specified RID using `PictureMobverRuntimeIdentifier`. |

The mode is not tied to the build configuration, so the same options work with `-c Debug` and `-c Release`. Release currently enables Native AOT; Debug does not.

Examples (PowerShell or a shell with the same `dotnet` syntax):

```sh
# Default: preserve all runtime assets (Debug or Release)
dotnet build src/PictureMobver.App -c Debug
dotnet build src/PictureMobver.App -c Release

# Keep only runtime assets for the current build machine
dotnet build src/PictureMobver.App -c Debug -p:PictureMobverRuntimeMode=CurrentPlatform
dotnet build src/PictureMobver.App -c Release -p:PictureMobverRuntimeMode=CurrentPlatform

# Explicit target: Windows x64
dotnet build src/PictureMobver.App -c Debug -p:PictureMobverRuntimeMode=Custom -p:PictureMobverRuntimeIdentifier=win-x64
dotnet build src/PictureMobver.App -c Release -p:PictureMobverRuntimeMode=Custom -p:PictureMobverRuntimeIdentifier=win-x64
```

Common RIDs you can use with `Custom`:

| Platform | RID |
| --- | --- |
| Windows x64 | `win-x64` |
| Windows ARM64 | `win-arm64` |
| Linux x64 | `linux-x64` |
| Linux ARM64 | `linux-arm64` |
| macOS Intel | `osx-x64` |
| macOS Apple Silicon | `osx-arm64` |

To add another platform, pass its .NET RID as `PictureMobverRuntimeIdentifier`. The list above is a set of common examples, not an exhaustive list. Check the [.NET RID catalog](https://learn.microsoft.com/en-us/dotnet/core/rid-catalog) for other supported targets.

Publish one target RID per command. For example:

```sh
dotnet publish src/PictureMobver.App -c Release -p:PictureMobverRuntimeMode=Custom -p:PictureMobverRuntimeIdentifier=win-x64
dotnet publish src/PictureMobver.App -c Release -p:PictureMobverRuntimeMode=Custom -p:PictureMobverRuntimeIdentifier=linux-x64
dotnet publish src/PictureMobver.App -c Release -p:PictureMobverRuntimeMode=Custom -p:PictureMobverRuntimeIdentifier=osx-arm64
```

Use `osx-x64` for Intel Macs. Native AOT publishing must be performed with the appropriate toolchain for the target OS. Native dependency availability can differ by platform; check the runtime assets of native libraries before treating every feature as portable to every target.

When switching RIDs, use separate publish output directories or clean the previous output to avoid mixing files from different targets. A single `RuntimeIdentifier` represents one target platform; build/publish each target separately rather than passing a semicolon-separated RID list to this setting.

## Tests

The solution contains unit and integration tests for sorting, tag filtering, gallery pagination and providers, local source discovery, preview and animation decoding, caching, sequential downloading, HTTP transfer behavior, atomic file writes, failure classification and queue duplicate/sample handling.

The real-network Danbooru integration tests are opt-in so ordinary test runs can stay deterministic. They require outbound HTTPS access to Danbooru and its media CDN.

PowerShell:

```powershell
$env:PICTUREMOBVER_RUN_LIVE_GALLERY_TESTS = "1"
dotnet test tests/PictureMobver.Infrastructure.Tests/PictureMobver.Infrastructure.Tests.csproj --filter "FullyQualifiedName~DanbooruLiveIntegrationTests"
```

Bash:

```bash
PICTUREMOBVER_RUN_LIVE_GALLERY_TESTS=1 dotnet test tests/PictureMobver.Infrastructure.Tests/PictureMobver.Infrastructure.Tests.csproj --filter "FullyQualifiedName~DanbooruLiveIntegrationTests"
```

Without the environment variable, the live tests are skipped.

## Planned work

Active follow-ups are tracked in GitHub issues rather than a static roadmap embedded in this README:

- [Post-refactor verification: Gallery Viewer, Local Library and Skia](https://github.com/AlexanderRozov/PictureMobver/issues/27)
- [Application orchestration and composition cleanup](https://github.com/AlexanderRozov/PictureMobver/issues/28)
- [Large-collection and local-library product work](https://github.com/AlexanderRozov/PictureMobver/issues/29)
- [Move hard-coded UI text into localized resources](https://github.com/AlexanderRozov/PictureMobver/issues/30)

Provider-specific capabilities, authentication and browser-capture limitations are documented in [Providers.md](docs/Providers.md).

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md) for the commit policy, branch workflow and completion checklist.

## License

See [LICENSE](LICENSE). Before redistributing builds, review the licenses of Avalonia, SkiaSharp, OpenCV and their native dependencies as well.
