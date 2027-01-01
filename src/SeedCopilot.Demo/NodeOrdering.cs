using SeedCopilot.Core;

namespace SeedCopilot.Demo;

internal static class NodeOrdering
{
    public static IReadOnlyList<ContentNode> OrderAsChildren(IEnumerable<ContentNode> nodes) =>
        nodes
            .OrderBy(node => PathTools.Slugify(node.Name), StringComparer.Ordinal)
            .ThenBy(node => node.Key.ToString("D"), StringComparer.Ordinal)
            .ToList();

    public static IReadOnlyList<ContentNode> OrderByPath(IEnumerable<ContentNode> nodes)
    {
        var list = nodes.ToList();
        return list
            .OrderBy(node => BuildPath(node, list.ToDictionary(n => n.Key)), StringComparer.Ordinal)
            .ThenBy(node => node.Key.ToString("D"), StringComparer.Ordinal)
            .ToList();
    }

    public static string BuildPath(ContentNode node, IReadOnlyDictionary<Guid, ContentNode> byKey)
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
