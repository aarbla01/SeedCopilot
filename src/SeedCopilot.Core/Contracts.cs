using System.Text.Json;

namespace SeedCopilot.Core;

public sealed record PlanRequest(IReadOnlyList<string>? SeedIds);

public sealed record PlanResult(IReadOnlyList<SeedPlan> Seeds, IReadOnlyList<string> Errors);

public sealed record SeedPlan(
    string Id,
    string Checksum,
    string Status,
    IReadOnlyList<PlannedOperation> Operations,
    IReadOnlyList<string> Warnings);

public sealed record PlannedOperation(int Index, string Op, string TargetPath, string Action, IReadOnlyList<ChangedValue> Changed);

public sealed record ChangedValue(string Alias, string? Old, string? New);

public sealed record ApplyRequest(IReadOnlyList<string>? SeedIds, string? Reason);

public sealed record ApplyResult(IReadOnlyList<AppliedSeed> Applied, FailedSeed? Failed, IReadOnlyList<string> Skipped);

public sealed record AppliedSeed(string Id, IReadOnlyList<Guid> NodeKeys, int WrittenCount);

public sealed record FailedSeed(string Id, string Code, string Error, IReadOnlyList<int>? WrittenOps);

public sealed record StatusRequest(bool IncludeDrift);

public sealed record StatusResult(
    StatusTotals Totals,
    IReadOnlyList<ChecksumMismatch> ChecksumMismatches,
    IReadOnlyList<DriftEntry> Drift,
    SeedHistoryRecord? LastApply,
    IReadOnlyList<string> MissingSeedFiles,
    IReadOnlyList<string> SeedErrors);

public sealed record StatusTotals(int Applied, int Pending, int Failed);

public sealed record ChecksumMismatch(string Id, string LedgerChecksum, string FileChecksum);

public sealed record DriftEntry(Guid NodeKey, string? Path, string? Alias, string Kind, string? Expected, string? Actual);

public sealed record ScaffoldRequest(
    string Id,
    string Description,
    string DocType,
    string ParentPath,
    string Name,
    IReadOnlyDictionary<string, JsonElement> Values,
    string Mode,
    string? Culture);

public sealed record ScaffoldResult(string FilePath, string SeedId, string CanonicalJson);

public sealed record ContentQueryRequest(
    string? Path,
    Guid? Key,
    string? DocType,
    bool IncludeValues,
    int Limit,
    string? Cursor);

public sealed record ContentNodeView(
    Guid Key,
    string Path,
    string DocType,
    string Name,
    bool Published,
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? Values);

public sealed record ContentQueryResult(IReadOnlyList<ContentNodeView> Nodes, string? NextCursor, bool Truncated);

public sealed record VerifyResult(string Overall, IReadOnlyList<VerifyCheck> Checks);

public sealed record VerifyCheck(string Name, string Status, string Detail);
