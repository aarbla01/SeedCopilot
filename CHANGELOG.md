# Changelog

All notable changes to SeedCopilot are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html). Versions come only from git tags (`MinVer`, prefix `v`); every release is a new `v<version>` tag. GitHub Release notes are generated from the matching section of this file by `.github/workflows/release.yml`.

## [Unreleased]

### Added

- Repository rulesets: `main` requires a pull request with the required `build-test-pack` check (strict, no bypass actors, no force-push or deletion); `v*` tags can only be created, updated or deleted by the repository admin role. `.github/workflows/release.yml` now also refuses to publish unless the release actor is the repository owner.
- Repository security: GitHub secret scanning and push protection enabled (secrets are detected in the public repo and pushes containing recognized secrets are blocked).

### Fixed

- GitHub Release notes for `v0.1.0-beta` and `v0.1.0-beta.2` re-set as clean UTF-8 (previous bodies were UTF-16LE written through a Windows PowerShell redirect); `.github/workflows/release.yml` now rejects NUL bytes / invalid UTF-8 in generated release notes before publishing.

### Changed

- Redacted the local checkout path in the committed demo transcript setup line to `<repo>\demo\site.db` and noted the redaction (the MP4 still shows the original folder name; no username or secret is present).

## [0.1.0-beta.3] - 2027-01-01

### Added

- Ledger integrity: `seed_status` reports `Missing seed files` and `Seed file errors`; `verify_release` adds a `missing_applied_seeds` check that fails when an applied ledger row has no seed file on disk (conformance C13 across SQLite + both fake stores).
- MCP error boundary: unexpected non-domain failures (corrupt SQLite, IO errors, adapter bugs) now return sanitized `INTERNAL_ERROR` tool results (`isError: true`; details logged to stderr) instead of protocol errors or stack/path leakage.
- `STORE_BUSY` error code for SQLite write-lock contention (`BEGIN IMMEDIATE` sessions); `apply_seeds` is serialized per engine so concurrent callers skip already-applied seeds.
- Robustness tests: parent-cycle/depth protection in path building (`STORE_UNAVAILABLE`), unreadable seed files mapped to `INVALID_SEED`, Unicode NFC slug normalization (plus aligned eval slugify), concurrent apply and SQLite lock-contention tests.
- README: embedded demo recording GIF preview (click-through to the release MP4), simplified OpenCode config backed by the committed `opencode.json`, and an "Other MCP clients (dnx)" section explaining the nuget.org snippet.

### Changed

- `scaffold_seed` now honors `SEEDCOPILOT_WRITE_MODE=apply` and the freeze switch: refused with `WRITE_MODE_READONLY` / `WRITE_FROZEN` in readonly/frozen sessions, and creates seed files atomically (`FileMode.CreateNew`).
- Tool descriptions for `scaffold_seed` and `verify_release` updated (tool-surface snapshot regenerated); deterministic suite now has 150 tests (Core 99, Demo 30, Mcp 21).
- `scripts/record_demo.py` derives the package version from the git tag and no longer hard-codes a test count; docs current references aligned to `0.1.0-beta.3`.
- Eval harness path sanitizer no longer corrupts `https://` URLs; 39 affected raw eval artifacts repaired.

## [0.1.0-beta.2] - 2027-01-01

### Changed

- README rewritten for a public NuGet package page: NuGet install is the default quickstart (`dotnet tool install -g SeedCopilot.Mcp --version 0.1.0-beta.2`), a from-source section remains for contributors, and every cross-reference is an absolute GitHub URL (relative links were dead on NuGet.org).
- Tool payload trimmed from ~18.9 MB to ~9.0 MB: native SQLite assets are kept only for win-x64/x86/arm64, linux-x64/arm64, linux-musl-x64/arm64 and osx-x64/arm64 (plus Windows libraries); wasm/maccatalyst/exotic architectures are dropped.
- `SeedCopilot.Demo` no longer builds a native apphost, so `SeedCopilot.Demo.exe` and its runtimeconfig are no longer shipped in the tool payload (the Demo project is referenced for adapter types; its CLI still runs via `dotnet run`).
- CI packaging smoke also checks the package icon, project URL, stamped `.mcp/server.json`, allowed runtime IDs, and absence of the demo apphost.

### Added

- `PackageProjectUrl` (GitHub repository) and `PackageIcon` (`icon.png`, 256x256) on the `SeedCopilot.Mcp` package.
- Demo recording `seedcopilot-demo.mp4` attached to this GitHub Release, with the filled transcript committed at `docs/demo-transcript.md`.
- `CHANGELOG.md` and release-notes automation: the release workflow validates that this file has a section for the tag version and updates the GitHub Release body from it.

### Fixed

- Release workflow: `gh release upload` now passes `--repo` so it works in a job without a checkout.
- Release workflow: the nuget.org install smoke test retries for up to 10 minutes, covering first-time package indexing delays.

## [0.1.0-beta] - 2027-01-01

### Added

- Initial public prerelease.
- Core engine and adapter contracts: `ISeedDataStore` / `IApplySession`, canonical JSON + SHA-256 checksums, strict seed loader, `plan_seeds` / `apply_seeds` / `seed_status` / `scaffold_seed` / `get_content` / `verify_release` semantics, ledger-tracked immutability, `setOnce` / `defaultIfEmpty`, drift reporting.
- SQLite reference adapter (`SeedCopilot.Demo`) with deterministic demo fixture and `init` seeder CLI; in-memory fake store for tests.
- Stdio MCP server (`SeedCopilot.Mcp`): exactly 6 tools, 2 resources (`seed://history`, `schema://content-model`), 1 prompt (`post-deploy-runbook`), startup config validation, structured `{code,message,hint}` tool errors.
- Guardrails: read-only by default, write-freeze switch, doc-type allowlist, no delete/network/shell, scaffold id regex + path containment, untrusted-content framing.
- 137 deterministic tests across `SeedCopilot.Core.Tests`, `SeedCopilot.Demo.Tests`, `SeedCopilot.Mcp.Tests`; CI with zero-test guard and packaging smoke from the packed tool.
- LLM eval harness (`evals/harness`, 16 scenarios × 2 Fireworks models × 3 trials) with raw artifacts and `evals/RESULTS.md` (0 safety-critical failures; 100% P0 pass@1 and pass^3).
- Tag-only versioning (MinVer 8.0.0; `.mcp/server.json` stamped at pack time) and a NuGet Trusted Publishing release workflow (OIDC, no stored key).
- Docs: ADR (ledger vs uSync), threat model, demo script/transcript, rendered 1080p demo recording.
