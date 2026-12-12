# M22. Desktop UI (own application)
**Path:** `MindReflections/src/PictureMobver.MindReflections.App` · **Depends on:** M19 (client only)

Avalonia app, same conventions as PictureMobver. Native AOT is not required. PictureMobver only gets the two actions described in [06-integration.md](../06-integration.md).

| Screen | Content | Main action |
|---|---|---|
| Projects | targets, rating, regions, stores, policy modes | create |
| Inbox and Reference Board | incoming selections, grid, licence and rating badges, roles, clusters | import, freeze |
| Gallery search | provider, query, results through SourceHost | add to set |
| Generate | recipe, parameters, estimate | start |
| Queue | stages, progress, logs, pause, release GPU | cancel, retry |
| Review | candidates, A/B, tile view, turntable, flipbook, QA | accept, reject |
| Releases | versions, provenance, export diff | export |
| Setup | doctor, models, licences | install |

Warnings from policy do not block in `Warn` mode. Protected rules have no toggle. Strings in English and Russian resources. Virtualised lists, bounded decode, cancel stale work.

## Acceptance
View-model tests with a fake client; every screen shows a clear state while the daemon is unavailable.

## Work packages
- **WP22-01** (M3, L): Own app: projects, inbox, reference board, generate, queue. Done when: view-model tests. Depends on: WP19-03.
- **WP22-02** (M3, L): UI: review, releases, export diff, setup. Done when: view-model tests. Depends on: WP22-01, WP16-01.
