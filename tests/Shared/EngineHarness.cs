using System.Text;
using System.Text.Json;
using SeedCopilot.Core;
using SeedCopilot.Tests.Fakes;

namespace SeedCopilot.Tests;

internal interface IStoreDriver : IDisposable
{
    ISeedDataStore Store { get; }

    string? DatabasePath { get; }

    Task SeedNodeAsync(Guid key, Guid? parentKey, string docType, string name, bool published, params (string Alias, string Json)[] values);

    Task MutateValueAsync(Guid key, string culture, string alias, string json);

    void DeleteNode(Guid key);

    void SetStoreFrozen(bool frozen);
}

internal sealed class EngineHarness : IDisposable
{
    private readonly IStoreDriver _driver;

    private EngineHarness(string kind, string directory, IStoreDriver driver, SeedCopilotOptions options)
    {
        Kind = kind;
        Directory = directory;
        _driver = driver;
        SeedsDir = options.SeedsDirectory;
        Store = driver.Store;
        Options = options;
        Engine = new SeedEngine(Store, options);
        Scaffolder = new SeedScaffolder(Store, options);
        Query = new ContentQuery(Store);
        Verifier = new ReleaseVerifier(Store, options, Engine);
    }

    public string Kind { get; }

    public string Directory { get; }

    public string SeedsDir { get; }

    public ISeedDataStore Store { get; }

    public SeedCopilotOptions Options { get; }

    public SeedEngine Engine { get; }

    public SeedScaffolder Scaffolder { get; }

    public ContentQuery Query { get; }

    public ReleaseVerifier Verifier { get; }

    public InMemorySeedStore? Fake => Store as InMemorySeedStore;

    public string? DatabasePath => _driver.DatabasePath;

    public static EngineHarness Create(
        string kind = "fake-rollback",
        string writeMode = SeedCopilotOptions.WriteModeApply,
        bool writeFreeze = false,
        IEnumerable<string>? requiredTypes = null)
    {
        var directory = Path.Combine(Path.GetTempPath(), "seedcopilot-tests", Guid.NewGuid().ToString("n"));
        var seedsDirectory = Path.Combine(directory, "seeds");
        System.IO.Directory.CreateDirectory(seedsDirectory);
        var driver = HarnessStoreFactory.CreateDriver(kind, directory, writeMode);
        var options = new SeedCopilotOptions(
            seedsDirectory,
            writeMode,
            writeFreeze,
            new HashSet<string>(StringComparer.Ordinal) { "siteSettings", "bannerSettings", "navigationRoot" },
            new HashSet<string>(requiredTypes ?? new[] { "siteSettings", "bannerSettings" }, StringComparer.Ordinal));
        return new EngineHarness(kind, directory, driver, options);
    }

    public string WriteSeed(string id, string json)
    {
        var path = Path.Combine(SeedsDir, id + ".json");
        File.WriteAllText(path, json);
        return path;
    }

    public async Task<string> SnapshotAsync()
    {
        var tree = await NodeTree.LoadAsync(Store, CancellationToken.None);
        var builder = new StringBuilder();
        foreach (var node in tree.AllNodes.OrderBy(n => n.Key.ToString("D"), StringComparer.Ordinal))
        {
            builder.Append($"N|{node.Key:D}|{node.ParentKey?.ToString("D")}|{node.DocTypeAlias}|{node.Name}|{node.Published}");
            foreach (var culture in node.Values.Keys.OrderBy(c => c, StringComparer.Ordinal))
            {
                foreach (var alias in node.Values[culture].Keys.OrderBy(a => a, StringComparer.Ordinal))
                {
                    builder.Append($"|{culture}:{alias}={CanonicalJson.Canonicalize(node.Values[culture][alias])}");
                }
            }

            builder.AppendLine();
        }

        foreach (var row in await Store.ListHistoryAsync(CancellationToken.None))
        {
            builder.AppendLine($"H|{row.SeedId}|{row.Checksum}|{row.Status}|{row.Reason}|{row.WrittenJson}|{row.WrittenOpsJson}|{row.Error}");
        }

        return builder.ToString();
    }

    public Task SeedNodeAsync(Guid key, Guid? parentKey, string docType, string name, bool published, params (string Alias, string Json)[] values) =>
        _driver.SeedNodeAsync(key, parentKey, docType, name, published, values);

    public Task MutateValueAsync(Guid key, string culture, string alias, string json) =>
        _driver.MutateValueAsync(key, culture, alias, json);

    public void DeleteNode(Guid key) => _driver.DeleteNode(key);

    public void SetStoreFrozen(bool frozen) => _driver.SetStoreFrozen(frozen);

    public async Task<ContentNode?> FindNodeAsync(Guid key) => await Store.FindByKeyAsync(key, CancellationToken.None);

    public async Task<int> CountChildrenNamedAsync(Guid parentKey, string name)
    {
        var children = await Store.FindChildrenAsync(parentKey, CancellationToken.None);
        return children.Count(child => string.Equals(child.Name, name, StringComparison.Ordinal));
    }

    public void Dispose()
    {
        _driver.Dispose();
        try
        {
            if (System.IO.Directory.Exists(Directory))
            {
                System.IO.Directory.Delete(Directory, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }
}

internal static class HarnessJson
{
    public static JsonElement Parse(string raw)
    {
        using var document = JsonDocument.Parse(raw);
        return document.RootElement.Clone();
    }
}
