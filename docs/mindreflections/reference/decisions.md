# Architecture decisions

| ADR | Decision | Rejected | Reason |
|---|---|---|---|
| 001 | Separate daemon | logic inside App | MCP without UI, crash isolation, AOT |
| 002 | ComfyUI behind a port | own inference runtime | cost of following new models |
| 003 | PMAsset + glTF as canonical form | export straight from workflows | one representation for all engines |
| 004 | Separate `mindreflections.db` | extend the media library DB | do not break existing features |
| 005 | One policy service in the domain | warnings only in UI | CLI and MCP cannot bypass |
| 006 | Windows native with `uv` | Docker only | memory on a 32 GB machine |
| 007 | Configurable filters permissive by default, protected rules fixed | no filters / all strict | adult game now, stricter options later |
| 008 | Single `p12` profile | 8/12/16 GB profiles | one target machine |
| 009 | No runtime generation | generation inside games | scope and store rules |
| 010 | Subsystem name MindReflections; short prefix `mref` for binaries and files | Forge | owner's choice; the old name clashes with an existing project |
| 011 | Separate `MindReflections.sln` inside the repository, sharing only `PictureMobver.Bridge` | project references, submodule, plugin | independent release, AOT, clean boundary |
| 012 | Own UI application; file inbox plus SourceHost | tab inside PictureMobver | same |

## Open questions for the owner
1. Approve branch `feature/mindreflections`?
2. First priority: 3D props or 2D sprites?
3. Unity version and render pipeline; Unreal version?
4. Custom engine: graphics API, axes, units, material model?
5. Which distribution regions and stores?
