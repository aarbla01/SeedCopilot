# ADR-001: Ledger-tracked content seeds instead of uSync content sync

## Status
Accepted (v1).

## Context
Releases often need to deploy *structural or settings content* — a settings node, a banner configuration, a navigation container — exactly once, while editorial content on those nodes keeps changing afterwards. The two common options are:

1. **uSync content sync**: imports/overwrites content from disk on every sync. It cannot express "write this once, never touch it again", and overwrites editor changes.
2. **Manual backoffice work**: repeatable but not auditable, not reviewable in version control, and easy to forget per environment.

## Decision
SeedCopilot models deployments as immutable **seed files** (`content-seeds/<id>.json`) executed once per environment and recorded in a **ledger**:

- A seed's checksum (SHA-256 of canonical JSON of the whole file) is stored when it is applied. Editing an applied seed trips `CHECKSUM_MISMATCH` and is never re-run; changes ship as a new seed with a new id.
- Seeds are ordered by id and applied atomically per seed (SQLite adapter: single transaction for content + ledger row). Retries of failed seeds are safe because `ensureNode` matches by key, then parent + docType + name, and value operations skip unchanged or populated values.
- Operations are narrow: `ensureNode` (match/create/adopt), `setOnce` (write only when the seed applies), `defaultIfEmpty` (write only when the property is empty for that culture). No deletes, no moves, no doc type changes.
- Guardrails: read-only by default, write-freeze switch, doc-type allowlist, and the only write tool is `apply_seeds`.
- The ledger stores a canonical `WrittenJson` snapshot so `seed_status(includeDrift=true)` reports later editor changes (report-only, never reverted).

## Alternatives considered
- **uSync content sync** — rejected: no run-once semantics; overwrites editor changes.
- **Content migrations written ad hoc per project** — rejected: no reuse, no ledger, no dry run, no structured errors for agents.
- **Broad CMS MCP server (e.g. hundreds of generic tools)** — rejected: large tool surface invites accidental edits; SeedCopilot exposes 6 task-level tools and an LLM-friendly refusal model.
- **Direct database writes** — rejected: bypasses validation and target-app guards; adapters must use the host's validated content APIs.

## Consequences
- Editors keep ownership of content after the seed has applied; drift is visible but not destructive.
- Changing a shipped seed requires a new seed (intentional friction).
- v2 adapters (Umbraco 17) cannot rely on cross-call transactions; the engine pre-validates before the first write and records `WrittenOpsJson` on failures (`Capabilities.Rollback = false`).
