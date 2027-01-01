using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using SeedCopilot.Core;

namespace SeedCopilot.Demo;

internal static class SqliteDemoStoreOperations
{
    public static string Timestamp() =>
        DateTimeOffset.UtcNow.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

    public static long? ReadIdByKey(SqliteConnection connection, SqliteTransaction? transaction, Guid key)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT Id FROM ContentNodes WHERE Key = @key";
        command.Parameters.AddWithValue("@key", key.ToString("D"));
        var result = command.ExecuteScalar();
        return result is null or DBNull ? null : Convert.ToInt64(result, CultureInfo.InvariantCulture);
    }

    public static ContentNode? ReadNodeByKey(SqliteConnection connection, SqliteTransaction? transaction, Guid key)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = NodeSelectSql + " WHERE n.Key = @key";
        command.Parameters.AddWithValue("@key", key.ToString("D"));
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        return ReadNode(connection, transaction, reader);
    }

    public static IReadOnlyList<ContentNode> ReadChildren(
        SqliteConnection connection, SqliteTransaction? transaction, Guid? parentKey, string? docTypeAlias)
    {
        long? parentId = null;
        if (parentKey is { } key)
        {
            parentId = ReadIdByKey(connection, transaction, key);
            if (parentId is null)
            {
                return Array.Empty<ContentNode>();
            }
        }

        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = NodeSelectSql
            + (parentId is null ? " WHERE n.ParentId IS NULL" : " WHERE n.ParentId = @parentId")
            + (docTypeAlias is null ? string.Empty : " AND n.DocTypeAlias = @docType");
        if (parentId is not null)
        {
            command.Parameters.AddWithValue("@parentId", parentId.Value);
        }

        if (docTypeAlias is not null)
        {
            command.Parameters.AddWithValue("@docType", docTypeAlias);
        }

        var rows = new List<(long Id, Guid Key, Guid? ParentKey, string DocType, string Name, bool Published)>();
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                rows.Add(ReadRow(reader));
            }
        }

        return rows.Select(row => LoadWithValues(connection, transaction, row)).ToList();
    }

    public static IReadOnlyList<ContentNode> ReadAllNodes(SqliteConnection connection, SqliteTransaction? transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = NodeSelectSql;
        var rows = new List<(long Id, Guid Key, Guid? ParentKey, string DocType, string Name, bool Published)>();
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                rows.Add(ReadRow(reader));
            }
        }

        return rows.Select(row => LoadWithValues(connection, transaction, row)).ToList();
    }

    public static IReadOnlyList<SeedHistoryRecord> ReadHistory(SqliteConnection connection, SqliteTransaction? transaction, string? seedId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = seedId is null
            ? "SELECT Id, Checksum, Status, AppliedUtc, Reason, WrittenJson, WrittenOpsJson, Error FROM SeedHistory ORDER BY Id"
            : "SELECT Id, Checksum, Status, AppliedUtc, Reason, WrittenJson, WrittenOpsJson, Error FROM SeedHistory WHERE Id = @id";
        if (seedId is not null)
        {
            command.Parameters.AddWithValue("@id", seedId);
        }

        var results = new List<SeedHistoryRecord>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            DateTimeOffset? appliedUtc = null;
            if (!reader.IsDBNull(3))
            {
                appliedUtc = DateTimeOffset.Parse(
                    reader.GetString(3), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
            }

            results.Add(new SeedHistoryRecord(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                appliedUtc,
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetString(7)));
        }

        return results;
    }

    public static void UpsertHistory(SqliteConnection connection, SqliteTransaction? transaction, SeedHistoryRecord record)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO SeedHistory(Id, Checksum, Status, AppliedUtc, Reason, WrittenJson, WrittenOpsJson, Error)
            VALUES(@id, @checksum, @status, @appliedUtc, @reason, @writtenJson, @writtenOpsJson, @error)
            ON CONFLICT(Id) DO UPDATE SET
                Checksum = excluded.Checksum,
                Status = excluded.Status,
                AppliedUtc = excluded.AppliedUtc,
                Reason = excluded.Reason,
                WrittenJson = excluded.WrittenJson,
                WrittenOpsJson = excluded.WrittenOpsJson,
                Error = excluded.Error
            """;
        command.Parameters.AddWithValue("@id", record.SeedId);
        command.Parameters.AddWithValue("@checksum", record.Checksum);
        command.Parameters.AddWithValue("@status", record.Status);
        command.Parameters.AddWithValue("@appliedUtc", (object?)record.AppliedUtc?.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture) ?? DBNull.Value);
        command.Parameters.AddWithValue("@reason", (object?)record.Reason ?? DBNull.Value);
        command.Parameters.AddWithValue("@writtenJson", (object?)record.WrittenJson ?? DBNull.Value);
        command.Parameters.AddWithValue("@writtenOpsJson", (object?)record.WrittenOpsJson ?? DBNull.Value);
        command.Parameters.AddWithValue("@error", (object?)record.Error ?? DBNull.Value);
        command.ExecuteNonQuery();
    }

    private const string NodeSelectSql = """
        SELECT n.Id, n.Key, p.Key AS ParentKey, n.DocTypeAlias, n.Name, n.Published
        FROM ContentNodes n
        LEFT JOIN ContentNodes p ON p.Id = n.ParentId
        """;

    private static (long Id, Guid Key, Guid? ParentKey, string DocType, string Name, bool Published) ReadRow(SqliteDataReader reader) =>
        (reader.GetInt64(0),
         Guid.Parse(reader.GetString(1)),
         reader.IsDBNull(2) ? null : Guid.Parse(reader.GetString(2)),
         reader.GetString(3),
         reader.GetString(4),
         reader.GetInt64(5) != 0);

    private static ContentNode ReadNode(SqliteConnection connection, SqliteTransaction? transaction, SqliteDataReader reader) =>
        LoadWithValues(connection, transaction, ReadRow(reader));

    private static ContentNode LoadWithValues(
        SqliteConnection connection, SqliteTransaction? transaction, (long Id, Guid Key, Guid? ParentKey, string DocType, string Name, bool Published) row)
    {
        using var valuesCommand = connection.CreateCommand();
        valuesCommand.Transaction = transaction;
        valuesCommand.CommandText = "SELECT Culture, PropertyAlias, ValueJson FROM ContentNodeValues WHERE NodeId = @id ORDER BY Culture, PropertyAlias";
        valuesCommand.Parameters.AddWithValue("@id", row.Id);
        var values = new Dictionary<string, Dictionary<string, JsonElement>>(StringComparer.Ordinal);
        using (var valueReader = valuesCommand.ExecuteReader())
        {
            while (valueReader.Read())
            {
                var culture = valueReader.GetString(0);
                var alias = valueReader.GetString(1);
                using var document = JsonDocument.Parse(valueReader.GetString(2));
                if (!values.TryGetValue(culture, out var perCulture))
                {
                    perCulture = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
                    values[culture] = perCulture;
                }

                perCulture[alias] = document.RootElement.Clone();
            }
        }

        return new ContentNode(
            row.Key,
            row.ParentKey,
            row.DocType,
            row.Name,
            row.Published,
            values.ToDictionary(
                pair => pair.Key,
                pair => (IReadOnlyDictionary<string, JsonElement>)pair.Value,
                StringComparer.Ordinal));
    }
}
