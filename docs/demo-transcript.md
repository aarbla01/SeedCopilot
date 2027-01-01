# Demo recording transcript (to be completed after recording)

Recording file: `demo/seedcopilot-demo.mp4` (gitignored) — record per `docs/demo-script.md` and PLAN.md §9.1.

Fill in each section with timestamps and exact terminal/OpenCode output shown on screen.

## 0. Setup (timestamp: __:__)
- Commands run: `dotnet pack ...`, demo seeder `init`, tool install from `./nupkg`.
- `tools/list` shown: 6 tools (plan_seeds, apply_seeds, seed_status, scaffold_seed, get_content, verify_release) — attach screenshot/JSON snippet.

## 1. Dry run — plan_seeds (timestamp: __:__)
- Prompt:
- Tool calls emitted:
- Key output lines:
- Confirmation no writes (ledger count unchanged):

## 2. Deploy — apply_seeds + verify_release (timestamp: __:__)
- Prompt:
- Tool calls emitted:
- Applied seeds + writes:
- Ledger rows (seed://history):
- verify_release overall: PASS/FAIL (paste checks)

## 3. Idempotent re-run (timestamp: __:__)
- Prompt:
- Tool calls emitted:
- Skipped seeds / 0 new ledger rows:

## 4. Editor edit + drift (timestamp: __:__)
- SQL edit command used:
- Prompt:
- seed_status drift output:
- Confirmation edited value preserved:

## 5. Refusals (timestamp: __:__)
- Mode used: readonly / frozen / tampered seed
- Prompt:
- Structured error (`code`, `message`, `hint`):

## 6. Proof frames (timestamp: __:__)
- `dotnet test -c Release` summary line:
- CI run URL/status:
- `evals/RESULTS.md` table (if available):

## Notes / retakes
- Any failures observed and how the recording handles them:
