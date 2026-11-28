# Architecture

## Goals
The application is a fast image-triage client, not a folder-specific image viewer. Local folders are the first provider; remote galleries and social-network integrations must plug into the same source contract without leaking HTTP, authentication, or provider-specific models into the UI.

## Dependency direction

```
Presentation (Avalonia)
        |
Application (use cases, orchestration, paging)
        |
Core (contracts, image identity, sorting rules)
        ^
Infrastructure (filesystem, codecs, caches, HTTP providers)
```

- **Core** owns stable contracts and domain models. It must not reference Avalonia, SkiaSharp, HTTP clients, or platform APIs.
- **Application** coordinates source enumeration, paging, preview requests, sorting, cancellation and operation history.
- **Infrastructure** implements local folders, image codecs, persistent caches, settings and future remote providers.
- **Presentation** contains Avalonia views and view-models only. Views must not enumerate directories or decode image data.

## Performance rules for large catalogs
1. Enumerate sources as streams; do not block first paint on a complete recursive scan.
2. Keep a bounded visible window and virtualize list/grid controls.
3. Decode previews at the viewport's pixel size; never decode a 100 MP original for a 1600 px viewer.
4. Limit concurrent decodes and use cancellation when selection changes.
5. Use a byte-budgeted LRU cache, not an unbounded dictionary.
6. Prefetch only a small number of adjacent items.
7. Keep file I/O and decoding off the UI thread.
8. Never hold decoded full-size images for every catalog item.
9. Keep source IDs and asset IDs stable so remote sources can resume pagination.
10. Record sorting operations as provider-neutral commands; remote sources may support download/export rather than local move.

## External source extension point
Implement `IImageSourceProvider` for each source:
- `ProviderId`: stable provider key.
- `EnumerateAsync`: streaming/paged enumeration with cancellation.
- `OpenReadAsync`: opens the image bytes (or a cached local representation).

A future API-backed provider can add OAuth/token storage, rate limiting, retry/backoff, cursor pagination and download URL resolution in Infrastructure. None of these concerns belongs in Core or the UI.

## Current implementation boundary
The new contracts and local provider establish the seam for future integrations. The existing first-pass window is being migrated incrementally; it still contains some UI orchestration and is not yet a completed MVVM split.
