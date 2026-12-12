# Rules for implementing agents

## 1. Before you start a work package (WP)
1. Read this file, `02-conventions.md`, `03-contracts.md`, your module spec and the specs of its direct dependencies. Nothing else is required.
2. Read the repository's `CONTRIBUTING.md`, `docs/Architecture.md` and `docs/CODEX_HANDOFF_CSHARP.md`. Source code wins over prose.
3. Confirm every WP in `depends_on` is merged. If not, stop and report.

## 2. Repository rules (inherited)
- One top-level type per file, named after the type. No nested types.
- One commit per completed, reviewable change: `type(scope): description`. Never commit to `main`.
- MindReflections branch: `feature/mindreflections`. `docs/Architecture.md` names another working branch, so **the owner must approve this branch before the first commit**. Add it to `.github/workflows/dotnet.yml` triggers (CI only runs on listed branches).
- Do not modify existing providers, the download queue or the Rust port unless the WP says so.

- Two solutions. Work for MindReflections stays in `MindReflections/`; only integration cards (IT01–IT06) may touch `src/` or `shared/`.

## 3. Scope discipline
- Change only the paths listed in your module spec. Need something elsewhere? Write it in the handoff report.
- `03-contracts.md` is frozen. To change a contract: propose an ADR, wait for the owner, then update the contract, all consumers and the doc in one commit.
- Do not add a NuGet or pip dependency without recording name, version, licence and reason in the handoff report.
- Do not invent model names, file URLs, hashes, node class names or API fields. Verify them against the installed software or official documentation. If you cannot, leave a failing or skipped test with a clear reason.

## 4. Definition of done
- `dotnet build MindReflections/MindReflections.sln -c Release` has no new warnings.
- `dotnet test MindReflections/MindReflections.sln -c Release` passes.
- Cards touching `src/` or `shared/`: `PictureMobver.sln` builds, tests pass and its Native AOT publish still works.
- Every acceptance criterion of the WP has a test or a written manual check with its result.
- Work needing a GPU or a game engine is marked **verified** only if it actually ran there.

## 5. Handoff report (put in the PR description)
```
WP: WPxx-yy
Changed: <paths>
Commands run: <command -> result>
Acceptance: <criterion -> evidence>
Not verified: <list, or "none">
New dependencies: <name version licence reason>
Questions / contract change requests: <list>
```

## 6. Choosing who does what
- Strongest model: M01, M03, M06, M07, contract changes, review of merges.
- Mid-size model: providers, stages, exporters, UI screens with a clear spec.
- A human is required for: GPU benchmarks (unless the agent has the machine), engine import checks, visual quality judgement, licence decisions.

## 7. Stop and ask when
A licence is unclear; a change would weaken the protected rules in M03; the spec contradicts the source code; an acceptance criterion cannot be met.
