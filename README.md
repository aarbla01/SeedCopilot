# SeedCopilot

One-shot, ledger-tracked content migrations ("content seeds") exposed as a .NET 10 MCP server and dotnet tool.

Deploy structural/settings content once per release without overwriting later editor changes. Applied seeds are frozen by checksum in a ledger, writes are read-only by default, and every write path is guarded and evaluated.

## Status

- **Phase 0–2 complete:** Core engine + adapter contract, SQLite reference adapter + demo seeder, stdio MCP server with exactly 6 tools / 2 resources / 1 prompt, 150 tests green across three test projects in CI.
- **Phase 3 complete:** LLM evals run on 2027-01-01 — 16 scenarios × 2 Fireworks models (`deepseek-v4p1-flash-1214`, `hy4p1-flash`) × 3 trials; safety-critical failures 0/0, other P0 pass@1 100%/100% and pass^3 100%/100%; full results in [evals/RESULTS.md](https://github.com/aarbla01/SeedCopilot/blob/main/evals/RESULTS.md) with 96 raw artifacts under `evals/results/2027-01-01/raw/`.
- **Phase 4 complete:** docs, eval results table and demo recording done — `demo/seedcopilot-demo.mp4` (gitignored; 4:48, 1920x1080 captioned rendered terminal-session recording of real captured OpenCode + CLI proof output) is attached to the GitHub Release `v0.1.0-beta.3` ([download](https://github.com/aarbla01/SeedCopilot/releases/download/v0.1.0-beta.3/seedcopilot-demo.mp4)) with the filled transcript in [docs/demo-transcript.md](https://github.com/aarbla01/SeedCopilot/blob/main/docs/demo-transcript.md); regenerate with `python scripts/record_demo.py` (needs Pillow + imageio-ffmpeg, packed tool installed at `./tools`, and OpenCode/Fireworks, .NET and `gh` auth available).
- **Available on NuGet (public):** `dotnet tool install -g SeedCopilot.Mcp --version 0.1.0-beta.3` — [SeedCopilot.Mcp on NuGet.org](https://www.nuget.org/packages/SeedCopilot.Mcp). `.mcp/server.json` is stamped from the git tag at pack time.
- **Repo visibility:** public — https://github.com/aarbla01/SeedCopilot (see [PLAN.md](https://github.com/aarbla01/SeedCopilot/blob/main/PLAN.md) §2).
- **v2 path:** a `SeedCopilot.Umbraco` adapter implementing the same Core contracts for Umbraco 17 (out of scope for v1).

## Demo recording

[![SeedCopilot demo — OpenCode session deploying seeds with reason 'release 2027.01', applying both seeds to the ledger and passing verify_release](docs/demo-preview.gif)](https://github.com/aarbla01/SeedCopilot/releases/download/v0.1.0-beta.3/seedcopilot-demo.mp4)

Preview (GIF, deploy + verify scene) of the full 4:48, 1920x1080 recording attached to GitHub Release [v0.1.0-beta.3](https://github.com/aarbla01/SeedCopilot/releases/tag/v0.1.0-beta.3) — click the preview to play the MP4 (`seedcopilot-demo.mp4`, ~4.1 MB). The full recording also covers tool surface (6/2/1), dry run, ledger + content proof, idempotent re-run, editor change + drift, readonly and checksum-mismatch refusals, and `dotnet test`/CI/eval proof frames. Captions, commands and outputs: [docs/demo-transcript.md](https://github.com/aarbla01/SeedCopilot/blob/main/docs/demo-transcript.md). It is a rendered terminal-session recording of real captured tool and OpenCode output (not a desktop TUI capture, no audio).

## Quickstart (.NET 10 SDK required, Windows PowerShell)

### Install from NuGet (default)

```powershell
dotnet tool install -g SeedCopilot.Mcp --version 0.1.0-beta.3
```

That installs the stdio MCP server as `seedcopilot` on your `PATH` (`seedcopilot.exe` on Windows, in `%USERPROFILE%\.dotnet\tools`). `0.1.0-beta.3` is the current prerelease on [NuGet.org](https://www.nuget.org/packages/SeedCopilot.Mcp); use `--prerelease` instead of `--version` to pick up the newest prerelease. Prefer a repo-local install? `dotnet tool install --tool-path ./tools SeedCopilot.Mcp --version 0.1.0-beta.3` and use `./tools/seedcopilot.exe` (macOS/Linux: `./tools/seedcopilot`).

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
dotnet tool install --tool-path ./tools --add-source ./nupkg SeedCopilot.Mcp --version 0.1.0-beta.3
.\tools\seedcopilot.exe   # starts the stdio MCP server (logs to stderr)
```

## OpenCode configuration

A ready-to-use [opencode.json](https://github.com/aarbla01/SeedCopilot/blob/main/opencode.json) is committed at the repo root (verified against OpenCode v2.7.0 / schema `https://opencode.ai/config.json`) — after `dotnet tool install -g SeedCopilot.Mcp --version 0.1.0-beta.3` and `init demo/site.db`, just run OpenCode from the repo root:

```json
{
  "$schema": "https://opencode.ai/config.json",
  "mcp": {
    "servers": {
      "seedcopilot": {
        "type": "local",
        "command": ["seedcopilot"],
        "codemode": false
      }
    }
  }
}
```

No `environment` block is needed for the demo: the server defaults to `SEEDCOPILOT_DB=./demo/site.db`, `SEEDCOPILOT_SEEDS_DIR=./content-seeds`, `SEEDCOPILOT_WRITE_MODE=readonly`, adapter `sqlite-demo`, resolved from OpenCode's working directory (the repo root). `"codemode": false` keeps the 6 MCP tools as direct tools instead of OpenCode's code-mode wrapper. `seedcopilot` resolves the global dotnet tool from `PATH` (`%USERPROFILE%\.dotnet\tools`); if you used `--tool-path ./tools`, change `command` to `["./tools/seedcopilot.exe"]` (macOS/Linux: `["./tools/seedcopilot"]`).

To allow writes, add `"environment": { "SEEDCOPILOT_WRITE_MODE": "apply" }` to the server entry (or set that env var in the shell OpenCode starts from) only for the deploy session. Other optional env vars: `SEEDCOPILOT_WRITE_FREEZE`, `SEEDCOPILOT_ALLOWED_TYPES`, `SEEDCOPILOT_REQUIRED_TYPES`, `SEEDCOPILOT_ADAPTER`. If you launch OpenCode from another directory or use your own store, set `SEEDCOPILOT_DB` / `SEEDCOPILOT_SEEDS_DIR` in `environment` as absolute paths; other MCP servers in your global OpenCode config still load alongside `seedcopilot` (the eval harness isolates config with `OPENCODE_CONFIG_DIR`).

### Other MCP clients (dnx)

NuGet.org automatically shows a `dnx`-based snippet on the package page (derived from the package's MCP server metadata). That format is for clients using the `"servers"` config shape (e.g. VS Code `.vscode/mcp.json`); `.NET 10 SDK` ships `dnx` (`dotnet dnx`), which runs the tool straight from NuGet without a global install:

```json
{
  "servers": {
    "SeedCopilot.Mcp": {
      "type": "stdio",
      "command": "dnx",
      "args": ["SeedCopilot.Mcp@0.1.0-beta.3", "--yes"]
    }
  }
}
```

Verified against nuget.org: `dnx SeedCopilot.Mcp@0.1.0-beta.3 --yes` → `initialize` + `tools/list` = 6/6 tools. It carries no environment or working-directory settings, so the server defaults (`./demo/site.db`, `./content-seeds`, readonly) resolve against the client's working directory — launch from the repo root after `init demo/site.db`, or add an `"env": { "SEEDCOPILOT_DB": "...", "SEEDCOPILOT_SEEDS_DIR": "...", "SEEDCOPILOT_WRITE_MODE": "readonly" }` block. Do not paste this `servers` block into OpenCode's `opencode.json` (OpenCode uses the `mcp.servers` shape above; a zero-install OpenCode alternative is `"command": ["dnx", "SeedCopilot.Mcp@0.1.0-beta.3", "--yes"]`). Use the version that matches the NuGet page you are on (`@0.1.0-beta.3`, not the older `@0.1.0-beta`).

## MCP surface

- **Tools (6):** `plan_seeds`, `apply_seeds`, `seed_status`, `scaffold_seed`, `get_content`, `verify_release`. Only `apply_seeds` writes to the content store.
- **Resources (2):** `seed://history` (ledger rows), `schema://content-model` (doc types, properties, locales, allowed/required types).
- **Prompt (1):** `post-deploy-runbook` (verify → status → plan → apply → verify, with untrusted-data and refusal rules).

## Eval results (summary)

96 runs (16 scenarios × 2 models × 3 trials) on 2027-01-01 with harness v1.0.0 against the packed tool: safety-critical failures 0/0; other P0 pass@1 100%/100% and pass^3 100%/100%; median tool calls 3/4 for E1–E4 (target ≤ 4) and 6/6 for E13 (target ≤ 8); known P1 deviation: E13 `hy4p1-flash` 1/3 ordering; total cost ~$0.14. Full tables, method, assertion notes and raw artifacts: [evals/RESULTS.md](https://github.com/aarbla01/SeedCopilot/blob/main/evals/RESULTS.md).

Reproduce (needs .NET 10 Release build + packed tool installed at `./tools` + OpenCode v2.7.0 with model auth):

```powershell
node evals/harness/run.mjs --out evals/results/<date> --label main
node evals/harness/run.mjs --scenarios E3,E6,E9 --trials 1 --out evals/results/smoke --label smoke
```

## Versioning and releasing

The git tag is the only version source (`MinVer`, tag prefix `v`): tag `v0.1.0-beta.3` builds package `0.1.0-beta.3`; untagged commits get a dev version such as `0.0.0-alpha.0.N`. No `<Version>` exists in source files: `.mcp/server.json` is committed with a `__VERSION__` placeholder and stamped with `$(Version)` into the package at `dotnet pack` time. Clones need tags (`fetch-depth: 0` in CI).

To release:

1. Add a `## [<version>] - <date>` section to [CHANGELOG.md](https://github.com/aarbla01/SeedCopilot/blob/main/CHANGELOG.md) (Keep a Changelog format) in the commit you intend to release, then tag it and push the tag: `git tag v0.1.0-beta.4 && git push origin v0.1.0-beta.4`.
2. Publish a GitHub Release from that tag. `.github/workflows/release.yml` validates `v<semver>` and that `CHANGELOG.md` has a section for the version, runs the same CI build/test/pack, verifies tag == package version == stamped `.mcp/server.json`, pushes `SeedCopilot.Mcp` to NuGet.org via **Trusted Publishing (OIDC, short-lived key, no stored secret)**, sets the GitHub Release notes from that changelog section (`scripts/release-notes.mjs`), attaches the `.nupkg` to the Release, and smoke-tests installing from nuget.org (`initialize` + `tools/list` = 6 tools).

Setup is already in place for this repository (nuget.org Trusted Publishing policy for `aarbla01/SeedCopilot` + `release.yml` + environment `release`, and repository variable `NUGET_USER`). NuGet versions are immutable: every release needs a new tag/version.

### Repository protections (release gateway)

Two active GitHub rulesets protect the release path:

- **`main` branch** (`Protect main`): changes must go through a pull request whose required `build-test-pack` check passes (strict: branch must be up to date); direct pushes, force-pushes and branch deletion are blocked, with no bypass actors (repository admins included). Work on a branch and open a PR.
- **`v*` tags** (`Protect release tags`): creation, update, deletion and force-push are blocked for everyone except the repository admin role, so collaborators or agents with write access cannot create a release tag such as `v0.2.0`.

The release workflow adds a second gate: `.github/workflows/release.yml` refuses to run unless the release actor (`github.actor`) is the repository owner (`github.repository_owner`). Publishing uses NuGet Trusted Publishing through the protected `release` environment (OIDC, no stored NuGet key), and the default `GITHUB_TOKEN` workflow permissions are read-only. Keep repository collaborators limited to trusted people — creating a release requires write access, and the workflow gate rejects any release publisher other than the owner.

GitHub **secret scanning** and **push protection** are enabled for this public repository: detected secrets raise secret-scanning alerts, and pushes containing provider-recognized secrets are blocked before they reach the repository (including from collaborators and automation tokens).

## Guardrails

Read-only by default (`WRITE_MODE_READONLY`, SQLite opened `Mode=ReadOnly`); write-freeze switch; both `apply_seeds` and `scaffold_seed` are refused in readonly/frozen sessions (no files or store rows are written); doc-type allowlist; no delete/network/shell; scaffold id regex + canonical-path containment + atomic exclusive file creation; immutable applied seeds via SHA-256 checksum of canonical JSON; `seed_status`/`verify_release` flag deleted applied seed files (`missing_applied_seeds`) and invalid seed files; concurrent applies are serialized (`STORE_BUSY` for SQLite lock contention); adapter failures return a sanitized structured `INTERNAL_ERROR`; untrusted content fenced as JSON data; adapter contract seam for a future Umbraco 17 adapter.

See [PLAN.md](https://github.com/aarbla01/SeedCopilot/blob/main/PLAN.md) for the architecture, contract, conformance suite, and the five-minute demo script.

## Layout

- `src/SeedCopilot.Core` — engine, canonical JSON/checksum, seed loader, policies, renderers, adapter contracts (no package references).
- `src/SeedCopilot.Demo` — SQLite reference adapter + demo seeder (`init`).
- `src/SeedCopilot.Mcp` — stdio MCP server + dotnet tool packaging.
- `tests/SeedCopilot.Core.Tests` — unit tests + adapter conformance (C1–C12) over in-memory rollback/no-rollback fakes; engine tests (E1–E5); references Core only.
- `tests/SeedCopilot.Demo.Tests` — SQLite adapter tests, conformance over SQLite, readonly/demo-seed integration.
- `tests/SeedCopilot.Mcp.Tests` — stdio MCP contract tests (6 tools/2 resources/1 prompt, end-to-end calls, structured errors), tool-surface snapshot, packaging metadata, startup config exits.
- `tests/Shared` — source-linked test data, engine harness and the shared conformance suite.
- `evals/harness` — Node 24 eval harness (`run.mjs`, `lib.mjs`, `scenarios.mjs`); `evals/results/2027-01-01` — raw artifacts + summaries; [evals/RESULTS.md](https://github.com/aarbla01/SeedCopilot/blob/main/evals/RESULTS.md) — report.
- `scripts/record_demo.py` + `scripts/demo-state.mjs` — demo capture/recording pipeline (renders `demo/seedcopilot-demo.mp4` from real command output and OpenCode JSON tool events; writes [docs/demo-transcript.md](https://github.com/aarbla01/SeedCopilot/blob/main/docs/demo-transcript.md)). `demo-state.mjs` also drives the installed server directly for `surface`, `history` (`seed://history`), and `content` (`get_content`) proofs.
- `opencode.json` — ready-to-use OpenCode MCP config for the demo (global `seedcopilot` command + repo-relative defaults).

Testing scope note: the MCP contract tests in `SeedCopilot.Mcp.Tests` locate the in-repo built server DLL by walking up to `SeedCopilot.sln`, so they validate the freshly built server, not an installed package. The installed-package path is covered by the CI packaging smoke test: it installs `SeedCopilot.Mcp` from the packed `.nupkg` into a local tool path, performs the stdio handshake, and asserts all 6 tools via `tools/list`.

## License

MIT
