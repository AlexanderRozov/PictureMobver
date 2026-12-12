# MindReflections: Architecture by Signatures

Declarations only, no bodies. Shared records and enums are in `03-contracts.md` and are not repeated. One top-level type per file. `ct` means `CancellationToken ct`. New types introduced here freeze together with the contracts (WP01-01).

## 0. Map
```
UI (ViewModels) ┐
CLI             ├─▶ IMrefClient ─HTTP/SSE─▶ Host endpoints ─▶ Use cases ─▶ Ports ─▶ Adapters
MCP tools       ┘                                              │
                                             Scheduler ─▶ IPipelineStage ─▶ ComfyUI | Blender | pm_native
```
Rules: front ends call only `IMrefClient`; use cases call only ports; adapters hold no business decisions.

## 1. Core (`PictureMobver.MindReflections.Core`)
```csharp
public sealed record Result<T>(T? Value, MrefError? Error) {
    public bool IsSuccess { get; }
    public static Result<T> Ok(T value);
    public static Result<T> Fail(string code, string message, bool retryable = false, string? hint = null);
}
public static class RunStateMachine   { public static bool TryTransition(RunStatus from, RunStatus to); }
public static class StageStateMachine { public static bool TryTransition(StageStatus from, StageStatus to, bool retryable, bool recovering); }
public static class CanonicalJson     { public static string Serialize(JsonElement element); }

// ports
public interface IProjectRepository {
    Task AddAsync(Project project, ct);  Task UpdateAsync(Project project, ct);
    Task<Project?> FindAsync(Guid id, ct);  Task<IReadOnlyList<Project>> ListAsync(ct);
}
public interface IReferenceRepository {
    Task SaveAsync(ReferenceSet set, ct);
    Task<ReferenceSet?> FindAsync(Guid setId, int? version, ct);
}
public interface IRunRepository {
    Task<Guid> CreateAsync(NewRun run, ct);
    Task<RunSnapshot?> FindAsync(Guid runId, ct);
    Task<IReadOnlyList<StageRow>> ListReadyAsync(int limit, ct);
    Task SetStageStatusAsync(Guid stageId, StageStatus expected, StageStatus next, ct);
    Task CommitStageAsync(Guid stageId, StageResult result, string cacheKey, ct);
    Task<int> RecoverInterruptedAsync(ct);
}
public interface IReleaseRepository {
    Task AddAsync(AssetRelease release, ct);  Task<AssetRelease?> FindAsync(Guid id, ct);
    Task<int> NextVersionAsync(Guid projectId, Guid assetKey, ct);
    Task<IReadOnlyList<AssetRelease>> ListAsync(Guid projectId, ct);
}
public interface IEventStore {
    Task<long> AppendAsync(MrefEvent e, ct);
    Task<IReadOnlyList<MrefEvent>> ReadAfterAsync(long sequence, int limit, ct);
}
public record NewRun(Guid ProjectId, Recipe Recipe, Guid? SetId, int? SetVersion, IReadOnlyDictionary<string,string> Parameters, string IdempotencyKey);
public record RunSnapshot(Guid Id, Guid ProjectId, RunStatus Status, IReadOnlyList<StageRow> Stages);
public record StageRow(Guid Id, Guid RunId, string NodeId, string StageType, StageStatus Status, int Attempt, MrefError? Error);
```

## 2. Application (`...MindReflections.Application`)
### Policy
```csharp
public sealed class PolicyService : IPolicyService {
    public PolicyService(IEnumerable<IPolicyRule> rules, ProtectedContentGuard guard);
    public Task<PolicyDecision> EvaluateAsync(PolicyContext context, ct);
}
public sealed class LicenseSourceRule : IPolicyRule { }
public sealed class ContentRatingRule : IPolicyRule { }
public sealed class RegionModelRule : IPolicyRule { }
public sealed class PlatformStoreRule : IPolicyRule { }
public sealed class RegionDistributionRule : IPolicyRule { }
public sealed class ProtectedContentGuard {                  // senior only; always enforced
    public ProtectedContentGuard(IProtectedTermList terms, IContentClassifier classifier);
    public Task<IReadOnlyList<PolicyFinding>> CheckAsync(PolicyContext context, ct);
}
public interface IProtectedTermList { bool IsAvailable { get; } bool Matches(string text); }
public sealed class NullContentClassifier : IContentClassifier { }
public sealed class AuditUseCase { public Task<IReadOnlyList<PolicyFinding>> RunAsync(Guid? projectId, ct); }
```
### References and analysis
```csharp
public sealed class ProjectService {
    public Task<Result<Project>> CreateAsync(string name, ProjectSettings settings, ct);
    public Task<Result<Project>> UpdateAsync(Guid id, ProjectSettings settings, ct);
}
public sealed class ReferenceSetService {
    public Task<Result<ReferenceSet>> CreateAsync(Guid projectId, string name, ct);
    public Task<Result<ReferenceSet>> AddFromFilesAsync(Guid setId, IReadOnlyList<string> paths, ct);
    public Task<Result<ReferenceSet>> ImportSelectionAsync(Guid setId, SelectionPackage package, string packageDirectory, ct);
    public Task<Result<ReferenceSet>> SetRoleAsync(Guid setId, Guid itemId, ReferenceRole role, double weight, ct);
    public Task<Result<ReferenceSet>> DeclareOwnershipAsync(Guid setId, IReadOnlyList<Guid> itemIds, string note, ct);
    public Task<Result<ReferenceSet>> FreezeAsync(Guid setId, ct);
    public Task<Result<ReferenceSet>> ForkAsync(Guid setId, ct);
}
public sealed class BlurDetector      { public double LaplacianVariance(string imagePath); }
public interface IImageEmbedder       { bool IsAvailable { get; } Task<float[]> EmbedAsync(string imagePath, ct); }
public sealed class ReferenceClusterer{ public IReadOnlyList<ReferenceCluster> Cluster(IReadOnlyList<(Guid Id, float[] Vector)> items, int seed); }
public interface IPaletteExtractor    { IReadOnlyList<string> Extract(IReadOnlyList<string> imagePaths, int count); }
public sealed class ReferenceSelector { public IReadOnlyList<ReferenceItem> Select(StyleBrief brief, ReferenceSet set, ReferenceRole role, int max, long seed); }
public sealed class StyleBriefBuilder { public Task<StyleBrief> BuildAsync(ReferenceSet set, long seed, ct); }
```
### Recipes and scheduling
```csharp
public sealed class RecipeLoader    { public Result<Recipe> Parse(string json); public Task<IReadOnlyList<Recipe>> LoadAllAsync(string directory, ct); }
public sealed class RecipeValidator { public IReadOnlyList<string> Validate(Recipe recipe, IReadOnlySet<string> stageTypes); }
public sealed class RunService {
    public Task<Result<Guid>> StartAsync(Guid projectId, string recipeId, Guid? setId, IReadOnlyDictionary<string,string> parameters, string idempotencyKey, ct);
    public Task<Result<bool>> CancelAsync(Guid runId, ct);
    public Task<Result<bool>> ResolveGateAsync(Guid runId, string nodeId, IReadOnlyList<string> chosenSha256, bool reject, string actor, ct);
}
public sealed class StageRegistry { public IPipelineStage Get(string stageType); public IReadOnlySet<string> Types { get; } }
public sealed class CacheKeyBuilder { public string Build(IPipelineStage stage, StageContext context, IReadOnlyList<string> modelHashes, string workflowHash); }
public sealed class GpuLease : IAsyncDisposable { public IReadOnlyList<string> ModelKeys { get; } }
public interface IResourceProbe { (int FreeVramMb, int FreeRamMb) Read(); }
public sealed class GpuArbiter      { public Task<GpuLease> AcquireAsync(ResourceRequest request, ct); }
public sealed class Scheduler       { public Task RunAsync(ct); public void Pause(); public void Resume(); }
public sealed class StageExecutor   { public Task ExecuteAsync(StageRow stage, ct); }
```
### Stages (each implements `IPipelineStage`)
```csharp
public sealed class ReferenceAnalyzeStage { }   // reference.analyze
public sealed class ImageGenerateStage { }      // image.generate
public sealed class ImageMatteStage { }         // image.matte
public sealed class MaterialMapsStage { }       // material.maps
public sealed class MeshGenerateStage { }       // mesh.generate
public sealed class MeshProcessStage { }        // mesh.process
public sealed class MeshRenderStage { }         // mesh.render
public sealed class SpriteProcessStage { }      // sprite.process
public sealed class VideoGenerateStage { }      // video.generate
public sealed class VideoFramesStage { }        // video.frames
public sealed class QaStage { }                 // qa.*
public sealed class HumanGateStage { }          // gate.human
public sealed class ReleaseBuildStage { }       // release.build
```
### Pipeline helpers
```csharp
public interface IMaterialEstimator { Task<MaterialMaps> EstimateAsync(string albedoPath, MaterialParameters p, string outDir, ct); }
public sealed class DeterministicMaterialEstimator : IMaterialEstimator { }
public record MaterialParameters(float NormalStrength, float Roughness, float RoughnessRange, float Metallic);
public record MaterialMaps(string Normal, string Height, string Roughness, string Metallic, string AmbientOcclusion);
public sealed class AtlasPacker      { public AtlasLayout Pack(IReadOnlyList<SpriteRect> sprites, int maxSize, int padding); }
public sealed class FrameRegistrar   { public RegistrationResult Register(IReadOnlyList<string> framePaths, string outDir); }
public sealed class LoopFinder       { public (int Start, int End) Find(IReadOnlyList<string> framePaths, int minLength); }
public record SpriteRect(string Id, int Width, int Height);
public record AtlasLayout(int Width, int Height, IReadOnlyDictionary<string,(int X,int Y)> Positions);
public record RegistrationResult(int Width, int Height, double PivotX, double PivotY);
```
### QA and release
```csharp
public sealed class QaRunner          { public Task<QaReport> RunAsync(QaInput input, ct); }
public sealed class ImageSizeCheck : IQaCheck { }
public sealed class SeamCheck : IQaCheck { }
public sealed class AlphaCheck : IQaCheck { }
public sealed class MeshBudgetCheck : IQaCheck { }
public sealed class ContactSheetBuilder { public Task<string> BuildAsync(IReadOnlyList<string> imagePaths, string outPath, ct); }
public sealed class PmAssetBuilder    { public Task<Result<AssetRelease>> BuildAsync(ReleaseRequest request, ct); }
public sealed class ProvenanceWriter  { public Task WriteAsync(Guid runId, string packageDir, ct); }
public sealed class AiDisclosureWriter{ public Task WriteAsync(IReadOnlyList<AssetRelease> releases, string path, ct); }
public record ReleaseRequest(Guid ProjectId, Guid RunId, Guid AssetKey, string Name, AssetKind Kind, ContentRating Rating,
    IReadOnlyDictionary<string,IReadOnlyList<ArtifactRef>> Files, string AcceptedBy);
```

## 3. Infrastructure (`...MindReflections.Infrastructure`)
```csharp
public sealed class MrefDatabaseMigrator     { public Task MigrateAsync(ct); }
public sealed class SqliteProjectRepository : IProjectRepository { }
public sealed class SqliteReferenceRepository : IReferenceRepository { }
public sealed class SqliteRunRepository : IRunRepository { }
public sealed class SqliteReleaseRepository : IReleaseRepository { }
public sealed class SqliteEventStore : IEventStore { }
public sealed class FileArtifactStore : IArtifactStore { }
public sealed class NvmlResourceProbe : IResourceProbe { }
public sealed class OnnxImageEmbedder : IImageEmbedder { }
public sealed class SkiaPaletteExtractor : IPaletteExtractor { }
public sealed class ModelCatalog : IModelCatalog { }
public sealed class ComfyProcessHost   { public Task EnsureStartedAsync(ct); public Task StopAsync(ct); }
public sealed class WorkflowLibrary    { public WorkflowDefinition Get(string id); public Result<JsonDocument> Bind(string id, IReadOnlyDictionary<string,JsonElement> values); }
public sealed class ComfyInferenceBackend : IInferenceBackend { }
public sealed class FakeInferenceBackend : IInferenceBackend { }          // tests
public sealed class BlenderRunner      { public Task<Result<BlenderResult>> RunAsync(string script, string jobJson, string workDir, ct); }
public sealed class FfmpegRunner       { public Task ExtractAsync(string video, string outDir, int fps, ct); public Task EncodeAsync(string frameDir, string outFile, int fps, ct); }
public static partial class PmNative   { /* [LibraryImport] mirrors section 7 */ }
public record WorkflowDefinition(string Id, IReadOnlyList<string> ModelKeys, int MaxReferences, string Hash);
public record BlenderResult(IReadOnlyList<string> Files, IReadOnlyDictionary<string,double> Stats);

// integration types (inbox, importer, SourceHost, mappers): see 06-integration.md
```

## 4. Host, client, contracts
```csharp
public static class HealthEndpoints    { public static void Map(IEndpointRouteBuilder app); }
public static class ProjectEndpoints   { public static void Map(IEndpointRouteBuilder app); }
public static class ReferenceEndpoints { public static void Map(IEndpointRouteBuilder app); }
public static class RunEndpoints       { public static void Map(IEndpointRouteBuilder app); }
public static class ReleaseEndpoints   { public static void Map(IEndpointRouteBuilder app); }
public static class EventStreamEndpoint{ public static void Map(IEndpointRouteBuilder app); }
public sealed class TokenAuthMiddleware{ public Task InvokeAsync(HttpContext context); }
public sealed class DaemonLock : IDisposable { public static DaemonLock? TryAcquire(string home); }

public interface IMrefClient {
    Task<BackendHealth> GetHealthAsync(ct);
    Task<Result<Project>> CreateProjectAsync(string name, ProjectSettings settings, ct);
    Task<IReadOnlyList<Project>> ListProjectsAsync(ct);
    Task<Result<ReferenceSet>> CreateSetAsync(Guid projectId, string name, ct);
    Task<Result<ReferenceSet>> AddFilesAsync(Guid setId, IReadOnlyList<string> paths, ct);
    Task<Result<ReferenceSet>> FreezeSetAsync(Guid setId, ct);
    Task<Result<Guid>> StartRunAsync(StartRunRequest request, ct);
    Task<RunSnapshot?> GetRunAsync(Guid runId, ct);
    Task<Result<bool>> CancelRunAsync(Guid runId, ct);
    Task<Result<bool>> ResolveGateAsync(Guid runId, string nodeId, GateDecision decision, ct);
    Task<Result<ExportPlan>> PlanExportAsync(Guid releaseId, ExportOptions options, ct);
    Task<Result<ExportRecord>> ApplyExportAsync(Guid planId, ct);
    IAsyncEnumerable<MrefEvent> WatchAsync(long afterSequence, ct);
}
public sealed class MrefClient : IMrefClient { }
public sealed class DaemonLauncher { public Task<Uri> EnsureRunningAsync(ct); }
public record StartRunRequest(Guid ProjectId, string RecipeId, Guid? SetId, IReadOnlyDictionary<string,string> Parameters, string IdempotencyKey);
public record GateDecision(IReadOnlyList<string> ChosenSha256, bool Reject, string Actor);
```

## 5. Exporters
```csharp
public sealed class ExportLockFile   { public static Task<ExportLockFile> LoadAsync(string root, ct); public string Classify(string path, string newSha256); public Task SaveAsync(ct); }
public sealed class SafePath         { public static Result<string> Combine(string root, string relative); }
public sealed class GltfExporter : IEngineExporter { }
public sealed class UnityExporter : IEngineExporter { }
public sealed class UnrealExporter : IEngineExporter { }
public sealed class PmAssetReader    { public PmAsset Read(string packageDir); }           // engine SDK
// Unity package (C#)
public sealed class PmAssetImporter  { public static void ImportInbox(); }
public sealed class MaterialFactory  { public static Material Create(PmMaterial source, string folder); }
public sealed class PrefabFactory    { public static GameObject Create(PmMesh source, string folder); }
```
Unreal (Python): `import_package(path: str) -> ImportReport`, `create_material_instance(spec: dict, folder: str)`, `import_mesh(spec: dict, folder: str)`.

## 6. CLI, MCP and embedded PictureMobver UI
```csharp
public sealed class CommandRouter   { public Task<int> RunAsync(string[] args, ct); }
public sealed class ProjectCommands { }  public sealed class RunCommands { }  public sealed class ExportCommands { }
public sealed class ReadTools     { /* system_status, project_list, recipe_list, gallery_search, run_status, artifact_preview, qa_report, export_plan */ }
public sealed class GenerateTools { /* project_create, refset_create, refset_add, refset_analyze, run_start, run_cancel */ }
public sealed class FullTools     { /* gate_resolve, export_apply */ }
public sealed class ToolGate      { public Result<bool> Authorize(string tool, McpMode mode); }
public enum McpMode { ReadOnly, Generate, Full }

public sealed class ProjectsViewModel       { public Task LoadAsync(ct); public Task CreateAsync(ct); }
public sealed class ReferenceBoardViewModel { public Task AddFilesAsync(IReadOnlyList<string> paths, ct); public Task FreezeAsync(ct); }
public sealed class GenerateViewModel       { public Task StartAsync(ct); }
public sealed class QueueViewModel          { public Task WatchAsync(ct); public Task CancelAsync(Guid runId, ct); }
public sealed class ReviewViewModel         { public Task AcceptAsync(ct); public Task RejectAsync(ct); }
public sealed class ReleasesViewModel       { public Task PlanAsync(ct); public Task ApplyAsync(ct); }
public sealed class SetupViewModel          { public Task RunDoctorAsync(ct); }
```

## 7. Native (`pm_native.h`)
```c
uint32_t  pm_abi_version(void);
pm_status pm_seam_score(pm_image_view img, float* out_h, float* out_v);
pm_status pm_normal_from_height(pm_image_view h, float strength, int32_t wrap, uint8_t* out_rgb);
pm_status pm_ao_from_height(pm_image_view h, int32_t radius, int32_t wrap, uint8_t* out_gray);
pm_status pm_pack_orm(pm_image_view ao, pm_image_view rough, pm_image_view metal, uint8_t* out_rgb);
pm_status pm_alpha_bleed(uint8_t* rgba, int32_t w, int32_t h, int32_t radius);
pm_status pm_palette_oklab(pm_image_view img, int32_t count, uint8_t* out_rgb);
```

## 8. Python
```python
# mref_setup
def doctor() -> list[Check]: ...
def install(home: Path) -> None: ...
def plan_models(preset: str) -> list[ModelFile]: ...
def pull_models(files: list[ModelFile]) -> None: ...
def bench(profile: str) -> BenchReport: ...
# mref_blender
def load_job(path: Path) -> MeshJob: ...
def clean_mesh(obj) -> None: ...
def decimate(obj, target_triangles: int) -> None: ...
def unwrap_and_bake(high, low, size: int) -> dict[str, Path]: ...
def make_lods(obj, ratios: list[float]) -> list: ...
def export_result(job: MeshJob, objs: list) -> None: ...
```
