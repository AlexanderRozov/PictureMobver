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

The desktop composition root now creates concrete Infrastructure adapters through explicit Microsoft.Extensions.DependencyInjection registrations. `MainWindow` asks the composition root to create feature controllers; it does not resolve repositories or providers itself. Some workflow state and orchestration remain in App-level Gallery presenters and viewer sessions; track the incremental cleanup in [issue #28](https://github.com/AlexanderRozov/PictureMobver/issues/28).

## Feature UI architecture

Desktop features use a **View + Feature Controller + Feature State** arrangement.

- **View (Avalonia):** owns layout, styles, controls and templates. It does not perform HTTP, persistence, retries or scheduling.
- **Feature Controller (App):** adapts UI events to Application requests, publishes progress to controls, owns focus/selection/dialogs and view-scoped cancellation.
- **Feature State (App):** is the presentation projection for selected items, visible counters, status and control state. It does not own workflows or persistence.
- **Application:** owns product workflows, lifecycle, retries, concurrency, pagination, checkpoints and immutable progress snapshots.
- **Infrastructure:** implements HTTP, SQLite, filesystem, image codec and cache ports.

Keep UI dispatch and Avalonia bitmap ownership in App. Do not mix controller callbacks and workflow commands into a second mutable ViewModel state. Extract cohesive feature components only when they have a distinct lifecycle; avoid creating parallel owners for the same feature.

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

## Provider architecture

Provider implementations live in Infrastructure and are registered by the desktop composition root. Application uses provider-neutral contracts and does not depend on site-specific HTTP details.

- API providers and browser-capture providers remain separate adapters even when they expose the same gallery model.
- Provider capabilities describe supported search, viewer, download and transfer behavior explicitly; do not reintroduce runtime type checks or infer capabilities from provider names.
- Validate media URLs against HTTPS and provider-specific host allow-lists before opening them.
- Keep authentication scoped to the provider API that requires it. Never forward browser cookies, OAuth tokens or session credentials to media CDNs.
- New providers require a documented source of truth, pagination, authentication, rate-limit behavior, URL validation and offline contract tests.

See [Providers.md](Providers.md) for the current provider matrix and provider-specific constraints.

## Persistence infrastructure

- Infrastructure JSON serialization uses source-generated metadata grouped by layer. `JsonFileStore<T>` receives `JsonTypeInfo<T>`; reflection-based serialization is not used for these persisted models.
- SQLite connection setup is shared through `SqliteConnectionFactory`. Each database owner retains its own schema initialization, WAL setup and versioned migrations because the queue, duplicate index and Media Library schemas are distinct.
- Preserve existing persisted paths, JSON property casing and formatting when changing a store. Treat schema and serialized formats as compatibility contracts.

