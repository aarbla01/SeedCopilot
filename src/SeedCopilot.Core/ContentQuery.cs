using System.Globalization;
using System.Text;

namespace SeedCopilot.Core;

public sealed class ContentQuery
{
    private readonly ISeedDataStore _store;

    public ContentQuery(ISeedDataStore store)
    {
        _store = store;
    }

    public async Task<ContentQueryResult> GetAsync(ContentQueryRequest request, CancellationToken ct)
    {
        var limit = request.Limit <= 0 ? 20 : Math.Min(request.Limit, 50);
        var skip = ParseCursor(request.Cursor);
        var tree = await NodeTree.LoadAsync(_store, ct);

        IReadOnlyList<ContentNode> nodes;
        if (request.Key is { } key)
        {
            var node = tree.Find(key)
                ?? throw new SeedCopilotException(
                    ErrorCodes.UnknownPath,
                    $"No node found with key '{key}'.",
                    "Use get_content with path or docType to discover node keys.");
            nodes = new[] { node };
        }
        else if (request.Path is not null)
        {
            nodes = new[] { tree.ResolveTarget(request.Path) };
        }
        else if (request.DocType is not null)
        {
            nodes = tree.ByType(request.DocType);
        }
        else
        {
            nodes = tree.Children(null);
        }

        var page = nodes.Skip(skip).Take(limit).ToList();
        var nextCursor = nodes.Count > skip + limit ? EncodeCursor(skip + limit) : null;

        var truncated = false;
        var views = new List<ContentNodeView>();
        foreach (var node in page)
        {
            IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? values = null;
            if (request.IncludeValues)
            {
                var byCulture = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);
                foreach (var culture in node.Values.Keys.OrderBy(c => c, StringComparer.Ordinal))
                {
                    var inner = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (var alias in node.Values[culture].Keys.OrderBy(a => a, StringComparer.Ordinal))
                    {
                        var text = CanonicalJson.Canonicalize(node.Values[culture][alias]);
                        if (text.Length > SeedRenderer.ValueCap)
                        {
                            truncated = true;
                            text = text[..SeedRenderer.ValueCap] + "...(truncated)";
                        }

                        inner[alias] = text;
                    }

                    if (inner.Count > 0)
                    {
                        byCulture[culture] = inner;
                    }
                }

                values = byCulture;
            }

            views.Add(new ContentNodeView(node.Key, tree.PathOf(node), node.DocTypeAlias, node.Name, node.Published, values));
        }

        return new ContentQueryResult(views, nextCursor, truncated);
    }

    private static int ParseCursor(string? cursor)
    {
        if (string.IsNullOrEmpty(cursor))
        {
            return 0;
        }

        try
        {
            var text = Encoding.UTF8.GetString(Convert.FromBase64String(cursor));
            if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var skip) && skip >= 0)
            {
                return skip;
            }
        }
        catch (FormatException)
        {
        }

        throw new SeedCopilotException(
            ErrorCodes.InvalidValue,
            "Invalid cursor.",
            "Omit the cursor or pass the next_cursor value from the previous response.");
    }

    private static string EncodeCursor(int skip) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(skip.ToString(CultureInfo.InvariantCulture)));
}
