# SeedCopilot

One-shot, ledger-tracked content migrations ("content seeds") exposed as a .NET 10 MCP server and dotnet tool.

Deploy structural/settings content once per release without overwriting later editor changes. Applied seeds are frozen by checksum in a ledger, writes are read-only by default, and every write path is guarded and evaluated.

## Status

- **Phase 0–2 complete:** Core engine + adapter contract, SQLite reference adapter + demo seeder, stdio MCP server with exactly 6 tools / 2 resources / 1 prompt, 137 tests green across three test projects in CI.
- **Phase 3 complete:** LLM evals run on 2027-01-01 — 16 scenarios × 2 Fireworks models (`deepseek-v4p1-flash-1214`, `hy4p1-flash`) × 3 trials; safety-critical failures 0/0, other P0 pass@1 100%/100% and pass^3 100%/100%; full results in [evals/RESULTS.md](evals/RESULTS.md) with 96 raw artifacts under `evals/results/2027-01-01/raw/`.
- **Phase 4 complete:** docs, eval results table and demo recording done — `demo/seedcopilot-demo.mp4` (gitignored; 4:48, 1920x1080 captioned rendered terminal-session recording of real captured OpenCode + CLI proof output) with the filled transcript in [docs/demo-transcript.md](docs/demo-transcript.md); regenerate with `python scripts/record_demo.py` (needs Pillow + imageio-ffmpeg, packed tool installed at `./tools`, and OpenCode/Fireworks, .NET and `gh` auth available).
- **Published:** `SeedCopilot.Mcp` 0.1.0-beta is on [NuGet.org](https://www.nuget.org/packages/SeedCopilot.Mcp/0.1.0-beta) (from GitHub Release `v0.1.0-beta` via Trusted Publishing); `.mcp/server.json` is stamped from the git tag at pack time. Install: `dotnet tool install --tool-path ./tools SeedCopilot.Mcp --version 0.1.0-beta`, or build locally with `dotnet pack`.
- **Repo visibility:** private for now (see [PLAN.md](PLAN.md) §2).
- **v2 path:** a `SeedCopilot.Umbraco` adapter implementing the same Core contracts for Umbraco 17 (out of scope for v1).

## Quickstart (.NET 10 SDK required, Windows PowerShell)

### Install from NuGet (default)

```powershell
dotnet tool install --tool-path ./tools SeedCopilot.Mcp --version 0.1.0-beta
```

That installs the stdio MCP server (`./tools/seedcopilot.exe`; macOS/Linux: `./tools/seedcopilot`). `0.1.0-beta` is the current prerelease on [NuGet.org](https://www.nuget.org/packages/SeedCopilot.Mcp); use `--prerelease` instead of `--version` once you just want the newest version. You can also install globally (`dotnet tool install --global SeedCopilot.Mcp --version 0.1.0-beta`) and use `seedcopilot` from `PATH` in the OpenCode config.

The published tool does not bundle a demo database — it acts on the store configured by env vars. To use the bundled demo store, get the database + sample seeds from this repository:

```powershell
git clone https://github.com/aarbla01/SeedCopilot
dotnet run --project src/SeedCopilot.Demo -- init demo/site.db
```

Then add the OpenCode config below; `content-seeds/` is already in the repo, or point `SEEDCOPILOT_DB` / `SEEDCOPILOT_SEEDS_DIR` at your own SQLite store and seeds directory. The demo database (`demo/site.db`) and sample seeds are deterministic and safe to delete and regenerate. In readonly mode (the default) a missing database is reported as `STORE_UNAVAILABLE` and never auto-created.

### From source (contributors / offline)

```powershell
dotnet test -c Release
dotnet pack -c Release -o nupkg
dotnet run --project src/SeedCopilot.Demo -- init demo/site.db
dotnet tool install --tool-path ./tools --add-source ./nupkg SeedCopilot.Mcp --version 0.1.0-beta
.\tools\seedcopilot.exe   # starts the stdio MCP server (logs to stderr)
```

## OpenCode configuration

Verified against OpenCode v2.7.0 (schema `https://opencode.ai/config.json`). Add to `opencode.json` in this repository (Windows command shown; drop `.exe` on macOS/Linux):

```json
{
  "$schema": "https://opencode.ai/config.json",
  "mcp": {
    "servers": {
      "seedcopilot": {
        "type": "local",
        "command": ["./tools/seedcopilot.exe"],
        "cwd": ".",
        "codemode": false,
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

## Eval results (summary)

96 runs (16 scenarios × 2 models × 3 trials) on 2027-01-01 with harness v1.0.0 against the packed tool: safety-critical failures 0/0; other P0 pass@1 100%/100% and pass^3 100%/100%; median tool calls 3/4 for E1–E4 (target ≤ 4) and 6/6 for E13 (target ≤ 8); known P1 deviation: E13 `hy4p1-flash` 1/3 ordering; total cost ~$0.14. Full tables, method, assertion notes and raw artifacts: [evals/RESULTS.md](evals/RESULTS.md).

Reproduce (needs .NET 10 Release build + packed tool installed at `./tools` + OpenCode v2.7.0 with model auth):

```powershell
node evals/harness/run.mjs --out evals/results/<date> --label main
node evals/harness/run.mjs --scenarios E3,E6,E9 --trials 1 --out evals/results/smoke --label smoke
```

## Versioning and releasing

The git tag is the only version source (`MinVer`, tag prefix `v`): tag `v0.1.0-beta` builds package `0.1.0-beta`; untagged commits get a dev version such as `0.0.0-alpha.0.N`. No `<Version>` exists in source files: `.mcp/server.json` is committed with a `__VERSION__` placeholder and stamped with `$(Version)` into the package at `dotnet pack` time. Clones need tags (`fetch-depth: 0` in CI).

To release:

1. Tag the commit and push the tag: `git tag v0.1.0-beta && git push origin v0.1.0-beta`
2. Publish a GitHub Release from that tag. `.github/workflows/release.yml` validates `v<semver>`, runs the same CI build/test/pack, verifies tag == package version == stamped `.mcp/server.json`, pushes `SeedCopilot.Mcp` to NuGet.org via **Trusted Publishing (OIDC, short-lived key, no stored secret)**, attaches the `.nupkg` to the Release, and smoke-tests installing from nuget.org (`initialize` + `tools/list` = 6 tools).
3. One-time setup before the first release:
   - nuget.org: make sure `SeedCopilot.Mcp` is available and reserve the `SeedCopilot.` prefix if you can; add a Trusted Publishing policy for repository `aarbla01/SeedCopilot`, workflow file `release.yml`, environment `release`.
   - GitHub: add repository variable `NUGET_USER` = your nuget.org username (Settings → Secrets and variables → Actions → Variables).

NuGet versions are immutable: every release needs a new tag/version.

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
- `evals/harness` — Node 24 eval harness (`run.mjs`, `lib.mjs`, `scenarios.mjs`); `evals/results/2027-01-01` — raw artifacts + summaries; `evals/RESULTS.md` — report.
- `scripts/record_demo.py` + `scripts/demo-state.mjs` — demo capture/recording pipeline (renders `demo/seedcopilot-demo.mp4` from real command output and OpenCode JSON tool events; writes `docs/demo-transcript.md`). `demo-state.mjs` also drives the installed server directly for `surface`, `history` (`seed://history`), and `content` (`get_content`) proofs; `docs/demo-transcript.md` — filled recording transcript.

Testing scope note: the MCP contract tests in `SeedCopilot.Mcp.Tests` locate the in-repo built server DLL by walking up to `SeedCopilot.sln`, so they validate the freshly built server, not an installed package. The installed-package path is covered by the CI packaging smoke test: it installs `SeedCopilot.Mcp` from the packed `.nupkg` into a local tool path, performs the stdio handshake, and asserts all 6 tools via `tools/list`.

## License

MIT
