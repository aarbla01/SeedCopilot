using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using SeedCopilot.Core;
using SeedCopilot.Demo;
using SeedCopilot.Tests.Fakes;

namespace SeedCopilot.Tests;

internal sealed class EngineHarness : IDisposable
{
    private EngineHarness(
        string kind,
        string directory,
        ISeedDataStore store,
        SeedCopilotOptions options)
    {
        Kind = kind;
        Directory = directory;
        DbPath = Path.Combine(directory, "site.db");
        SeedsDir = options.SeedsDirectory;
        Store = store;
        Options = options;
        Engine = new SeedEngine(store, options);
        Scaffolder = new SeedScaffolder(store, options);
        Query = new ContentQuery(store);
        Verifier = new ReleaseVerifier(store, options, Engine);
    }

    public string Kind { get; }

    public string Directory { get; }

    public string DbPath { get; }

    public string SeedsDir { get; }

    public ISeedDataStore Store { get; }

    public SeedCopilotOptions Options { get; }

    public SeedEngine Engine { get; }

    public SeedScaffolder Scaffolder { get; }

    public ContentQuery Query { get; }

    public ReleaseVerifier Verifier { get; }

    public InMemorySeedStore? Fake => Store as InMemorySeedStore;

    public static EngineHarness Create(
        string kind = "sqlite",
        string writeMode = SeedCopilotOptions.WriteModeApply,
        bool writeFreeze = false,
        IEnumerable<string>? requiredTypes = null)
    {
        var directory = Path.Combine(Path.GetTempPath(), "seedcopilot-tests", Guid.NewGuid().ToString("n"));
        var seedsDirectory = Path.Combine(directory, "seeds");
        System.IO.Directory.CreateDirectory(seedsDirectory);

        ISeedDataStore store;
        if (kind == "sqlite")
        {
            var dbPath = Path.Combine(directory, "site.db");
            DemoDatabase.CreateFresh(dbPath);
            store = new SqliteDemoStore(dbPath, writesAllowed: writeMode == SeedCopilotOptions.WriteModeApply);
        }
        else
        {
            store = new InMemorySeedStore(DemoFixture.CreateSchema(), DemoFixture.CreateInitialNodes(), rollback: kind != "fake-norollback");
        }

        var options = new SeedCopilotOptions(
            seedsDirectory,
            writeMode,
            writeFreeze,
            new HashSet<string>(StringComparer.Ordinal) { "siteSettings", "bannerSettings", "navigationRoot" },
            new HashSet<string>(requiredTypes ?? new[] { "siteSettings", "bannerSettings" }, StringComparer.Ordinal));

        return new EngineHarness(kind, directory, store, options);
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

    public async Task SeedNodeAsync(Guid key, Guid? parentKey, string docType, string name, bool published, params (string Alias, string Json)[] values)
    {
        if (Fake is { } fake)
        {
            var inner = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var (alias, json) in values)
            {
                inner[alias] = Json(json);
            }

            fake.SeedNode(new ContentNode(
                key, parentKey, docType, name, published,
                new Dictionary<string, IReadOnlyDictionary<string, JsonElement>>(StringComparer.Ordinal) { [string.Empty] = inner }));
            return;
        }

        using var connection = new SqliteConnection($"Data Source={DbPath};Pooling=False");
        connection.Open();
        using var transaction = connection.BeginTransaction();
        long? parentId = parentKey is null ? null : LookupId(connection, transaction, parentKey.Value);
        using (var insert = connection.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = "INSERT INTO ContentNodes(Key, ParentId, DocTypeAlias, Name, Published, UpdatedUtc) VALUES(@key, @parent, @docType, @name, @published, @updated); SELECT last_insert_rowid();";
            insert.Parameters.AddWithValue("@key", key.ToString("D"));
            insert.Parameters.AddWithValue("@parent", (object?)parentId ?? DBNull.Value);
            insert.Parameters.AddWithValue("@docType", docType);
            insert.Parameters.AddWithValue("@name", name);
            insert.Parameters.AddWithValue("@published", published ? 1 : 0);
            insert.Parameters.AddWithValue("@updated", "2027-01-01T00:00:00Z");
            var id = (long)(insert.ExecuteScalar() ?? 0L);
            foreach (var (alias, json) in values)
            {
                using var value = connection.CreateCommand();
                value.Transaction = transaction;
                value.CommandText = "INSERT INTO ContentNodeValues(NodeId, Culture, PropertyAlias, ValueJson) VALUES(@id, '', @alias, @value)";
                value.Parameters.AddWithValue("@id", id);
                value.Parameters.AddWithValue("@alias", alias);
                value.Parameters.AddWithValue("@value", CanonicalJson.Canonicalize(Json(json)));
                value.ExecuteNonQuery();
            }
        }

        transaction.Commit();
    }

    public async Task MutateValueAsync(Guid key, string culture, string alias, string json)
    {
        if (Fake is { } fake)
        {
            await Task.CompletedTask;
            fake.EditValue(key, culture, alias, Json(json));
            return;
        }

        using var connection = new SqliteConnection($"Data Source={DbPath};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO ContentNodeValues(NodeId, Culture, PropertyAlias, ValueJson)
            SELECT Id, @culture, @alias, @value FROM ContentNodes WHERE Key = @key
            ON CONFLICT(NodeId, Culture, PropertyAlias) DO UPDATE SET ValueJson = excluded.ValueJson
            """;
        command.Parameters.AddWithValue("@culture", culture);
        command.Parameters.AddWithValue("@alias", alias);
        command.Parameters.AddWithValue("@value", CanonicalJson.Canonicalize(Json(json)));
        command.Parameters.AddWithValue("@key", key.ToString("D"));
        command.ExecuteNonQuery();
    }

    public void DeleteNode(Guid key)
    {
        if (Fake is { } fake)
        {
            fake.DeleteNode(key);
            return;
        }

        using var connection = new SqliteConnection($"Data Source={DbPath};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            DELETE FROM ContentNodeValues WHERE NodeId IN (SELECT Id FROM ContentNodes WHERE Key = @key);
            DELETE FROM ContentNodes WHERE Key = @key;
            """;
        command.Parameters.AddWithValue("@key", key.ToString("D"));
        command.ExecuteNonQuery();
    }

    public async Task<ContentNode?> FindNodeAsync(Guid key) => await Store.FindByKeyAsync(key, CancellationToken.None);

    public void SetStoreFrozen(bool frozen)
    {
        if (Fake is { } fake)
        {
            fake.Frozen = frozen;
            return;
        }

        using var connection = new SqliteConnection($"Data Source={DbPath};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE Settings SET Value = @value WHERE Key = 'writeFreeze'";
        command.Parameters.AddWithValue("@value", frozen ? "true" : "false");
        command.ExecuteNonQuery();
    }

    public async Task<int> CountChildrenNamedAsync(Guid parentKey, string name)
    {
        var children = await Store.FindChildrenAsync(parentKey, CancellationToken.None);
        return children.Count(child => string.Equals(child.Name, name, StringComparison.Ordinal));
    }

    public static JsonElement Json(string raw)
    {
        using var document = JsonDocument.Parse(raw);
        return document.RootElement.Clone();
    }

    public static string BannerSeedJson(string titleJson = "\"Welcome\"", int maxItems = 3) => """
        {
          "id": "2027-01-01-banner-settings",
          "description": "Banner settings node for the demo microsite",
          "operations": [
            {"op":"ensureNode","key":"8f14e45f-ceea-467a-9f9b-2f6f5c9b0a11","docType":"bannerSettings","name":"Banner Settings","parent":"/site/settings","published":true},
            {"op":"setOnce","target":"/site/settings/banner-settings","culture":null,"values":{"title":__TITLE__,"isEnabled":true}},
            {"op":"defaultIfEmpty","target":"/site/settings/banner-settings","culture":null,"values":{"maxItems":__MAXITEMS__}}
          ]
        }
        """.Replace("__TITLE__", titleJson).Replace("__MAXITEMS__", maxItems.ToString(System.Globalization.CultureInfo.InvariantCulture));

    public static string SiteSettingsSeedJson() => """
        {
          "id": "2027-01-01-site-settings",
          "description": "Site settings node for the demo microsite",
          "operations": [
            {"op":"ensureNode","key":"55555555-5555-5555-5555-555555555555","docType":"siteSettings","name":"Site Settings","parent":"/site/settings","published":true},
            {"op":"setOnce","target":"/site/settings/site-settings","culture":null,"values":{"siteName":"Demo Microsite","tagline":"Fabricated demo content"}}
          ]
        }
        """;

    private static long? LookupId(SqliteConnection connection, SqliteTransaction transaction, Guid key)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT Id FROM ContentNodes WHERE Key = @key";
        command.Parameters.AddWithValue("@key", key.ToString("D"));
        var result = command.ExecuteScalar();
        return result is null or DBNull ? null : Convert.ToInt64(result);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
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
