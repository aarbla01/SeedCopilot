using System.Text.Json;
using SeedCopilot.Core;

namespace SeedCopilot.Demo;

public static class DemoEditorSemantics
{
    public static readonly IReadOnlyList<DataTypeSchema> DataTypes =
    [
        new("textstring", "textstring", "{}"),
        new("boolean", "boolean", "{}"),
        new("integer", "integer", "{}"),
        new("richText", "richText", "{}"),
    ];

    public static PropertySchema Create(
        string docTypeAlias,
        string alias,
        string dataTypeAlias,
        bool mandatory = false)
    {
        var editor = DataTypes.Single(d => d.Alias == dataTypeAlias).Editor;
        return CreateForEditor(docTypeAlias, alias, dataTypeAlias, editor, mandatory);
    }

    public static PropertySchema CreateForEditor(
        string docTypeAlias,
        string alias,
        string dataTypeAlias,
        string editor,
        bool mandatory)
    {
        return editor switch
        {
            "textstring" => new PropertySchema(alias, docTypeAlias, dataTypeAlias, editor, mandatory, ValueKinds.String,
                IsEmpty: IsNullOrWhitespace, NormalizeValue: Clone, IsValid: IsStringOrNull),
            "boolean" => new PropertySchema(alias, docTypeAlias, dataTypeAlias, editor, mandatory, ValueKinds.Scalar,
                IsEmpty: _ => false, NormalizeValue: Clone, IsValid: IsBoolean),
            "integer" => new PropertySchema(alias, docTypeAlias, dataTypeAlias, editor, mandatory, ValueKinds.Scalar,
                IsEmpty: _ => false, NormalizeValue: Clone, IsValid: IsInteger),
            "richText" => new PropertySchema(alias, docTypeAlias, dataTypeAlias, editor, mandatory, ValueKinds.RichText,
                IsEmpty: IsNullOrWhitespace, NormalizeValue: Clone, IsValid: IsStringOrNull),
            _ => new PropertySchema(alias, docTypeAlias, dataTypeAlias, editor, mandatory, ValueKinds.Json,
                IsEmpty: IsDefaultEmpty, NormalizeValue: Clone, IsValid: _ => true),
        };
    }

    public static bool IsDefaultEmpty(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Undefined or JsonValueKind.Null => true,
        JsonValueKind.String => string.IsNullOrWhiteSpace(value.GetString()),
        JsonValueKind.Array => value.GetArrayLength() == 0,
        JsonValueKind.Object => !value.EnumerateObject().Any(),
        _ => false,
    };

    private static bool IsNullOrWhitespace(JsonElement value) =>
        value.ValueKind == JsonValueKind.Null || (value.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(value.GetString()));

    private static bool IsStringOrNull(JsonElement value) =>
        value.ValueKind is JsonValueKind.String or JsonValueKind.Null;

    private static bool IsBoolean(JsonElement value) =>
        value.ValueKind is JsonValueKind.True or JsonValueKind.False;

    private static bool IsInteger(JsonElement value) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out _);

    private static JsonElement Clone(JsonElement value) => value.Clone();
}
