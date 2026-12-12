# M22. MindReflections desktop UI (general asset workflows)
**Path:** `MindReflections/src/PictureMobver.MindReflections.App` · **Depends on:** M19 (client only)

Avalonia app for general MindReflections workflows such as material, prop, sprite and motion generation. It is not the Character Studio editor. The Character Studio editor is embedded in the existing PictureMobver Avalonia application at `src/PictureMobver.App/Features/CharacterStudio`, using the same M19 typed client. Do not duplicate Character Studio's canvas, layer stack, rig editor or animation editor here.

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
- View-model tests with a fake client; every screen shows a clear state while the daemon is unavailable.
- The general MindReflections app does not duplicate the embedded Character Studio editor.
- PictureMobver's Character Studio remains usable without the general MindReflections app being open; it only requires the headless daemon for AI operations.

## Work packages
- **WP22-01** (M3, L): General app: projects, inbox, reference board, generate, queue. Done when: view-model tests. Depends on: WP19-03.
- **WP22-02** (M3, L): General app: review, releases, export diff, setup. Done when: view-model tests. Depends on: WP22-01, WP16-01.
