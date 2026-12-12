# Architecture

## Dependency direction

```
Presentation (Avalonia views)
        |
Application (use cases, coordinators, retry policy)
        |
Core (identity, domain models, ports)
        ^
Infrastructure (filesystem, codecs, caches, HTTP providers, SQLite)
```

- **Core** owns stable domain models and contracts. It must not reference Avalonia, SkiaSharp, HttpClient, SQLite or platform APIs.
- **Application** owns use cases and orchestration. It selects providers through Core contracts, coordinates cancellation and reports outcomes. It must not depend on concrete Infrastructure classes.
- **Infrastructure** implements provider adapters, file stores, image codecs, persistent caches and SQLite repositories.
- **App** contains Avalonia views and the composition root. Views call Application use cases; only the composition root wires Infrastructure implementations.

The current solution has not fully reached this boundary: `GalleryDownloadQueue` is constructed and orchestrated from `MainWindow`, and Download all maintains a separate session. Sequential traversal, pause/stop state and outcome journaling now live in the App-level `GalleryViewerSequentialSession`; `GalleryImageViewerWindow` supplies the UI-bound load/save callback and owns presentation. Treat the remaining queue and Download all boundaries as migration debt and move one use case at a time. Do not perform a broad MVVM rewrite as part of a reliability fix.

## Download pipeline boundaries

A download is a durable operation, not a viewer action. Its stages are independent:

1. Resolve an immutable media plan (ordered URL/referer candidates and original/reduced classification).
2. Fetch bytes as a stream to a unique temporary file while computing SHA-256.
3. Validate status, content type, image signature, byte length and candidate identity.
4. Atomically finalize the output without replacing an existing valid file.
5. Decode a bounded preview from the saved file. Display failure must not invalidate the saved original.

An immutable `LoadedMedia` (source ID, post ID, media index, candidate, path, byte length, SHA-256, extension and verification time) crosses stage boundaries. Do not use mutable window fields as the identity of an in-flight download.

## Shared policies

- One `DownloadFailureClassifier` defines transient, rate-limited, missing, rejected and local-I/O failures.
- Retry-After is carried from the HTTP adapter to Application policy.
- Disk-full, permission and path errors never reduce network concurrency.
- All workflows persist per-item outcomes in SQLite; queue, Download all and Sequential must not maintain separate definitions of completion.
- Reduced/sample output is distinct from original completion and can be explicitly upgraded.
- Duplicate detection never silently deletes a just-downloaded file or a whole gallery directory.

## Code organization

- Keep one top-level type per source file. Each `class`, `record`, `struct`, `interface` and `enum` must have its own file named after that type.
- Do not declare nested types. A helper class, record, enum or struct belongs in its own file, even when it is used by only one containing type.
- Keep partial declarations in separate files only when partial types are required by source generation or a framework convention; each file must still contain only that one logical type.
- Do not introduce new multi-type files or nested types. Split existing files incrementally when touching the relevant code; avoid unrelated bulk file moves.
- Generated source is exempt because its layout is controlled by the generator.

## Performance rules

1. Enumerate sources as streams; do not block first paint on a complete recursive scan.
2. Batch collection changes and virtualize large list/grid controls.
3. Decode previews at viewport pixel size; never decode a 100 MP original for a 1600 px viewer.
4. Limit concurrent decodes and cancel stale selection work.
5. Use a byte-budgeted LRU cache, not an unbounded dictionary.
6. Prefetch only adjacent items.
7. Keep file I/O and decoding off the UI thread.
8. Never hold decoded full-size images for every catalog item.
9. Use stable source and asset IDs so remote providers can resume cursor pagination.
10. Treat sorting as a source capability: local files can move/copy; remote providers may download/export.

## External source extension point

Implement `IImageSourceProvider` in Infrastructure and register it in the composition root:
- `ProviderId`: stable provider key.
- `EnumerateAsync`: streaming/paged enumeration with cancellation.
- `OpenReadAsync`: opens image bytes or a cached local representation.

A gallery adapter owns website-specific API/authentication, request headers, pagination and URL resolution. It must not own the shared queue, retry policy, duplicate cleanup or durable completion state. Provider-specific HTTP details belong in Infrastructure; provider selection and operation orchestration belong in Application.

## Current performance implementation

- The local source is enumerated asynchronously and the UI receives batches of 128 records.
- The first image can be displayed before the entire folder scan completes.
- Previews are capped at 2560x1600, decode concurrency is limited to two and a 128 MiB LRU cache stores preview buffers.
- The selected image's immediate neighbors are prefetched.
- The current window still contains some orchestration. A full MVVM split and bounded thumbnail-grid pipeline remain follow-up work.

## Gallery Browser

Remote gallery sources use `IGallerySourceProvider`:
- `SearchAsync`: provider-specific tag query and page request.
- `SuggestTagsAsync`: provider-specific tag autocomplete endpoint.
- `OpenReadAsync`: provider-authenticated media stream.
- `DownloadAsync`: legacy provider-specific download path, to be migrated behind the shared transfer use case.

`GallerySourceProviderRegistry` selects providers by stable source ID. The persistent `GalleryDownloadQueue` is currently SQLite-backed, but its UI orchestration is not yet isolated in Application.

## Provider and multi-presentation architecture roadmap

This section extends the existing boundaries into a concrete plan for adding providers and reusing the same application logic from desktop, web and command-line hosts. It is a migration plan, not a claim that these targets already exist.

### Current code facts and constraints

- The current gallery contract is `IGallerySourceProvider` in Core. It exposes source identity, search, tag suggestions, media streams, viewer media and a legacy `DownloadAsync` entry point.
- `GallerySearchRequest` currently contains only a free-form tag string, page and page size. Provider-specific filters must not be smuggled into undocumented tag syntax as the contract evolves.
- `GalleryPost` is the provider-neutral result model. Keep provider-specific JSON DTOs inside Infrastructure and map them into this model.
- `GallerySourceProviderRegistry` is in Application, while the Avalonia `MainWindow` currently constructs concrete providers and the registry itself. This is composition-root leakage and must be removed incrementally.
- The current provider contract has no explicit capabilities or structured source metadata. Do not infer support by checking concrete provider types or source IDs in UI code.
- Existing Booru providers share Booru-specific parsing and request conventions. Wallhaven is a JSON REST API and must be a separate adapter; it must not inherit a Booru parser/base class.
- Do not introduce a broad MVVM rewrite while fixing download reliability. Move one use case and one responsibility at a time.

### Target solution boundaries

The intended dependency direction is:

```
Desktop UI (Avalonia) ─┐
Web UI (future) ───────┼──> Application use cases ───> Core contracts/models
CLI / API host (future)┘              |
                              Infrastructure adapters
                       (providers, HTTP, files, SQLite, codecs)
```

Responsibilities:

- **Core**: provider-neutral entities, value objects, request/result models, capability metadata and interfaces. No Avalonia, ASP.NET Core, SkiaSharp, HttpClient or SQLite references.
- **Application**: search, gallery browsing, queue management, download/resume, history, duplicate review and settings use cases. Owns orchestration, cancellation, retry decisions and progress events. Depends only on Core contracts.
- **Infrastructure**: Wallhaven and other provider adapters, HTTP clients, authentication storage adapters, media transfer, file storage, image codecs, cache and SQLite implementations.
- **Presentation.Abstractions (optional)**: only if multiple hosts need shared presentation-facing event/view models. Do not move domain behavior here.
- **App.Desktop**: Avalonia views and desktop composition root. UI invokes Application use cases and renders their state; it does not construct individual providers.
- **App.Web (future)**: ASP.NET Core host and web client. Controllers/minimal API endpoints invoke the same Application use cases; they do not implement a second search or download pipeline.
- **App.Cli (optional)**: thin host for diagnostics, batch tasks and automation using the same use cases.

The Web host must not reference Avalonia or desktop window classes. The Application and Core projects must remain usable without either UI stack.

### Provider contract evolution

Evolve the existing contract compatibly and incrementally. The target contract should expose:

- Stable `ProviderId` / existing `SourceId` and a display name.
- A structured `ProviderCapabilities` value, not UI-specific booleans scattered through views.
- A structured search request with common fields (query/tags, page/cursor, page size, sort and rating/purity intent) plus a provider-specific options object only where necessary.
- A provider-neutral search page containing items, exact/approximate total metadata, next-page/cursor information and normalized rate-limit metadata.
- Provider-neutral media descriptors distinguishing preview, sample and original URLs, plus dimensions, format and known byte length.
- Stream-opening methods for media. Download orchestration, retry policy, resumability and durable completion remain shared Application/Infrastructure services, not provider-owned workflows.

Capabilities should cover at least tag search, tag suggestions, pagination/cursors, exact totals, authentication, collections/multiple media, original media, resumable transfer and provider-side sorting. Capabilities describe what a provider actually supports; unsupported filters must be reported or omitted rather than silently ignored.

Do not break every provider in one change. Add metadata/default adapters first, migrate providers one by one, and keep the existing interface working until all call sites have moved.

### Pixiv and Zerochan providers

Both providers are independent Infrastructure adapters and do not inherit the Booru parser.

**Pixiv**
- Uses the public web AJAX search endpoint and maps artwork metadata into GalleryPost.
- Defaults to safe search. An optional PHPSESSID can be injected for account-gated AJAX requests; the cookie is never forwarded to the image CDN.
- Resolves original page URLs lazily through the illustration pages endpoint and exposes multi-page works through the viewer contract.
- Sends the Pixiv site Referer for CDN media and validates HTTPS URLs on i.pximg.net.
- The web AJAX API is reverse-engineered, not a stable official public API. Keep parsing isolated and fixture-tested. The desktop settings dialog accepts an optional PHPSESSID; it is stored separately as a Windows DPAPI-protected value scoped to the current user. The cookie is attached only to Pixiv AJAX requests, never image CDN requests or logs.

**Zerochan**
- Uses the read-only JSON endpoints, maps original and preview URLs separately, and supports pagination and documented tag/sort/time/dimension/color filters.
- Sends an identifying User-Agent and throttles search requests below the documented 60 requests/minute limit.
- Validates HTTPS media URLs on Zerochan domains and sends the site Referer for media.
- The API documentation asks clients to include the project name and Zerochan username in User-Agent. The desktop settings dialog exposes the Zerochan username and applies it to search and media request User-Agent headers.

### Wallhaven provider: first non-Booru adapter

Implement Wallhaven as `WallhavenGalleryProvider` in Infrastructure using the official JSON API, not HTML scraping.

- API documentation: https://wallhaven.cc/help/api
- Search endpoint: `GET https://wallhaven.cc/api/v1/search`.
- Page size is controlled by the service (currently 24 results per page); consume the response metadata rather than assuming a locally configured page size is honored.
- Map `data[].id`, `data[].path` (original), `data[].thumbs.small`, `data[].thumbs.large` / `original`, dimensions, file size, file type and purity into provider-neutral gallery models.
- Read `meta.current_page`, `meta.last_page`, `meta.total`, `meta.per_page` and `meta.seed` to construct accurate pagination state. Do not calculate total pages from a guessed page size.
- Support API query parameters where available: `q`, `categories`, `purity`, `sorting`, `order`, `toplist_range`, `resolutions`, `ratios`, `colors`, `page` and `seed`.
- Keep query syntax parsing in the Wallhaven adapter (or a dedicated parser beside it). Translate supported tokens to documented API parameters; preserve unknown user terms as search text or report unsupported syntax. Do not make the UI depend on Wallhaven's query grammar.
- Default to safe content. Sketchy/NSFW results require an explicitly configured user choice and a valid API key. Never widen purity automatically.
- Send the API key in the `X-API-Key` request header. Never put it in a URL, logs, exception text, telemetry or persisted search history.
- API key configuration must use the application's settings/credential abstraction. Do not hardcode secrets or add a plain-text key to source control. If secure credential storage is not yet available, implement the provider with an injected optional credential and defer UI persistence until the settings boundary exists.
- Handle HTTP 429 and `Retry-After` as rate-limit metadata for the shared retry policy. Do not reuse E-Hentai's request interval as a global policy. Keep a provider-specific conservative request gate and make it testable.
- Validate all media URLs as absolute HTTPS URLs on expected hosts before opening them. API response URLs are data, not trusted instructions.
- The provider must not own the download queue, SQLite completion journal, global retry policy or UI state.

Required tests with a fake `HttpMessageHandler`:

1. Parse a representative successful search response and map preview/original URLs, dimensions, size, format and purity.
2. Map page, last page, exact total and seed correctly; stop at the last page.
3. SFW search works without an API key; API key is sent only as a header when configured.
4. Sketchy/NSFW search is not enabled by default and missing credentials produce a clear actionable error.
5. Normalize 401/403, malformed JSON, API error payloads and missing media URLs into useful provider errors without leaking credentials.
6. Preserve and honor 429 `Retry-After` for Application retry policy.
7. Reject non-HTTPS or unexpected media hosts.
8. Cancellation interrupts search and media stream opening.

### Additional provider discovery and implementation order

Use the Grabber project (https://github.com/bionus/imgbrd-grabber) as a discovery/reference catalogue, not as a runtime dependency and not as proof that a source is currently accessible. Verify each provider against its official API/site rules, authentication model, rate limits and current availability before implementation.

Candidates to evaluate after Wallhaven:

| Priority | Provider/source | Reason | Main risks / verification |
|---|---|---|---|
| High | Pixiv | Large illustration source and clear user value | AJAX API is reverse-engineered; session lifecycle, original URL access and policy must be monitored |
| High | ArtStation | Portfolio/art source with useful metadata | API stability, pagination and media variants |
| High | Zerochan | Anime illustration catalogue | Read-only JSON API, identifying User-Agent, 60 requests/minute limit and original media mapping |
| Medium | DeviantArt | Broad artist/portfolio content | OAuth, API access and rate limits |
| Medium | Sankaku | Tag-based image catalogue | Authentication, content controls and API limits |
| Medium | Kemono | Archive-style source | Availability, legal/policy constraints and unstable endpoints |
| Evaluate | E-Shuushuu, FurAffinity, Nijie, Newgrounds, Philomena, Shimmie, Szurubooru, Mastodon, Tumblr | Expand source coverage where demand justifies it | Verify official access, auth, pagination, media rights and maintenance cost |

Do not add providers solely to increase the count. Each adapter must have a documented source of truth, supported capabilities, authentication story, rate-limit behavior, URL validation and automated tests. Sources without a stable/allowed API may be explicitly marked experimental and isolated from stable providers.

### Shared application services and progress delivery

The following workflows should be implemented once in Application and reused by every host:

- Search and paginate galleries.
- Browse post details and resolve media variants.
- Add/review/reorder/cancel queue items.
- Download, pause, resume, retry and reconcile partial files.
- Persist per-item outcomes and history.
- Find/review duplicates and perform confirmed actions.
- Manage provider settings and credentials.

Progress is emitted as provider-neutral application events (operation ID, item ID, stage, completed bytes, total bytes when known, status and error category). Desktop subscribes and updates Avalonia controls. A future Web host can publish the same events through SignalR or Server-Sent Events. The transport is host-specific; event semantics and work orchestration are not.

A reconnecting client must be able to query current operation/queue state from the durable store. Do not rely on transient UI events as the only record of progress or completion.

### Incremental migration plan

1. **Architecture baseline (this document):** record boundaries, provider extension rules, Wallhaven scope and provider discovery priorities.
2. **Composition root:** move concrete provider construction out of `MainWindow` into a desktop composition root/Infrastructure registration extension. Keep registry lookup in Application.
3. **Wallhaven vertical slice:** add provider, options/credentials injection, parser, pagination, request throttling and focused tests; register it through composition, then expose provider metadata to the existing source selector.
4. **Capabilities and structured search:** add capability metadata and structured filters without breaking current providers; migrate one adapter at a time.
5. **Application use cases:** extract gallery search and queue/download orchestration from `MainWindow` and `GalleryImageViewerWindow`. UI becomes a client of use cases.
6. **Shared progress and persistence:** publish operation events and reconcile them with the SQLite outcome journal; desktop and future web clients use the same state.
7. **Web host proof:** add a minimal ASP.NET Core host that invokes the same search and queue use cases. Do not duplicate providers or download logic.
8. **Additional providers:** implement candidates only after the extension point and tests are stable.

### Non-negotiable implementation rules

- Work only on `feature/reliable-download-pipeline` unless the user explicitly authorizes another branch.
- Never modify `main` or the Rust port during this C# work.
- Before each commit, fetch the current branch HEAD and use an expected-SHA guard when updating the ref. If the head changed, stop and reconcile.
- Keep commits small and focused; do not mix a provider, broad UI refactor and unrelated reliability fixes in one commit.
- Add tests for parsing, pagination, auth, rate limits, cancellation and URL validation before wiring UI.
- Do not claim build/test success unless the corresponding commands or CI checks actually ran and passed.
- Preserve the existing E-Hentai and other provider behavior while introducing shared abstractions.
- Keep secrets out of logs, URLs, fixtures and committed settings.

## Implementation status

Status is tracked here so the architecture document remains the source of truth for the migration.

| Roadmap step | Status | Notes |
|---|---|---|
| 1. Architecture baseline | Done | Boundaries, provider contract direction, Wallhaven scope and source evaluation list are documented above. |
| 2. Desktop composition root | Implemented, CI pending | Concrete gallery providers are now created by `DesktopComposition`, not by `MainWindow`. The X provider is passed in by the desktop host because its capture bridge is wired to the Avalonia WebView. |
| 3. Wallhaven vertical slice | Implemented, CI pending | Added the JSON API adapter, SFW defaults, optional injected API key, structured query-token mapping, pagination metadata, media-host validation, rate-limit handling, resumable transfer integration, tests and source-selector registration. The API key is not yet persisted in UI settings; secure credential/settings integration remains separate work. |
| 4. Capabilities and structured search | Core contract implemented; provider migration in progress | Added default capability metadata and backward-compatible structured filters. Wallhaven advertises its supported filters and consumes structured requests; legacy providers retain their existing query syntax. Added contract tests. |
| 5. Application use cases | Search page use case implemented; queue/viewer extraction pending | Provider lookup, transient HTTP retry policy and Retry-After handling live in Application. Desktop delegates page searches through composition. Gallery-wide aggregation, thumbnail scheduling, queue and viewer orchestration remain in the UI. |
| 6. Shared progress and persistence | In progress elsewhere | Existing SQLite queue/outcome journal and transfer services remain the foundation; a unified cross-host operation event model is not implemented. |
| 7. Web host proof | Not started | No ASP.NET Core host or web client has been added. |
| 8. Additional providers | Pixiv and Zerochan implemented; settings wired; CI pending | Pixiv session is DPAPI-protected on Windows and scoped to AJAX requests; Zerochan username is configurable. No other candidates added. |

Implementation commits are kept focused on `feature/reliable-download-pipeline`. CI status must be checked against the latest branch HEAD before declaring the Wallhaven slice complete.



### Konachan and Safebooru providers

Both sources are read-only Booru adapters implemented on the shared `BooruGalleryProviderBase` HTTP, streaming and resumable-transfer layer. They do not inherit Gelbooru's authentication, HTML fallback or site-specific recovery behavior.

**Konachan**
- Uses the official Moebooru `/post.json` endpoint.
- Uses one-based `page` pagination and clamps requests to the documented 100-post maximum.
- Maps `file_url`, `preview_url`, `sample_url`, tags, dimensions, file size, rating and file extension.
- Uses the Moebooru `/tag.json` endpoint for tag suggestions.
- Allows HTTPS media on the configured Konachan host and its subdomains only.

**Safebooru**
- Uses the read-only Gelbooru 0.2 DAPI endpoint `index.php?page=dapi&s=post&q=index&json=1`.
- Converts the application's one-based page number to the API's zero-based `pid`.
- Clamps the requested page size to the documented 1,000-post maximum.
- Maps DAPI post metadata and uses the DAPI tag endpoint for suggestions.
- Allows HTTPS media on `safebooru.org` and its subdomains only.

Both providers use the shared resumable media transfer implementation and validate media hosts before both normal and range-based downloads. Empty or malformed API responses are not silently interpreted as successful search results.

Official API references:
- Konachan: https://konachan.com/help/api
- Safebooru: https://safebooru.org/index.php?page=help&topic=dapi

| Additional provider | Status | Notes |
|---|---|---|
| Konachan | Implemented, CI pending | Moebooru JSON search, tag suggestions, pagination and media host validation. |
| Safebooru | Implemented, CI pending | Gelbooru 0.2 DAPI JSON search, zero-based pagination, tag suggestions and media host validation. |

## Application orchestration boundary follow-up

The desktop shell must not depend on feature controllers. `ShellController` receives a narrow keyboard-event callback from the composition layer and remains responsible only for window-level presentation concerns.

Local Library duplicate workflows depend on the Core `IDuplicateIndexRepository` port. The SQLite implementation is created and registered by `DesktopComposition`; Local Library and Duplicate Finder views do not depend on the concrete repository. This preserves the existing SQLite storage and scan behavior without a data migration.

Gallery's asynchronous pause gate is an Application service supplied through the feature-scoped controller services. Avalonia controls still own the pause/resume interaction and status rendering; the gate itself is independent of the UI framework.
