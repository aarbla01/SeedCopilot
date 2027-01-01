using System.Text.Json;
using Microsoft.Data.Sqlite;
using SeedCopilot.Core;
using SeedCopilot.Demo;
using Xunit;

namespace SeedCopilot.Tests;

internal static class HarnessStoreFactory
{
    public static TheoryData<string> ConformanceKinds() => new() { "sqlite" };

    public static IStoreDriver CreateDriver(string kind, string directory, string writeMode)
    {
        if (kind != "sqlite")
        {
            throw new InvalidOperationException($"SeedCopilot.Demo.Tests only hosts store kind 'sqlite' (got '{kind}').");
        }

        var dbPath = Path.Combine(directory, "site.db");
        DemoDatabase.CreateFresh(dbPath);
        return new SqliteStoreDriver(dbPath, writesAllowed: writeMode == SeedCopilotOptions.WriteModeApply);
    }
}

internal sealed class SqliteStoreDriver : IStoreDriver
{
    private readonly string _dbPath;

    public SqliteStoreDriver(string dbPath, bool writesAllowed)
    {
        _dbPath = dbPath;
        Store = new SqliteDemoStore(dbPath, writesAllowed);
    }

    public ISeedDataStore Store { get; }

    public string? DatabasePath => _dbPath;

    public Task SeedNodeAsync(Guid key, Guid? parentKey, string docType, string name, bool published, params (string Alias, string Json)[] values)
    {
        using var connection = Open();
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
                value.Parameters.AddWithValue("@value", CanonicalJson.Canonicalize(TestSeeds.Json(json)));
                value.ExecuteNonQuery();
            }
        }

        transaction.Commit();
        return Task.CompletedTask;
    }

    public Task MutateValueAsync(Guid key, string culture, string alias, string json)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO ContentNodeValues(NodeId, Culture, PropertyAlias, ValueJson)
            SELECT Id, @culture, @alias, @value FROM ContentNodes WHERE Key = @key
            ON CONFLICT(NodeId, Culture, PropertyAlias) DO UPDATE SET ValueJson = excluded.ValueJson
            """;
        command.Parameters.AddWithValue("@culture", culture);
        command.Parameters.AddWithValue("@alias", alias);
        command.Parameters.AddWithValue("@value", CanonicalJson.Canonicalize(TestSeeds.Json(json)));
        command.Parameters.AddWithValue("@key", key.ToString("D"));
        command.ExecuteNonQuery();
        return Task.CompletedTask;
    }

    public void DeleteNode(Guid key)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            DELETE FROM ContentNodeValues WHERE NodeId IN (SELECT Id FROM ContentNodes WHERE Key = @key);
            DELETE FROM ContentNodes WHERE Key = @key;
            """;
        command.Parameters.AddWithValue("@key", key.ToString("D"));
        command.ExecuteNonQuery();
    }

    public void SetStoreFrozen(bool frozen)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE Settings SET Value = @value WHERE Key = 'writeFreeze'";
        command.Parameters.AddWithValue("@value", frozen ? "true" : "false");
        command.ExecuteNonQuery();
    }

    public void Dispose() => SqliteConnection.ClearAllPools();

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection($"Data Source={_dbPath};Pooling=False");
        connection.Open();
        return connection;
    }

    private static long? LookupId(SqliteConnection connection, SqliteTransaction transaction, Guid key)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT Id FROM ContentNodes WHERE Key = @key";
        command.Parameters.AddWithValue("@key", key.ToString("D"));
        var result = command.ExecuteScalar();
        return result is null or DBNull ? null : Convert.ToInt64(result);
    }
}
