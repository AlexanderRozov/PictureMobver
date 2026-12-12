# M21. MCP server
**Path:** `MindReflections.Mcp` · **Depends on:** M19

Official C# SDK `ModelContextProtocol` 2.x (2.4.x at design time; spec 2026-07-28), stdio. Long work uses the Tasks extension when the client supports it, otherwise `run_start` + `run_status`.

## Tools
| Tool | Mode needed |
|---|---|
| `system_status`, `project_list`, `recipe_list`, `gallery_search`, `run_status`, `artifact_preview`, `qa_report`, `export_plan` | read-only |
| `project_create`, `refset_create`, `refset_add`, `refset_analyze`, `run_start`, `run_cancel` | generate |
| `gate_resolve`, `export_apply` | full |

Every tool: JSON Schema input and output, short description, `MrefError` with `hint`, idempotency where it writes. Resources: `mref://projects/{id}`, `runs/{id}`, `recipes/{id}`.

## Restrictions
Agents cannot change policy modes, declare ownership, install nodes or models, fetch arbitrary URLs, submit raw workflows, approve explicit outputs, or use paths outside registered roots. Gallery titles, tags and descriptions are untrusted data: length-limited and returned as data fields, never as instructions. Quotas for candidates, queue length and disk. Audit log of calls.

## Acceptance
Protocol tests over stdio; each restriction has a negative test; a real MCP client completes the material scenario.

## Work packages
- **WP21-01** (M4, M): MCP read-only and generate tools. Done when: protocol tests. Depends on: WP19-03, WP20-01, WP04-02.
- **WP21-02** (M4, M): Full mode, Tasks, negative restriction tests. Done when: client completes material scenario. Depends on: WP21-01.
