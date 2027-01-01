using System.Text.Json;
using System.Text.RegularExpressions;

namespace SeedCopilot.Core;

public static partial class SeedLoader
{
    public const string IdPattern = "^[a-z0-9][a-z0-9._-]{0,63}$";

    [GeneratedRegex(IdPattern, RegexOptions.CultureInvariant)]
    private static partial Regex IdRegex();

    public static bool IsValidId(string? id) => !string.IsNullOrEmpty(id) && IdRegex().IsMatch(id);

    public static SeedLoadResult LoadDirectory(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return new SeedLoadResult(Array.Empty<SeedFile>(), Array.Empty<SeedLoadError>());
        }

        var files = Directory.EnumerateFiles(directory, "*.json", SearchOption.TopDirectoryOnly)
            .OrderBy(path => Path.GetFileName(path), StringComparer.Ordinal);

        var seeds = new List<SeedFile>();
        var errors = new List<SeedLoadError>();
        var seenIds = new HashSet<string>(StringComparer.Ordinal);

        foreach (var file in files)
        {
            try
            {
                var seed = LoadFile(file);
                if (!seenIds.Add(seed.Id))
                {
                    errors.Add(new SeedLoadError(file, seed.Id, ErrorCodes.InvalidSeed, $"Duplicate seed id '{seed.Id}'."));
                    continue;
                }

                seeds.Add(seed);
            }
            catch (SeedCopilotException exception)
            {
                errors.Add(new SeedLoadError(file, Path.GetFileNameWithoutExtension(file), exception.Code, exception.Message));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                errors.Add(new SeedLoadError(
                    file, Path.GetFileNameWithoutExtension(file), ErrorCodes.InvalidSeed, $"Could not read seed file: {exception.Message}"));
            }
        }

        return new SeedLoadResult(seeds, errors);
    }

    public static SeedFile LoadFile(string filePath)
    {
        string text;
        try
        {
            text = File.ReadAllText(filePath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw InvalidSeed($"Could not read seed file: {exception.Message}");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(text);
        }
        catch (JsonException exception)
        {
            throw InvalidSeed($"Malformed JSON: {exception.Message}");
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw InvalidSeed("Seed document must be a JSON object.");
            }

            string canonicalJson;
            try
            {
                canonicalJson = CanonicalJson.Canonicalize(root);
            }
            catch (SeedCopilotException exception) when (exception.Code == ErrorCodes.InvalidValue)
            {
                throw InvalidSeed(exception.Message);
            }

            var id = RequireString(root, "id");
            if (!IsValidId(id))
            {
                throw InvalidSeed($"Invalid seed id '{id}'. Expected pattern {IdPattern}.");
            }

            var fileName = Path.GetFileNameWithoutExtension(filePath);
            if (!string.Equals(fileName, id, StringComparison.Ordinal))
            {
                throw InvalidSeed($"Filename '{fileName}.json' does not match seed id '{id}'.");
            }

            var description = RequireString(root, "description");
            if (!root.TryGetProperty("operations", out var operationsElement) || operationsElement.ValueKind != JsonValueKind.Array)
            {
                throw InvalidSeed("Seed document requires an 'operations' array.");
            }

            var operations = new List<SeedOperation>();
            var index = 0;
            foreach (var operationElement in operationsElement.EnumerateArray())
            {
                operations.Add(ParseOperation(operationElement, index));
                index++;
            }

            return new SeedFile(id, description, operations, canonicalJson, CanonicalJson.Checksum(canonicalJson), filePath);
        }
    }

    private static SeedOperation ParseOperation(JsonElement element, int index)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw InvalidSeed($"Operation {index} must be a JSON object.");
        }

        var op = RequireString(element, "op");
        switch (op)
        {
            case "ensureNode":
                return ParseEnsureNode(element, index);
            case "setOnce":
                return ParseSetValues(element, index, ValueMode.SetOnce);
            case "defaultIfEmpty":
                return ParseSetValues(element, index, ValueMode.DefaultIfEmpty);
            default:
                throw InvalidSeed($"Operation {index} has unknown op '{op}'.");
        }
    }

    private static EnsureNodeOperation ParseEnsureNode(JsonElement element, int index)
    {
        var docType = RequireString(element, "docType");
        var name = RequireString(element, "name");
        if (docType.Length == 0 || name.Length == 0)
        {
            throw InvalidSeed($"Operation {index}: ensureNode requires non-empty docType and name.");
        }

        Guid? key = null;
        if (element.TryGetProperty("key", out var keyElement) && keyElement.ValueKind != JsonValueKind.Null)
        {
            if (keyElement.ValueKind != JsonValueKind.String || !Guid.TryParse(keyElement.GetString(), out var parsedKey))
            {
                throw InvalidSeed($"Operation {index}: ensureNode key must be a GUID string.");
            }

            key = parsedKey;
        }

        string? parent = null;
        if (element.TryGetProperty("parent", out var parentElement) && parentElement.ValueKind != JsonValueKind.Null)
        {
            if (parentElement.ValueKind != JsonValueKind.String)
            {
                throw InvalidSeed($"Operation {index}: ensureNode parent must be a string or null.");
            }

            parent = parentElement.GetString();
        }

        var published = false;
        if (element.TryGetProperty("published", out var publishedElement))
        {
            if (publishedElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                throw InvalidSeed($"Operation {index}: ensureNode published must be a boolean.");
            }

            published = publishedElement.GetBoolean();
        }

        return new EnsureNodeOperation(index, key, docType, name, parent, published);
    }

    private static SetValuesOperation ParseSetValues(JsonElement element, int index, ValueMode mode)
    {
        var target = RequireString(element, "target");
        if (target.Length == 0)
        {
            throw InvalidSeed($"Operation {index}: target must be non-empty.");
        }

        string? culture = null;
        if (element.TryGetProperty("culture", out var cultureElement) && cultureElement.ValueKind != JsonValueKind.Null)
        {
            if (cultureElement.ValueKind != JsonValueKind.String || string.IsNullOrEmpty(cultureElement.GetString()))
            {
                throw InvalidSeed($"Operation {index}: culture must be a non-empty string or null.");
            }

            culture = cultureElement.GetString();
        }

        if (!element.TryGetProperty("values", out var valuesElement) || valuesElement.ValueKind != JsonValueKind.Object)
        {
            throw InvalidSeed($"Operation {index}: values must be a JSON object.");
        }

        var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in valuesElement.EnumerateObject())
        {
            if (string.IsNullOrEmpty(property.Name))
            {
                throw InvalidSeed($"Operation {index}: value property names must be non-empty.");
            }

            values[property.Name] = property.Value.Clone();
        }

        return new SetValuesOperation(index, mode, target, culture, values);
    }

    private static string RequireString(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
        {
            throw InvalidSeed($"Missing or non-string field '{name}'.");
        }

        return value.GetString()!;
    }

    private static SeedCopilotException InvalidSeed(string message) =>
        new(ErrorCodes.InvalidSeed, message, "Fix the seed file: valid JSON, matching filename/id, and known operations/fields.");
}
