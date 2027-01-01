using Microsoft.Data.Sqlite;
using SeedCopilot.Core;

namespace SeedCopilot.Demo;

public static class DemoDatabase
{
    public static void CreateFresh(string dbPath)
    {
        var fullPath = Path.GetFullPath(dbPath);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        foreach (var suffix in new[] { string.Empty, "-wal", "-shm", "-journal" })
        {
            var candidate = fullPath + suffix;
            if (File.Exists(candidate))
            {
                File.Delete(candidate);
            }
        }

        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = fullPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        }.ToString();

        using var connection = new SqliteConnection(connectionString);
        connection.Open();

        using (var schema = connection.CreateCommand())
        {
            schema.CommandText = """
                CREATE TABLE DataTypes(Alias TEXT PRIMARY KEY, Editor TEXT NOT NULL, ConfigJson TEXT NOT NULL);
                CREATE TABLE DocTypes(Alias TEXT PRIMARY KEY, Name TEXT NOT NULL, IsElement INTEGER NOT NULL, AllowAsRoot INTEGER NOT NULL);
                CREATE TABLE DocTypeProperties(
                    DocTypeAlias TEXT NOT NULL,
                    PropertyAlias TEXT NOT NULL,
                    DataTypeAlias TEXT NOT NULL,
                    Required INTEGER NOT NULL,
                    PRIMARY KEY(DocTypeAlias, PropertyAlias));
                CREATE TABLE Locales(Code TEXT PRIMARY KEY, Name TEXT NOT NULL, IsDefault INTEGER NOT NULL);
                CREATE TABLE ContentNodes(
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Key TEXT UNIQUE NOT NULL,
                    ParentId INTEGER NULL,
                    DocTypeAlias TEXT NOT NULL,
                    Name TEXT NOT NULL,
                    Published INTEGER NOT NULL DEFAULT 0,
                    UpdatedUtc TEXT NOT NULL);
                CREATE TABLE ContentNodeValues(
                    NodeId INTEGER NOT NULL,
                    Culture TEXT NOT NULL DEFAULT '',
                    PropertyAlias TEXT NOT NULL,
                    ValueJson TEXT NOT NULL,
                    PRIMARY KEY(NodeId, Culture, PropertyAlias));
                CREATE TABLE SeedHistory(
                    Id TEXT PRIMARY KEY,
                    Checksum TEXT NOT NULL,
                    Status TEXT NOT NULL,
                    AppliedUtc TEXT,
                    Reason TEXT,
                    WrittenJson TEXT,
                    WrittenOpsJson TEXT,
                    Error TEXT);
                CREATE TABLE Settings(Key TEXT PRIMARY KEY, Value TEXT NOT NULL);
                """;
            schema.ExecuteNonQuery();
        }

        using var transaction = connection.BeginTransaction();

        foreach (var dataType in DemoEditorSemantics.DataTypes)
        {
            Execute(connection, transaction,
                "INSERT INTO DataTypes(Alias, Editor, ConfigJson) VALUES(@alias, @editor, @config)",
                ("@alias", dataType.Alias), ("@editor", dataType.Editor), ("@config", dataType.ConfigJson));
        }

        foreach (var docType in DemoFixture.DocTypes)
        {
            Execute(connection, transaction,
                "INSERT INTO DocTypes(Alias, Name, IsElement, AllowAsRoot) VALUES(@alias, @name, @element, @root)",
                ("@alias", docType.Alias), ("@name", docType.Name), ("@element", docType.IsElement ? 1 : 0), ("@root", docType.AllowAsRoot ? 1 : 0));
        }

        foreach (var property in DemoFixture.Properties)
        {
            Execute(connection, transaction,
                "INSERT INTO DocTypeProperties(DocTypeAlias, PropertyAlias, DataTypeAlias, Required) VALUES(@docType, @alias, @dataType, @required)",
                ("@docType", property.DocTypeAlias), ("@alias", property.Alias), ("@dataType", property.DataTypeAlias), ("@required", property.Mandatory ? 1 : 0));
        }

        foreach (var locale in DemoFixture.Locales)
        {
            Execute(connection, transaction,
                "INSERT INTO Locales(Code, Name, IsDefault) VALUES(@code, @name, @default)",
                ("@code", locale.Code), ("@name", locale.Name), ("@default", locale.IsDefault ? 1 : 0));
        }

        Execute(connection, transaction, "INSERT INTO Settings(Key, Value) VALUES('writeFreeze', 'false')");

        var now = DateTimeOffset.UtcNow.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);
        var ids = new Dictionary<Guid, long>();
        foreach (var node in DemoFixture.CreateInitialNodes())
        {
            long? parentId = node.ParentKey is { } parentKey ? ids[parentKey] : null;
            using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO ContentNodes(Key, ParentId, DocTypeAlias, Name, Published, UpdatedUtc)
                VALUES(@key, @parent, @docType, @name, @published, @updated);
                SELECT last_insert_rowid();
                """;
            insert.Parameters.AddWithValue("@key", node.Key.ToString("D"));
            insert.Parameters.AddWithValue("@parent", (object?)parentId ?? DBNull.Value);
            insert.Parameters.AddWithValue("@docType", node.DocTypeAlias);
            insert.Parameters.AddWithValue("@name", node.Name);
            insert.Parameters.AddWithValue("@published", node.Published ? 1 : 0);
            insert.Parameters.AddWithValue("@updated", now);
            var nodeId = (long)(insert.ExecuteScalar() ?? throw new InvalidOperationException("Insert returned no id."));
            ids[node.Key] = nodeId;

            foreach (var (culture, values) in node.Values)
            {
                foreach (var (alias, value) in values)
                {
                    Execute(connection, transaction,
                        "INSERT INTO ContentNodeValues(NodeId, Culture, PropertyAlias, ValueJson) VALUES(@nodeId, @culture, @alias, @value)",
                        ("@nodeId", nodeId), ("@culture", culture), ("@alias", alias), ("@value", CanonicalJson.Canonicalize(value)));
                }
            }
        }

        transaction.Commit();
    }

    private static void Execute(SqliteConnection connection, SqliteTransaction transaction, string sql, params (string Name, object Value)[] parameters)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        command.ExecuteNonQuery();
    }
}
