# 03. Shared contracts (frozen after WP01-01)

Namespace `PictureMobver.MindReflections.Core`.

## Enums
```csharp
enum LicenseClass { Unknown, Open, Attribution, ShareAlike, Restricted, Own }
enum ContentRating { Unrated, General, Suggestive, Explicit }
enum ReferenceRole { Subject, Style, Material, Shape, Palette, Motion }
enum AssetKind { Material, Mesh, Sprite, SpriteAnimation, Video }
enum RunStatus { Queued, Running, WaitingForHuman, Succeeded, Failed, Cancelled }
enum StageStatus { Queued, Admitted, Running, WaitingForHuman, Succeeded, Skipped, Failed, Cancelled }
enum PolicyMode { Off, Warn, Enforce }
enum PolicyOutcome { Allow, Warn, Block }
enum Severity { Info, Warning, Error }
```

## References
```csharp
record ReferenceItem(Guid Id, Guid SetId, string Sha256, ReferenceRole Role,
    double Weight, LicenseClass License, string? LicenseUrl, string? Author, string? SourcePageUrl,
    string? SourceId, ContentRating Rating, IReadOnlyList<string> SourceTags,
    bool? DepictsRealPerson, DateTimeOffset AcquiredAtUtc);
record ReferenceSet(Guid Id, Guid ProjectId, string Name, int Version, bool Frozen,
    IReadOnlyList<ReferenceItem> Items);
record StyleBrief(Guid SetId, int SetVersion, IReadOnlyList<string> PaletteHex,
    IReadOnlyList<ReferenceCluster> Clusters, string StylePrompt, IReadOnlyList<string> Warnings);
record ReferenceCluster(int Index, IReadOnlyList<Guid> ItemIds, Guid RepresentativeId);
```

## Project and policy
```csharp
record Project(Guid Id, string Name, ProjectSettings Settings, DateTimeOffset CreatedAtUtc);
record ProjectSettings(ContentRating MaxRating, string? DeveloperRegion,
    IReadOnlyList<string> DistributionRegions, IReadOnlyList<string> StorePlatforms,
    PolicySettings Policy, IReadOnlyList<EngineTarget> Targets, AssetBudgets Budgets);
record PolicySettings(PolicyMode License, PolicyMode Content, PolicyMode Region, PolicyMode Platform);
record EngineTarget(string TargetId, string RootPath);
record AssetBudgets(int PropTriangles, int TextureSize);
record PolicyFinding(string RuleId, PolicyOutcome Outcome, string Message, string? SubjectId);
record PolicyDecision(PolicyOutcome Outcome, IReadOnlyList<PolicyFinding> Findings);
```
`PolicySettings` deliberately has no member for protected rules.
Defaults: License `Warn`, Content `Off`, Region `Warn`, Platform `Warn`, `MaxRating = Explicit`.

## Artifacts
```csharp
record ArtifactRef(string Sha256, string Kind, long Size, IReadOnlyDictionary<string,string> Meta);
interface IArtifactStore {
  Task<ArtifactRef> PutAsync(Stream content, string kind, IReadOnlyDictionary<string,string> meta, CancellationToken ct);
  Task<Stream> OpenReadAsync(string sha256, CancellationToken ct);
  Task<string> MaterializeAsync(string sha256, string directory, string fileName, CancellationToken ct);
  Task<int> CollectGarbageAsync(bool dryRun, CancellationToken ct);
}
```

## Recipes and execution
```csharp
record Recipe(string Id, int Version, IReadOnlyList<RecipeParameter> Parameters, IReadOnlyList<RecipeNode> Nodes);
record RecipeParameter(string Name, string Type, bool Required, string? Default);
record RecipeNode(string Id, string Type, IReadOnlyList<string> After,
    IReadOnlyDictionary<string,JsonElement> Params);
record ResourceRequest(int VramMb, int RamMb, bool ExclusiveGpu, IReadOnlyList<string> ModelKeys);
record StageContext(Guid RunId, Guid StageId, Project Project, RecipeNode Node, long Seed,
    IReadOnlyDictionary<string,IReadOnlyList<ArtifactRef>> Inputs, string WorkDirectory, StyleBrief? Brief);
record StageResult(IReadOnlyDictionary<string,IReadOnlyList<ArtifactRef>> Outputs,
    QaReport? Qa, IReadOnlyList<string> Degradations, MrefError? Error);
record StageProgress(double? Fraction, string Message);
interface IPipelineStage {
  string StageType { get; }  int CodeVersion { get; }
  ResourceRequest Estimate(StageContext context);
  Task<StageResult> ExecuteAsync(StageContext context, IProgress<StageProgress> progress, CancellationToken ct);
}
```

## Inference
```csharp
record WorkflowRequest(string WorkflowId, IReadOnlyDictionary<string,JsonElement> Bindings,
    IReadOnlyDictionary<string,ArtifactRef> InputFiles, IReadOnlyList<string> ModelKeys);
record InferenceTicket(string Id);
record InferenceEvent(string Type, double? Fraction, string? Message, IReadOnlyList<string> OutputPaths);
record BackendHealth(bool Ready, string Version, int FreeVramMb, int FreeRamMb, IReadOnlyList<string> Problems);
interface IInferenceBackend {
  Task<BackendHealth> CheckAsync(CancellationToken ct);
  Task<InferenceTicket> SubmitAsync(WorkflowRequest request, CancellationToken ct);
  IAsyncEnumerable<InferenceEvent> WatchAsync(InferenceTicket ticket, CancellationToken ct);
  Task CancelAsync(InferenceTicket ticket, CancellationToken ct);
  Task UnloadAsync(CancellationToken ct);
}
```

## QA, release, export
```csharp
record QaCheck(string Id, Severity Severity, bool Passed, double? Value, double? Threshold, string Message);
record QaReport(IReadOnlyList<QaCheck> Checks) { bool Passed => Checks.All(c => c.Passed || c.Severity != Severity.Error); }
record AssetRelease(Guid Id, Guid ProjectId, Guid AssetKey, int Version, string Name, AssetKind Kind,
    ContentRating Rating, string PackagePath, DateTimeOffset AcceptedAtUtc, string AcceptedBy);
record ExportOptions(string TargetId, string RootPath, bool Overwrite);
record ExportFileChange(string RelativePath, string Action, string Sha256);   // add | update | conflict
record ExportPlan(Guid PlanId, Guid ReleaseId, ExportOptions Options,
    IReadOnlyList<ExportFileChange> Changes, PolicyDecision Policy);
record ExportRecord(Guid Id, Guid PlanId, DateTimeOffset AtUtc, int FilesWritten);
interface IEngineExporter {
  string TargetId { get; }
  Task<ExportPlan> PlanAsync(AssetRelease release, ExportOptions options, CancellationToken ct);
  Task<ExportRecord> ApplyAsync(ExportPlan plan, CancellationToken ct);
}
```

## Events and errors
```csharp
record MrefEvent(long Sequence, string Type, Guid? RunId, Guid? StageId, string PayloadJson, DateTimeOffset AtUtc);
record MrefError(string Code, string Message, bool Retryable, string? Hint);
```
Event types: `run.changed`, `stage.changed`, `stage.progress`, `gate.opened`, `release.created`, `system.gpu`.

| Code | Meaning |
|---|---|
| `VALIDATION_FAILED` | bad input |
| `NOT_FOUND` | unknown id |
| `CONFLICT` | state or idempotency conflict |
| `POLICY_BLOCKED` | an enforced or protected rule blocked the action |
| `MODEL_MISSING` | required model not installed |
| `BACKEND_UNAVAILABLE` | ComfyUI, Blender or native library not usable |
| `OUT_OF_MEMORY` | ladder exhausted |
| `QA_FAILED` | error-severity check failed |
| `EXPORT_CONFLICT` | target file changed outside MindReflections |
| `CANCELLED` | cancelled by user or agent |

## Shared descriptors
```csharp
enum PolicyCategory { License, Content, Region, Platform }
record ModelDescriptor(string Key, string Task, string License, string? UsagePolicyUrl,
    bool? CommercialUse, IReadOnlyList<string> TerritoryExclusions, int MinVramMb, bool Installed);
interface IModelCatalog { Task<IReadOnlyList<ModelDescriptor>> ListAsync(CancellationToken ct); }
```
Policy service types (`PolicyContext`, `IPolicyRule`, `IContentClassifier`) are specified in `modules/M03-policy.md`; `IQaCheck` and `QaInput` in `modules/M14-qa.md`. They live in Core and freeze with this file.
