# Changelog

All notable changes to SeedCopilot are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html). Versions come only from git tags (`MinVer`, prefix `v`); every release is a new `v<version>` tag. GitHub Release notes are generated from the matching section of this file by `.github/workflows/release.yml`.

## [Unreleased]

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
