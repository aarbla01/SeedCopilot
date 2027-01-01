using System.Text.Json;

namespace SeedCopilot.Core;

internal static class Validation
{
    public static async Task EnsureWritableAsync(ISeedDataStore store, SeedCopilotOptions options, CancellationToken ct)
    {
        if (!options.WritesAllowed)
        {
            throw new SeedCopilotException(
                ErrorCodes.WriteModeReadonly,
                "Writes are disabled: SEEDCOPILOT_WRITE_MODE is readonly.",
                "Ask the operator to run with SEEDCOPILOT_WRITE_MODE=apply, or use plan_seeds to preview changes.");
        }

        if (options.WriteFreeze || await store.IsWriteFrozenAsync(ct))
        {
            throw new SeedCopilotException(
                ErrorCodes.WriteFrozen,
                "Writes are frozen; apply_seeds is refused.",
                "Ask the operator to lift the write-freeze or run in a non-frozen environment.");
        }
    }

    public static DocTypeSchema RequireDocType(ContentSchema schema, string alias)
    {
        return schema.FindDocType(alias)
            ?? throw new SeedCopilotException(
                ErrorCodes.UnknownDocType,
                $"Unknown document type '{alias}'.",
                "Check schema://content-model for available document types.");
    }

    public static PropertySchema RequireProperty(ContentSchema schema, string docTypeAlias, string alias)
    {
        return schema.FindProperty(docTypeAlias, alias)
            ?? throw new SeedCopilotException(
                ErrorCodes.UnknownProperty,
                $"Document type '{docTypeAlias}' has no property '{alias}'.",
                "Check schema://content-model for property aliases.");
    }

    public static string? NormalizeCulture(ContentSchema schema, string? culture)
    {
        if (culture is null)
        {
            return null;
        }

        if (!schema.HasLocale(culture))
        {
            throw new SeedCopilotException(
                ErrorCodes.InvalidCulture,
                $"Unknown culture '{culture}'.",
                "Use null for the invariant culture or one of the locales in schema://content-model.");
        }

        return culture;
    }

    public static void RequireValidValue(PropertySchema property, string alias, JsonElement value)
    {
        if (!property.IsValid(value))
        {
            throw new SeedCopilotException(
                ErrorCodes.InvalidValue,
                $"Value for property '{alias}' is not valid for editor '{property.Editor}' (expected {property.ValueKind}).",
                "Check the property's editor type in schema://content-model.");
        }
    }

    public static void RequireAllowedDocType(SeedCopilotOptions options, string docTypeAlias)
    {
        if (!options.AllowedDocTypes.Contains(docTypeAlias))
        {
            throw new SeedCopilotException(
                ErrorCodes.DisallowedDocType,
                $"Document type '{docTypeAlias}' is not in the seed allowlist.",
                $"Allowed types: {string.Join(", ", options.AllowedDocTypes.Order(StringComparer.Ordinal))}. See schema://content-model.");
        }
    }

    public static JsonElement? GetValue(ContentNode node, string culture, string alias)
    {
        if (node.Values.TryGetValue(culture, out var perCulture) && perCulture.TryGetValue(alias, out var value))
        {
            return value;
        }

        return null;
    }

    public static string CanonicalValue(PropertySchema property, JsonElement value) =>
        CanonicalJson.Canonicalize(property.NormalizeValue(value));

    public static string Display(string value)
    {
        const int max = 80;
        return value.Length <= max ? value : value[..max] + "...";
    }
}
