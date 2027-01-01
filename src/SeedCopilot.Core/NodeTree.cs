namespace SeedCopilot.Core;

public sealed class NodeTree
{
    private readonly Dictionary<Guid, ContentNode> _nodes;

    public NodeTree(IEnumerable<ContentNode> nodes)
    {
        _nodes = nodes.ToDictionary(node => node.Key, node => node);
    }

    public IEnumerable<ContentNode> AllNodes => _nodes.Values;

    public static async Task<NodeTree> LoadAsync(IContentReader reader, CancellationToken ct)
    {
        var nodes = new Dictionary<Guid, ContentNode>();
        var queue = new Queue<Guid?>();
        queue.Enqueue(null);
        while (queue.Count > 0)
        {
            var parent = queue.Dequeue();
            var children = await reader.FindChildrenAsync(parent, ct);
            foreach (var child in children)
            {
                if (nodes.TryAdd(child.Key, child))
                {
                    queue.Enqueue(child.Key);
                }
            }
        }

        return new NodeTree(nodes.Values);
    }

    public NodeTree Clone() => new(_nodes.Values.Select(CloneNode));

    public ContentNode? Find(Guid key) => _nodes.GetValueOrDefault(key);

    public IReadOnlyList<ContentNode> Children(Guid? parentKey) =>
        _nodes.Values
            .Where(node => node.ParentKey == parentKey)
            .OrderBy(node => PathTools.Slugify(node.Name), StringComparer.Ordinal)
            .ThenBy(node => node.Key.ToString("D"), StringComparer.Ordinal)
            .ToList();

    public IReadOnlyList<ContentNode> ByType(string docTypeAlias) =>
        _nodes.Values
            .Where(node => string.Equals(node.DocTypeAlias, docTypeAlias, StringComparison.Ordinal))
            .OrderBy(PathOf, StringComparer.Ordinal)
            .ThenBy(node => node.Key.ToString("D"), StringComparer.Ordinal)
            .ToList();

    public ContentNode ResolveTarget(string path)
    {
        if (!PathTools.TryParseRootedPath(path, out var segments))
        {
            throw new SeedCopilotException(
                ErrorCodes.UnknownPath,
                $"Path '{path}' must start with '/'.",
                "Use absolute paths like /site/settings/banner-settings or a node key.");
        }

        if (segments.Length == 0)
        {
            throw new SeedCopilotException(
                ErrorCodes.UnknownPath,
                $"Path '{path}' refers to the content root, not a node.",
                "Provide a full node path.");
        }

        ContentNode? current = null;
        foreach (var segment in segments)
        {
            var candidates = Children(current?.Key);
            var matches = candidates.Where(node => PathTools.SegmentMatches(segment, node)).ToList();
            if (matches.Count == 0)
            {
                throw new SeedCopilotException(
                    ErrorCodes.UnknownPath,
                    $"Path '{path}': no node matches segment '{segment}'. Candidates: {DescribeCandidates(candidates)}",
                    "Check the path; get_content lists nodes and their paths.");
            }

            if (matches.Count > 1)
            {
                throw new SeedCopilotException(
                    ErrorCodes.AmbiguousPath,
                    $"Path '{path}': segment '{segment}' matches multiple nodes: {DescribeCandidates(matches)}",
                    "Use a more specific path or address the node by key.");
            }

            current = matches[0];
        }

        return current!;
    }

    public Guid? ResolveParent(string? parentPath)
    {
        if (string.IsNullOrWhiteSpace(parentPath) || parentPath == "/")
        {
            return null;
        }

        return ResolveTarget(parentPath).Key;
    }

    public string PathOf(Guid key)
    {
        var segments = new List<string>();
        var current = Find(key);
        while (current is not null)
        {
            if (segments.Count >= 100)
            {
                throw new SeedCopilotException(
                    ErrorCodes.StoreUnavailable,
                    "Content hierarchy is invalid: parent chain is cyclic or deeper than 100 levels.",
                    "Check the content store for a parent cycle or corrupt node links.");
            }

            segments.Add(PathTools.Slugify(current.Name));
            current = current.ParentKey is { } parentKey ? Find(parentKey) : null;
        }

        segments.Reverse();
        return "/" + string.Join('/', segments);
    }

    public string PathOf(ContentNode node) => PathOf(node.Key);

    public void Set(ContentNode node) => _nodes[node.Key] = node;

    public void Remove(Guid key) => _nodes.Remove(key);

    public ContentNode WithValue(Guid key, string culture, string alias, System.Text.Json.JsonElement value)
    {
        var node = _nodes[key];
        var values = node.Values.ToDictionary(
            pair => pair.Key,
            pair => (IDictionary<string, System.Text.Json.JsonElement>)pair.Value.ToDictionary(
                item => item.Key, item => item.Value.Clone(), StringComparer.Ordinal),
            StringComparer.Ordinal);
        if (!values.TryGetValue(culture, out var perCulture))
        {
            perCulture = new Dictionary<string, System.Text.Json.JsonElement>(StringComparer.Ordinal);
            values[culture] = perCulture;
        }

        perCulture[alias] = value.Clone();
        var updated = node with
        {
            Values = values.ToDictionary(
                pair => pair.Key,
                pair => (IReadOnlyDictionary<string, System.Text.Json.JsonElement>)pair.Value,
                StringComparer.Ordinal),
        };
        _nodes[key] = updated;
        return updated;
    }

    private static string DescribeCandidates(IEnumerable<ContentNode> candidates)
    {
        var list = candidates.Take(8).Select(node => $"{PathTools.Slugify(node.Name)} ({node.DocTypeAlias})").ToList();
        return list.Count == 0 ? "none" : string.Join(", ", list);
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
                culture => (IReadOnlyDictionary<string, System.Text.Json.JsonElement>)culture.Value.ToDictionary(
                    value => value.Key, value => value.Value.Clone(), StringComparer.Ordinal),
                StringComparer.Ordinal));
}
