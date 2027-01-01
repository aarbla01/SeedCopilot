using System.Text.Json;

namespace SeedCopilot.Core;

public static class ValueKinds
{
    public const string Scalar = "scalar";
    public const string String = "string";
    public const string Json = "json";
    public const string Media = "media";
    public const string Block = "block";
    public const string RichText = "richText";
}

public static class SeedStatuses
{
    public const string Applied = "applied";
    public const string Failed = "failed";
}

public sealed record ApplyCapabilities(bool Rollback, bool Publish);

public sealed record EnsureNodeRequest(Guid? Key, Guid? ParentKey, string DocTypeAlias, string Name, bool Published);

public sealed record ContentNode(
    Guid Key,
    Guid? ParentKey,
    string DocTypeAlias,
    string Name,
    bool Published,
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, JsonElement>> Values);

public sealed record DocTypeSchema(string Alias, string Name, bool IsElement, bool AllowAsRoot);

public sealed record DataTypeSchema(string Alias, string Editor, string ConfigJson);

public sealed record LocaleSchema(string Code, string Name, bool IsDefault);

public sealed record PropertySchema(
    string Alias,
    string DocTypeAlias,
    string DataTypeAlias,
    string Editor,
    bool Mandatory,
    string ValueKind,
    Func<JsonElement, bool> IsEmpty,
    Func<JsonElement, JsonElement> NormalizeValue,
    Func<JsonElement, bool> IsValid);

public sealed class ContentSchema
{
    private readonly Dictionary<string, DocTypeSchema> _docTypes;
    private readonly Dictionary<(string DocType, string Alias), PropertySchema> _properties;
    private readonly Dictionary<string, List<PropertySchema>> _propertiesByDocType;
    private readonly HashSet<string> _locales;

    public ContentSchema(
        IEnumerable<DocTypeSchema> docTypes,
        IEnumerable<PropertySchema> properties,
        IEnumerable<DataTypeSchema> dataTypes,
        IEnumerable<LocaleSchema> locales)
    {
        DocTypes = docTypes.ToList();
        Properties = properties.ToList();
        DataTypes = dataTypes.ToList();
        Locales = locales.ToList();

        _docTypes = DocTypes.ToDictionary(d => d.Alias, StringComparer.Ordinal);
        _properties = Properties.ToDictionary(p => (DocType: p.DocTypeAlias, Alias: p.Alias));
        _propertiesByDocType = Properties
            .GroupBy(p => p.DocTypeAlias, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        _locales = Locales.Select(l => l.Code).ToHashSet(StringComparer.Ordinal);
    }

    public IReadOnlyList<DocTypeSchema> DocTypes { get; }

    public IReadOnlyList<PropertySchema> Properties { get; }

    public IReadOnlyList<DataTypeSchema> DataTypes { get; }

    public IReadOnlyList<LocaleSchema> Locales { get; }

    public DocTypeSchema? FindDocType(string alias) => _docTypes.GetValueOrDefault(alias);

    public PropertySchema? FindProperty(string docTypeAlias, string propertyAlias) =>
        _properties.GetValueOrDefault((docTypeAlias, propertyAlias));

    public IReadOnlyList<PropertySchema> PropertiesOf(string docTypeAlias) =>
        _propertiesByDocType.TryGetValue(docTypeAlias, out var list) ? list : Array.Empty<PropertySchema>();

    public bool HasLocale(string code) => _locales.Contains(code);
}

public sealed record SeedHistoryRecord(
    string SeedId,
    string Checksum,
    string Status,
    DateTimeOffset? AppliedUtc,
    string? Reason,
    string? WrittenJson,
    string? WrittenOpsJson,
    string? Error);

public interface IContentReader
{
    Task<ContentNode?> FindByKeyAsync(Guid key, CancellationToken ct);

    Task<IReadOnlyList<ContentNode>> FindChildrenAsync(Guid? parentKey, CancellationToken ct);

    Task<IReadOnlyList<ContentNode>> FindByParentAndTypeAsync(Guid? parentKey, string docTypeAlias, CancellationToken ct);
}

public interface ISeedDataStore : IContentReader
{
    ApplyCapabilities Capabilities { get; }

    Task<ContentSchema> GetSchemaAsync(CancellationToken ct);

    Task<bool> PingAsync(CancellationToken ct);

    Task<bool> IsWriteFrozenAsync(CancellationToken ct);

    Task<IReadOnlyList<ContentNode>> FindByTypeAsync(string docTypeAlias, CancellationToken ct);

    Task<SeedHistoryRecord?> GetHistoryAsync(string seedId, CancellationToken ct);

    Task<IReadOnlyList<SeedHistoryRecord>> ListHistoryAsync(CancellationToken ct);

    Task<IApplySession> BeginApplyAsync(CancellationToken ct);
}

public interface IApplySession : IContentReader, IAsyncDisposable
{
    Task<ContentNode> EnsureNodeAsync(EnsureNodeRequest request, CancellationToken ct);

    Task SetValuesAsync(Guid key, string? culture, IReadOnlyDictionary<string, JsonElement> values, CancellationToken ct);

    Task PublishAsync(Guid key, CancellationToken ct);

    Task CommitAsync(SeedHistoryRecord applied, CancellationToken ct);

    Task FailAsync(SeedHistoryRecord failed, CancellationToken ct);
}
