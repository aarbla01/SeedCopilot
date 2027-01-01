using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using SeedCopilot.Core;

namespace SeedCopilot.Demo;

public sealed class SqliteDemoStore : ISeedDataStore
{
    private readonly string _dbPath;
    private readonly bool _writesAllowed;
    private readonly int _busyTimeoutSeconds;

    public SqliteDemoStore(string dbPath, bool writesAllowed, int busyTimeoutSeconds = 30)
    {
        _dbPath = Path.GetFullPath(dbPath);
        _writesAllowed = writesAllowed;
        _busyTimeoutSeconds = busyTimeoutSeconds;
    }

    public string DatabasePath => _dbPath;

    public ApplyCapabilities Capabilities { get; } = new(Rollback: true, Publish: true);

    public static SqliteDemoStore FromEnvironment()
    {
        var raw = Environment.GetEnvironmentVariable("SEEDCOPILOT_DB");
        var path = string.IsNullOrWhiteSpace(raw) ? "./demo/site.db" : raw;
        var writeMode = (Environment.GetEnvironmentVariable("SEEDCOPILOT_WRITE_MODE") ?? SeedCopilotOptions.WriteModeReadOnly)
            .Trim().ToLowerInvariant();
        return new SqliteDemoStore(path, writesAllowed: writeMode == SeedCopilotOptions.WriteModeApply);
    }

    public Task<ContentSchema> GetSchemaAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = OpenRead();
        var dataTypes = new List<DataTypeSchema>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT Alias, Editor, ConfigJson FROM DataTypes ORDER BY Alias";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                dataTypes.Add(new DataTypeSchema(reader.GetString(0), reader.GetString(1), reader.GetString(2)));
            }
        }

        var docTypes = new List<DocTypeSchema>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT Alias, Name, IsElement, AllowAsRoot FROM DocTypes ORDER BY Alias";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                docTypes.Add(new DocTypeSchema(reader.GetString(0), reader.GetString(1), reader.GetInt64(2) != 0, reader.GetInt64(3) != 0));
            }
        }

        var properties = new List<PropertySchema>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT p.DocTypeAlias, p.PropertyAlias, p.DataTypeAlias, p.Required, d.Editor
                FROM DocTypeProperties p
                JOIN DataTypes d ON d.Alias = p.DataTypeAlias
                ORDER BY p.DocTypeAlias, p.PropertyAlias
                """;
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var docTypeAlias = reader.GetString(0);
                var alias = reader.GetString(1);
                var dataTypeAlias = reader.GetString(2);
                var mandatory = reader.GetInt64(3) != 0;
                var editor = reader.GetString(4);
                properties.Add(DemoEditorSemantics.CreateForEditor(docTypeAlias, alias, dataTypeAlias, editor, mandatory));
            }
        }

        var locales = new List<LocaleSchema>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT Code, Name, IsDefault FROM Locales ORDER BY Code";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                locales.Add(new LocaleSchema(reader.GetString(0), reader.GetString(1), reader.GetInt64(2) != 0));
            }
        }

        return Task.FromResult(new ContentSchema(docTypes, properties, dataTypes, locales));
    }

    public Task<bool> PingAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            if (!File.Exists(_dbPath))
            {
                return Task.FromResult(false);
            }

            using var connection = OpenConnection(SqliteOpenMode.ReadOnly);
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT 1";
            command.ExecuteScalar();
            return Task.FromResult(true);
        }
        catch (Exception)
        {
            return Task.FromResult(false);
        }
    }

    public Task<bool> IsWriteFrozenAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = OpenRead();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Value FROM Settings WHERE Key = 'writeFreeze'";
        var raw = command.ExecuteScalar() as string;
        var frozen = raw is not null && (raw.Trim().Equals("true", StringComparison.OrdinalIgnoreCase) || raw.Trim() == "1");
        return Task.FromResult(frozen);
    }

    public Task<ContentNode?> FindByKeyAsync(Guid key, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = OpenRead();
        return Task.FromResult(SqliteDemoStoreOperations.ReadNodeByKey(connection, null, key));
    }

    public Task<IReadOnlyList<ContentNode>> FindChildrenAsync(Guid? parentKey, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = OpenRead();
        var nodes = SqliteDemoStoreOperations.ReadChildren(connection, null, parentKey, docTypeAlias: null);
        return Task.FromResult(NodeOrdering.OrderAsChildren(nodes));
    }

    public Task<IReadOnlyList<ContentNode>> FindByParentAndTypeAsync(Guid? parentKey, string docTypeAlias, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = OpenRead();
        var nodes = SqliteDemoStoreOperations.ReadChildren(connection, null, parentKey, docTypeAlias);
        return Task.FromResult(NodeOrdering.OrderAsChildren(nodes));
    }

    public Task<IReadOnlyList<ContentNode>> FindByTypeAsync(string docTypeAlias, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = OpenRead();
        var nodes = SqliteDemoStoreOperations.ReadAllNodes(connection, null)
            .Where(node => string.Equals(node.DocTypeAlias, docTypeAlias, StringComparison.Ordinal))
            .ToList();
        return Task.FromResult(NodeOrdering.OrderByPath(nodes));
    }

    public Task<SeedHistoryRecord?> GetHistoryAsync(string seedId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = OpenRead();
        return Task.FromResult(SqliteDemoStoreOperations.ReadHistory(connection, null, seedId).FirstOrDefault());
    }

    public Task<IReadOnlyList<SeedHistoryRecord>> ListHistoryAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = OpenRead();
        return Task.FromResult(SqliteDemoStoreOperations.ReadHistory(connection, null, seedId: null));
    }

    public Task<IApplySession> BeginApplyAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!_writesAllowed)
        {
            throw new SeedCopilotException(
                ErrorCodes.WriteModeReadonly,
                "Store was opened in readonly mode.",
                "Start with SEEDCOPILOT_WRITE_MODE=apply to enable writes.");
        }

        if (!File.Exists(_dbPath))
        {
            throw StoreUnavailable();
        }

        var connection = OpenConnection(SqliteOpenMode.ReadWrite);
        try
        {
            // BEGIN IMMEDIATE acquires the SQLite write lock up front so concurrent writers contend at
            // session start (translated to STORE_BUSY) instead of reading a stale ledger and failing mid-apply.
            var transaction = connection.BeginTransaction(deferred: false);
            return Task.FromResult<IApplySession>(new SqliteApplySession(connection, transaction));
        }
        catch (SqliteException exception) when (exception.SqliteErrorCode is 5 or 6)
        {
            connection.Dispose();
            throw new SeedCopilotException(
                ErrorCodes.StoreBusy,
                "The content store is locked by another writer.",
                "Wait for the apply in progress to finish, then retry.");
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private SqliteConnection OpenRead()
    {
        if (!File.Exists(_dbPath))
        {
            throw StoreUnavailable();
        }

        return OpenConnection(SqliteOpenMode.ReadOnly);
    }

    private SqliteConnection OpenConnection(SqliteOpenMode mode)
    {
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = _dbPath,
            Mode = mode,
            Pooling = false,
            DefaultTimeout = _busyTimeoutSeconds,
        };
        var connection = new SqliteConnection(builder.ToString());
        connection.Open();
        return connection;
    }

    internal static SeedCopilotException StoreUnavailable() =>
        new(
            ErrorCodes.StoreUnavailable,
            "The content store database file was not found or could not be opened.",
            "Run the demo seeder (dotnet run --project src/SeedCopilot.Demo -- init demo/site.db) and check SEEDCOPILOT_DB.");

    private sealed class SqliteApplySession : IApplySession
    {
        private readonly SqliteConnection _connection;
        private readonly SqliteTransaction _transaction;
        private bool _ended;

        public SqliteApplySession(SqliteConnection connection, SqliteTransaction transaction)
        {
            _connection = connection;
            _transaction = transaction;
        }

        public Task<ContentNode?> FindByKeyAsync(Guid key, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(SqliteDemoStoreOperations.ReadNodeByKey(_connection, _transaction, key));
        }

        public Task<IReadOnlyList<ContentNode>> FindChildrenAsync(Guid? parentKey, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var nodes = SqliteDemoStoreOperations.ReadChildren(_connection, _transaction, parentKey, docTypeAlias: null);
            return Task.FromResult(NodeOrdering.OrderAsChildren(nodes));
        }

        public Task<IReadOnlyList<ContentNode>> FindByParentAndTypeAsync(Guid? parentKey, string docTypeAlias, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var nodes = SqliteDemoStoreOperations.ReadChildren(_connection, _transaction, parentKey, docTypeAlias);
            return Task.FromResult(NodeOrdering.OrderAsChildren(nodes));
        }

        public Task<ContentNode> EnsureNodeAsync(EnsureNodeRequest request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var key = request.Key ?? Guid.NewGuid();
            var now = SqliteDemoStoreOperations.Timestamp();
            if (SqliteDemoStoreOperations.ReadNodeByKey(_connection, _transaction, key) is not null)
            {
                using var update = _connection.CreateCommand();
                update.Transaction = _transaction;
                update.CommandText = "UPDATE ContentNodes SET Name = @name, Published = @published, UpdatedUtc = @updated WHERE Key = @key";
                update.Parameters.AddWithValue("@name", request.Name);
                update.Parameters.AddWithValue("@published", request.Published ? 1 : 0);
                update.Parameters.AddWithValue("@updated", now);
                update.Parameters.AddWithValue("@key", key.ToString("D"));
                update.ExecuteNonQuery();
                return Task.FromResult(SqliteDemoStoreOperations.ReadNodeByKey(_connection, _transaction, key)!);
            }

            long? parentId = null;
            if (request.ParentKey is { } parentKey)
            {
                parentId = SqliteDemoStoreOperations.ReadIdByKey(_connection, _transaction, parentKey)
                    ?? throw new SeedCopilotException(
                        ErrorCodes.UnknownPath,
                        $"Parent node '{parentKey}' does not exist.",
                        "Create the parent node first or fix the parent path.");
            }

            using var insert = _connection.CreateCommand();
            insert.Transaction = _transaction;
            insert.CommandText = """
                INSERT INTO ContentNodes(Key, ParentId, DocTypeAlias, Name, Published, UpdatedUtc)
                VALUES(@key, @parent, @docType, @name, @published, @updated)
                """;
            insert.Parameters.AddWithValue("@key", key.ToString("D"));
            insert.Parameters.AddWithValue("@parent", (object?)parentId ?? DBNull.Value);
            insert.Parameters.AddWithValue("@docType", request.DocTypeAlias);
            insert.Parameters.AddWithValue("@name", request.Name);
            insert.Parameters.AddWithValue("@published", request.Published ? 1 : 0);
            insert.Parameters.AddWithValue("@updated", now);
            insert.ExecuteNonQuery();
            return Task.FromResult(SqliteDemoStoreOperations.ReadNodeByKey(_connection, _transaction, key)!);
        }

        public Task SetValuesAsync(Guid key, string? culture, IReadOnlyDictionary<string, JsonElement> values, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var nodeId = SqliteDemoStoreOperations.ReadIdByKey(_connection, _transaction, key)
                ?? throw new SeedCopilotException(
                    ErrorCodes.UnknownPath,
                    $"Node '{key}' does not exist.",
                    "Ensure the node exists before setting values.");
            var normalizedCulture = culture ?? string.Empty;
            foreach (var (alias, value) in values)
            {
                using var upsert = _connection.CreateCommand();
                upsert.Transaction = _transaction;
                upsert.CommandText = """
                    INSERT INTO ContentNodeValues(NodeId, Culture, PropertyAlias, ValueJson)
                    VALUES(@nodeId, @culture, @alias, @value)
                    ON CONFLICT(NodeId, Culture, PropertyAlias) DO UPDATE SET ValueJson = excluded.ValueJson
                    """;
                upsert.Parameters.AddWithValue("@nodeId", nodeId);
                upsert.Parameters.AddWithValue("@culture", normalizedCulture);
                upsert.Parameters.AddWithValue("@alias", alias);
                upsert.Parameters.AddWithValue("@value", CanonicalJson.Canonicalize(value));
                upsert.ExecuteNonQuery();
            }

            using var touch = _connection.CreateCommand();
            touch.Transaction = _transaction;
            touch.CommandText = "UPDATE ContentNodes SET UpdatedUtc = @updated WHERE Id = @id";
            touch.Parameters.AddWithValue("@updated", SqliteDemoStoreOperations.Timestamp());
            touch.Parameters.AddWithValue("@id", nodeId);
            touch.ExecuteNonQuery();
            return Task.CompletedTask;
        }

        public Task PublishAsync(Guid key, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            using var update = _connection.CreateCommand();
            update.Transaction = _transaction;
            update.CommandText = "UPDATE ContentNodes SET Published = 1, UpdatedUtc = @updated WHERE Key = @key";
            update.Parameters.AddWithValue("@updated", SqliteDemoStoreOperations.Timestamp());
            update.Parameters.AddWithValue("@key", key.ToString("D"));
            if (update.ExecuteNonQuery() == 0)
            {
                throw new SeedCopilotException(
                    ErrorCodes.UnknownPath,
                    $"Node '{key}' does not exist.",
                    "Ensure the node exists before publishing.");
            }

            return Task.CompletedTask;
        }

        public Task CommitAsync(SeedHistoryRecord applied, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            SqliteDemoStoreOperations.UpsertHistory(_connection, _transaction, applied);
            _transaction.Commit();
            _ended = true;
            return Task.CompletedTask;
        }

        public Task FailAsync(SeedHistoryRecord failed, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            _transaction.Rollback();
            SqliteDemoStoreOperations.UpsertHistory(_connection, null, failed);
            _ended = true;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            if (!_ended)
            {
                try
                {
                    _transaction.Rollback();
                }
                catch (InvalidOperationException)
                {
                }
            }

            _transaction.Dispose();
            _connection.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
