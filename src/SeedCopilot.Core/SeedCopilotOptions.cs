namespace SeedCopilot.Core;

public sealed record SeedCopilotOptions(
    string SeedsDirectory,
    string WriteMode,
    bool WriteFreeze,
    IReadOnlySet<string> AllowedDocTypes,
    IReadOnlySet<string> RequiredDocTypes)
{
    public const string WriteModeReadOnly = "readonly";
    public const string WriteModeApply = "apply";

    public const string DefaultAllowedTypes = "siteSettings,bannerSettings,navigationRoot";
    public const string DefaultRequiredTypes = "siteSettings,bannerSettings";

    public bool WritesAllowed => WriteMode == WriteModeApply;

    public static SeedCopilotOptions FromEnvironment(Func<string, string?>? getEnvironment = null)
    {
        getEnvironment ??= Environment.GetEnvironmentVariable;

        var seedsDirectory = getEnvironment("SEEDCOPILOT_SEEDS_DIR");
        if (string.IsNullOrWhiteSpace(seedsDirectory))
        {
            seedsDirectory = "./content-seeds";
        }

        var writeMode = (getEnvironment("SEEDCOPILOT_WRITE_MODE") ?? WriteModeReadOnly).Trim().ToLowerInvariant();
        if (writeMode is not (WriteModeReadOnly or WriteModeApply))
        {
            throw new SeedCopilotException(
                ErrorCodes.ConfigInvalid,
                $"Invalid SEEDCOPILOT_WRITE_MODE '{writeMode}'. Expected 'readonly' or 'apply'.",
                "Set SEEDCOPILOT_WRITE_MODE=readonly (default) or apply.");
        }

        var writeFreeze = ParseBoolean(getEnvironment("SEEDCOPILOT_WRITE_FREEZE"), "SEEDCOPILOT_WRITE_FREEZE");

        var allowed = ParseList(getEnvironment("SEEDCOPILOT_ALLOWED_TYPES"), DefaultAllowedTypes);
        var required = ParseList(getEnvironment("SEEDCOPILOT_REQUIRED_TYPES"), DefaultRequiredTypes);

        return new SeedCopilotOptions(
            Path.GetFullPath(seedsDirectory),
            writeMode,
            writeFreeze,
            allowed,
            required);
    }

    private static bool ParseBoolean(string? raw, string envName)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        return raw.Trim().ToLowerInvariant() switch
        {
            "true" or "1" => true,
            "false" or "0" => false,
            _ => throw new SeedCopilotException(
                ErrorCodes.ConfigInvalid,
                $"Invalid {envName} value '{raw}'. Expected true or false.",
                $"Set {envName}=true or false."),
        };
    }

    private static IReadOnlySet<string> ParseList(string? raw, string defaultValue)
    {
        var source = string.IsNullOrWhiteSpace(raw) ? defaultValue : raw;
        return source
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.Ordinal);
    }
}
