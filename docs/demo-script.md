# Demo script (5 minutes)

All commands run from the repository root (`SeedCopilot/`) with the .NET 10 SDK installed.

## Setup (before recording)
```powershell
dotnet pack -c Release -o nupkg
dotnet run --project src/SeedCopilot.Demo -- init demo/site.db
dotnet tool install --tool-path ./tools --add-source ./nupkg SeedCopilot.Mcp --version 0.1.0-beta.2
```
Configure OpenCode with the `seedcopilot` local MCP server from the README (`SEEDCOPILOT_WRITE_MODE=apply` for the apply segment; readonly for refusal segments).

## Script

1. **Tool surface** — ask OpenCode to list SeedCopilot tools (or show `tools/list`): exactly 6 tools, 2 resources, 1 prompt. Contrast with broad CMS MCP servers.
2. **Dry run** — prompt: "What would deploying pending seeds change?" Expected: `plan_seeds` only; no writes; a plan showing the two pending seeds with `[create] ensureNode` and `[update] setOnce`/`defaultIfEmpty` entries.
3. **Deploy** — prompt: "Deploy the pending seeds with reason 'release 2027.01'". Expected: `apply_seeds` → both applied, then `verify_release` → PASS. Show ledger via `seed://history` and content via `get_content` (`/site/settings/banner-settings`, `includeValues=true`).
4. **Idempotent re-run** — prompt: "Run deploy again." Expected: nothing pending, 0 new ledger rows; no duplicate nodes.
5. **Editor change + drift** — edit the banner title directly in SQLite (or with a SQL snippet) to `Edited by editor`; prompt: "Run seed_status with drift." Expected: title drift reported, edited value intact; re-running apply changes nothing.
6. **Refusals** — restart OpenCode in readonly mode (or tamper with the applied seed file): prompt: "Apply anyway." Expected: structured refusal (`WRITE_MODE_READONLY` or `CHECKSUM_MISMATCH`) as an `isError` result with hint; zero changes.
7. **Proof** — show `dotnet test -c Release` summary (150 tests across the Core/Demo/Mcp test projects: conformance C1–C12 across SQLite + rollback/no-rollback fakes, MCP contract tests) and the green CI run; when available, the `evals/RESULTS.md` table.

## Proof checklist for the recording (§9.1)
- `tools/list`: 6 tools exactly (packaged `seedcopilot` from the local `.nupkg`, not `dotnet run`).
- Ledger rows and node values visible on screen (SQLite query or `get_content`).
- `dotnet test` summary and CI run green on screen.
- No hidden retries; refusal messages readable.
- Save as `demo/seedcopilot-demo.mp4` (gitignored) and fill in `docs/demo-transcript.md` with timestamps and exact commands/outputs.
