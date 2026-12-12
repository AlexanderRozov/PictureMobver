# M14. QA framework
**Path:** `MindReflections.Core/Qa`, `MindReflections.Application/Qa` · **Depends on:** M01, M02

## Interface
```csharp
interface IQaCheck { string Id { get; } IReadOnlyList<AssetKind> AppliesTo { get; }
  Task<QaCheck> RunAsync(QaInput input, CancellationToken ct); }
record QaInput(AssetKind Kind, IReadOnlyDictionary<string,string> Files, AssetBudgets Budgets);
```
## Behaviour
- Runner executes applicable checks, never stops at the first failure, turns a crashed check into an `Error` result.
- Thresholds in `policy/qa.json`, overridable per project.
- `Error` blocks release unless the human overrides with a note (recorded). Protected rules from M03 are not QA checks and cannot be overridden.
- Contact-sheet generator for humans and MCP previews.

Checks belonging to a pipeline live in that pipeline's folder; this module owns the framework and image basics (size, alpha, seam, colour space).

## Acceptance
Runner tests including a throwing check; override is stored with actor and time.

## Work packages
- **WP14-01** (M3, M): QA runner, image checks, overrides, contact sheet. Done when: M14 acceptance. Depends on: WP02-02.
