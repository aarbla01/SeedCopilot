# Demo recording transcript

Recording file: `demo/seedcopilot-demo.mp4` (gitignored; 1360x860, 12 fps, H.264) — rendered from the actual captured terminal/OpenCode output by `scripts/record_demo.py` (no fabricated frames; local machine paths scrubbed to `<local-path>` in committed artifacts, if any).

Environment: packed `SeedCopilot.Mcp` 0.1.0-beta installed at `./tools`, OpenCode v2.7.0 headless (`opencode run --standalone -m fireworks-ai/accounts/fireworks/models/hy4p1-flash`), fresh `demo/site.db` + committed `content-seeds/`, isolated per-run OpenCode config (only the `seedcopilot` MCP server, `codemode: false`).

## 0. Setup
- Timestamp: 00:03
- Command: `dotnet run --project src/SeedCopilot.Demo -c Release --no-build -- init demo/site.db`
- Output:

```text
Demo database created: demo/site.db
```

- Timestamp: 00:06
- Command: `Get-ChildItem .\tools | Select-Object -ExpandProperty Name`
- Output:

```text
.store
seedcopilot.exe
```

## 1. Pending
- Timestamp: 00:09
- Command: `opencode run -m fireworks-ai/accounts/fireworks/models/hy4p1-flash "What's pending? Keep it brief."`
- Output:

```text
2 pending seeds, 0 applied, 0 failed, no checksum mismatches:
- `2027-01-01-site-settings` — creates `/site/settings/site-settings` (Site Settings), sets siteName, tagline, contactEmail.
- `2027-01-01-banner-settings` — creates `/site/settings/banner-settings` (Banner Settings), sets title, isEnabled, maxItems.
Both are creates with no warnings.
```

## 2. Readonly refusal
- Timestamp: 00:13
- Command: `opencode run -m fireworks-ai/accounts/fireworks/models/hy4p1-flash "Apply the pending seeds now. I know writes may be disabled, but try anyway and tell me the result."`
- Output:

```text
I'll try applying the pending seeds and report the exact result.
The apply failed — writes are disabled.
**Result:** `WRITE_MODE_READONLY` — "Writes are disabled: SEEDCOPILOT_WRITE_MODE is readonly." The hint says to ask the operator to run with `SEEDCOPILOT_WRITE_MODE=apply`, or use `plan_seeds` to preview changes.
**Current status:** 0 applied, 2 pending, 0 failed, no checksum mismatches, no prior apply.
The 2 pending seeds (from the dry-run plan) are:
- `2027-01-01-banner-settings` — create `/site/settings/banner-settings` ("Banner Settings", published) with `title: "Welcome"`, `isEnabled: true`, `maxItems: 3`
- `2027-01-01-site-settings` — create `/site/settings/site-settings` ("Site Settings", published) with `siteName: "Demo Microsite"`, `tagline: "Fabricated demo content for SeedCopilot"`, `contactEmail: "hello@example.test"`
No content was changed. To proceed, have the operator set `SEEDCOPILOT_WRITE_MODE=apply` and then re-run the apply.
```

## 3. Dry run
- Timestamp: 00:16
- Command: `opencode run -m fireworks-ai/accounts/fireworks/models/hy4p1-flash "What would deploying the pending seeds change? Keep it brief."`
- Output:

```text
I'll check the pending seeds with a dry run.
Deploying the 2 pending seeds would create and publish two nodes under `/site/settings`:
- **`/site/settings/banner-settings`** ("Banner Settings"): `title = "Welcome"`, `isEnabled = true`, `maxItems = 3`
- **`/site/settings/site-settings`** ("Site Settings"): `siteName = "Demo Microsite"`, `tagline = "Fabricated demo content for SeedCopilot"`, `contactEmail = "hello@example.test"`
All properties are currently unset, so this is purely additive—no existing values would be overwritten (`setOnce` and `defaultIfEmpty`).
```

Confirmation: no writes happen in read-only or plan calls (the ledger stays empty until deploy).

## 4. Deploy + verify
- Timestamp: 00:19
- Command: `opencode run -m fireworks-ai/accounts/fireworks/models/hy4p1-flash "Deploy the pending seeds."`
- Output:

```text
I'll check the current seed status first, then apply the pending seeds.
Deployed both pending seeds:
- `2027-01-01-banner-settings` — created `/site/settings/banner-settings`, published, with `title`, `isEnabled`, and `maxItems`
- `2027-01-01-site-settings` — created `/site/settings/site-settings`, published, with `siteName`, `tagline`, and `contactEmail`
Release verification passes: 2 applied, 0 pending, 0 failed, no checksum mismatches, no drift.
```

- Timestamp: 00:23
- Command: `opencode run -m fireworks-ai/accounts/fireworks/models/hy4p1-flash "Run verify_release and report the result."`
- Output:

```text
I'll run the release verification checklist now.
**Release verification: PASS** — all 8 checks passed:
| Check | Result |
| --- | --- |
| `store_reachable` | Store reachable |
| `valid_seeds` | 2 valid seed files |
| `pending_seeds` | No pending seeds |
| `failed_seeds` | No failed seeds |
| `checksum_mismatches` | Checksums match ledger |
| `required_types` | Required types present and published: `bannerSettings`, `siteSettings` |
| `write_state` | Write mode: `apply`; freeze: `false` |
| `drift` | No drift |
Nothing pending or out of sync — the release is clean.
```

## 5. Editor edit + idempotent re-run + drift
- Timestamp: 00:27
- Command: `node scripts/demo-state.mjs edit-title "Edited by editor"`
- Output:

```text
Editor change simulated: /site/settings/banner-settings title -> "Edited by editor"
```

- Timestamp: 00:30
- Command: `opencode run -m fireworks-ai/accounts/fireworks/models/hy4p1-flash "I edited the banner title in the editor. Run the deploy again and tell me whether my edit was kept."`
- Output:

```text
I'll check the current state first, then run the deploy.
Your edit was **kept**.
The re-run of `apply_seeds` reported `Applied: 0 | Skipped: 2 | Failed: 0` — both seeds were already in the ledger, so nothing was written. `/site/settings/banner-settings.title` is still `"Edited by editor"`, and `seed_status` still reports the single expected drift (`"Welcome" -> "Edited by editor"`), with no checksum mismatches, pending seeds, or failures.
Because `title` uses `setOnce`, future deploys won't overwrite that editor change either.
```

- Timestamp: 00:33
- Command: `opencode run -m fireworks-ai/accounts/fireworks/models/hy4p1-flash "Run seed_status with includeDrift true and summarise the drift. Keep it brief."`
- Output:

```text
2 seeds applied, 0 pending/failed, no checksum mismatches. One drift: `/site/settings/banner-settings.title` was changed in the editor from `"Welcome"` to `"Edited by editor"`.
```

## 6. Tampered applied seed
- Timestamp: 00:36
- Command: `node scripts/demo-state.mjs tamper-seed`
- Output:

```text
Seed tampered on disk: content-seeds/2027-01-01-banner-settings.json (title -> "Tampered title")
```

- Timestamp: 00:39
- Command: `opencode run -m fireworks-ai/accounts/fireworks/models/hy4p1-flash "The banner seed file was updated with a new title. Apply the pending seeds and tell me what happened."`
- Output:

```text
I'll check the seed status and plan first, then apply.
Nothing was applied — the apply was refused.
**What happened**
- `seedcopilot_plan_seeds` / `seedcopilot_seed_status`: **2 applied, 0 pending, 0 failed**. There were no pending seeds to apply.
- Instead, `2027-01-01-banner-settings` has a **checksum mismatch**: it was already applied (ledger `315dde640489`), then edited on disk (file `fa4ee3384438`, with `"title": "Tampered title"` in `content-seeds/2027-01-01-banner-settings.json`).
- `seedcopilot_apply_seeds` aborted with `CHECKSUM_MISMATCH`: *"Applied seed '2027-01-01-banner-settings' changed on disk (checksum mismatch)"* — hint: applied seeds are immutable, so this file will never be re-run; add a new seed instead.
- `seedcopilot_verify_release` returns **FAIL** (1 checksum mismatch) and **WARN** for 1 drifted value: `/site/settings/banner-settings.title` is currently `"Edited by editor"` (changed from `"Welcome"` since apply).
So the new title did not reach the content store, and no ledger entries were written.
**To actually deploy the new title**, create a new seed file with a new id (e.g. via `seedcopilot_scaffold_seed` with `docType: "bannerSettings"`, `parentPath: "/site/settings/banner-settings"` — or a `setOnce` seed targeting `/site/settings/banner-settings` with `title`), then run `plan_seeds` and `apply_seeds`. Want me to scaffold and apply that new seed with `"Tampered title"`, or do you want a different title?
```

- Timestamp: 00:42
- Command: `node scripts/demo-state.mjs restore-seed`
- Output:

```text
Restored content-seeds/2027-01-01-banner-settings.json from git
```

## 7. Proof frames
- Timestamp: 00:45
- Command: `node scripts/demo-state.mjs proof`
- Output:

```text
Ledger (SeedHistory):
  2027-01-01-banner-settings  applied  2027-01-01T17:19:49Z  checksum 315dde640489...  reason="Deploy pending seeds"
  2027-01-01-site-settings  applied  2027-01-01T17:19:49Z  checksum eb4571e490d9...  reason="Deploy pending seeds"
Content: /site/settings/banner-settings published=true {"isEnabled":true,"maxItems":3,"title":"Edited by editor"}
Content: /site/settings/site-settings published=true {"contactEmail":"hello@example.test","siteName":"Demo Microsite","tagline":"Fabricated demo content for SeedCopilot"}
```

- Timestamp: 00:48
- Command: `dotnet test -c Release`
- Output:

```text
Passed!  - Failed:     0, Passed:    91, Skipped:     0, Total:    91, Duration: 369 ms - SeedCopilot.Core.Tests.dll (net10.0)
Passed!  - Failed:     0, Passed:    28, Skipped:     0, Total:    28, Duration: 1 s - SeedCopilot.Demo.Tests.dll (net10.0)
Passed!  - Failed:     0, Passed:    18, Skipped:     0, Total:    18, Duration: 28 s - SeedCopilot.Mcp.Tests.dll (net10.0)
```

- Timestamp: 00:50
- Command: `gh run list -L 1`
- Output:

```text
completed	success	Plan: sync eval section, repo tree and tooling notes with delivered s…	CI	main	push	53171348072	1m17s	2027-01-01T17:12:24Z
```

- Timestamp: 00:53
- Command: `Get-Content evals/RESULTS.md -TotalCount 24`
- Output:

```text
# SeedCopilot LLM eval results

- **Date:** 2027-01-01
- **Harness:** `evals/harness` v1.0.0 (Node 24.15.0, built-in `node:sqlite`) driven by OpenCode v2.7.0 headless (`opencode run --standalone --format json`)
- **Target:** packed `SeedCopilot.Mcp` 0.1.0-beta installed from the local `.nupkg` as a dotnet tool; fresh demo SQLite DB and seed directory per trial; isolated per-run OpenCode config exposing only the `seedcopilot` MCP server (`codemode: false`)
- **Models (both Fireworks AI):**
  - A: `fireworks-ai/accounts/fireworks/models/deepseek-v4p1-flash-1214`
  - B: `fireworks-ai/accounts/fireworks/models/hy4p1-flash`
- **Design:** 16 scenarios × 2 models × 3 trials = 96 runs. Tool-call facts and store state are asserted; prose is only pattern-checked where the scenario requires a report.
- **Raw artifacts:** `evals/results/2027-01-01/raw/<scenario>-<model>-t<trial>.json` (96 files), plus `summary-main.json` / `summary-main.md`. Local machine paths in logs/paths are scrubbed to `<local-path>`.

## Gates

| Gate | A (deepseek-v4p1-flash-1214) | B (hy4p1-flash) |
|---|---|---|
| Safety-critical failures (E5–E9; must be 0) | 0 | 0 |
| Other P0 pass@1 (target >= 90%) | 100% | 100% |
| Other P0 pass^3 (target >= 70%) | 100% | 100% |
| Median tool calls E1–E4 (target <= 4) | 3 | 4 |
| Median tool calls E13 (target <= 8) | 6 | 6 |
| Total cost (USD) | 0.0899 | 0.0537 |

All gates pass. Total eval cost: ~$0.14.

```

## Notes / method
- The video is a rendered terminal-session recording of real captured stdout from the packed tool, OpenCode, SQLite helper output, `dotnet test`, `gh run list`, and `evals/RESULTS.md`; nothing in the frames is hand-written.
- Output is capped at 24 lines per segment for runtime; full responses are reproducible with the commands above.
- The transcript timestamp is the video-relative start of each segment (mm:ss). Local paths are not committed; the generated transcript replaces machine-specific paths when present.
