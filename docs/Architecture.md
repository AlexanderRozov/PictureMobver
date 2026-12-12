# PictureMobver architecture

This document is the single current reference for solution boundaries, desktop feature UI, workflow ownership, downloads and performance. Provider-specific behavior remains in the provider documents; repository contribution and code-writing rules remain in `CONTRIBUTING.md` and `docs/CODEX_HANDOFF_CSHARP.md`.

## 1. Solution structure and dependency direction

```text
Avalonia App (Views, Feature Controllers, Feature State, composition root)
                         |
                    Application
                         |
                       Core
                         ^
                  Infrastructure
```

| Project | Owns | Must not own |
|---|---|---|
| `PictureMobver.Core` | Domain models, stable identities, provider-neutral contracts and ports | Avalonia, SkiaSharp, HTTP, SQLite, platform APIs |
| `PictureMobver.Application` | Use cases, workflow coordinators/state machines, cancellation, scheduling, retry decisions, progress contracts | UI controls, Avalonia dispatch, concrete Infrastructure types |
| `PictureMobver.Infrastructure` | HTTP/provider adapters, filesystem, image codecs, caches, SQLite and implementations of ports | Product workflow policy or UI state |
| `PictureMobver.App` | Avalonia views, feature controllers/state projections and the desktop composition root | HTTP policy, retry policy, durable workflow state or business orchestration in views/controllers |

Dependencies point inward. Infrastructure implements ports defined by Core or Application. App may reference Infrastructure to construct implementations in the composition root; feature views and controllers must consume application-facing contracts rather than concrete adapters.

The composition root is explicit and reflection-free. It creates shared services once, passes feature-scoped dependencies to controllers and defines disposal ownership. Do not introduce service-locator reach-through from feature controllers.

## 2. Desktop feature UI

PictureMobver uses one presentation pattern: **Feature View + Feature Controller + Feature State**. This is a presenter/controller architecture, not a mixture of controller-driven code-behind and command-driven MVVM.

### View (Avalonia)

- Declares controls, layout, styles and visual templates.
- Forwards user intent through the feature view contract/events.
- Does not perform HTTP, filesystem/database persistence, retry, scheduling or business decisions.
- Does not keep a second copy of feature state in event handlers.

### Feature Controller (App)

- Subscribes to view events and maps user input to typed Application requests.
- Calls Application use cases/coordinators.
- Dispatches accepted immutable state/progress snapshots to the UI thread.
- Projects state into Avalonia controls and observable UI collections.
- Owns view-lifetime resources only: subscriptions, dialogs, focus, selection/scroll/bitmap presentation, UI dispatch and cancellation of view-only work.
- Disposes subscriptions and view-scoped resources.

A controller may be split into files for cohesive capabilities, but partial files must not become independent owners of the same lifecycle. Prefer a composed feature-specific adapter when a capability has its own state, lifecycle and testable contract. Feature controllers and views consume Application/Core ports; concrete Infrastructure implementations are created and wired only by `DesktopComposition`.

### Feature State

Feature State is the single source of truth for values displayed by the feature: selected item, visible counters, status text, progress snapshot and enabled/visible state.

- It has no HTTP, filesystem, SQLite or provider dependencies.
- It does not execute workflows or own retry/scheduling.
- It is updated by controller commands and Application state/progress events.
- It is a projection, not a second mutable copy of Application workflow state.

Do not add ViewModel types that mix UI state with callbacks into controllers. Existing ViewModel-shaped types are migration targets only where command execution and workflow ownership still need separation; do not rename/move types without migrating their call sites safely.

### Application and Infrastructure

Application owns product use cases, workflow state machines, cancellation semantics, retries, concurrency, pagination, checkpoints, persistence contracts and immutable progress snapshots. It exposes operations as methods and progress/state as immutable events or snapshots. It never receives callbacks that manipulate controls.

Infrastructure implements ports for HTTP, providers, SQLite, filesystem, image codecs, image conversion, animation decoding, compression, retouching and caches. It does not own product workflow policy. App-level configuration persistence also goes through `IJsonFileStore<T>`; `JsonFileStore<T>` is registered/constructed at the composition boundary.

### State ownership test

For every mutable field, there must be exactly one authoritative owner:

- What the user currently sees or selected: Feature State / App.
- Progress or lifecycle of an operation that must survive view refresh or resume: Application coordinator/session.
- Disposable Avalonia object or view-lifetime token: Feature Controller / App.
- Durable bytes/rows or external-system detail: Infrastructure.

A controller may keep a transient projection for rendering, but it must not mirror mutable workflow state. View disposal must not silently corrupt or cancel a resumable Application session.

### Progress and cancellation

- Application emits immutable progress snapshots with operation/session identity.
- Controllers ignore stale snapshots from superseded operations and dispatch accepted snapshots to the UI thread.
- User cancellation is sent to the Application operation/session.
- View-only cancellation (preview decode, thumbnail bitmap creation, selection debounce) remains in App.
- HTTP progress is measured/reported by the Application workflow through provider-neutral contracts. App formats and renders it; it does not own transfer counters or retry decisions.
- Workflow persistence goes through Application ports implemented by Infrastructure. Controllers never save workflow/session state directly.

## 3. Current workflow ownership

The system deliberately has multiple workflow coordinators over shared application services. Do not force unrelated workflows into one universal coordinator.

### Gallery search and browser

Application owns provider-neutral search criteria/policy, provider registry, navigation state, browser-session mapping, thumbnail scheduling/acquisition/coordinator, local tag use cases and the workflows already extracted into Application.

Relevant Application components include:

- `GallerySourceProviderRegistry` and search services.
- `GalleryBrowserNavigationState` and `GalleryBrowserSessionCoordinator`.
- `GallerySearchSessionCoordinator` owns the active search run, linked cancellation, single-run guard and shared pause gate.
- `GallerySearchProgressTracker` aggregates concurrent provider callbacks into thread-safe, UI-neutral per-source snapshots.
- `GalleryThumbnailScheduler`, `GalleryThumbnailPipelineState`, `GalleryThumbnailAcquisitionService` and `GalleryThumbnailCoordinator`. `GalleryThumbnailAcquisitionService` owns bounded network reads for both small thumbnails and viewer previews, provider request-gate permits and adaptive-gate feedback; App retains byte caching, decoding and bitmap ownership. The pipeline state owns the current thumbnail generation, cancellation token, exclusive batch/visible-restore phase and large-result suppression; App owns only viewport geometry, item projection and bitmap lifetime.
- `GalleryLocalTagService`.

App supplies viewport geometry and provider-neutral loading/presentation adapters; it owns Avalonia collection updates, bitmap caches and UI rendering. Thumbnail decoding, animation decoding, image conversion, viewer-original caching and byte-budgeted cache implementations are exposed through Application ports and supplied by Infrastructure at composition time.

`GalleryController` is now the UI adapter for search lifecycle and progress: it validates UI inputs, builds provider-neutral options/callbacks, delegates execution to `GallerySearchSessionCoordinator`, and renders snapshots from `GallerySearchProgressTracker`. Search cancellation, active-run ownership, pause/resume coordination and per-source progress aggregation live in Application. Localized text, Avalonia controls, and discovered-post presentation remain in App. Provider-registry resolution and UI dispatch remain at the App boundary; Application must not receive Avalonia callbacks. WebView capture providers are wrapped in feature-scoped `WebCaptureProviderBridge` adapters created by `DesktopComposition`.

### Gallery downloads

There are three distinct workflows with different user semantics:

1. **Persistent queue** — durable scheduling, ordering, restart recovery and queue-specific operations.
2. **Download All** — search/discovery-driven bounded workers, page/result limits and resumable discovery session.
3. **Sequential viewer** — viewer-selected traversal, media-index progression and pause/stop behavior.

Application owns each workflow's state transitions, scheduling, cancellation and progress contracts. Shared Application services handle item-level download/retry behavior where already integrated. Infrastructure owns HTTP transport, provider-specific URL resolution, file writes, hashing, SQLite and durable stores. App owns dialogs, controls, bitmap lifetime and rendering.

These workflows should converge on shared item-transfer and outcome services, not be collapsed into one workflow engine. Preserve the application-wide concurrency cap and provider-specific request gates. A sample/reduced result is not an original success.

### Sequential viewer

Application owns sequential traversal/session state, media acquisition/retry/fallback policy and sequential media processing. The viewer owns Avalonia bitmap presentation, zoom, playback controls and save-format UI. Original-media cache, image conversion and animated-frame decoding are consumed through `IViewerMediaCache`, `IImageConverter` and `IAnimatedImageDecoder`; Infrastructure supplies the disk/Skia adapters.

A valid download must not be invalidated by a preview decode failure. Keep acquisition, durable save and display as separate stages.

### Local Library

Local Library now uses Application services for streamed catalog loading, tag-metadata hydration and filtering, search parsing, sorting/undo, duplicate highlighting and tag-name normalization. `LocalLibraryController` coordinates view events and selection; dedicated tag and duplicate presenters own their UI lifecycles. Duplicate persistence/scanning is passed through `IDuplicateIndexRepository` and `IDuplicateScanner` contracts. Shell keyboard routing uses a callback rather than a concrete Local Library controller reference.

Keep Infrastructure construction in `DesktopComposition`. Further extraction from `LocalLibraryController` should target cohesive UI workflows with their own lifecycle, not split methods into generic managers or duplicate the Application services already extracted.

Do not change tag persistence semantics, positive/negative tag selection, duplicate review behavior or existing Local Library user workflows as part of boundary cleanup.

## 4. Download and media pipeline

A download is a durable operation, not a viewer action. Keep these stages independent:

1. Resolve an immutable media plan containing ordered URL/referer candidates and original/reduced classification.
2. Fetch bytes as a stream to a unique temporary file while computing SHA-256 and byte length.
3. Validate HTTP status, content type, image signature, expected length and candidate identity.
4. Atomically finalize the output without replacing an existing valid file.
5. Decode a bounded preview from the saved file. Display failure must not invalidate the saved original.

Carry immutable media identity across asynchronous boundaries: source ID, post ID, media index, selected candidate, path, byte length, SHA-256, extension and verification time. Never recover an in-flight item's identity from mutable viewer fields after an await.

### Shared failure policy

The shared failure classifier distinguishes:

| Category | Examples | Policy |
|---|---|---|
| Transient | Connection reset, timeout, truncated body, HTTP 408/5xx | Bounded retry with backoff |
| RateLimited | HTTP 429 or provider throttle with Retry-After | Delay the affected provider/workflow as specified |
| Missing | HTTP 404/410 | Do not retry the same candidate; try another candidate when available |
| Rejected | 401/403, challenge page, invalid signature, unsupported media | No blind retry; report actionable failure |
| LocalIo | Disk full, permission denied, invalid destination path | Do not reduce network concurrency; report local failure |

Retry policy consumes normalized failure data and Retry-After metadata. It must not retry every exception indiscriminately.

### Durable outcomes and integrity

- Persist per-item outcomes in SQLite through an Application port.
- Keep queue operational state separate from the shared per-item outcome journal.
- Record output path, SHA-256, byte length and verification time for successful/reduced outputs.
- Failed outcomes retain actionable error details and must not claim a verified file.
- A reduced/sample output is distinct from an original and can be explicitly upgraded.
- Duplicate detection must not silently delete downloaded files or gallery directories. Cleanup is a separate user-confirmed quarantine/trash operation.

### HTTP and provider tests

Provider and transfer behavior must be testable offline with injected handlers or a local loopback server. Cover large/slow streamed bodies, interrupted streams, 404/410, challenge HTML/JSON, 429 and both Retry-After forms, 5xx/provider-specific failures, ignored Range, invalid Content-Range/changed ETag, cancellation and destination write failures. Live provider tests remain opt-in and are not substitutes for deterministic tests.

E-Hentai is an HTML gallery adapter, not a Booru provider. Keep its HTML parsing and quota/509 recovery isolated; do not spread E-Hentai semantics into shared Booru abstractions.

## 5. Performance and large collections

Large local libraries and gallery result sets are first-class workloads.

- Stream directory enumeration; do not wait for a complete scan before first results.
- Batch collection and metadata changes.
- Virtualize large list/grid controls; create visual elements only for visible and nearby items.
- Keep result enumeration independent from thumbnail visibility and thumbnail download completion.
- Bound every queue, worker pool, cache and in-flight request; document the bound at its owning service.
- Decode previews close to viewport pixel size and keep full-resolution originals out of thumbnail caches.
- Use byte-budgeted LRU caches, deduplicate in-flight work and cancel stale requests.
- Keep file I/O, HTTP and image decoding off the UI thread.
- Prefetch only visible/nearby or adjacent items; make background thumbnail work pausable/cancellable.
- Batch database operations and avoid repeated full-queue serialization or excessive small disk writes.
- Expose long-running work state and durable failures so it can be resumed or diagnosed.

Current documented implementation limits and the repeatable 10k/50k/100k performance protocol are maintained in [Large Collection Performance](Large-Collection-Performance.md). Update that guide when implementation limits change.

## 6. Provider extension point

Implement provider adapters in Infrastructure and register them in the desktop composition root. Application selects providers through stable IDs and Core contracts.

- Provider-specific authentication, HTTP headers, pagination, parsing and URL resolution stay in Infrastructure.
- Provider-neutral search, capability decisions, retry policy and workflow orchestration stay in Application.
- Provider DTOs remain inside Infrastructure and map to provider-neutral Core/Application models.
- Validate absolute HTTPS media URLs and expected hosts before opening streams.
- Never leak credentials into URLs, logs, exceptions, telemetry or search history.
- Describe provider capabilities explicitly; do not infer them through concrete provider type checks in UI code.
- Keep parser behavior fixture-tested and HTTP behavior deterministic/offline.

Provider-specific setup and API notes belong in the relevant provider document, not duplicated here.

## 7. Code organization and architectural constraints

The following source-organization rules are intentional and remain in force:

- Keep one top-level type per source file. Each `class`, `record`, `struct`, `interface` and `enum` must have its own file named after that type.
- Do not declare nested types. A helper class, record, enum or struct belongs in its own file, even when it is used by only one containing type.
- Keep partial declarations in separate files only when partial types are required by source generation or a framework convention; each file must still contain only that one logical type.
- Do not introduce new multi-type files or nested types. Split existing files incrementally when touching the relevant code; avoid unrelated bulk file moves.
- Generated source is exempt because its layout is controlled by the generator.
- Do not create a partial controller file merely to move methods. Extract a composed object only when it has a cohesive responsibility, independent state/lifecycle and a testable contract.
- Avoid a generic base controller, generic event bus, MediatR or another DI framework.
- Preserve existing user-visible behavior and persisted formats unless a migration is explicitly part of the task.
- Prefer narrow contracts and explicit composition over service-locator access or concrete Infrastructure dependencies in feature code.

For contribution workflow, commit policy and task completion checks, follow `CONTRIBUTING.md`. For agent handoff/task protocol, follow `docs/CODEX_HANDOFF_CSHARP.md`. This architecture document does not replace or weaken those rules.

## 8. Issue #28 migration backlog

This is the remaining architecture work, not a claim that the target state is already complete.

1. Move Gallery search-run cancellation, pause/resume, progress aggregation and operation lifecycle into an Application-owned search session/coordinator. Keep UI dispatch and control rendering in App. (Completed.)
2. Move Gallery thumbnail-pipeline generation, cancellation, exclusive batch/visible-restore lifecycle and suppression state into Application. Keep viewport calculation, bitmap ownership and Avalonia rendering in App. (Completed.)
3. Replace Local Library's concrete catalog/repository dependencies with narrow Application/Core ports and use cases; retain Infrastructure implementations in `DesktopComposition`.
4. Decouple `ShellController` from `LocalLibraryController`; Shell must coordinate window-level UI only.
5. Audit remaining feature controllers for concrete Infrastructure dependencies and workflow persistence/scheduling. Migrate one cohesive use case at a time.
6. Remove obsolete contracts only after all call sites and tests use their replacements.
7. Update this document in the same change as future boundary migrations.
8. Run focused tests, full Release build/tests and Linux x64 Native AOT at the final verification stage. Record manual desktop checks separately; do not claim them based on unit tests.

## 9. Completion criteria

A workflow is migrated only when:

- Its Application entry point can be used without constructing Avalonia controls.
- Application owns the operation's mutable lifecycle and cancellation semantics.
- Progress is provider-neutral and represented by immutable snapshots.
- Infrastructure dependencies are accessed through ports, with concrete wiring limited to composition.
- The feature controller is an event/UI adapter and has one source of truth for rendered state.
- Regression tests cover state transitions, cancellation, persistence and failure behavior.
- Existing user-visible behavior and persisted data remain compatible, or a deliberate migration is provided.


## Image decoding and resolution limits

Image dimensions are governed by the Application-level `ImageDecodeLimits` policy. The maximum encoded width or height is **10,000 pixels**. This is a hard input boundary, not a promise that every 10,000 × 10,000 image is decoded at full size: native working memory is separately bounded to 128 MiB (32-bit pixels), and individual pipelines may use a smaller pixel budget when they hold several simultaneous buffers.

- Gallery thumbnails and Local Library previews use the shared bounded Skia decoder and retain their smaller preview pixel budget.
- The full-size gallery viewer uses `IImageFilePreviewDecoder`; its Skia implementation lives in Infrastructure and returns the UI-neutral Core `ImagePreview` buffer. App only copies that buffer into an Avalonia bitmap.
- Animated GIF/WebP frame decoding, image conversion, compression, duplicate hashing/review and OpenCV retouch validate dimensions before allocating decoded pixels.
- EXIF orientation copies are included in the working-set checks where a second full bitmap is created.
- No App feature should decode an original file directly through Avalonia's `Bitmap.Decode*` APIs. No feature should call `SKBitmap.Decode` before validating codec dimensions and the relevant working-set budget.

Keep backend types (`SKCodec`, `SKBitmap`, `SKImage`) inside Infrastructure. Application owns the UI-neutral decode contract and shared limits; App owns only presentation and Avalonia bitmap lifetime.
