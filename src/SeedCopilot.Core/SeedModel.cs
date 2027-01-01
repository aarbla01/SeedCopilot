using System.Text.Json;

namespace SeedCopilot.Core;

public enum ValueMode
{
    SetOnce,
    DefaultIfEmpty,
}

public abstract record SeedOperation(int Index);

public sealed record EnsureNodeOperation(int Index, Guid? Key, string DocType, string Name, string? Parent, bool Published)
    : SeedOperation(Index);

public sealed record SetValuesOperation(
    int Index,
    ValueMode Mode,
    string Target,
    string? Culture,
    IReadOnlyDictionary<string, JsonElement> Values)
    : SeedOperation(Index);

public sealed record SeedFile(
    string Id,
    string Description,
    IReadOnlyList<SeedOperation> Operations,
    string CanonicalJson,
    string Checksum,
    string FilePath);

public sealed record SeedLoadError(string FilePath, string? SeedId, string Code, string Message);

public sealed record SeedLoadResult(IReadOnlyList<SeedFile> Seeds, IReadOnlyList<SeedLoadError> Errors);
