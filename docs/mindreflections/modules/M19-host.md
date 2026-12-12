# M19. Daemon, HTTP API and client
**Path:** `MindReflections.Host`, `MindReflections.Client` · **Depends on:** M01, M02, M06 (others register as they appear)

## Lifecycle
Single instance through `daemon.lock` (port, token, pid; current-user permissions). Clients start it if absent. Exits when idle with no clients.

## Security
Loopback only, bearer token, `Host` and `Origin` validation, request size limits.

## Endpoints (`/v1`)
| Method | Path |
|---|---|
| GET | `health`, `models`, `recipes` |
| GET/POST/PATCH | `projects`, `projects/{id}` |
| POST/GET | `reference-sets`, `reference-sets/{id}`, `/items`, `/freeze`, `/analyze` |
| POST | `runs` (header `Idempotency-Key`) |
| GET | `runs/{id}` · POST `runs/{id}/cancel`, `runs/{id}/gates/{nodeId}` |
| GET | `artifacts/{sha}`, `artifacts/{sha}/preview`, `releases` |
| POST | `releases/{id}/export/plan`, `export/{planId}/apply` |
| POST | `gpu/release`, `queue/pause`, `queue/resume`, `audit` |
| POST/GET/PATCH | `character-projects`, `character-projects/{id}` | Character workspace and editor metadata |
| POST | `character-projects/{id}/source`, `{id}/analyze`, `{id}/proposals/{proposalId}/accept` | Source import, decomposition and human approval |
| POST/GET | `character-projects/{id}/operations`, `{id}/operations/{operationId}`, `{id}/operations/{operationId}/cancel` | Bounded layer/refinement operations |
| GET | `events` (SSE, `Last-Event-ID` resumes from `IEventStore`) |

Errors: `MrefError` JSON with 400/404/409/422/503.

## Client
Typed, AOT-safe, reconnecting SSE; after reconnect it re-reads state.

## Acceptance
Integration tests with fake backend for each endpoint; wrong token and foreign `Origin` rejected; second start attaches to the first instance.

## Work packages
- **WP19-01** (M1, M): Daemon, lifecycle, security, run endpoints, SSE. Done when: M19 security and lifecycle tests. Depends on: WP06-02.
- **WP19-02** (M1, S): Typed client. Done when: reconnect test, AOT clean. Depends on: WP19-01.
- **WP19-03** (M3, M): Remaining endpoints: references, releases, export, audit. Done when: endpoint tests. Depends on: WP19-01, WP04-01, WP05-01, WP15-01.
