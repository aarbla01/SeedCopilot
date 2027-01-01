# SeedCopilot

One-shot, ledger-tracked content migrations ("content seeds") exposed as a .NET 10 MCP server and dotnet tool.

Deploy structural/settings content once per release without overwriting later editor changes. Applied seeds are frozen by checksum in a ledger, writes are read-only by default, and every write path is guarded and evaluated.

- **Status:** early development — see [PLAN.md](PLAN.md) for the implementation plan.
- **v1 target:** self-contained demo (SQLite mini-CMS), `git clone` → `dotnet test` → `dotnet pack` → connect with OpenCode. No Umbraco, database server, or network required.
- **v2 path:** a `SeedCopilot.Umbraco` adapter implementing the same Core contracts for Umbraco 17.

## Quickstart

Coming once Phase 0/1 land. See [PLAN.md](PLAN.md) for the five-minute demo script and architecture.

## License

MIT
