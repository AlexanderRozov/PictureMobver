# 02. Conventions

## C#
`net10.0`, nullable and implicit usings as in `Directory.Build.props`. Records for data, constructor injection, explicit DI registrations. `CancellationToken` on every async I/O method. No `async void` outside UI event handlers. JSON only through source-generated `JsonSerializerContext`. P/Invoke only via `[LibraryImport]`.
Listings in these documents are condensed; in code, split them into one type per file.

## Errors
Expected failures are `MrefError(Code, Message, Retryable, Hint)`; exceptions are for bugs and I/O surprises. Codes are stable `UPPER_SNAKE` strings listed in `03-contracts.md`.

## Time, ids, paths
UTC `DateTimeOffset`, ISO 8601. Ids are UUIDv7 (`Guid.CreateVersion7`). Paths in the database and manifests are relative with `/`. Every external path is canonicalised and checked to stay inside a registered root; symlinks and junctions escaping the root are rejected.

## Files
Write to `tmp/`, flush, then atomic move. Never modify an artifact.

## Logging
JSON-lines logging in the same format as PictureMobver. Fields: `runId`, `stageId`, `module`, `durationMs`, `peakVramMb`, `peakRamMb`. No tokens, API keys or prompt text above Debug level. No outbound telemetry.

## Tests
xUnit (same versions as existing test projects). Categories: default (no GPU, no network), `Trait("Category","Gpu")`, `Live`, `Engine`. Fakes live next to tests. Time and randomness are injected.

## Python
3.12, `uv` with a committed lock file, `ruff`, `pytest`. Workers take `--job job.json`, write `result.json`, exit non-zero on failure, keep no state.

## C++
C++20, CMake presets for win-x64 and linux-x64, C ABI only, no exceptions across the boundary, caller allocates output buffers.
