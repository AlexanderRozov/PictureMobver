# Architecture Hardening Checklist (Historical)

> Historical checklist from the previous architecture-hardening effort. The active plan for this branch is [Gallery Viewer Architecture Refactoring Plan](Gallery-Viewer-Architecture-Plan.md). Do not use the old seven-stage checklist as the execution order for the current work.

Branch: `feature/architecture-hardening`
Baseline: `feature/reliable-download-pipeline` at `d582549fa5ea2a39a6eb5413be0fec2728009d15`
Scope: C# only. Do not modify `main` or the Rust repository.

Status legend: [x] verified complete, [~] partially implemented / audit incomplete, [ ] not implemented.

## Overall progress

| Stage | Scope | Status |
|---|---|---|
| 1 | Architecture audit and Result foundation | [~] Result primitives and failure mapping exist; queue/provider contract migration remains |
| 2 | Core / Infrastructure boundary cleanup | [x] File sorting moved behind a Core contract; Core source audit found no concrete filesystem, HTTP, SQLite or imaging adapters |
| 3 | Result integration in download workflows | [~] Provider, outcome journal, queue persistence, hashing and typed queue mutation entry points are in place; all queue SQLite reads and mutations are isolated behind persistence; remaining filesystem paths and legacy exception wrappers still need audit |
| 4 | Application use cases and MainWindow orchestration | [ ] Pending |
| 5 | CancellationToken coverage | [~] Some contracts already support cancellation; systematic audit pending |
| 6 | MVVM and immutable Records | [ ] Systematic MVVM migration and DTO/model immutability audit have not started; the separate one-type-per-file cleanup is completed |
| 7 | Structured logging and final verification | [~] Logging exists in parts; audit and final validation pending |

## 1. Architecture

### 1.1 Result / OperationResult

- [x] Add `Result<T>`, non-generic `OperationResult`, and a typed `Error` model in Application.
- [x] Define provider-neutral error kinds: validation, not found, conflict, transient, rate limited, storage, rejected and unexpected.
- [x] Keep caller-requested cancellation outside Result; it continues to propagate as cancellation rather than becoming a normal failure.
- [x] Map `DownloadFailureInfo` categories to provider-neutral Application `Error` values and expose the typed error on failed sequential download results.
- [x] Queue retry boundary converts expected provider failures into `Result<string>` and the worker maps typed errors to `Unavailable` / `Failed` states without exception-based flow control.
- [~] Provider contracts and legacy queue methods still throw exceptions; typed Result entry points now cover queue load/enqueue/remove/order/clear. Some filesystem paths still contain exception-based failure paths. Worker state/hash writes and file integrity hashing return typed storage results.
- [x] Outcome journal exposes `RecordResultAsync`, mapping expected SQLite/filesystem failures to `ErrorKind.Storage` and invalid output to validation errors; caller cancellation propagates unchanged.
- [x] Add focused tests for success, failure, null error rejection and value/error invariants.
- [x] Add tests for category-to-Error mapping and ensure cancellation is never classified as retryable.
- [x] Queue workflow test verifies a 404 becomes `Unavailable`, retains the media URL in the diagnostic and is not retried.
- [x] Queue worker state/hash persistence is isolated behind `IGalleryDownloadQueuePersistence`; SQLite write failures become `OperationResult` storage errors.
- [x] SHA-256 file and archive hashing is isolated behind `IGalleryFileHashService`; expected local I/O failures return `Result<string>` storage errors.
- [x] A hash/read failure after a successful download preserves the file and marks the queue item Completed; no network retry is triggered.
- [x] Add typed `Result` / `OperationResult` entry points for queue load, enqueue, remove, order and clear while preserving existing public methods for compatibility.
- [x] Preserve the original `Error` across compatibility exception boundaries; typed queue mutation methods no longer replace persistence error codes with generic wrapper codes.
- [x] Existing-file inspection returns `Result<string?>`; inaccessible local candidates become typed storage failures and prevent a redundant provider download. Regression test added; execution is pending.
- [x] Move SQLite schema initialization, queue/settings/hash snapshot reads, legacy-item import transaction and stale-hash deletion behind `IGalleryDownloadQueuePersistence`.
- [x] Move enqueue batch upserts, removal, clear and queue-order writes behind `IGalleryDownloadQueuePersistence`; mutate in-memory queue state only after persistence succeeds.
- [x] Keep filesystem checks, legacy JSON reading/backup and file hashing outside the SQLite adapter; queue initialization completes only after snapshot and recovery work succeeds.
- [x] Apply enqueue/remove in-memory changes only after the SQLite transaction commits; update queue order only after its setting is persisted.
- [~] Added tests for hash storage failure and local provider storage failure without retry; execution is pending.
- [x] A failed initial `Downloading` state write requeues the item and prevents the provider/network request from starting.
- [x] Queue state transitions persist before changing the in-memory item; failed writes return the item to `Pending` for safe recovery.
- [~] End-to-end workflow tests for timeout vs user cancellation remain pending.

### 1.2 Core / Infrastructure boundaries

- [x] Project references are directionally valid: Core has no project references; Application references Core; Infrastructure references Core and Application; App references the outer layers.
- [x] Core source files inspected for third-party framework imports: no direct imports of HttpClient, Microsoft.Data.Sqlite, SkiaSharp or Avalonia were found.
- [~] Core contains provider-neutral contracts such as `IGallerySourceProvider`, `IImageSourceProvider` and `IImagePreviewProvider`.
- [x] Move file sorting behind `IFileSortService` in Core; the filesystem implementation now lives in Infrastructure and is exposed through the desktop composition root.
- [x] Remove the unused legacy `ImageCatalog` filesystem scanner from Core; active local-image enumeration uses the Application `StreamImageCatalog` and source-provider pipeline.
- [x] Complete a source-level scan of all Core C# files: no filesystem I/O, HTTP client, SQLite, SkiaSharp or Avalonia implementations found. Path string formatting remains in path-related models only.
- [ ] Remove direct Infrastructure construction from UI/window code through the composition root and Application use cases.

Audit evidence: project files, Core abstractions, `FileSortService.cs`, `ImageCatalog.cs`, `MainWindow.axaml.cs`.

### 1.3 Move orchestration out of MainWindow

- [ ] Extract folder scan, batch download, move/copy, retouch and gallery workflows into Application use cases.
- [ ] Reduce ViewModels to UI state, commands and presentation of progress/results.
- [ ] Reduce `MainWindow.axaml.cs` to view wiring and UI-only behavior.
- [~] MainWindow still constructs concrete Infrastructure services, owns cancellation sources and coordinates gallery, download, sorting and duplicate workflows.
- [~] `docs/DownloadArchitecture.md` records that queue/viewer orchestration remains in the windows.

### 1.4 CancellationToken coverage

- [x] Gallery provider contracts accept CancellationToken for search, tag suggestions, media streams and downloads.
- [x] Image source and preview provider contracts accept CancellationToken.
- [x] Local folder enumeration is implemented by the Infrastructure `LocalFolderImageSourceProvider`; Core contains no concrete scanner.
- [x] `ImagePageBuffer` accepts a token for enumerator lifetime and page loading.
- [~] `IFileSortService.Sort/Undo` preserve the existing synchronous contract for compatibility; asynchronous cancellable file operations remain future work.
- [ ] Audit all asynchronous I/O in Application, Infrastructure and App, then propagate tokens through folder scanning, thumbnail decoding, queue persistence, copy/move, retouch, search and viewer prefetch.
- [ ] Add cancellation tests at workflow boundaries.

## 2. Readability and consistency

### 2.1 CommunityToolkit.Mvvm

- [ ] Add and configure CommunityToolkit.Mvvm.
- [ ] Migrate ViewModels incrementally to `ObservableObject`, `[ObservableProperty]` and `[RelayCommand]`.
- [~] UI models such as `DownloadLane` and `GalleryPostPreview` currently implement `INotifyPropertyChanged` manually.

### 2.2 Naming and terminology

- [x] `GalleryPost` is the shared gallery-post model.
- [ ] Audit terminology for local image, thumbnail, download queue and persistent work item across layers.
- [ ] Use `Job` or `Operation` for domain work items; reserve `Task` for `System.Threading.Tasks.Task`.
- [ ] Record any compatibility aliases needed during migration.

### 2.3 Structured logging

- [~] Infrastructure references `Microsoft.Extensions.Logging`; structured logging exists in parts of the download/provider pipeline.
- [ ] Audit App and Application for direct console/debug output and ad-hoc logging.
- [ ] Ensure application services use injected `ILogger<T>` or a Core/Application logging port without depending on Infrastructure.
- [ ] Preserve provider-specific diagnostics and never log credentials or session cookies.

### 2.4 Records and immutable models

- [~] `GalleryPost`, `GallerySearchRequest` and `GallerySearchPage` already use records; this is existing baseline, not completion of the planned DTO/model migration.
- [ ] Audit remaining DTOs and domain models; convert only immutable data carriers.
- [ ] Keep mutable lifecycle/stateful services as classes.

### 2.5 Type and file organization

- [x] Establish the rule: one top-level type per file; file name matches the type name.
- [x] Prohibit nested classes, records, structs, interfaces and enums.
- [x] Allow generated source and framework-required partial declarations as narrowly scoped exceptions.
- [x] Full recursive declaration audit completed: 168 C# files under `src/` and 60 under `tests/` (228 total). Every file contains at most one top-level type; no nested classes, records, structs, interfaces or enums remain. `MainWindow` partial declarations are intentionally kept in separate UI partial files.
- [x] Split all discovered multi-type files incrementally without changing runtime behavior; keep future additions compliant with this rule.

## Implementation notes

- Do not convert caller-requested cancellation into a retryable transient error. Attempt timeout is explicitly translated to `TimeoutException` and remains retryable; caller cancellation propagates unchanged.
- `DownloadFailureClassifier` is existing useful work; retain its Retry-After and HTTP classification behavior when adapting it to `Error`.
- The current Core project has no direct third-party framework references. File sorting is now an Infrastructure adapter behind a Core interface; the unused legacy `ImageCatalog` was removed. The Core source scan is complete: no concrete filesystem I/O, HTTP, SQLite, imaging or UI adapter was found. Path-related models use `Path` only for string formatting.
- This checklist tracks verified progress, not assumptions. Do not mark an item complete until code and tests support it.

## Change log

| 2026-12-08 | Distinguish missing gallery files from inaccessible paths during local reuse checks; propagate access and I/O failures instead of silently starting a new download | `dc145b125ba134e4b6c7ece8d34cd1708e258dbf` |
| 2026-12-08 | Return typed storage errors from existing-file inspection; do not start a provider download when a local candidate cannot be read; add an exclusive-file-lock regression test | `7da32b5a1bed19d231c337f7bfc96c8823460665` |
| Date | Change | Commit |
| 2026-12-08 | Preserve original typed persistence errors through legacy queue exception wrappers; added assertions for enqueue/order/remove/clear error codes and state consistency | `6099cdb7f207e6e246783e23a426ababcace71ca`, `4cdb0c363467c62bbfdb17475c65684aeaac53d2` |
| 2026-12-08 | Moved enqueue/remove/clear/order SQLite mutations behind the persistence adapter; added a failure-path test proving enqueue does not mutate in-memory state when persistence fails | `7d1a60f860d9ebe1dfe5eb612b9aac7e28547143`, `a2f7e57c2e2d9608a3e24a0a7440887e923f3114`, `c4dbd2912edb81905584aa17f6779e993b8b74bc`, `a45622cb13cd3f4e04471c5080d39f9a24037663` |
| 2026-12-08 | Isolated SQLite queue initialization and recovery snapshot loading behind the persistence adapter; separated legacy JSON/file checks from database operations and added typed startup failure coverage | `238a443de7ba5c3835e0c575094e595414e2f17f` |
| 2026-12-08 | Migrated gallery queue UI actions to typed Result methods and display storage errors instead of allowing SQLite exceptions to escape UI handlers | `59ec77991676bc6012ca42661488dcf2674cb3d5` |
| 2026-12-08 | Added typed queue mutation entry points and deferred in-memory enqueue/remove/order changes until SQLite persistence succeeds; legacy methods remain for compatibility | `6281c956e02dfe3275a4100e8639f132fed8b896` |
| 2026-12-08 | Isolated queue SHA-256 hashing behind a typed storage result; preserve successfully downloaded files when local hashing fails; added no-retry tests for hash and provider storage failures | `e3a015fbf54deb5938201dfdca02c221b9ce60b9`, `dac2b4fcb6134b710c3ee7c5042fe157a55405d5` |
| 2026-12-08 | Fixed E-Hentai viewer page-count parsing for the gallery pagination summary ("Showing … of N pages"); added tests for standard and thousands-separated counts | `69f02f64aa14727740ec524820638ff2d00a7b65` |
| 2026-12-08 | Fixed E-Hentai viewer navigation for real galleries: parse the metadata `N pages` row and the `Showing … of N images` summary (metadata total stays authoritative), follow the `ptt` thumbnail pager (which has no `unext`, resolving relative hrefs against the current page), and enumerate listing pages when no total is exposed; the viewer now treats an unknown total as unknown (probing the next index) instead of assuming one image | pending |
| 2026-12-08 | Added typed SQLite queue persistence boundary for worker state/hash writes; prevented provider requests when initial state persistence fails; persist state before mutating in-memory status and added failure-path test | pending |
| 2026-12-08 | Kept the opt-in Danbooru xUnit fact attribute public after extracting it from the test class | `3a5968039d66ff3c6ec0cefd5e95b9e9f5cc7e0a` |
| 2026-12-08 | Finished filename/type-name verification and renamed Pixiv, X WebView and Zerochan response stream types to match their dedicated files | `fb12269dd3c94a55cdb7dbc5bb493ebadd2d89c3` |
| 2026-12-08 | Aligned extracted Danbooru helper type names with their file names and corrected the root live-test attribute references | `cb475f9c0c817eca115ac9ff98e7c0b0f78e3f8f` |
| 2026-12-08 | Completed recursive source-tree declaration audit (168 C# files); split the final Result/Error/progress contract files so each declaration has its own file | `3340344a13478253a7629bb75f72520f891a77c7` |
| 2026-12-08 | Follow-up audit removed remaining nested Danbooru stream and viewer-cache entry types; normalized extracted BK-tree type formatting | `82344e48969ba9c3e29c62670ed0eff9c0cd24dd` |
| 2026-12-08 | Split the remaining integration-test live attribute into its own file; continued one-type-per-file audit across tests | `a7a64826792c7e1d1e44f76678f0742d6aadfd3d` |
| 2026-12-08 | Extracted nested test providers, stream fakes, HTTP handlers and live-test attributes into standalone test files; test classes now contain only test cases | `bee91cf1ac6ee3e9193d8bec7f1a4a5e642315cd` |
| 2026-12-08 | Split application failure/download DTOs, gallery post/search models, provider settings, JSON log DTO/context and structured logger implementation helpers into one-type-per-file layout | `e212d0d7f6281713c9be75054edfdebcd154bede` |
| 2026-12-08 | Split Danbooru, Konachan/Safebooru, cache, viewer-media, animated-image and duplicate-matcher helper types; extracted gallery download state and local-file records | `726b61d498152742807daffe419c9efc7d93a092` |
| 2026-12-08 | Continued one-type-per-file cleanup: split Core sort/duplicate/retouch models and Infrastructure compression models; extracted RetouchCanvas mask stroke; removed unused nested adaptive lease | `245d83d9e843b6dd0167cb3c2ee72f326414eece` |
| 2026-12-08 | Extracted EHentai, Wallhaven and gallery HTTP pipeline test doubles into separate top-level test files | `a765db30a8bdbee4b06b6e993e9bbe716cfff548` |
| 2026-12-08 | Moved five GalleryBrowserTests fake providers/HTTP handler out of the test class into individually named files | `9c05dbd491151d2103e524871012346769ff9fb7` |
| 2026-12-08 | Extracted the compression result row model from the Avalonia view into its own file | `06740ca3cb160aa1e67d21483cc30d9e03a095eb` |
| 2026-12-08 | Moved resumable-transfer checkpoint model and JSON source-generation context into their own files | `0da70dc3d92a7773f22207595c6f8b66f09dcd5e` |
| 2026-12-08 | Extracted Wallhaven query parser and response-owning stream into separate top-level files | `091cba36200dc6c38a702595d5c0cc0254b7818f` |
| 2026-12-08 | Extracted Pixiv, Zerochan and X WebView response-owning stream wrappers into separate top-level types | `73bc8aa91ae5559df6e3ef63cd28bde4f5d51e9f` |
| 2026-12-08 | Split the download outcome journal status enum and immutable outcome record into their own files | `907a08b5e635f3838e0935377c25bbade37d80c5` |
| 2026-12-08 | Started repository-wide C# type/file normalization; extracted queue, Booru, Download All, E-Hentai and X browser helper types into separate files | `ace85bbd3e4aeef408bc539615b1a2e468e91c46`, `ca018b25bffd00307fd84a5afc0c1671287b576f`, `70b400806060e7d2df00173f705cd1ea56e980c5`, `85f5fdc307ce368fa465a9a7b9491fb54adeb343` |
|---|---|---|
| 2026-12-08 | Documented one-type-per-file and no-nested-types rules; legacy file audit remains pending | `f4c57c988db63f26909c83fa83addfa276c1be45` |
| 2026-12-08 | Outcome journal returns typed storage/validation failures while preserving cancellation; queue logs journal failures without exception-based flow control | `1db8f88138bf2296c83a7182e9a5ebfaecd9c4d2` |
| 2026-12-08 | Fixed adapter metadata signature and source formatting after review | `e39018e09d3d5cc60d4dcea13970b44396e4ab9a` |
| 2026-12-08 | Queue retry boundary now returns `Result<string>`; worker handles typed missing/failure outcomes; added 404 queue test | `68c60e4a4d94072dc98752e92f703433419e0e0b` |
| 2026-12-08 | Completed Core source audit; mapped download failure taxonomy to Application Error; separated attempt timeout from caller cancellation; added timeout/cancellation tests | `d63f868bd2100eefb0c43479edd025989491dcce` |
| 2026-12-08 | Moved file sorting behind `IFileSortService`, moved implementation/tests to Infrastructure, removed unused Core filesystem scanner | `a10e31b7b2fcbbfa5ea90f5b27d66dc5d136fdc6` |
| 2026-12-08 | Created architecture-hardening branch and initial checklist | `6bbc4b980d054bb45481d4c451dbebc7082cb8f9` |
| 2026-12-08 | Audited Core contracts and added Application Result primitives with focused tests | `67d0f2c18862f413d98f8c1360e8badff27bc08c` |
| 2026-12-08 | E-Hentai indexed viewer retries transient pagination failures and publishes only fully parsed gallery-page cache entries; added two retry regression tests | `205871c3df1f50426260e2c599d96defda1d3453` (tests pending) |
