# Architecture

## Dependency direction

```
Presentation (Avalonia)
        |
Application (use cases, provider registry, orchestration)
        |
Core (contracts, image identity, sorting rules)
        ^
Infrastructure (filesystem, codecs, caches, HTTP providers)
```

- **Core** owns stable contracts and domain models. It must not reference Avalonia, SkiaSharp, HTTP clients, or platform APIs.
- **Application** owns use cases and provider selection. It coordinates source enumeration, paging, preview requests, sorting, cancellation and operation history.
- **Infrastructure** implements local folders, image codecs, persistent caches, settings and future remote providers.
- **Presentation** contains Avalonia views and view-models only. Views must not enumerate directories or decode image data.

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
Implement `IImageSourceProvider` in Infrastructure and register it in `ImageSourceProviderRegistry`:
- `ProviderId`: stable provider key.
- `EnumerateAsync`: streaming/paged enumeration with cancellation.
- `OpenReadAsync`: opens image bytes or a cached local representation.

A Gelbooru provider can use tag queries, post IDs and cursor/page navigation. A Twitter/X provider must account for current API access, authentication, rate limits and platform terms. OAuth/token storage, retries, backoff, cursor pagination and download URL resolution belong in Infrastructure. None of these concerns belongs in Core or Presentation.

## Current performance implementation
- The local source is enumerated asynchronously and the UI receives batches of 128 records.
- The first image can be displayed before the entire folder scan completes.
- Previews are capped at 2560x1600, decode concurrency is limited to two and a 128 MiB LRU cache stores preview buffers.
- The selected image's immediate neighbors are prefetched.
- The current window still contains some orchestration. A full MVVM split and bounded thumbnail-grid pipeline remain follow-up work.


## Gallery Browser

Remote gallery sources use a separate `IGallerySourceProvider` contract instead of overloading the local-folder provider:
- `SearchAsync`: provider-specific tag query and page request.
- `SuggestTagsAsync`: provider-specific tag autocomplete endpoint.
- `OpenReadAsync`: validated HTTPS media stream.
- `DownloadAsync`: source-specific original-file resolution and safe local write.

`GallerySourceProviderRegistry` selects providers by stable source ID. The first adapter is `DanbooruGalleryProvider`. It maps post IDs, preview/original URLs, tags, dimensions, size, rating and file extension. The Avalonia Gallery Browser is a separate tab and does not replace the Local Browser.

The persistent `GalleryDownloadQueue` stores post metadata and queue state under the user's application data directory. It writes state through a temporary file and recovers items interrupted in the Downloading state as Pending after restart. Downloads use a temporary `.part` file and are moved into the destination when complete.

### Compatibility roadmap

Do not route every website through the Danbooru adapter. Add adapters according to their actual API/auth model:
- Danbooru-compatible JSON API family: implement a configurable adapter only after confirming endpoint and response compatibility per site.
- Gelbooru and variants: dedicated adapter(s) for API key/user ID and response differences.
- e621, yande.re, Konachan, Safebooru and Shimmie: verify API, rate limits, pagination and policy independently.
- Pixiv, E-Hentai, Twitter/X, Reddit and DeviantArt: dedicated providers for authentication, post discovery and media resolution.
- User-defined sources: importable source definition with declared capabilities and validation.

The current MVP does not yet provide thumbnail-grid virtualization, tag autocomplete UI, credential management, content-hash duplicate detection, source plugins, or adapters beyond Danbooru. These are follow-up milestones, not implied capabilities.
