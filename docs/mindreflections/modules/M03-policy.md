# M03. Policy engine
**Path:** `MindReflections.Core/Policy` (rules), `MindReflections.Application/Policy` (service), `policy/` (data) · **Depends on:** M01

## Purpose
One place that decides whether an action is allowed. Configurable filters are **prototypes** today and can be tightened later without touching callers.

## Interface
```csharp
enum PolicyStage { Import, PromptSubmit, ModelSelect, OutputReview, Release, Export }
record PolicyContext(PolicyStage Stage, ProjectSettings Settings, IReadOnlyList<ReferenceItem> References,
    string? Prompt, ModelDescriptor? Model, ContentRating OutputRating, IReadOnlyList<string> OutputFiles);
interface IPolicyRule { string Id { get; } PolicyCategory Category { get; }
    Task<IReadOnlyList<PolicyFinding>> EvaluateAsync(PolicyContext context, CancellationToken ct); }
interface IContentClassifier { Task<ContentAssessment> AssessAsync(string imagePath, CancellationToken ct); }
record ContentAssessment(bool Available, ContentRating Rating, bool? ApparentMinorRisk, double Confidence);
interface IPolicyService { Task<PolicyDecision> EvaluateAsync(PolicyContext context, CancellationToken ct); }
```
`ModelDescriptor` comes from M08 and is declared in Core.

## Part A: configurable filters (prototypes)
`Off` skips the rule, `Warn` records and continues, `Enforce` turns a `Block` finding into `POLICY_BLOCKED`.

| Rule | Default | Prototype behaviour |
|---|---|---|
| `license.source` | Warn | flags `Unknown`, `Restricted`, `ShareAlike` |
| `content.rating` | Off | compares rating with `MaxRating` |
| `region.model` | Warn | model `territoryExclusions` contains `DeveloperRegion` (unset region: info) |
| `platform.store` | Warn | evaluates `policy/platforms.json` for `StorePlatforms` |
| `region.distribution` | Warn | evaluates `policy/regions.json`; ships with an empty rule list |

`NullContentClassifier` returns `Available = false`. New rules are added by registration only.

## Part B: protected rules (not prototypes, not configurable)
1. No sexual content involving minors or characters who appear to be minors.
2. No sexual content depicting a real, identifiable person without consent. MindReflections has no consent workflow, so real-person references are blocked for explicit runs.

`ProtectedContentGuard` is a separate class the service **always** calls. It is not an `IPolicyRule`, has no mode, no setting, no environment variable, no MCP or CLI override.
- Applies to imports with rating `Suggestive`/`Explicit`, to prompts, to every output of a run that may be sexual, and to releases.
- Signals: maintained blocklists for prompts and source tags (data shipped with the app, extendable, not reducible by the user); an age-appearance classifier; the `DepictsRealPerson` flag.
- **Fail closed:** explicit generation is unavailable until the blocklists and a working classifier are installed. General-audience work is not affected.
- Explicit outputs also require a human gate. Classifiers are unreliable on stylised art and never replace review.
- A blocked item is not kept as an artifact; only rule id, time and run id are logged.
- Booru-type sources carry a high share of prohibited material: in explicit projects, items from them are excluded unless every check passes.

## Rating of outputs
Set from the classifier if available, otherwise inherited as the highest rating among inputs, and editable upwards by the human.

## Audit
`AuditUseCase` re-evaluates all releases under current settings and lists violations. It changes nothing.

## Acceptance
- Table tests for each rule in all three modes.
- Tests prove no settings value, API field or flag disables Part B (reflection check on settings types plus behaviour tests).
- With no classifier, an explicit run fails with `POLICY_BLOCKED` and a hint; a general run succeeds.
- Tests use synthetic markers in a test blocklist, never real prohibited material or terms.

## Work packages
- **WP03-01** (M1, M): Policy service and configurable rule prototypes. Done when: rule table tests in three modes. Depends on: WP01-02.
- **WP03-02** (M2, L): Protected content guard, fail closed. Done when: M03 Part B tests, human review of code. Depends on: WP03-01.
- **WP03-03** (M2, L): Evaluate and integrate local classifier. Done when: report on accuracy and licence; owner approves. Depends on: WP03-02.
