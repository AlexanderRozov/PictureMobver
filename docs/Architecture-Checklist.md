# Architecture Hardening Checklist

Branch: `feature/architecture-hardening`
Baseline: `feature/reliable-download-pipeline` at `d582549fa5ea2a39a6eb5413be0fec2728009d15`
Scope: C# only. Do not modify `main` or the Rust repository.

Status legend: [x] verified complete, [~] partially implemented / audit incomplete, [ ] not implemented.

## 1. Architecture

### 1.1 Result / OperationResult

- [x] Add `Result<T>`, non-generic `OperationResult`, and a typed `Error` model in Application.
- [x] Define provider-neutral error kinds: validation, not found, conflict, transient, rate limited, storage, rejected and unexpected.
- [x] Keep caller-requested cancellation outside Result; it continues to propagate as cancellation rather than becoming a normal failure.
- [ ] Map `DownloadFailureClassifier` to application errors and migrate download operations from exception-based expected-failure flow.
- [x] Add focused tests for success, failure, null error rejection and value/error invariants.
- [ ] Add integration tests for download classification and cancellation behavior.

### 1.2 Core / Infrastructure boundaries

- [x] Project references are directionally valid: Core has no project references; Application references Core; Infrastructure references Core and Application; App references the outer layers.
- [x] Core source files inspected for third-party framework imports: no direct imports of HttpClient, Microsoft.Data.Sqlite, SkiaSharp or Avalonia were found.
- [~] Core contains provider-neutral contracts such as `IGallerySourceProvider`, `IImageSourceProvider` and `IImagePreviewProvider`.
- [ ] Core still contains concrete filesystem implementations: `FileSortService` performs File/Directory operations and `ImageCatalog` enumerates directories. These should become Core contracts plus Infrastructure implementations.
- [ ] Complete a full source-level scan for hidden filesystem/network dependencies and move any remaining concrete adapters out of Core.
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
- [~] `ImageCatalog.ScanAsync` accepts a token and checks it while enumerating, but this concrete filesystem implementation is currently in Core.
- [~] `ImagePageBuffer` accepts a token for enumerator lifetime and page loading.
- [ ] `FileSortService.Sort/Undo` are synchronous and have no cancellation support.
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

- [x] `GalleryPost`, `GallerySearchRequest` and `GallerySearchPage` are records in Core.
- [ ] Audit remaining DTOs and domain models; convert only immutable data carriers.
- [ ] Keep mutable lifecycle/stateful services as classes.

## Implementation notes

- Do not convert caller-requested cancellation into a retryable transient error. Attempt timeout and user cancellation must remain distinguishable.
- `DownloadFailureClassifier` is existing useful work; retain its Retry-After and HTTP classification behavior when adapting it to `Error`.
- The current Core project has no direct third-party framework references, but it is not yet a pure abstraction/domain layer: `FileSortService` and `ImageCatalog` contain concrete filesystem access.
- This checklist tracks verified progress, not assumptions. Do not mark an item complete until code and tests support it.

## Change log

| Date | Change | Commit |
|---|---|---|
| 2026-12-08 | Created architecture-hardening branch and initial checklist | `6bbc4b980d054bb45481d4c451dbebc7082cb8f9` |
| 2026-12-08 | Audited Core contracts and added Application Result primitives with focused tests | `67d0f2c18862f413d98f8c1360e8badff27bc08c` |
