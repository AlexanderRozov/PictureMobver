# MindReflections: Task Cards for New Developers

## How to take a task
1. Read `AGENTS.md` and only the signature section named on the card.
2. Check that every card in **After** is merged.
3. Write the listed tests first; they fail; then implement.
4. Do not change a signature. If it looks wrong, ask the architect.
5. Open a PR with the handoff report from `AGENTS.md`.

Stuck for more than half a day: ask, and show what you tried.

**Level:** J = newcomer, M = some experience with this codebase, S = senior or architect (newcomers do not take these).
**Before any J card starts:** the senior cards T01 and T02 must be merged.

Integration cards IT01–IT06 are in `06-integration.md`.

## Board
| Wave | Cards that can run in parallel |
|---|---|
| 0 | T01 (S) |
| 1 | T02 (S), T03 (J), T12 (J), T14 (J), T17 (J), T21 (M), T24 (J), T32 (M), T34 (J), T38 (J) |
| 2 | T04 (J), T05 (J), T06 (M), T07 (M), T08 (M), T13 (M), T22 (J) |
| 3 | T09 (S), T10 (J), T15 (S), T18 (S), T23 (J), T25 (M) |
| 4 | T11 (J), T16 (J), T19 (J), T20 (M), T26 (J), T28 (M), T37 (M) |
| 5 | T27 (M), T29 (J), T30 (J), T33 (M), T35 (M) |
| 6 | T31 (J), T36 (M), T39 (J) |
| 7 | T40 (J) |

## Cards

### T01 [S] Skeleton and frozen contracts
- **Signatures:** section 0-4. **After:** -
- **Implement:** all projects, records, enums, ports
- **Steps:** create projects; add to sln and CI; architecture test
- **Tests:** Core_HasNoForbiddenReferences
- **Watch out:** every later card depends on these names

### T02 [S] Result and state machines
- **Signatures:** section 1. **After:** T01
- **Implement:** Result<T>, RunStateMachine, StageStateMachine, CanonicalJson
- **Steps:** transition table from M01
- **Tests:** Stage_AllPairs_MatchTable; CanonicalJson_KeyOrderIsStable
- **Watch out:** use invariant culture for numbers

### T03 [J] Database migrator
- **Signatures:** section 3. **After:** T01
- **Implement:** MrefDatabaseMigrator
- **Steps:** SQL from 04-data.md; version table; backup before upgrade
- **Tests:** Migrate_EmptyDb_CreatesAll; Migrate_Twice_IsNoOp
- **Watch out:** never edit a released migration

### T04 [J] Project and release repositories
- **Signatures:** section 3. **After:** T03
- **Implement:** SqliteProjectRepository, SqliteReleaseRepository
- **Steps:** parameterised SQL; settings as JSON
- **Tests:** Project_RoundTrip; NextVersion_Increments
- **Watch out:** no string concatenation in SQL

### T05 [J] Reference repository and event store
- **Signatures:** section 3. **After:** T03
- **Implement:** SqliteReferenceRepository, SqliteEventStore
- **Steps:** versioned sets; monotonic sequence
- **Tests:** Set_KeepsOldVersions; ReadAfter_ReturnsOnlyNewer
- **Watch out:** frozen versions are never updated

### T06 [M] Run repository
- **Signatures:** section 3. **After:** T03
- **Implement:** SqliteRunRepository
- **Steps:** compare-and-set status; one transaction on commit; recovery
- **Tests:** SetStatus_WrongExpected_Fails; Recover_RequeuesRunning
- **Watch out:** status and outputs commit together

### T07 [M] Artifact store
- **Signatures:** section 3. **After:** T03
- **Implement:** FileArtifactStore
- **Steps:** hash while writing to tmp; atomic move; GC dry run
- **Tests:** Put_SameContent_OneFile; Put_Interrupted_NothingVisible
- **Watch out:** never overwrite an artifact

### T08 [M] Policy service and configurable rules
- **Signatures:** section 2. **After:** T02
- **Implement:** PolicyService, LicenseSourceRule, ContentRatingRule, RegionModelRule, PlatformStoreRule, RegionDistributionRule, NullContentClassifier
- **Steps:** Off skips, Warn records, Enforce blocks; data from policy/
- **Tests:** each rule in three modes
- **Watch out:** the guard is called even when every mode is Off

### T09 [S] Protected content guard
- **Signatures:** section 2. **After:** T08
- **Implement:** ProtectedContentGuard, IProtectedTermList, AuditUseCase
- **Steps:** M03 Part B; fail closed; human review
- **Tests:** Explicit_WithoutClassifier_Blocked; Settings_CannotDisableGuard
- **Watch out:** tests use synthetic markers only

### T10 [J] Project and reference set services
- **Signatures:** section 2. **After:** T04,T05,T08
- **Implement:** ProjectService, ReferenceSetService
- **Steps:** validate, call policy, save
- **Tests:** Freeze_ThenAdd_ReturnsConflict; Add_Duplicate_Rejected
- **Watch out:** return Result, do not throw for expected errors

### T11 [J] Gallery providers (PictureMobver solution, after IT01)
- **Signatures:** existing `IGallerySourceProvider`; 06-integration.md. **After:** T10
- **Implement:** OpenverseSourceProvider, WikimediaSourceProvider, PolyHavenSourceProvider
- **Steps:** read official API docs; map licence; register
- **Tests:** parser tests on saved fixtures
- **Watch out:** missing licence means Unknown, never guess

### T12 [J] Blur and clustering
- **Signatures:** section 2. **After:** T01
- **Implement:** BlurDetector, ReferenceClusterer
- **Steps:** Laplacian variance; seeded k-means
- **Tests:** Sharp_ScoresHigherThanBlurred; Cluster_SameSeed_SameResult
- **Watch out:** no global Random

### T13 [M] Embeddings, palette, brief
- **Signatures:** section 2,3. **After:** T12
- **Implement:** OnnxImageEmbedder, SkiaPaletteExtractor, StyleBriefBuilder, ReferenceSelector
- **Steps:** cache by hash; fallback without model
- **Tests:** Brief_IsDeterministic; NoModel_WarnsOneCluster
- **Watch out:** dispose native objects

### T14 [J] Recipe loader and validator
- **Signatures:** section 2. **After:** T01
- **Implement:** RecipeLoader, RecipeValidator
- **Steps:** parse; schema; cycle detection
- **Tests:** Cycle_Rejected; UnknownStage_Rejected
- **Watch out:** no expression language

### T15 [S] Scheduler and GPU arbiter
- **Signatures:** section 2. **After:** T06,T07,T14
- **Implement:** RunService, Scheduler, StageExecutor, StageRegistry, GpuArbiter, GpuLease, CacheKeyBuilder
- **Steps:** M06
- **Tests:** TwoGpuStages_NeverOverlap; Restart_Resumes
- **Watch out:** one GPU lease at a time

### T16 [J] Resource probe
- **Signatures:** section 3. **After:** T15
- **Implement:** NvmlResourceProbe
- **Steps:** read free VRAM and RAM; fake for tests
- **Tests:** Probe_NoGpu_ReturnsZeroNotThrow
- **Watch out:** values are in MB

### T17 [J] Fake inference backend
- **Signatures:** section 3. **After:** T01
- **Implement:** FakeInferenceBackend
- **Steps:** scripted progress, failure, cancel
- **Tests:** Fake_EmitsProgressThenFiles
- **Watch out:** used by everyone, keep it simple

### T18 [S] ComfyUI backend
- **Signatures:** section 3. **After:** T07,T17,T38
- **Implement:** ComfyProcessHost, WorkflowLibrary, ComfyInferenceBackend
- **Steps:** M07; record fixtures from pinned version
- **Tests:** UndeclaredBinding_Rejected; ProcessDeath_Retryable
- **Watch out:** never accept raw workflows

### T19 [J] Simple stages
- **Signatures:** section 2. **After:** T15,T13,T24,T25
- **Implement:** ReferenceAnalyzeStage, HumanGateStage, QaStage, ReleaseBuildStage
- **Steps:** thin wrappers over services
- **Tests:** one test per stage with fakes
- **Watch out:** no logic duplicated from services

### T20 [M] Image stages
- **Signatures:** section 2. **After:** T18,T13
- **Implement:** ImageGenerateStage, ImageMatteStage
- **Steps:** bind workflow; store outputs
- **Tests:** Generate_UsesSeed; Matte_ProducesAlpha
- **Watch out:** report degradations

### T21 [M] Native image functions
- **Signatures:** section 7. **After:** T01
- **Implement:** pm_native section 7
- **Steps:** C ABI; validate sizes; golden images
- **Tests:** Flat_Height_Gives_128_128_255
- **Watch out:** no exceptions across the boundary

### T22 [J] C# bindings
- **Signatures:** section 3. **After:** T21
- **Implement:** PmNative
- **Steps:** LibraryImport; ABI version check
- **Tests:** Abi_Mismatch_Unavailable
- **Watch out:** pin buffers correctly

### T23 [J] Material estimator and stage
- **Signatures:** section 2. **After:** T22
- **Implement:** IMaterialEstimator, DeterministicMaterialEstimator, MaterialMapsStage
- **Steps:** height, normal, AO, constants
- **Tests:** Maps_HaveInputSize; Maps_AreTileable
- **Watch out:** wrap around at edges

### T24 [J] QA runner and checks
- **Signatures:** section 2. **After:** T01
- **Implement:** QaRunner, ImageSizeCheck, SeamCheck, AlphaCheck, ContactSheetBuilder
- **Steps:** run all; a crashed check is an Error
- **Tests:** ThrowingCheck_DoesNotStopRunner
- **Watch out:** thresholds come from policy/qa.json

### T25 [M] PMAsset builder
- **Signatures:** section 2. **After:** T07,T08,T24
- **Implement:** PmAssetBuilder, ProvenanceWriter, AiDisclosureWriter
- **Steps:** build in tmp; validate schema; atomic move
- **Tests:** Golden_Material_Manifest; Tampered_File_Fails
- **Watch out:** no absolute paths in output

### T26 [J] Safe path, lock file, glTF export
- **Signatures:** section 5. **After:** T25
- **Implement:** SafePath, ExportLockFile, GltfExporter
- **Steps:** plan writes nothing; then apply
- **Tests:** Traversal_Rejected; Plan_WritesNothing
- **Watch out:** check symlinks too

### T27 [M] Unity exporter and importer
- **Signatures:** section 5. **After:** T26
- **Implement:** UnityExporter, PmAssetImporter, MaterialFactory, PrefabFactory
- **Steps:** materials first, prefabs with T33
- **Tests:** engine checklist from M16
- **Watch out:** GUIDs must survive update

### T28 [M] Daemon core
- **Signatures:** section 4. **After:** T06,T15
- **Implement:** DaemonLock, TokenAuthMiddleware, HealthEndpoints, RunEndpoints, EventStreamEndpoint
- **Steps:** loopback; token; SSE resume
- **Tests:** WrongToken_401; SecondStart_Attaches
- **Watch out:** validate Host and Origin

### T29 [J] Remaining endpoints
- **Signatures:** section 4. **After:** T28,T10,T25,T26
- **Implement:** ProjectEndpoints, ReferenceEndpoints, ReleaseEndpoints
- **Steps:** DTO to service, Result to status code
- **Tests:** one integration test per route
- **Watch out:** endpoints contain no logic

### T30 [J] Client
- **Signatures:** section 4. **After:** T28
- **Implement:** IMrefClient, MrefClient, DaemonLauncher
- **Steps:** typed calls; reconnect; AOT safe
- **Tests:** Reconnect_ReReadsState
- **Watch out:** source-generated JSON only

### T31 [J] CLI
- **Signatures:** section 6. **After:** T30
- **Implement:** CommandRouter, ProjectCommands, RunCommands, ExportCommands
- **Steps:** parse, call client, exit codes
- **Tests:** E2E_FakeBackend_Script
- **Watch out:** progress goes to stderr

### T32 [M] Blender runner and worker
- **Signatures:** section 3. **After:** T01
- **Implement:** BlenderRunner, mref_blender functions
- **Steps:** job.json in, result.json out
- **Tests:** Worker_TestMesh_WithinBudget
- **Watch out:** no state between runs

### T33 [M] Mesh stages
- **Signatures:** section 2. **After:** T32,T20
- **Implement:** MeshGenerateStage, MeshProcessStage, MeshRenderStage, MeshBudgetCheck
- **Steps:** M11
- **Tests:** Budget_Exceeded_IsError
- **Watch out:** height in metres is an input

### T34 [J] Atlas, registration, loop
- **Signatures:** section 2. **After:** T01
- **Implement:** AtlasPacker, FrameRegistrar, LoopFinder
- **Steps:** MaxRects; common bbox; frame difference
- **Tests:** Atlas_NoOverlap; Loop_FindsKnownCycle
- **Watch out:** deterministic order

### T35 [M] Sprite and video stages
- **Signatures:** section 2,3. **After:** T34,T20
- **Implement:** SpriteProcessStage, VideoGenerateStage, VideoFramesStage, FfmpegRunner
- **Steps:** M12 and M13
- **Tests:** Frames_RoundTrip_Count
- **Watch out:** pass ffmpeg arguments as a list

### T36 [M] MCP server
- **Signatures:** section 6. **After:** T30
- **Implement:** ToolGate, ReadTools, GenerateTools, FullTools
- **Steps:** M21
- **Tests:** ReadOnly_CannotStartRun; Agent_CannotApproveExplicit
- **Watch out:** gallery text is untrusted data

### T37 [M] Unreal and engine SDK
- **Signatures:** section 5. **After:** T25
- **Implement:** UnrealExporter, PmAssetReader, Unreal Python functions
- **Steps:** M17 and M18
- **Tests:** Cube_1m_Is_100_Units
- **Watch out:** flip normal green exactly once

### T38 [J] Setup and model catalogue
- **Signatures:** section 8. **After:** T01
- **Implement:** mref_setup functions, ModelCatalog
- **Steps:** doctor first, then install, then models
- **Tests:** Corrupt_File_Refetched
- **Watch out:** never invent URLs or hashes

### T39 [J] UI: projects, board, generate
- **Signatures:** section 6. **After:** T30
- **Implement:** ProjectsViewModel, ReferenceBoardViewModel, GenerateViewModel
- **Steps:** views plus view models with fake client
- **Tests:** ViewModel_DaemonDown_ShowsState
- **Watch out:** strings go to resx, both languages

### T40 [J] UI: queue, review, releases, setup
- **Signatures:** section 6. **After:** T39
- **Implement:** QueueViewModel, ReviewViewModel, ReleasesViewModel, SetupViewModel
- **Steps:** same pattern as T39
- **Tests:** Cancel_CallsClientOnce
- **Watch out:** virtualise long lists
