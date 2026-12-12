# Application Orchestration Refactoring Plan

## Status

- Working branch: `refactor/provider-contract`
- Scope: move product-defining workflows out of Avalonia presenters and UI partial classes into the existing Application layer.
- Approach: incremental strangler migration; keep the four-project solution and existing persisted formats.
- Build, tests and CI: intentionally not run during implementation until explicitly requested.

## UI architecture decision

The single desktop UI pattern is defined in [Feature UI Architecture](Feature-UI-Architecture.md): Feature View + Feature Controller + Feature State. This replaces mixed controller-driven and command-driven MVVM ownership. Existing Gallery ViewModels are transitional state holders; they must not become alternate workflow owners. The migration order and acceptance criteria in that document are normative for new UI work.

## 1. Problem statement

The current dependency direction is nominally layered, but orchestration still lives primarily in App:

- `GalleryController` is one partial class spread across Browser, DownloadAll, Queue, Tags, Thumbnails, Viewer and XCollection files. The partial split improves navigation but all parts share a large mutable state and lifecycle.
- The controller reaches through `DesktopComposition` to concrete infrastructure services and owns search, discovery, download scheduling, retries, checkpoints, local-file reconciliation, tag workflows and viewer startup.
- `GalleryDownloadQueue` combines durable queue behavior, scheduling, transfer coordination and persistence-facing concerns in a roughly 1,000-line Infrastructure class.
- `GalleryImageViewerWindow` still constructs and drives sequential download behavior alongside image presentation.
- App-level session/state classes and UI callbacks are mixed with product workflow state.
- Application already contains useful pieces (gallery search, tag use cases, viewer navigation, download failure classification), but it is not yet the owner of the end-to-end workflows.

The goal is not to move every line out of App. Avalonia controls, dialogs, dispatching, bitmap lifetime and visual state remain in App. Product decisions, workflow state transitions, cancellation, retry policy, scheduling and coordination belong in Application.

## 2. Target architecture

```text
App
  Views / presenters / UI adapters / composition root
       |
       v
Application
  Feature coordinators / use cases / workflow state / policies
       |
       v
Core
  Domain models / stable ports / identity / result contracts
       ^
       |
Infrastructure
  SQLite / HTTP providers / filesystem / image codecs / cache adapters
```

Rules:

1. Application must not reference Avalonia, App, SkiaSharp, SQLite or concrete Infrastructure implementations.
2. UI presenters call feature-level Application entry points and translate progress/state notifications into UI updates.
3. Infrastructure implements ports; only the composition root creates concrete adapters.
4. Do not pass `DesktopComposition` into feature controllers. Inject narrow feature services and UI adapters.
5. Do not introduce MediatR, a new DI framework, generic pipelines or additional projects for this refactor.
6. Preserve cancellation, bounded channels, backpressure, streaming, progress, retries, checkpoints, ordering, file naming, duplicate handling and current concurrency limits.
7. Persisted JSON/SQLite schemas remain compatible. Any required migration must be explicit and separately documented.
8. Keep the three download entry points distinct where their semantics differ. Share the item-transfer execution and outcome pipeline; do not force queue, Download All and Sequential into one giant workflow.

## 3. Target feature boundaries

### 3.1 Gallery application facade

Create a small feature-facing API (name may be refined after implementation audit), for example:

- `GallerySearchCoordinator` — multi-provider search, live discovery, pagination, filtering and navigation.
- `GalleryDownloadCoordinator` — queue submission, Download All session lifecycle, and sequential download lifecycle.
- `GalleryTagCoordinator` — local tag lookup, suggestions, assignment/removal and selected-post tag state.
- `GalleryThumbnailCoordinator` — bounded thumbnail work scheduling, viewport priority and cancellation; image decoding remains behind an Application port.
- `GallerySessionCoordinator` — restore/save browser session and reconcile persisted workflow checkpoints.

Avoid creating one coordinator per existing partial file. A coordinator is justified by a cohesive product capability and owns its own state.

### 3.2 Download lanes

The three lanes have different entry conditions and must retain them:

| Lane | Owns | Application target | Infrastructure target |
|---|---|---|---|
| Persistent queue | durable pending items, ordering, retry/requeue, global slots, status | queue workflow/scheduler and state transitions | SQLite persistence, hashing, atomic file store, HTTP transfer |
| Download All | discovery stream, bounded channel, lane workers, resumable session, extension policy, pause/stop | Download All coordinator and session store port | settings/session persistence and shared transfer adapter |
| Sequential | ordered traversal from selected post, pause/stop, counters, per-item outcome | sequential workflow/session and progress contract | provider/media loading and atomic storage |

Shared pipeline:
- one item-level download execution contract;
- one normalized outcome/error classification contract;
- lane-specific concurrency policies that preserve current behavior: persistent queue global cap of three, Download All user-configured lanes, and Sequential's single active media item;
- one outcome journal contract.

The queue remains durable. Download All remains discovery-driven and resumable. Sequential remains viewer-driven. These are three policies over shared execution, not three copies of the transfer implementation.

### 3.3 Gallery presenter

After migration, `GalleryController` should only:
- subscribe to view events;
- map control values to request DTOs;
- call Application coordinators;
- marshal progress/state notifications to Avalonia's UI thread;
- update controls, observable UI collections and bitmaps;
- own view-specific cancellation/disposal and dialogs.

It must not:
- enumerate provider pages or decide pagination rules;
- schedule download workers or own bounded download channels;
- implement retry/backoff/extension/duplicate policy;
- write workflow checkpoints or queue persistence;
- coordinate sequential traversal;
- reach through the composition root for services.

Split the presenter by feature only after the shared mutable orchestration state has been removed. Partial files alone do not count as completion.

### 3.4 Viewer

`GalleryImageViewerWindow` remains responsible for image layout, zoom, keyboard/mouse input, Avalonia Bitmap presentation, save dialogs and UI thread dispatch.

Move sequential traversal, cursor progression, pause/stop state, per-item download orchestration, outcome aggregation and progress calculation to Application. Keep media decoding/presentation and the existing image-session/cache adapters behind ports.

### 3.5 Local Library and other features

LocalLibrary has already had its first extraction pass (`LocalLibraryLoader`, `LocalLibraryFilter`, `LocalLibrarySortingService`, `LocalLibraryState`). Do not redo that work. Audit remaining controller dependencies and move only residual product policy/use cases into Application. Preserve positive/negative tag selection, tag persistence, sorting/undo and duplicate workflows.

Compression/Retouch and X capture are outside the first migration slice. They receive a dependency audit after Gallery is stable; do not mix unrelated feature changes into the download migration.

## 4. Migration phases

### Phase 0 — Architecture inventory and contracts
- [x] Inspect current branch, project boundaries and major Gallery/Application/Infrastructure entry points.
- [x] Add this plan and align `DownloadArchitecture.md` with it.
- [ ] Map each Gallery workflow's current owner, state, persistence, callbacks and dependencies.
- [ ] Record current user-visible invariants and existing tests without running them.

**Exit:** every workflow has a known source of truth and a safe extraction seam.

### Phase 1 — Shared download execution contract
- [x] Define Application-facing request/result/progress contracts for one media download attempt.
- [x] Move normalized error/outcome policy to Application/Core where appropriate.
- [ ] Keep provider adapters, HTTP streams, filesystem writes, hashing and SQLite in Infrastructure.
- [x] Make the persistent queue and Download All use the same Application provider-attempt adapter and normalized failure taxonomy.
- [x] Move Sequential viewer original acquisition/retry policy and per-media load/identity-check/save orchestration into Application; retain stream staging behind IMediaFileStore and cache/bitmap work behind their existing adapters.
- [x] Preserve lane-specific limits and per-provider throttling: persistent queue caps active transfers at three; Download All keeps configured lanes and provider gates; Sequential processes one media item at a time.

**Exit:** there is one item-level transfer path; lane-specific policies still behave independently.

### Phase 2 — Download All out of GalleryController
- [x] Move bounded discovery channel, worker orchestration, lane scheduling, pause/stop, extension filtering, duplicate detection and adaptive back-off to an Application `DownloadAllCoordinator`.
- [x] Move Download All settings/session contracts and JSON persistence behind an Application store port implemented by Infrastructure.
- [x] Add an Application settings/session-store port and Infrastructure persistence adapter; preserve the existing JSON shape and recovery behavior.
- [x] Move extension filtering, target de-duplication and backoff policy out of the presenter.
- [x] Expose immutable progress/state events and commands to App.
- [x] Leave settings dialog construction and control rendering in App.

**Exit:** Download All can run without referencing an Avalonia control or presenter.

### Phase 3 — Persistent queue boundary
- [x] Move queue worker scheduling, retry policy, adaptive concurrency and outcome orchestration into Application; retain SQLite-backed queue state and persistence in Infrastructure.
- [x] Move queue item/status/order/snapshot contracts and persistence/hash/state ports into Application; Infrastructure implements the ports.
- [x] Keep durable state transitions, queue ordering, retry/remove/clear semantics and legacy migration in the Application processor/Infrastructure persistence adapter.
- [x] Make the App-facing queue API an Application contract; GalleryController and GalleryQueueViewModel no longer depend on the concrete Infrastructure queue type.
- [x] Keep GalleryQueueViewModel as the presenter-facing queue adapter; it maps Application queue contracts to Avalonia controls.

**Exit:** Infrastructure queue code is an adapter/store, not the product workflow coordinator.

### Phase 4 — Sequential viewer workflow
- [x] Move sequential session orchestration from App into Application.
- [x] Define progress/status snapshots instead of passing UI callbacks such as `SetStatus`.
- [x] Make viewer window subscribe to workflow events and issue pause/resume/stop commands.
- [x] Keep image decode, animation rendering, zoom and bitmap ownership in App/Infrastructure; move viewer media acquisition policy behind Application.

**Exit:** viewer window contains no traversal/download policy.

### Phase 5 — Gallery search, tags, thumbnails and browser session
- [x] Keep search criteria normalization, include/exclude precedence, provider query construction, multi-provider page walking, pagination and result filtering in Application.
- [x] Move selected-source state, page/reset/advance transitions and search-result pagination state into Application's browser navigation state.
- [x] Move browser session capture/restore mapping, persisted search-criteria reconstruction and thumbnail cursor policy into Application.
- [x] Keep tag suggestion/assignment coordination behind the existing Application use cases.
- [x] Move bounded thumbnail batch worker scheduling, concurrency and retry policy into an Application coordinator; keep bitmap cache and Avalonia image creation in App.
- [x] Move viewport geometry, visible-item priority promotion and resumable background cursor into Application's thumbnail scheduler.
- [x] Move bounded provider thumbnail HTTP acquisition, response validation and adaptive-gate feedback into Application; keep local-file decode and bitmap presentation in App.
- [x] Move the large-result suppression threshold/decision into Application; the checkbox remains a user override and the presenter only renders the warning/cancels pending work.
- [x] Move local-file index metadata and access behind Application ports; Infrastructure owns directory enumeration, image-header validation and original-vs-sample selection.
- [x] Replace `DesktopComposition` injection into GalleryController with a Gallery feature dependency contract.
- [ ] Remove remaining search lifecycle adapters and presenter-owned cancellation/pause/progress state from GalleryController; Avalonia control rendering and UI dispatch remain in App by design.

**Exit:** GalleryController is a thin presenter and can be understood without reading all workflow implementation files.

### Phase 6 — Local Library and composition cleanup
- [ ] Audit LocalLibraryController after its first extraction; move any remaining business policy into Application.
- [ ] Make DesktopComposition the only place that knows concrete Infrastructure implementations across Gallery, LocalLibrary and Shell.
- [x] Inject a Gallery-specific service contract into GalleryController instead of the full composition root; audit remaining presenters separately.
- [ ] Remove stale duplicate contracts/helpers only after all call sites are migrated.

**Exit:** App references Infrastructure only from composition/bootstrap and unavoidable UI adapter edges.

### Phase 7 — Verification and documentation
- [ ] Add/update focused tests for each coordinator and persistence adapter.
- [ ] Verify restart/resume, pause/stop, cancellation, duplicate avoidance, partial failure and ordering.
- [ ] Verify Queue and Download All share the provider-attempt adapter and Sequential uses the shared failure taxonomy through the Application acquisition service, while preserving each lane's concurrency policy.
- [ ] Review Native AOT compatibility and allocations/backpressure.
- [ ] Update architecture diagrams and mark manual scenarios.
- [ ] Run build/tests/CI only after the user authorizes verification.

**Exit:** behavior and persistence compatibility are demonstrated; architecture documentation matches code.

## 5. Non-regression checklist

- Search across multiple providers remains concurrent and streaming.
- Include/exclude tags keep their current live-filter behavior.
- Gallery session restore retains selected providers, query, filters, scroll and thumbnail cursor.
- Thumbnail viewport priority, background-loading option, large-result guard and bounded caches remain intact.
- Queue order, pause/resume, retry, remove, clear-completed and clear-all remain intact.
- Download All retains page/image limits, per-source throttling, lanes, extension allow/ignore policy, resume checkpoint and partial-failure reporting.
- Sequential viewer starts from selected post and preserves format, pause/resume, stop, counters and outcome journal.
- Local file reuse, duplicate avoidance and original-file preservation remain intact.
- Existing SQLite and JSON data remain readable.
- No UI thread blocking; cancellation and disposal await owned work where required.

## 6. Working rules

- Work on `refactor/provider-contract`; do not modify or merge `main`.
- Implement one migration seam at a time and keep commits reviewable.
- Update this document as each phase is completed; distinguish implemented, statically inspected and runtime-verified.
- Do not run build, tests or CI until the user asks.
- Do not claim a scenario is verified merely because code was moved.


### Implementation note — shared item download service

The retrying one-post download executor has been moved from Infrastructure to `Application/Gallery/GalleryPostDownloadService`. It depends only on Core provider contracts and Application result/failure contracts. `DesktopComposition` constructs it and Download All consumes it. Its focused tests were moved to the new Application service API (not executed).

This does **not** complete the shared pipeline: the persistent queue still owns a separate transfer/retry implementation. Queue convergence and the global concurrency policy remain open in Phase 1/3.


### Implementation note — Download All orchestration extraction

The live Download All execution pipeline is now Application-owned:

- `DownloadAllCoordinator` creates a `DownloadAllRun` with a bounded channel and worker set.
- The run owns item reservation, page/image limits, extension allow/ignore policy, duplicate target tracking, per-source gates, lane back-off, retry execution, outcome recording, progress snapshots and cancellation.
- App feeds discovered provider-neutral `GalleryPost` values into the run and translates immutable lane/item/progress events into Avalonia view state and local gallery index updates.
- Failure log file I/O is behind `IDownloadAllFailureLog`; Infrastructure provides `DownloadAllFailureLog` and preserves the existing tab-separated log format.
- The old App-only `PageDownloadState` and `DownloadWorkItem` types were removed.
- Focused Application tests cover successful download/outcome recording, duplicate target suppression and extension filtering. They were added but not executed.

The JSON settings/session object and atomic settings-file persistence are still in App, as are the settings dialog and provider credential controls. The Application session-store port and persistence adapter remain a separate pending slice. Build/tests/CI were not run.


### Implementation note — Download All settings/session persistence

The persisted settings model and resumable session contract now live in Application. Infrastructure implements `IDownloadAllSettingsStore` using source-generated JSON metadata and the same AppData path, property names, indented JSON and temporary-file/replace strategy as the former App-owned store. The App settings dialog continues to edit the settings model, but load/save are delegated through the composition root. A round-trip compatibility test was added and not executed.


### Implementation note — persistent queue workflow extraction

The persistent queue's worker/orchestration path has moved into `Application/Gallery/GalleryDownloadQueueProcessor`:

- three queue workers and the application-wide three-download cap;
- per-source adaptive request/download gates and retry/backoff decisions;
- existing-file reuse, failure classification, outcome recording and progress reporting through ports;
- the processor depends on `IGalleryDownloadQueueState`, `IGalleryFileHashService`, `IGalleryDownloadOutcomeRecorder` and Core provider contracts.

Queue item/status/order/snapshot models, the persistence/hash/state ports and the presenter-facing `IGalleryDownloadQueue` contract now live in Application. Infrastructure's `GalleryDownloadQueue` implements those contracts and retains SQLite state, legacy JSON migration, local-file inspection, hash index storage and atomic persistence. `SqliteGalleryDownloadQueuePersistence` remains the SQLite adapter. The App ViewModel and GalleryController now consume `IGalleryDownloadQueue`, not the concrete queue class.

The Infrastructure queue source is now approximately 740 lines (from about 1,041); roughly 370 lines of worker orchestration now live in Application. Existing queue integration tests exercise the new processor through the adapter; they were not run. Further extraction of the remaining storage/state implementation is a separate follow-up, not claimed complete.


The presenter-facing `IGalleryDownloadQueue` interface is also in Application. `GalleryQueueViewModel` and `GalleryController` consume this interface; the concrete SQLite-backed queue is selected only in `DesktopComposition`.


### Implementation note — browser session and local file index

The browser session DTO and `IGalleryBrowserSessionStore` now live in Application; Infrastructure's `JsonGalleryBrowserSessionStore` persists the same AppData file and JSON shape. The local gallery file model and `ILocalGalleryFileIndex` / factory ports are in Application, while Infrastructure performs directory enumeration, supported-extension filtering, image-header validation, sample/original preference and file existence checks. App presenters consume the ports and retain only preview/UI state. Round-trip browser-session and local-index tests were added but not executed.


### Implementation note — thumbnail batch execution

The bounded thumbnail worker pool and retry loop have moved into `Application/GalleryThumbnailCoordinator`. It accepts provider-neutral `GalleryPost` values and host-supplied load/publish callbacks; it owns channel backpressure, concurrency clamping, retry count/delay and batch outcome counts. App retains Avalonia viewport measurement, priority selection, pause-gate interaction, bitmap creation/presentation and LRU caches. The previous App-side channel/consumer implementation was removed. Application tests were added for retry success and terminal failure; not executed.


### Implementation note — shared provider attempt

`GalleryDownloadProviderAdapter` now owns the provider capability routing and typed failure conversion for one transfer attempt. Both `GalleryDownloadQueueProcessor` and `GalleryPostDownloadService` use it; the latter supplies Download All's five-attempt/timeout policy, while the persistent queue retains its three-attempt and adaptive-gate policy. Sequential traversal has moved to Application, but its viewer media-session still performs acquisition and save through the viewer; that distinct path remains open for Phase 4. Concurrency was intentionally not forced into one global limit: the existing queue, Download All and Sequential limits differ and are preserved.


### Implementation note — Sequential viewer acquisition and per-media processing

Sequential traversal and pause/stop/counters were already owned by `Application/GallerySequentialSession`. This slice moved the remaining product workflow around each item into Application:

- `GalleryViewerMediaAcquisitionService` owns local-file fallback, the 512 MiB original limit, provider media opening, alternate-original URL fallback, retry classification/backoff and verified staging through `IMediaFileStore`.
- `GallerySequentialMediaProcessor` owns the load → verify source/post/media identity → save → normalized outcome sequence. App supplies only adapters for the viewer's existing decode and atomic-save pipeline.
- `GalleryViewerMediaSession` in App now focuses on cache residency, active-item pinning and prefetch coordination; bitmap decode, animation, zoom and UI presentation remain in App.
- Sequential session tests were moved from the App test project to Application tests and updated to the Application API. Focused processor tests were added. None were executed.

This is not a claim that all viewer code is in Application: image decoding, animation, bitmap ownership, cache display integration and save-format UI remain presentation/infrastructure concerns by design.


### Implementation note — Gallery tag workflow and composition boundary

Gallery local-tag operations now go through `Application/GalleryLocalTagService`: lazy asset registration when the tag editor is opened, provider-tag import with original source text preserved, local-tag projection, suggestions, assignment and removal. The service depends on Core media/tag ports and existing Application tag use cases. GalleryController no longer calls media-library or tag repositories directly.

GalleryController also no longer receives `DesktopComposition`. MainWindow asks the composition root for a feature-scoped `GalleryControllerServices` contract containing only the services/adapters needed by Gallery. The presenter has no `_composition` reach-through in its partial files. A few explicitly UI-facing adapters (viewer cache factory, logger and image converter) are exposed by the feature contract; moving their concrete construction out of the composition root is not intended.

Search policy and criteria were already in Application. Browser session capture/restore and selected-source/page state are now also Application-owned. The presenter retains only UI control synchronization, provider-registry resolution and search lifecycle adapters (pause gate, cancellation, live progress rendering). No build, tests or CI were run.


### Implementation note — thumbnail scheduling and acquisition

The Application thumbnail subsystem now has three focused responsibilities:

- `GalleryThumbnailScheduler` owns viewport-to-index calculation, overscan, visible-item promotion, deduplication of promoted indexes and the resumable background cursor. App only supplies ScrollViewer geometry and maps returned indexes to view models.
- `GalleryThumbnailAcquisitionService` owns HTTPS preview URL validation, the 4 MiB response bound, HTML/JSON rejection, provider request-gate acquisition and success/failure feedback. It returns encoded bytes; App keeps the byte/bitmap caches and Skia/Avalonia decoding.
- `GalleryThumbnailCoordinator` owns bounded workers and retry scheduling.

Scheduler tests cover viewport geometry, visible priority, cursor progression and large-result suppression. Browser navigation tests cover source selection, reset behavior, page advancement and pagination state. Browser session tests cover persistence mapping. All tests were added but not executed.


### Implementation note — browser navigation state

`GalleryBrowserNavigationState` now owns selected provider IDs, current page and the has-more state. It provides explicit transitions for source selection, session restore, search start/reset, search outcome application and guarded page advancement. `GalleryController` resolves selected IDs through the provider registry and mirrors the current page into status labels; it no longer mutates a source-ID set or owns pagination state. Download All session capture/restore and browser-session capture use the same Application state. Focused navigation tests were added but not run.

## Issue #28 follow-up — boundary cleanup

The current implementation slice makes two dependency-boundary corrections:

- `ShellController` no longer references `LocalLibraryController`. The desktop window passes a narrow keyboard-event callback, so Shell remains a window-level UI coordinator and does not depend on a feature controller.
- Local Library duplicate workflows now consume `IDuplicateIndexRepository` from Core rather than `SqliteDuplicateIndexRepository`. The SQLite implementation is resolved only by `DesktopComposition`; `DuplicateFinderWindow` and the Local Library presenters use the port.

The duplicate finder remains explicitly user-initiated and keeps the same persisted SQLite implementation and behavior. No schema or stored data migration is involved.

Remaining work for this issue: move Gallery search-run cancellation/pause/progress ownership into Application, finish the Local Library use-case boundary audit, remove obsolete contracts only after call-site migration, update the architecture overview, then run the focused/full test and Native AOT verification pass.
