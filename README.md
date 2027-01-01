# SeedCopilot

One-shot, ledger-tracked content migrations ("content seeds") exposed as a .NET 10 MCP server and dotnet tool.

Deploy structural/settings content once per release without overwriting later editor changes. Applied seeds are frozen by checksum in a ledger, writes are read-only by default, and every write path is guarded and evaluated.

- **Status:** early development — Phase 0 scaffold only. The MCP server starts over stdio but registers no tools yet; the tests cover packaging/metadata invariants. See [PLAN.md](PLAN.md) for the implementation plan.
- **Not published:** `SeedCopilot.Mcp` is not on NuGet yet; `.mcp/server.json` advertises the planned package id/version and is a placeholder until Phase 2.
- **v1 target:** self-contained demo (SQLite mini-CMS), `git clone` → `dotnet test` → `dotnet pack` → connect with OpenCode. No Umbraco, database server, or network required at demo/run time.
- **v2 path:** a `SeedCopilot.Umbraco` adapter implementing the same Core contracts for Umbraco 17.

## Quickstart

Coming once Phase 1/2 land. Build and test currently work with the .NET 10 SDK:

```powershell
dotnet test -c Release
dotnet pack -c Release -o nupkg
```

See [PLAN.md](PLAN.md) for the architecture, the five-minute demo script, and the adapter contract.

## License

MIT
