# Work packages and roadmap

Sizes: S, M, L are relative effort, not time. `requires` marks work needing a GPU, a game engine or a human. Packages in the same wave have no dependencies on each other and can run in parallel; avoid two agents editing one project at once.

## Milestones
| Milestone | Outcome |
|---|---|
| M0 | measured go/no-go for every model |
| M1 | fake recipe runs, survives restart, driven by CLI |
| M2 | licensed reference sets, setup, policy guard |
| M3 | **first vertical slice**: references to material in Unity, with UI |
| M4 | agents can drive it through MCP |
| M5 | 3D props in Unity |
| M6 | Unreal and custom engine |
| M7 | sprites and motion |
| M8 | release |
| M9 | Character Studio: understanding, semantic layers, reconstruction and editable rig; editor embedded in PictureMobver |

## Milestone M0
| WP | Wave | Size | Requires | Depends on | Deliverable | Done when |
|---|---|---|---|---|---|---|
| WP00-01 | 0 | S | human | - | Record machine, engine versions, branch approval | answers stored in reference/decisions.md |
| WP00-02 | 1 | M | gpu | WP00-01 | Spike: FLUX.2 klein 4B and Z-Image-Turbo | peak VRAM/RAM, time, sample sheet, go/no-go, API workflow saved |
| WP00-03 | 1 | M | gpu | WP00-01 | Spike: TRELLIS.2 512 and 1024, BiRefNet | same measurements; decision on resolution and fallback |
| WP00-04 | 1 | M | gpu | WP00-01 | Spike: Wan 2.2 TI2V-5B | same measurements at 480p and 720p |
| WP00-05 | 2 | S | gpu | WP00-02 | Spike: tileability and Marigold vs deterministic maps | comparison and chosen method |

## Milestone M1
| WP | Wave | Size | Requires | Depends on | Deliverable | Done when |
|---|---|---|---|---|---|---|
| WP01-01 | 1 | M | - | WP00-01 | Freeze contracts and project skeleton | projects in solution and CI, contracts compile, architecture tests |
| WP01-02 | 2 | S | - | WP01-01 | State machines, canonical JSON, DTOs | M01 acceptance |
| WP02-01 | 2 | M | - | WP01-01 | Schema, migrations, repositories, event store | migration and repository tests |
| WP02-02 | 3 | M | - | WP02-01 | Artifact store and GC | M02 acceptance |
| WP03-01 | 3 | M | - | WP01-02 | Policy service and configurable rule prototypes | rule table tests in three modes |
| WP06-01 | 3 | M | - | WP01-02 | Recipe loader, schema, validation | invalid recipes rejected |
| WP06-02 | 4 | L | - | WP02-02, WP03-01, WP06-01 | Scheduler, GPU lease, cache, recovery, fake stages | M06 acceptance |
| WP19-01 | 5 | M | - | WP06-02 | Daemon, lifecycle, security, run endpoints, SSE | M19 security and lifecycle tests |
| WP19-02 | 6 | S | - | WP19-01 | Typed client | reconnect test, AOT clean |
| WP20-01 | 7 | S | - | WP19-02 | CLI run/status/approve | fake end-to-end in CI |

## Milestone M2
| WP | Wave | Size | Requires | Depends on | Deliverable | Done when |
|---|---|---|---|---|---|---|
| WP08-01 | 2 | M | - | WP01-01 | Doctor, installer, pinned runtime | clean-machine install log |
| WP08-02 | 3 | M | - | WP08-01 | Model registry, pull, verify, presets | corruption and resume tests |
| WP03-02 | 4 | L | - | WP03-01 | Protected content guard, fail closed | M03 Part B tests, human review of code |
| WP04-01 | 4 | M | - | WP02-02, WP03-01 | Reference sets use cases and endpoints | M04 freeze tests |
| WP03-03 | 5 | L | gpu | WP03-02 | Evaluate and integrate local classifier | report on accuracy and licence; owner approves |
| WP04-02 | 5 | M | - | WP04-01 | Integration IT01-IT04 and Openverse, Wikimedia providers in PictureMobver | golden packages import, existing tests pass |
| WP05-01 | 5 | M | - | WP04-01, WP06-02 | Style Brief and selector | M05 acceptance |

## Milestone M3
| WP | Wave | Size | Requires | Depends on | Deliverable | Done when |
|---|---|---|---|---|---|---|
| WP09-01 | 2 | M | - | WP01-01 | pm_native image functions and bindings | golden tests on two OSes |
| WP07-01 | 4 | L | - | WP02-02, WP08-01 | ComfyUI process and protocol, fake server | fake-server tests |
| WP14-01 | 4 | M | - | WP02-02 | QA runner, image checks, overrides, contact sheet | M14 acceptance |
| WP07-02 | 5 | M | gpu | WP07-01, WP08-02, WP00-02 | Workflow manifests and image stages | one GPU smoke per workflow |
| WP15-01 | 5 | M | - | WP02-02, WP03-01, WP14-01 | PMAsset builder, schema, provenance, disclosure draft | golden manifests |
| WP04-03 | 6 | M | - | WP04-02 | Poly Haven, ambientCG, museum providers | fixture tests |
| WP10-01 | 6 | L | - | WP05-01, WP06-02, WP09-01, WP14-01, WP15-01 | Material stages with deterministic estimator | fake-backend end-to-end |
| WP16-01 | 6 | M | engine | WP15-01 | Unity exporter and importer for materials | engine test passes |
| WP19-03 | 6 | M | - | WP19-01, WP04-01, WP05-01, WP15-01 | Remaining endpoints: references, releases, export, audit | endpoint tests |
| WP10-02 | 7 | M | gpu | WP10-01, WP07-02, WP00-05 | Material on GPU, optional Marigold | 1K set from 35 images |
| WP22-01 | 7 | L | - | WP19-03 | Embedded PictureMobver Character Studio shell, project browser, canvas and layer stack via Mref client | controller/view-model tests |
| WP22-02 | 8 | L | - | WP22-01, WP16-01 | Embedded decomposition review, rig and animation workspace | editor round-trip and interaction tests |

## Milestone M4
| WP | Wave | Size | Requires | Depends on | Deliverable | Done when |
|---|---|---|---|---|---|---|
| WP21-01 | 8 | M | - | WP19-03, WP20-01, WP04-02 | MCP read-only and generate tools | protocol tests |
| WP21-02 | 9 | M | - | WP21-01 | Full mode, Tasks, negative restriction tests | client completes material scenario |

## Milestone M5
| WP | Wave | Size | Requires | Depends on | Deliverable | Done when |
|---|---|---|---|---|---|---|
| WP09-02 | 3 | M | - | WP09-01 | Mesh, UV, KTX2 functions | golden tests, licences recorded |
| WP11-01 | 4 | L | - | WP02-02 | Blender worker on test mesh | worker tests, glTF valid |
| WP11-02 | 6 | L | gpu | WP11-01, WP07-02, WP05-01, WP14-01, WP00-03 | Prop pipeline and mesh QA | 7 of 10 props pass |
| WP16-02 | 7 | M | engine | WP11-02, WP16-01, WP15-01 | Unity mesh, LOD, collider import | engine test |

## Milestone M6
| WP | Wave | Size | Requires | Depends on | Deliverable | Done when |
|---|---|---|---|---|---|---|
| WP18-01 | 6 | M | - | WP15-01 | glTF export, ExportProfile, golden corpus | validator clean |
| WP17-01 | 7 | L | engine | WP15-01, WP11-02 | Unreal exporter and plugin | M17 acceptance |
| WP18-02 | 7 | M | - | WP18-01, WP09-02 | C# and C++ readers, KTX2 | readers load corpus |

## Milestone M7
| WP | Wave | Size | Requires | Depends on | Deliverable | Done when |
|---|---|---|---|---|---|---|
| WP12-01 | 5 | M | - | WP09-01, WP14-01, WP06-02 | Sprite processing, atlas, QA | deterministic atlas tests |
| WP13-01 | 5 | M | - | WP09-01, WP14-01, WP06-02 | Frame tooling, registration, loop, encode | frame sequence tests |
| WP12-02 | 6 | M | gpu | WP12-01, WP07-02, WP11-01 | Sprite recipes and directional render | assets import in engine |
| WP13-02 | 6 | L | gpu | WP13-01, WP07-02, WP00-04 | Video generation and motion recipes | looping animation in both engines |
| WP16-03 | 8 | M | engine | WP16-02, WP12-02, WP13-02 | Unity sprites, clips, video | engine test |
| WP17-02 | 8 | M | engine | WP17-01, WP12-02, WP13-02 | Unreal flipbooks and media | engine test |

## Milestone M8
| WP | Wave | Size | Requires | Depends on | Deliverable | Done when |
|---|---|---|---|---|---|---|
| WP08-03 | 4 | M | - | WP08-02 | Repair, update, rollback, uninstall | M08 acceptance |
| WP99-01 | 10 | L | human | WP22-02, WP21-02, WP16-03, WP17-02, WP18-02, WP08-03, WP03-03, WP04-03, WP19-03 | Release: clean install, licences, audit, docs | first asset on a clean machine by following docs |

## Milestone M9 — Character Studio\n| WP | Wave | Size | Requires | Depends on | Deliverable | Done when |\n|---|---|---|---|---|---|---|\n| WP23-01 | 1 | M | - | WP01-01 | Character domain and proposal contracts | schema and deterministic validation tests |\n| WP23-02 | 2 | L | gpu | WP05-01, WP07-02, WP14-01 | pose/keypoint and semantic segmentation stages | fixture and model smoke tests; confidence/occlusion metadata |\n| WP23-03 | 3 | L | gpu | WP23-02, WP12-01 | occlusion reconstruction, layer composition and QA | extracted/reconstructed provenance and human review gate |\n| WP23-04 | 4 | L | gpu | WP23-03 | rig proposal and deterministic 2D runtime | rig round-trip and deformation/physics tests |\n| WP23-05 | 5 | M | - | WP19-03, WP22-01, WP23-03 | Character API/client endpoints and embedded editor integration | fake-host end-to-end inside PictureMobver |\n\n

## Task prompt template for an agent
```
Implement <WP id> from docs/mindreflections/plan/tasks.yaml.
Read AGENTS.md, 02-conventions.md, 03-contracts.md, the module spec and the specs of dependencies.
Change only the module paths. Meet every done_when and acceptance item. End with the handoff report from AGENTS.md.
```
