# M04. Reference intake
**Path:** `Application/References`, `Infrastructure/References` · **Depends on:** M01–M03, `PictureMobver.Bridge`

Read [06-integration.md](../06-integration.md) first.

## Use cases
`CreateSet`, `AddFromFiles(paths)`, `ImportSelection(package)`, `SetRole`, `SetWeight`, `DeclareOwnership`, `Freeze`, `Fork`.

## Behaviour
- Copy bytes into the artifact store and verify SHA-256, so a set survives moves and deletion.
- Reject exact duplicates; warn on near duplicates (own pHash, threshold 8).
- Up to 200 items, 30–40 recommended. Frozen sets are immutable.
- Local files and unmapped licences are `Unknown`; unmapped ratings are `Unrated`.
- Gallery access only through `IReferenceSource`. Providers, downloads, rate limits and credentials belong to PictureMobver.
- New open-licence providers (Openverse, Wikimedia Commons, then CC0 collections) are implemented in PictureMobver as ordinary `IGallerySourceProvider`s and report licence through `SourceInfo`.

## Acceptance
Golden selection packages import; corrupted or traversal file names are rejected; re-import changes nothing; mutating a frozen set returns `CONFLICT`.

## Work packages
- **WP04-01** (M2, M): Reference sets use cases and endpoints. Done when: M04 freeze tests. Depends on: WP02-02, WP03-01.
- **WP04-02** (M2, M): Integration IT01-IT04 and Openverse, Wikimedia providers in PictureMobver. Done when: golden packages import, existing tests pass. Depends on: WP04-01.
- **WP04-03** (M3, M): Poly Haven, ambientCG, museum providers. Done when: fixture tests. Depends on: WP04-02.
