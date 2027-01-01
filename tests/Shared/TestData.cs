using System.Text.Json;
using SeedCopilot.Core;

namespace SeedCopilot.Tests;

internal static class TestKeys
{
    public static readonly Guid Site = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static readonly Guid Home = Guid.Parse("22222222-2222-2222-2222-222222222222");
    public static readonly Guid Help = Guid.Parse("33333333-3333-3333-3333-333333333333");
    public static readonly Guid SettingsFolder = Guid.Parse("44444444-4444-4444-4444-444444444444");
    public static readonly Guid SiteSettings = Guid.Parse("55555555-5555-5555-5555-555555555555");
    public static readonly Guid Banner = Guid.Parse("8f14e45f-ceea-467a-9f9b-2f6f5c9b0a11");
    public static readonly Guid Third = Guid.Parse("66666666-6666-6666-6666-666666666666");
}

internal static class TestEditorSemantics
{
    public static readonly IReadOnlyList<DataTypeSchema> DataTypes =
    [
        new("textstring", "textstring", "{}"),
        new("boolean", "boolean", "{}"),
        new("integer", "integer", "{}"),
        new("richText", "richText", "{}"),
    ];

    public static PropertySchema Create(string docTypeAlias, string alias, string dataTypeAlias, bool mandatory = false)
    {
        var editor = DataTypes.Single(d => d.Alias == dataTypeAlias).Editor;
        return CreateForEditor(docTypeAlias, alias, dataTypeAlias, editor, mandatory);
    }

    public static PropertySchema CreateForEditor(
        string docTypeAlias, string alias, string dataTypeAlias, string editor, bool mandatory) => editor switch
    {
        "textstring" => new PropertySchema(alias, docTypeAlias, dataTypeAlias, editor, mandatory, ValueKinds.String, IsNullOrWhitespace, Clone, IsStringOrNull),
        "boolean" => new PropertySchema(alias, docTypeAlias, dataTypeAlias, editor, mandatory, ValueKinds.Scalar, _ => false, Clone, IsBoolean),
        "integer" => new PropertySchema(alias, docTypeAlias, dataTypeAlias, editor, mandatory, ValueKinds.Scalar, _ => false, Clone, IsInteger),
        "richText" => new PropertySchema(alias, docTypeAlias, dataTypeAlias, editor, mandatory, ValueKinds.RichText, IsNullOrWhitespace, Clone, IsStringOrNull),
        _ => new PropertySchema(alias, docTypeAlias, dataTypeAlias, editor, mandatory, ValueKinds.Json, IsDefaultEmpty, Clone, _ => true),
    };

    private static bool IsDefaultEmpty(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Undefined or JsonValueKind.Null => true,
        JsonValueKind.String => string.IsNullOrWhiteSpace(value.GetString()),
        JsonValueKind.Array => value.GetArrayLength() == 0,
        JsonValueKind.Object => !value.EnumerateObject().Any(),
        _ => false,
    };

    private static bool IsNullOrWhitespace(JsonElement value) =>
        value.ValueKind == JsonValueKind.Null || (value.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(value.GetString()));

    private static bool IsStringOrNull(JsonElement value) => value.ValueKind is JsonValueKind.String or JsonValueKind.Null;

    private static bool IsBoolean(JsonElement value) => value.ValueKind is JsonValueKind.True or JsonValueKind.False;

    private static bool IsInteger(JsonElement value) => value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out _);

    private static JsonElement Clone(JsonElement value) => value.Clone();
}

internal static class TestSchema
{
    public static readonly IReadOnlyList<DocTypeSchema> DocTypes =
    [
        new("site", "Site", IsElement: false, AllowAsRoot: true),
        new("settingsFolder", "Settings Folder", IsElement: false, AllowAsRoot: false),
        new("bannerSettings", "Banner Settings", IsElement: false, AllowAsRoot: false),
        new("siteSettings", "Site Settings", IsElement: false, AllowAsRoot: false),
        new("navigationRoot", "Navigation Root", IsElement: false, AllowAsRoot: false),
        new("homePage", "Home Page", IsElement: false, AllowAsRoot: false),
        new("helpPage", "Help Page", IsElement: false, AllowAsRoot: false),
    ];

    public static readonly IReadOnlyList<LocaleSchema> Locales =
    [
        new("en-US", "English (United States)", IsDefault: true),
    ];

    public static readonly IReadOnlyList<PropertySchema> Properties =
    [
        TestEditorSemantics.Create("bannerSettings", "title", "textstring"),
        TestEditorSemantics.Create("bannerSettings", "isEnabled", "boolean"),
        TestEditorSemantics.Create("bannerSettings", "maxItems", "integer"),
        TestEditorSemantics.Create("bannerSettings", "subheading", "textstring"),
        TestEditorSemantics.Create("siteSettings", "siteName", "textstring", mandatory: true),
        TestEditorSemantics.Create("siteSettings", "tagline", "textstring"),
        TestEditorSemantics.Create("siteSettings", "contactEmail", "textstring"),
        TestEditorSemantics.Create("navigationRoot", "headerLinkText", "textstring"),
        TestEditorSemantics.Create("navigationRoot", "showSearch", "boolean"),
        TestEditorSemantics.Create("homePage", "heading", "textstring"),
        TestEditorSemantics.Create("homePage", "body", "richText"),
        TestEditorSemantics.Create("helpPage", "helpTitle", "textstring"),
        TestEditorSemantics.Create("helpPage", "helpBody", "richText"),
    ];

    public static ContentSchema CreateSchema() =>
        new(DocTypes, Properties, TestEditorSemantics.DataTypes, Locales);
}

internal static class TestData
{
    public static IReadOnlyList<ContentNode> InitialNodes() =>
    [
        Node(TestKeys.Site, null, "site", "Site", true),
        Node(TestKeys.Home, TestKeys.Site, "homePage", "Home", true, ("heading", "Welcome to the Demo"), ("body", "<p>Fabricated demo content.</p>")),
        Node(TestKeys.Help, TestKeys.Site, "helpPage", "Help", true, ("helpTitle", "Help Centre"), ("helpBody", "<p>How can we help?</p>")),
        Node(TestKeys.SettingsFolder, TestKeys.Site, "settingsFolder", "Settings", true),
    ];

    private static ContentNode Node(
        Guid key, Guid? parent, string docType, string name, bool published, params (string Alias, string Value)[] values)
    {
        var inner = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var (alias, value) in values)
        {
            inner[alias] = TestSeeds.Json(JsonSerializer.Serialize(value));
        }

        return new ContentNode(
            key, parent, docType, name, published,
            new Dictionary<string, IReadOnlyDictionary<string, JsonElement>>(StringComparer.Ordinal) { [string.Empty] = inner });
    }
}

internal static class TestSeeds
{
    public static JsonElement Json(string raw)
    {
        using var document = JsonDocument.Parse(raw);
        return document.RootElement.Clone();
    }

    public static string BannerSeedJson(string titleJson = "\"Welcome\"", int maxItems = 3) => """
        {
          "id": "2027-01-01-banner-settings",
          "description": "Banner settings node for the demo microsite",
          "operations": [
            {"op":"ensureNode","key":"8f14e45f-ceea-467a-9f9b-2f6f5c9b0a11","docType":"bannerSettings","name":"Banner Settings","parent":"/site/settings","published":true},
            {"op":"setOnce","target":"/site/settings/banner-settings","culture":null,"values":{"title":__TITLE__,"isEnabled":true}},
            {"op":"defaultIfEmpty","target":"/site/settings/banner-settings","culture":null,"values":{"maxItems":__MAXITEMS__}}
          ]
        }
        """.Replace("__TITLE__", titleJson).Replace("__MAXITEMS__", maxItems.ToString(System.Globalization.CultureInfo.InvariantCulture));

    public static string SiteSettingsSeedJson() => """
        {
          "id": "2027-01-01-site-settings",
          "description": "Site settings node for the demo microsite",
          "operations": [
            {"op":"ensureNode","key":"55555555-5555-5555-5555-555555555555","docType":"siteSettings","name":"Site Settings","parent":"/site/settings","published":true},
            {"op":"setOnce","target":"/site/settings/site-settings","culture":null,"values":{"siteName":"Demo Microsite","tagline":"Fabricated demo content"}}
          ]
        }
        """;

    public static string BadParentSeed(string id, string parentPath) => """
        {
          "id": "__ID__",
          "description": "seed with a parent that may not exist",
          "operations": [
            {"op":"ensureNode","key":"66666666-6666-6666-6666-666666666666","docType":"siteSettings","name":"Third Settings","parent":"__PARENT__","published":true},
            {"op":"setOnce","target":"/site/settings/third-settings","culture":null,"values":{"siteName":"Third"}}
          ]
        }
        """.Replace("__ID__", id).Replace("__PARENT__", parentPath);
}
