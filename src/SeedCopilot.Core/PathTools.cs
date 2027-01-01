using System.Text;

namespace SeedCopilot.Core;

public static class PathTools
{
    public static string Slugify(string name)
    {
        var builder = new StringBuilder(name.Length);
        var pendingDash = false;
        foreach (var character in name.Normalize(NormalizationForm.FormC))
        {
            if (char.IsLetterOrDigit(character))
            {
                if (pendingDash && builder.Length > 0)
                {
                    builder.Append('-');
                }

                pendingDash = false;
                builder.Append(char.ToLowerInvariant(character));
            }
            else
            {
                pendingDash = true;
            }
        }

        return builder.Length == 0 ? "node" : builder.ToString();
    }

    public static string[] SplitPath(string path) =>
        path.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public static bool SegmentMatches(string segment, ContentNode node) =>
        string.Equals(segment, Slugify(node.Name), StringComparison.OrdinalIgnoreCase)
        || string.Equals(segment, node.DocTypeAlias, StringComparison.OrdinalIgnoreCase);

    public static bool TryParseRootedPath(string? path, out string[] segments)
    {
        segments = Array.Empty<string>();
        if (string.IsNullOrWhiteSpace(path) || path == "/")
        {
            return true;
        }

        if (!path.StartsWith('/'))
        {
            return false;
        }

        segments = SplitPath(path);
        return true;
    }
}
