# 00. Product definition

## Goal
A full application (not a bridge) that manages references, generation, review, packaging and engine export, exposes an MCP server for AI agents, and installs its own runtime.

## Scope of 1.0
- Pipelines: **Material** (seamless PBR), **Prop** (textured 3D mesh), **Sprite** (2D with alpha), **Motion** (video, sprite animation, flipbook), and an optional **Character** extension (semantic layers, occlusion reconstruction, editable 2D rig proposal).
- Targets: Unity, Unreal, custom engine (open package + SDK), plain glTF.
- Front ends: PictureMobver tab, CLI, MCP.

Out of scope: base-model training, guaranteed fully automatic production-quality rigging from one image, audio generation, cloud generation, multi-user server, **generation at game runtime**. Character rigging is an assisted proposal requiring human review, not a fully autonomous guarantee.

## Fixed decisions (v0.2)
| Topic | Decision |
|---|---|
| Hardware | RTX 5070 12 GB, 32 GB RAM. One profile: `p12` |
| Languages | C# (application), C++ (native processing), Python (setup, Blender, engine scripts) |
| Content | The target game may contain explicit adult content. Content, licence, region and platform filters **do not block by default** |
| Filters | Built as replaceable prototypes with `Off / Warn / Enforce` modes, so they can be tightened later |
| Protected rules | No sexual content involving minors or minor-appearing characters; no sexual content depicting real people without consent. Always enforced, no setting |
| Audience | Users and players in different regions; nothing may assume EU only |
| Documentation | English; UI strings English and Russian |

## Consequences of the permissive defaults
- With the licence policy in `Warn`, a user can generate from images they have no rights to. Stores require the publisher to hold those rights. Provenance is therefore **always recorded**, so assets can be audited or removed later.
- Changing a policy to `Enforce` must work retroactively: `mref audit` re-evaluates every release.

## Success scenario
A user collects 35 images, freezes a reference set, runs `material.standard` and `prop.standard`, reviews candidates, accepts two assets and syncs them into a Unity project without editing files by hand. An agent can do the same through MCP, except approvals reserved for the human.
