# 04. Data and storage

## Database `mindreflections.db` (SQLite, WAL, separate from PictureMobver data)
```sql
CREATE TABLE schema_version(version INTEGER NOT NULL);
CREATE TABLE project(id TEXT PRIMARY KEY, name TEXT NOT NULL, settings_json TEXT NOT NULL, created_utc TEXT NOT NULL);
CREATE TABLE reference_set(id TEXT NOT NULL, version INTEGER NOT NULL, project_id TEXT NOT NULL REFERENCES project(id),
  name TEXT NOT NULL, frozen INTEGER NOT NULL DEFAULT 0, PRIMARY KEY(id, version));
CREATE TABLE reference_item(id TEXT NOT NULL, set_id TEXT NOT NULL, set_version INTEGER NOT NULL,
  sha256 TEXT NOT NULL, data_json TEXT NOT NULL,
  PRIMARY KEY(id, set_version), FOREIGN KEY(set_id, set_version) REFERENCES reference_set(id, version));
CREATE TABLE run(id TEXT PRIMARY KEY, project_id TEXT NOT NULL REFERENCES project(id), recipe_id TEXT NOT NULL,
  recipe_version INTEGER NOT NULL, recipe_json TEXT NOT NULL, set_id TEXT, set_version INTEGER,
  params_json TEXT NOT NULL, status TEXT NOT NULL, created_utc TEXT NOT NULL, idempotency_key TEXT UNIQUE);
CREATE TABLE stage_execution(id TEXT PRIMARY KEY, run_id TEXT NOT NULL REFERENCES run(id), node_id TEXT NOT NULL,
  status TEXT NOT NULL, attempt INTEGER NOT NULL, cache_key TEXT, seed INTEGER, qa_json TEXT,
  metrics_json TEXT, error_json TEXT, UNIQUE(run_id, node_id));
CREATE TABLE artifact(sha256 TEXT PRIMARY KEY, kind TEXT NOT NULL, rel_path TEXT NOT NULL,
  size INTEGER NOT NULL, meta_json TEXT NOT NULL, created_utc TEXT NOT NULL);
CREATE TABLE stage_artifact(stage_id TEXT NOT NULL REFERENCES stage_execution(id), sha256 TEXT NOT NULL REFERENCES artifact(sha256),
  direction TEXT NOT NULL, slot TEXT NOT NULL, ordinal INTEGER NOT NULL, PRIMARY KEY(stage_id, direction, slot, ordinal));
CREATE TABLE policy_finding(id TEXT PRIMARY KEY, subject_type TEXT NOT NULL, subject_id TEXT NOT NULL,
  rule_id TEXT NOT NULL, outcome TEXT NOT NULL, message TEXT NOT NULL, at_utc TEXT NOT NULL);
CREATE TABLE release(id TEXT PRIMARY KEY, project_id TEXT NOT NULL, asset_key TEXT NOT NULL, version INTEGER NOT NULL,
  data_json TEXT NOT NULL, UNIQUE(project_id, asset_key, version));
CREATE TABLE export_record(id TEXT PRIMARY KEY, release_id TEXT NOT NULL REFERENCES release(id),
  plan_json TEXT NOT NULL, at_utc TEXT NOT NULL);
CREATE TABLE event(sequence INTEGER PRIMARY KEY AUTOINCREMENT, data_json TEXT NOT NULL, at_utc TEXT NOT NULL);
```

## Layout
```
<MrefHome>/        default: LocalApplicationData/PictureMobver/MindReflections; configurable
  mindreflections.db  daemon.lock
  artifacts/ab/<sha256>
  projects/<projectId>/releases/<name>/v<N>/<name>.pmasset/
  models/  runtime/  logs/  tmp/
```

## Cache key
`SHA-256(stageType | CodeVersion | ordered input hashes | canonical params JSON | model file hashes | workflow hash | seed)`.
