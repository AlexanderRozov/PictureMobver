# 06. Integration with PictureMobver

**Status:** supersedes anything elsewhere that implies MindReflections references PictureMobver projects or lives inside its app.

## Decision
One repository, **two solutions**, one small shared contract.

- PictureMobver **produces** images and their source metadata. It works fully without MindReflections.
- MindReflections **consumes** them. It references no PictureMobver project except `PictureMobver.Bridge`.

```
PictureMobver/                      repository root
  PictureMobver.sln                 + PictureMobver.Bridge, PictureMobver.SourceHost
  src/  tests/                      existing
  shared/PictureMobver.Bridge/      contract only: net10.0, no dependencies, AOT-safe
  MindReflections/
    MindReflections.sln             includes ../shared/PictureMobver.Bridge
    Directory.Build.props           own file, stops inheritance from the root
    src/  tests/  native/  python/  recipes/  policy/  integrations/  docs/
```

## Three channels
| # | Direction | Mechanism | Needs the other side running |
|---|---|---|---|
| 1 | User sends a selection | PictureMobver writes a **selection package** into an inbox folder | no |
| 2 | MindReflections or an agent searches galleries | `mref-host` starts `PictureMobver.SourceHost` (JSON-RPC over stdio); results are delivered as the same selection package | started on demand |
| 3 | Results go back | optional: the user adds the release folder as a Local Library root | no |

Channel 1 is built first. Channel 2 reuses the existing providers, rate limits and credentials; MindReflections never sees secrets.

## Selection package (`pm-selection/1`)
```
<inbox>/<packageId>/
  selection.json
  files/<sha256>.<ext>
```
Written to `<packageId>.tmp` and renamed when complete. The importer verifies every hash, copies files into its own artifact store, then moves the package to `done/` or `rejected/`. Importing twice is harmless. Default inbox: `LocalApplicationData/PictureMobver/Bridge/inbox`.

```csharp
public sealed record SelectionPackage(string Schema, Guid Id, DateTimeOffset CreatedAtUtc,
    string ProducerVersion, IReadOnlyList<SelectionItem> Items);
public sealed record SelectionItem(string FileName, string Sha256, int? Width, int? Height,
    IReadOnlyList<string> Tags, string? ProviderRating, SourceInfo Source);
public sealed record SourceInfo(string ProviderId, string? PostId, string? PageUrl, string? FileUrl,
    string? Author, string? LicenseId, string? LicenseUrl, bool IsSample);
public static class SelectionWriter { public static Task<string> WriteAsync(SelectionPackage package, IReadOnlyDictionary<string,string> sourcePaths, string inbox, CancellationToken ct); }
public static class SelectionReader { public static Task<SelectionPackage> ReadAsync(string packageDirectory, CancellationToken ct); }
```
Null means unknown. Neither side guesses. Unknown fields are ignored; a breaking change bumps the schema.

## Provenance in PictureMobver (the one real change there)
`MediaAsset` holds file identity only. Source data must be saved **at download time**, keyed by SHA-256:
```csharp
public interface IProvenanceStore {
    Task SaveAsync(string sha256, SourceInfo source, IReadOnlyList<string> tags, string? rating, CancellationToken ct);
    Task<ProvenanceRecord?> FindAsync(string sha256, CancellationToken ct);
}
public sealed record ProvenanceRecord(string Sha256, SourceInfo Source, IReadOnlyList<string> Tags, string? Rating);
public sealed class SendToMindReflectionsUseCase { public Task<int> SendAsync(IReadOnlyList<string> filePaths, CancellationToken ct); }
public sealed class SendPostsToMindReflectionsUseCase { public Task<int> SendAsync(IReadOnlyList<GalleryPost> posts, CancellationToken ct); }
```
Before implementing, check what the tag repository already persists for provider tags. Files downloaded earlier have no provenance and arrive as `Unknown`.

## SourceHost
```csharp
public sealed class SourceHostServer {
    public Task<IReadOnlyList<ProviderInfo>> ListProvidersAsync(CancellationToken ct);
    public Task<SearchResult> SearchAsync(string providerId, string query, string? pageToken, CancellationToken ct);
    public Task<string> FetchAsync(string providerId, IReadOnlyList<string> postRefs, string inbox, CancellationToken ct); // package path
}
```
`ProviderInfo`, `SearchResult` live in Bridge. `postRefs` are opaque tokens from the last search. No arbitrary URLs are accepted.

## MindReflections side
```csharp
public sealed class SelectionInboxWatcher { public Task RunAsync(CancellationToken ct); }
public sealed class SelectionImporter { public Task<Result<ReferenceSet>> ImportAsync(string packageDirectory, Guid setId, CancellationToken ct); }
public interface IReferenceSource {   // implemented by SourceHostClient
    Task<IReadOnlyList<ProviderInfo>> ListProvidersAsync(CancellationToken ct);
    Task<SearchResult> SearchAsync(string providerId, string query, string? pageToken, CancellationToken ct);
    Task<string> FetchAsync(string providerId, IReadOnlyList<string> postRefs, CancellationToken ct);
}
public sealed class RatingMapper  { public ContentRating Map(string providerId, string? providerRating); }
public sealed class LicenseMapper { public LicenseClass Map(string providerId, string? licenseId); }
```
Unmapped rating is `Unrated`, unmapped licence is `Unknown`. The protected content guard treats `Unrated` items from booru-type providers as explicit.

## UI
MindReflections has its own Avalonia app (`PictureMobver.MindReflections.App`). PictureMobver gets only two actions: **Send to MindReflections** and **Open MindReflections**, hidden when it is not installed. Reason: PictureMobver is Native AOT, so it cannot load UI plugins at runtime, and compiling the generator into it would tie both release cycles together.

## Rejected
| Option | Why not |
|---|---|
| Project references to Core/Infrastructure | every PictureMobver refactor breaks the generator |
| Reading its SQLite database | schema becomes a public contract |
| Runtime plugin | incompatible with Native AOT |
| HTTP push only | fails when the daemon is not running |
| Separate repository or submodule | friction now; possible later because the boundary is already clean |

## Build and CI
New workflow `mindreflections.yml`, triggered by `MindReflections/**` and `shared/**`. `shared/**` changes must pass both solutions. Golden packages in `shared/PictureMobver.Bridge/fixtures` are tested by producer and consumer.

## Order of work
| Card | Level | After | Task | Done when |
|---|---|---|---|---|
| IT01 | S | - | Bridge project, fixtures, both solutions, CI | both solutions build; AOT publish of PictureMobver still passes |
| IT02 | M | IT01 | Provenance store and capture at download | new downloads have a record; download tests still pass |
| IT03 | J | IT02 | Send actions and writer | package matches the golden schema |
| IT04 | J | IT01, T10 | Inbox watcher, importer, mappers | golden packages import; a corrupted file is rejected |
| IT05 | M | IT01 | SourceHost | search and fetch with fixture providers |
| IT06 | J | IT05, T28 | SourceHost client, endpoints, MCP `gallery_search` | agent searches and fills a set |

IT01 can start in parallel with T01. IT04 is the first moment the two programs work together.
