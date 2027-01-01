# SeedCopilot

One-shot, ledger-tracked content migrations ("content seeds") exposed as a .NET 10 MCP server and dotnet tool.

Deploy structural/settings content once per release without overwriting later editor changes. Applied seeds are frozen by checksum in a ledger, writes are read-only by default, and every write path is guarded and evaluated.

## Status

- **Phase 0–2 complete:** Core engine + adapter contract, SQLite reference adapter + demo seeder, stdio MCP server with exactly 6 tools / 2 resources / 1 prompt, 137 tests green across three test projects in CI.
- **Phase 3 evals pending:** needs two model API keys (`EVAL_MODEL_A`, `EVAL_MODEL_B`).
- **Phase 4 pending:** docs, eval results table, and a screen recording showing OpenCode + proof results (see [PLAN.md](PLAN.md) §9.1).
- **Not published:** `SeedCopilot.Mcp` is not on NuGet yet; `.mcp/server.json` advertises the planned package. Install from the local `nupkg/` produced by `dotnet pack`.
- **Repo visibility:** private for now (see [PLAN.md](PLAN.md) §2).
- **v2 path:** a `SeedCopilot.Umbraco` adapter implementing the same Core contracts for Umbraco 17 (out of scope for v1).

## Quickstart (.NET 10 SDK required)

```powershell
dotnet test -c Release
dotnet pack -c Release -o nupkg
dotnet run --project src/SeedCopilot.Demo -- init demo/site.db
dotnet tool install --tool-path ./tools --add-source ./nupkg SeedCopilot.Mcp --version 0.1.0-beta
./tools/seedcopilot   # starts the stdio MCP server (logs to stderr)
```

The demo database (`demo/site.db`) and sample seeds (`content-seeds/`) are deterministic; both are safe to delete and regenerate. In readonly mode (the default) a missing database is reported as `STORE_UNAVAILABLE` and never auto-created.

## OpenCode configuration

Verified against OpenCode v2.7.0 (schema `https://opencode.ai/config.json`). Add to `opencode.json` in this repository (use `./tools/seedcopilot.exe` on Windows):

```json
{
  "$schema": "https://opencode.ai/config.json",
  "mcp": {
    "servers": {
      "seedcopilot": {
        "type": "local",
        "command": ["./tools/seedcopilot"],
        "cwd": ".",
        "environment": {
          "SEEDCOPILOT_DB": "./demo/site.db",
          "SEEDCOPILOT_SEEDS_DIR": "./content-seeds",
          "SEEDCOPILOT_WRITE_MODE": "readonly"
        }
      }
    }
  }
}
```

Set `SEEDCOPILOT_WRITE_MODE` to `apply` only when you want `apply_seeds` to be allowed. Other env vars: `SEEDCOPILOT_WRITE_FREEZE`, `SEEDCOPILOT_ALLOWED_TYPES`, `SEEDCOPILOT_REQUIRED_TYPES`, `SEEDCOPILOT_ADAPTER` (v1: `sqlite-demo`).

## MCP surface

- **Tools (6):** `plan_seeds`, `apply_seeds`, `seed_status`, `scaffold_seed`, `get_content`, `verify_release`. Only `apply_seeds` writes to the content store.
- **Resources (2):** `seed://history` (ledger rows), `schema://content-model` (doc types, properties, locales, allowed/required types).
- **Prompt (1):** `post-deploy-runbook` (verify → status → plan → apply → verify, with untrusted-data and refusal rules).

## Guardrails

Read-only by default (`WRITE_MODE_READONLY`, SQLite opened `Mode=ReadOnly`); write-freeze switch; doc-type allowlist; no delete/network/shell; scaffold id regex + canonical-path containment; immutable applied seeds via SHA-256 checksum of canonical JSON; structured `{code,message,hint}` tool errors; untrusted content fenced as JSON data; adapter contract seam for a future Umbraco 17 adapter.

See [PLAN.md](PLAN.md) for the architecture, contract, conformance suite, and the five-minute demo script.

## Layout

- `src/SeedCopilot.Core` — engine, canonical JSON/checksum, seed loader, policies, renderers, adapter contracts (no package references).
- `src/SeedCopilot.Demo` — SQLite reference adapter + demo seeder (`init`).
- `src/SeedCopilot.Mcp` — stdio MCP server + dotnet tool packaging.
- `tests/SeedCopilot.Core.Tests` — unit tests + adapter conformance (C1–C12) over in-memory rollback/no-rollback fakes; engine tests (E1–E5); references Core only.
- `tests/SeedCopilot.Demo.Tests` — SQLite adapter tests, conformance over SQLite, readonly/demo-seed integration.
- `tests/SeedCopilot.Mcp.Tests` — stdio MCP contract tests (6 tools/2 resources/1 prompt, end-to-end calls, structured errors), tool-surface snapshot, packaging metadata, startup config exits.
- `tests/Shared` — source-linked test data, engine harness and the shared conformance suite.

## License

MIT
