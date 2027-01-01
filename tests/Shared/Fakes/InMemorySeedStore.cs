using System.Text.Json;
using SeedCopilot.Core;

namespace SeedCopilot.Tests.Fakes;

public sealed class InMemorySeedStore : ISeedDataStore
{
    private readonly ContentSchema _schema;
    private readonly Dictionary<Guid, ContentNode> _nodes;
    private readonly Dictionary<string, SeedHistoryRecord> _history = new(StringComparer.Ordinal);
    private bool _frozen;

    public InMemorySeedStore(ContentSchema schema, IEnumerable<ContentNode> nodes, bool rollback = true)
    {
        _schema = schema;
        _nodes = nodes.ToDictionary(node => node.Key, CloneNode);
        Capabilities = new ApplyCapabilities(Rollback: rollback, Publish: true);
    }

    public ApplyCapabilities Capabilities { get; }

    public bool Frozen
    {
        get => _frozen;
        set => _frozen = value;
    }

    public Guid? FailSetValuesKey { get; set; }

    public int ReadDelayMs { get; set; }

    public void SeedNode(ContentNode node)
    {
        lock (_nodes)
        {
            _nodes[node.Key] = CloneNode(node);
        }
    }

    public Task<ContentSchema> GetSchemaAsync(CancellationToken ct) => Task.FromResult(_schema);

    public Task<bool> PingAsync(CancellationToken ct) => Task.FromResult(true);

    public Task<bool> IsWriteFrozenAsync(CancellationToken ct) => Task.FromResult(_frozen);

    public Task<ContentNode?> FindByKeyAsync(Guid key, CancellationToken ct)
    {
        lock (_nodes)
        {
            return Task.FromResult(_nodes.TryGetValue(key, out var node) ? CloneNode(node) : null);
        }
    }

    public Task<IReadOnlyList<ContentNode>> FindChildrenAsync(Guid? parentKey, CancellationToken ct)
    {
        lock (_nodes)
        {
            var children = _nodes.Values.Where(n => n.ParentKey == parentKey).Select(CloneNode);
            return Task.FromResult<IReadOnlyList<ContentNode>>(InMemoryOrdering.OrderAsChildren(children));
        }
    }

    public Task<IReadOnlyList<ContentNode>> FindByParentAndTypeAsync(Guid? parentKey, string docTypeAlias, CancellationToken ct)
    {
        lock (_nodes)
        {
            var children = _nodes.Values
                .Where(n => n.ParentKey == parentKey && string.Equals(n.DocTypeAlias, docTypeAlias, StringComparison.Ordinal))
                .Select(CloneNode);
            return Task.FromResult<IReadOnlyList<ContentNode>>(InMemoryOrdering.OrderAsChildren(children));
        }
    }

    public Task<IReadOnlyList<ContentNode>> FindByTypeAsync(string docTypeAlias, CancellationToken ct)
    {
        lock (_nodes)
        {
            var matches = _nodes.Values
                .Where(n => string.Equals(n.DocTypeAlias, docTypeAlias, StringComparison.Ordinal))
                .Select(CloneNode);
            return Task.FromResult<IReadOnlyList<ContentNode>>(InMemoryOrdering.OrderByPath(matches));
        }
    }

    public Task<SeedHistoryRecord?> GetHistoryAsync(string seedId, CancellationToken ct)
    {
        lock (_history)
        {
            return Task.FromResult(_history.GetValueOrDefault(seedId));
        }
    }

    public async Task<IReadOnlyList<SeedHistoryRecord>> ListHistoryAsync(CancellationToken ct)
    {
        if (ReadDelayMs > 0)
        {
            await Task.Delay(ReadDelayMs, ct);
        }

        lock (_history)
        {
            return _history.Values.OrderBy(r => r.SeedId, StringComparer.Ordinal).ToList();
        }
    }

    public Task<IApplySession> BeginApplyAsync(CancellationToken ct) =>
        Task.FromResult<IApplySession>(new Session(this));

    public void EditValue(Guid key, string? culture, string alias, JsonElement value)
    {
        lock (_nodes)
        {
            var node = _nodes[key];
            var values = node.Values.ToDictionary(
                pair => pair.Key,
                pair => (IDictionary<string, JsonElement>)pair.Value.ToDictionary(v => v.Key, v => v.Value.Clone(), StringComparer.Ordinal),
                StringComparer.Ordinal);
            var normalizedCulture = culture ?? string.Empty;
            if (!values.TryGetValue(normalizedCulture, out var perCulture))
            {
                perCulture = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
                values[normalizedCulture] = perCulture;
            }

            perCulture[alias] = value.Clone();
            _nodes[key] = node with
            {
                Values = values.ToDictionary(pair => pair.Key, pair => (IReadOnlyDictionary<string, JsonElement>)pair.Value, StringComparer.Ordinal),
            };
        }
    }

    public void DeleteNode(Guid key)
    {
        lock (_nodes)
        {
            _nodes.Remove(key);
        }
    }

    private static ContentNode CloneNode(ContentNode node) =>
        new(
            node.Key,
            node.ParentKey,
            node.DocTypeAlias,
            node.Name,
            node.Published,
            node.Values.ToDictionary(
                culture => culture.Key,
                culture => (IReadOnlyDictionary<string, JsonElement>)culture.Value.ToDictionary(
                    value => value.Key, value => value.Value.Clone(), StringComparer.Ordinal),
                StringComparer.Ordinal));

    private sealed class Session : IApplySession
    {
        private readonly InMemorySeedStore _store;
        private readonly Dictionary<Guid, ContentNode> _staged;

        public Session(InMemorySeedStore store)
        {
            _store = store;
            _staged = store._nodes.Values.ToDictionary(node => node.Key, node => CloneNode(node));
        }

        public Task<ContentNode?> FindByKeyAsync(Guid key, CancellationToken ct) =>
            Task.FromResult(_staged.TryGetValue(key, out var node) ? CloneNode(node) : null);

        public Task<IReadOnlyList<ContentNode>> FindChildrenAsync(Guid? parentKey, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ContentNode>>(
                InMemoryOrdering.OrderAsChildren(_staged.Values.Where(n => n.ParentKey == parentKey).Select(CloneNode)));

        public Task<IReadOnlyList<ContentNode>> FindByParentAndTypeAsync(Guid? parentKey, string docTypeAlias, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ContentNode>>(
                InMemoryOrdering.OrderAsChildren(_staged.Values
                    .Where(n => n.ParentKey == parentKey && string.Equals(n.DocTypeAlias, docTypeAlias, StringComparison.Ordinal))
                    .Select(CloneNode)));

        public Task<ContentNode> EnsureNodeAsync(EnsureNodeRequest request, CancellationToken ct)
        {
            var key = request.Key ?? Guid.NewGuid();
            if (_staged.TryGetValue(key, out var existing))
            {
                var updated = existing with { Name = request.Name, Published = request.Published };
                _staged[key] = updated;
                return Task.FromResult(CloneNode(updated));
            }

            if (request.ParentKey is { } parentKey && !_staged.ContainsKey(parentKey))
            {
                throw new SeedCopilotException(ErrorCodes.UnknownPath, $"Parent node '{parentKey}' does not exist.", "Create the parent node first.");
            }

            var created = new ContentNode(
                key,
                request.ParentKey,
                request.DocTypeAlias,
                request.Name,
                request.Published,
                new Dictionary<string, IReadOnlyDictionary<string, JsonElement>>(StringComparer.Ordinal));
            _staged[key] = created;
            return Task.FromResult(CloneNode(created));
        }

        public Task SetValuesAsync(Guid key, string? culture, IReadOnlyDictionary<string, JsonElement> values, CancellationToken ct)
        {
            if (_store.FailSetValuesKey == key)
            {
                throw new SeedCopilotException(ErrorCodes.UnknownPath, "Injected adapter failure while writing values.", "Simulated mid-seed failure.");
            }

            if (!_staged.TryGetValue(key, out var node))
            {
                throw new SeedCopilotException(ErrorCodes.UnknownPath, $"Node '{key}' does not exist.", "Ensure the node exists before setting values.");
            }

            var existingValues = node.Values.ToDictionary(
                pair => pair.Key,
                pair => (IDictionary<string, JsonElement>)pair.Value.ToDictionary(v => v.Key, v => v.Value.Clone(), StringComparer.Ordinal),
                StringComparer.Ordinal);
            var normalizedCulture = culture ?? string.Empty;
            if (!existingValues.TryGetValue(normalizedCulture, out var perCulture))
            {
                perCulture = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
                existingValues[normalizedCulture] = perCulture;
            }

            foreach (var (alias, value) in values)
            {
                perCulture[alias] = value.Clone();
            }

            _staged[key] = node with
            {
                Values = existingValues.ToDictionary(pair => pair.Key, pair => (IReadOnlyDictionary<string, JsonElement>)pair.Value, StringComparer.Ordinal),
            };
            return Task.CompletedTask;
        }

        public Task PublishAsync(Guid key, CancellationToken ct)
        {
            if (!_staged.TryGetValue(key, out var node))
            {
                throw new SeedCopilotException(ErrorCodes.UnknownPath, $"Node '{key}' does not exist.", "Ensure the node exists before publishing.");
            }

            _staged[key] = node with { Published = true };
            return Task.CompletedTask;
        }

        public Task CommitAsync(SeedHistoryRecord applied, CancellationToken ct)
        {
            lock (_store._nodes)
            {
                _store._nodes.Clear();
                foreach (var (key, node) in _staged)
                {
                    _store._nodes[key] = CloneNode(node);
                }
            }

            lock (_store._history)
            {
                _store._history[applied.SeedId] = applied;
            }

            return Task.CompletedTask;
        }

        public Task FailAsync(SeedHistoryRecord failed, CancellationToken ct)
        {
            if (!_store.Capabilities.Rollback)
            {
                lock (_store._nodes)
                {
                    _store._nodes.Clear();
                    foreach (var (key, node) in _staged)
                    {
                        _store._nodes[key] = CloneNode(node);
                    }
                }
            }

            lock (_store._history)
            {
                _store._history[failed.SeedId] = failed;
            }

            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

internal static class InMemoryOrdering
{
    public static IReadOnlyList<ContentNode> OrderAsChildren(IEnumerable<ContentNode> nodes) =>
        nodes
            .OrderBy(node => PathTools.Slugify(node.Name), StringComparer.Ordinal)
            .ThenBy(node => node.Key.ToString("D"), StringComparer.Ordinal)
            .ToList();

    public static IReadOnlyList<ContentNode> OrderByPath(IEnumerable<ContentNode> nodes)
    {
        var list = nodes.ToList();
        var byKey = list.ToDictionary(n => n.Key);
        return list
            .OrderBy(node => BuildPath(node, byKey), StringComparer.Ordinal)
            .ThenBy(node => node.Key.ToString("D"), StringComparer.Ordinal)
            .ToList();
    }

    private static string BuildPath(ContentNode node, IReadOnlyDictionary<Guid, ContentNode> byKey)
    {
        var segments = new List<string>();
        var current = node;
        var guard = 0;
        while (current is not null && guard++ < 100)
        {
            segments.Add(PathTools.Slugify(current.Name));
            current = current.ParentKey is { } parentKey && byKey.TryGetValue(parentKey, out var parent) ? parent : null;
        }

        segments.Reverse();
        return "/" + string.Join('/', segments);
    }
}
