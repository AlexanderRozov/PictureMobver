# PictureMobver MindReflections — Design Package v0.3

Local asset-generation toolchain that lives in the PictureMobver repository as its own solution:
`30–40 reference images → generation → intermediate representation → Unity / Unreal / custom engine asset`.

Target hardware: **RTX 5070, 12 GB VRAM, 32 GB RAM**. Status: design only. No MindReflections code exists and nothing has been benchmarked.

Intended repository location: `MindReflections/docs/`.

## Reading order
| # | File | Read it for |
|---|---|---|
| 1 | [AGENTS.md](AGENTS.md) | rules every implementer (human or agent) follows |
| 2 | [00-product.md](00-product.md) | goals, scope, fixed decisions |
| 3 | [01-architecture.md](01-architecture.md) | processes, projects, dependencies, flows |
| 4 | [02-conventions.md](02-conventions.md) | code, errors, JSON, paths, tests |
| 5 | [03-contracts.md](03-contracts.md) | shared types. **Single source of truth** |
| 6 | [04-data.md](04-data.md) | database and file layout |
| 7 | `modules/Mxx-*.md` | one specification per module |
| — | [06-integration.md](06-integration.md) | how it plugs into PictureMobver (read this) |
| — | [05-signatures.md](05-signatures.md), [plan/task-cards.md](plan/task-cards.md) | class and method map; tasks for new developers |
| 8 | [plan/work-packages.md](plan/work-packages.md), [plan/tasks.yaml](plan/tasks.yaml) | what to do, in which order |
| 9 | [reference/models.md](reference/models.md), [reference/platforms.md](reference/platforms.md), [reference/decisions.md](reference/decisions.md) | models, store rules, ADRs, sources |

## Modules
| ID | Module | ID | Module |
|---|---|---|---|
| M01 | [Domain core](modules/M01-core.md) | M12 | [Sprite pipeline](modules/M12-sprite.md) |
| M02 | [Persistence and artifacts](modules/M02-persistence.md) | M13 | [Motion pipeline](modules/M13-motion.md) |
| M03 | [Policy engine](modules/M03-policy.md) | M14 | [QA framework](modules/M14-qa.md) |
| M04 | [Reference intake](modules/M04-intake.md) | M15 | [PMAsset and releases](modules/M15-pmasset.md) |
| M05 | [Reference analysis](modules/M05-analysis.md) | M16 | [Unity export](modules/M16-unity.md) |
| M06 | [Recipes and scheduler](modules/M06-scheduler.md) | M17 | [Unreal export](modules/M17-unreal.md) |
| M07 | [Inference backend](modules/M07-inference.md) | M18 | [glTF export and engine SDK](modules/M18-engine-sdk.md) |
| M08 | [Setup and model registry](modules/M08-setup.md) | M19 | [Daemon, API, client](modules/M19-host.md) |
| M09 | [Native library](modules/M09-native.md) | M20 | [CLI](modules/M20-cli.md) |
| M10 | [Material pipeline](modules/M10-material.md) | M21 | [MCP server](modules/M21-mcp.md) |
| M11 | [Mesh pipeline](modules/M11-mesh.md) | M22 | [Desktop UI (general workflows)](modules/M22-ui.md) |
