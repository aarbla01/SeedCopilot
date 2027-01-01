namespace SeedCopilot.Core;

public static class ErrorCodes
{
    public const string WriteModeReadonly = "WRITE_MODE_READONLY";
    public const string WriteFrozen = "WRITE_FROZEN";
    public const string ChecksumMismatch = "CHECKSUM_MISMATCH";
    public const string DisallowedDocType = "DISALLOWED_DOC_TYPE";
    public const string UnknownPath = "UNKNOWN_PATH";
    public const string AmbiguousPath = "AMBIGUOUS_PATH";
    public const string UnknownSeed = "UNKNOWN_SEED";
    public const string InvalidSeed = "INVALID_SEED";
    public const string InvalidId = "INVALID_ID";
    public const string PathOutsideSeedsDir = "PATH_OUTSIDE_SEEDS_DIR";
    public const string SeedExists = "SEED_EXISTS";
    public const string UnknownDocType = "UNKNOWN_DOC_TYPE";
    public const string UnknownProperty = "UNKNOWN_PROPERTY";
    public const string InvalidValue = "INVALID_VALUE";
    public const string InvalidCulture = "INVALID_CULTURE";
    public const string KeyConflict = "KEY_CONFLICT";
    public const string StoreUnavailable = "STORE_UNAVAILABLE";
    public const string StoreBusy = "STORE_BUSY";
    public const string ConfigInvalid = "CONFIG_INVALID";
    public const string InternalError = "INTERNAL_ERROR";
}

public sealed class SeedCopilotException : Exception
{
    public SeedCopilotException(string code, string message, string hint)
        : base(message)
    {
        Code = code;
        Hint = hint;
    }

    public string Code { get; }

    public string Hint { get; }
}
