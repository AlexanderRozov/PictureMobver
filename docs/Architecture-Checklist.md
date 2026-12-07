# Architecture Hardening Checklist

Branch: `feature/architecture-hardening`
Baseline: `feature/reliable-download-pipeline` at `d582549fa5ea2a39a6eb5413be0fec2728009d15`
Scope: C# only. Do not modify `main` or the Rust repository.

Status legend: [x] verified complete, [~] partially implemented / audit incomplete, [ ] not implemented.

## 1. Architecture

### 1.1 Result / OperationResult

- [ ] Add `Result<T>`, non-generic `OperationResult`, and a typed error model in Application.
- [ ] Define expected failure categories and map `DownloadFailureClassifier` to them.
- [ ] Keep user cancellation distinct from failed operations; caller-requested cancellation must not be classified as a transient download failure.
- [~] Existing `DownloadFailureClassifier` and `DownloadFailureInfo` already provide failure categories and Retry-After metadata, but they classify exceptions. `SequentialPostDownloader.DownloadAsync` still catches exceptions and returns a bespoke `PostDownloadResult`; other flows also use exception-based control flow.
- [ ] Add tests for success, expected failures, cancellation, and unexpected exceptions.

### 1.2 Core / Infrastructure boundaries

- [~] Project references: Core has no references to Infrastructure, Application, Avalonia, SQLite or SkiaSharp in its project file; Application references Core only. Infrastructure references Core and Application. App references Infrastructure and Application.
- [~] Core already contains provider contracts such as `IGallerySourceProvider`; `GalleryPost`, `GallerySearchRequest` and `GallerySearchPage` are immutable records.
- [ ] Complete a source-level Core scan for forbidden namespaces and platform dependencies.
- [ ] Inventory all ports currently declared outside Core and move only the genuinely cross-layer contracts.
- [ ] Remove direct Infrastructure dependencies from UI/window code; keep concrete registrations in the composition root.

Audit evidence: `PictureMobver.Core.csproj`, `PictureMobver.Application.csproj`, `PictureMobver.Infrastructure.csproj`, `PictureMobver.App.csproj`, `IGallerySourceProvider.cs`, `GalleryPost.cs`, `MainWindow.axaml.cs`.

### 1.3 Move orchestration out of MainWindow

- [ ] Extract folder scan, batch download, move/copy, retouch and gallery workflows into Application use cases.
- [ ] Reduce ViewModels to UI state, commands and presentation of progress/results.
- [ ] Reduce `MainWindow.axaml.cs` to view wiring and UI-only behavior.
- [~] The current MainWindow still constructs and coordinates concrete services including `GalleryDownloadQueue`, `GalleryDownloadOutcomeJournal`, `AtomicMediaFileStore`, image/cache services and duplicate-index persistence. It owns multiple cancellation sources and a large set of gallery workflow event handlers.
- [~] `docs/DownloadArchitecture.md` explicitly records that queue/viewer orchestration is still in windows and describes the target boundary.

### 1.4 CancellationToken coverage

- [~] The core gallery-provider contract accepts optional `CancellationToken` on search, tag suggestions, stream opening and download methods.
- [~] The sequential downloader propagates cancellation to provider calls and retry delays, and distinguishes caller cancellation from attempt timeout.
- [ ] Audit every asynchronous I/O method in Core, Application, Infrastructure and App for a CancellationToken parameter.
- [ ] Propagate tokens through folder scanning, thumbnail decoding, queue persistence, copy/move, retouch, gallery search and viewer prefetch.
- [ ] Add cancellation tests at each long-running workflow boundary.

## 2. Readability and consistency

### 2.1 CommunityToolkit.Mvvm

- [ ] Add and configure CommunityToolkit.Mvvm.
- [ ] Migrate ViewModels incrementally to `ObservableObject`, `[ObservableProperty]` and `[RelayCommand]`.
- [~] UI models such as `DownloadLane` and `GalleryPostPreview` currently implement `INotifyPropertyChanged` manually. These are UI state wrappers; migrate only where the toolkit reduces complexity without obscuring behavior.

### 2.2 Naming and terminology

- [~] `GalleryPost` is already the shared gallery-post model.
- [ ] Audit terminology for local image, thumbnail, download queue and persistent work item across layers.
- [ ] Use `Job` or `Operation` for domain work items; reserve `Task` for `System.Threading.Tasks.Task`.
- [ ] Record any compatibility aliases needed during migration.

### 2.3 Structured logging

- [~] Infrastructure references `Microsoft.Extensions.Logging`; structured logging and correlation scopes already exist in parts of the download/provider pipeline.
- [ ] Audit App and Application for direct console/debug output and ad-hoc logging.
- [ ] Ensure application services use injected `ILogger<T>` or a Core/Application logging port without depending on Infrastructure.
- [ ] Preserve useful provider-specific diagnostic events and avoid logging credentials or session cookies.

### 2.4 Records and immutable models

- [x] `GalleryPost`, `GallerySearchRequest` and `GallerySearchPage` are records in Core.
- [ ] Audit remaining DTOs and domain models; convert only immutable data carriers.
- [ ] Keep mutable lifecycle/stateful services as classes.

## Audit notes

- The README states that the main window still retains orchestration and that the thumbnail grid is not yet a fully virtualized bounded producer/consumer pipeline.
- The current MainWindow code-behind imports Infrastructure namespaces and constructs Infrastructure services directly. This is a concrete boundary/orchestration debt, not merely a documentation issue.
- `DownloadFailureClassifier` is useful existing work and should be reused. Do not replace its taxonomy wholesale when introducing Result.
- Do not treat caller cancellation as a retryable transient failure. Attempt timeout and user cancellation must remain distinguishable.
- This checklist is a baseline, not a claim that every source file has already been audited. Items marked [~] require deeper call-site/source scans before being marked complete.

## Change log

| Date | Change | Commit |
|---|---|---|
| 2026-12-08 | Created architecture-hardening branch and recorded initial repository audit | Pending |
