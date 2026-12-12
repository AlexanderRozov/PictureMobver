# M20. CLI `mref`
**Path:** `MindReflections.Cli` · **Depends on:** M19

Commands: `status`, `project create|list`, `refset create|add|freeze|analyze`, `recipe list`, `run start|status|cancel|approve`, `export plan|apply`, `audit`, `gpu release`. Environment commands are forwarded to M08 (`doctor`, `models`).

`--json` everywhere; progress on stderr; exit codes 0 ok, 1 failure, 2 usage, 3 policy blocked, 4 waiting for human.

## Acceptance
A scripted end-to-end run against the fake backend in CI.

## Work packages
- **WP20-01** (M1, S): CLI run/status/approve. Done when: fake end-to-end in CI. Depends on: WP19-02.
