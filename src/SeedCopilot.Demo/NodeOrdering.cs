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
            current = current.ParentKey is { } parentKey && byKey.TryGetValue(parentKey, out var parent) ? parent : null;
        }

        segments.Reverse();
        return "/" + string.Join('/', segments);
    }
}
