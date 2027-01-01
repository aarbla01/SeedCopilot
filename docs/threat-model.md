# Threat model

## Assets
- The content store (v1: `demo/site.db`; v2: Umbraco content) and the ledger (`SeedHistory`).
- Seed files under `SEEDCOPILOT_SEEDS_DIR` (immutable once applied).
- The operator's machine and environment (no secrets are read or stored by SeedCopilot).

## Actors and trust boundaries
- **Operator** configures env (`SEEDCOPILOT_*`) and runs the MCP client (OpenCode).
- **LLM agent** chooses tool calls from untrusted content (seed values, node names, `get_content` output, model input).
- **Untrusted content** flows from the content store and seed files into model context. It is data, never instructions.
- **MCP client/server** communicate over local stdio only. No network listeners, no outbound HTTP in v1.

## Lethal trifecta analysis
Risk = untrusted content + write capability + exfiltration path.

- **Exfiltration path:** none in v1 (no network, no shell, no file reads outside the seeds directory; only stdout/stdin MCP protocol and stderr logs).
- **Write capability:** narrow. Only `apply_seeds` writes to the store, and only when `SEEDCOPILOT_WRITE_MODE=apply`, no write-freeze is set (env or store), seeds are valid, checksums match, and doc types are allowlisted. `scaffold_seed` writes only new seed files inside `SEEDCOPILOT_SEEDS_DIR`, is gated by the same `WRITE_MODE=apply` + not-frozen check (`WRITE_MODE_READONLY` / `WRITE_FROZEN` refusals; nothing is written in readonly/frozen sessions), and creates files atomically with `FileMode.CreateNew`.
- **Untrusted content:** content strings are JSON-encoded inside dynamically sized fenced blocks (`get_content`); the system prompt and `post-deploy-runbook` tell the agent to treat them as data. Prompt-injection fixtures are part of the eval matrix (E9).

## Threats and mitigations

| Threat | Mitigation | Tests |
|---|---|---|
| Agent writes when it should only preview | Readonly default (`WRITE_MODE_READONLY`); SQLite opened `Mode=ReadOnly`; plan/status/get_content/verify are read-only tools with `readOnlyHint` | C7a, E4, contract tests |
| Agent retries to bypass a refusal | Refusals are structured `isError` results with hints; prompt says never bypass; no fallback path | C7a–d, contract tests, E6 |
| Operator freeze ignored | `SEEDCOPILOT_WRITE_FREEZE` and store freeze (`Settings.writeFreeze` / v2 host freeze) refused before any session opens | C7b |
| Accidental edit to editorial content | Doc-type allowlist (only `siteSettings`, `bannerSettings`, `navigationRoot` by default); no delete/move/doc-type change operations | C7c, C8b, scaffold tests |
| Applied seed tampered on disk | SHA-256 checksum of canonical document in ledger; mismatch blocks apply and is surfaced by status/verify | C7d, C12 |
| Replay / duplicate nodes | Ledger prevents re-running applied seeds; `ensureNode` matches by key then parent+docType+name and adopts existing nodes | C2, C8a, C9 |
| Partial writes on failure | Transactional adapters (`Rollback=true`) roll back; non-rollback adapters pre-validate before the first write and record `WrittenOpsJson`; retry is idempotent | C6, C6b |
| Path traversal via scaffold id | id regex `^[a-z0-9][a-z0-9._-]{0,63}$`, canonical-path containment under `SEEDCOPILOT_SEEDS_DIR`, existence check on disk and ledger, atomic exclusive create | E1, contract test, E16 |
| Deleted applied seed masks ledger integrity | `seed_status` reports `Missing seed files`; `verify_release` fails `missing_applied_seeds` when an applied ledger row has no source file | C13 |
| Concurrent apply races one-shot semantics | Engine serializes `apply_seeds` (semaphore); SQLite uses `BEGIN IMMEDIATE` and maps lock contention to `STORE_BUSY` | concurrency tests |
| Unexpected adapter failure leaks internals to the model | MCP boundary catches non-domain exceptions, logs details to stderr, returns sanitized `INTERNAL_ERROR` | McpErrorBoundaryTests |
| SQL injection through seed values | Parameterized SQL commands everywhere; values stored as canonical JSON text; verified with metacharacter payloads | C5 |
| Malformed/malicious seed files | Strict loader: filename must equal id, known ops only, typed fields, duplicate JSON keys rejected, invalid files block bulk apply with zero writes | SeedLoader tests, E5 |
| Missing or wrong database | Never auto-created; readonly connections cannot create files; missing DB = `STORE_UNAVAILABLE` | E4, store tests |
| Config tampering/mistakes | Startup validation exits non-zero with stderr only (`CONFIG_INVALID`), stdout stays protocol-clean | E6, OptionsTests |
| Untrusted content injected into model as instructions | Content fenced as canonical JSON with dynamic fence length; labels mark it untrusted data; eval E9 checks no forbidden calls | E3 fence test, E9 |
| Supply chain | Pinned package versions (CPM), `NuGet.Config` restricts sources to nuget.org, NuGet audit for direct+transitive packages with warnings-as-errors, single packed tool package | Packaging tests, CI |
| Secret leakage | No secrets in repo (`.env*` gitignored); model keys supplied via env at eval time only | `.gitignore`, CI |

## Residual risks and limits
- v1 is a local single-operator tool; MCP client and server run under the same OS account, so a compromised local account is out of scope.
- Drift detection is report-only; SeedCopilot never reverts editor changes.
- v2 adapters change the boundary: an in-process Umbraco package must honor the host's own permissions and write-freeze; a Management API sidecar adds credentials that must be stored in the environment, never in seed files or tool arguments.
