using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SeedCopilot.Core;

public sealed class SeedScaffolder
{
    private readonly ISeedDataStore _store;
    private readonly SeedCopilotOptions _options;

    public SeedScaffolder(ISeedDataStore store, SeedCopilotOptions options)
    {
        _store = store;
        _options = options;
    }

    public async Task<ScaffoldResult> ScaffoldAsync(ScaffoldRequest request, CancellationToken ct)
    {
        // scaffold_seed writes a new seed file under the seeds directory, so it honors the same
        // readonly/freeze guard as content writes: nothing is created unless writes are enabled.
        await Validation.EnsureWritableAsync(_store, _options, ct);

        if (!SeedLoader.IsValidId(request.Id))
        {
            throw new SeedCopilotException(
                ErrorCodes.InvalidId,
                $"Invalid seed id '{request.Id}'. Expected pattern {SeedLoader.IdPattern}.",
                "Use lowercase letters, digits and . _ - (max 64 chars), e.g. 2027-01-01-banner-settings.");
        }

        var mode = request.Mode switch
        {
            "setOnce" => ValueMode.SetOnce,
            "defaultIfEmpty" => ValueMode.DefaultIfEmpty,
            _ => throw new SeedCopilotException(
                ErrorCodes.InvalidValue, $"Invalid mode '{request.Mode}'.", "Use 'setOnce' or 'defaultIfEmpty'."),
        };

        var seedsDirectory = _options.SeedsDirectory;
        var targetPath = Path.GetFullPath(Path.Combine(seedsDirectory, request.Id + ".json"));
        EnsureContained(seedsDirectory, targetPath);

        if (string.IsNullOrWhiteSpace(request.Name))
        {
            throw new SeedCopilotException(ErrorCodes.InvalidValue, "name must be non-empty.", "Provide a node name.");
        }

        if (request.Values.Count == 0)
        {
            throw new SeedCopilotException(ErrorCodes.InvalidValue, "values must contain at least one property.", "Provide at least one property alias and JSON value.");
        }

        if (File.Exists(targetPath) || await _store.GetHistoryAsync(request.Id, ct) is not null)
        {
            throw new SeedCopilotException(
                ErrorCodes.SeedExists,
                $"Seed '{request.Id}' already exists.",
                "Choose a new seed id; applied seeds are immutable.");
        }

        var schema = await _store.GetSchemaAsync(ct);
        Validation.RequireDocType(schema, request.DocType);
        Validation.RequireAllowedDocType(_options, request.DocType);

        if (!PathTools.TryParseRootedPath(request.ParentPath, out _))
        {
            throw new SeedCopilotException(
                ErrorCodes.UnknownPath,
                $"Parent path '{request.ParentPath}' must start with '/'.",
                "Use an absolute path such as /site/settings, or '/' for the root.");
        }

        var tree = await NodeTree.LoadAsync(_store, ct);
        string parentPath;
        if (string.IsNullOrWhiteSpace(request.ParentPath) || request.ParentPath == "/")
        {
            parentPath = "/";
        }
        else
        {
            var parentNode = tree.ResolveTarget(request.ParentPath);
            parentPath = tree.PathOf(parentNode);
        }

        var culture = Validation.NormalizeCulture(schema, request.Culture);
        foreach (var (alias, value) in request.Values)
        {
            var property = Validation.RequireProperty(schema, request.DocType, alias);
            Validation.RequireValidValue(property, alias, value);
        }

        var key = Guid.NewGuid();
        var valuesObject = new JsonObject();
        foreach (var (alias, value) in request.Values)
        {
            valuesObject[alias] = JsonNode.Parse(value.GetRawText());
        }

        var setOperation = new JsonObject
        {
            ["op"] = mode == ValueMode.SetOnce ? "setOnce" : "defaultIfEmpty",
            ["target"] = (parentPath == "/" ? string.Empty : parentPath) + "/" + PathTools.Slugify(request.Name),
            ["values"] = valuesObject,
        };
        if (culture is null)
        {
            setOperation["culture"] = null;
        }
        else
        {
            setOperation["culture"] = JsonValue.Create(culture);
        }

        var operations = new JsonArray
        {
            new JsonObject
            {
                ["op"] = "ensureNode",
                ["key"] = key.ToString("D"),
                ["docType"] = request.DocType,
                ["name"] = request.Name,
                ["parent"] = parentPath,
                ["published"] = true,
            },
            setOperation,
        };

        var document = new JsonObject
        {
            ["id"] = request.Id,
            ["description"] = request.Description,
            ["operations"] = operations,
        };

        var canonicalJson = CanonicalJson.Canonicalize(JsonSerializer.SerializeToElement(document));
        Directory.CreateDirectory(seedsDirectory);
        var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(canonicalJson + "\n");
        try
        {
            // CreateNew is atomic: concurrent scaffold calls for the same id cannot overwrite each other.
            await using var stream = new FileStream(targetPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, useAsync: true);
            await stream.WriteAsync(bytes, ct);
        }
        catch (IOException) when (File.Exists(targetPath))
        {
            throw new SeedCopilotException(
                ErrorCodes.SeedExists,
                $"Seed '{request.Id}' already exists.",
                "Choose a new seed id; applied seeds are immutable.");
        }

        return new ScaffoldResult(targetPath, request.Id, canonicalJson);
    }

    private static void EnsureContained(string seedsDirectory, string targetPath)
    {
        var root = Path.GetFullPath(seedsDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!targetPath.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            throw new SeedCopilotException(
                ErrorCodes.PathOutsideSeedsDir,
                "Scaffold target escapes SEEDCOPILOT_SEEDS_DIR.",
                "Use a simple seed id; paths are not allowed.");
        }
    }
}
