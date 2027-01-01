using System.Text.Json;
using SeedCopilot.Core;

namespace SeedCopilot.Demo;

public static class DemoFixture
{
    public static readonly Guid SiteKey = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static readonly Guid HomeKey = Guid.Parse("22222222-2222-2222-2222-222222222222");
    public static readonly Guid HelpKey = Guid.Parse("33333333-3333-3333-3333-333333333333");
    public static readonly Guid SettingsKey = Guid.Parse("44444444-4444-4444-4444-444444444444");
    public static readonly Guid SiteSettingsSeedKey = Guid.Parse("55555555-5555-5555-5555-555555555555");
    public static readonly Guid BannerSettingsSeedKey = Guid.Parse("8f14e45f-ceea-467a-9f9b-2f6f5c9b0a11");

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
        DemoEditorSemantics.Create("bannerSettings", "title", "textstring"),
        DemoEditorSemantics.Create("bannerSettings", "isEnabled", "boolean"),
        DemoEditorSemantics.Create("bannerSettings", "maxItems", "integer"),
        DemoEditorSemantics.Create("bannerSettings", "subheading", "textstring"),
        DemoEditorSemantics.Create("siteSettings", "siteName", "textstring", mandatory: true),
        DemoEditorSemantics.Create("siteSettings", "tagline", "textstring"),
        DemoEditorSemantics.Create("siteSettings", "contactEmail", "textstring"),
        DemoEditorSemantics.Create("navigationRoot", "headerLinkText", "textstring"),
        DemoEditorSemantics.Create("navigationRoot", "showSearch", "boolean"),
        DemoEditorSemantics.Create("homePage", "heading", "textstring"),
        DemoEditorSemantics.Create("homePage", "body", "richText"),
        DemoEditorSemantics.Create("helpPage", "helpTitle", "textstring"),
        DemoEditorSemantics.Create("helpPage", "helpBody", "richText"),
    ];

    public static ContentSchema CreateSchema() =>
        new(DocTypes, Properties, DemoEditorSemantics.DataTypes, Locales);

    public static IReadOnlyList<ContentNode> CreateInitialNodes() =>
    [
        Node(SiteKey, null, "site", "Site", true),
        Node(HomeKey, SiteKey, "homePage", "Home", true, ("heading", "Welcome to the Demo"), ("body", "<p>Fabricated demo content.</p>")),
        Node(HelpKey, SiteKey, "helpPage", "Help", true, ("helpTitle", "Help Centre"), ("helpBody", "<p>How can we help?</p>")),
        Node(SettingsKey, SiteKey, "settingsFolder", "Settings", true),
    ];

    private static ContentNode Node(
        Guid key, Guid? parent, string docType, string name, bool published, params (string Alias, string Value)[] values)
    {
        var inner = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var (alias, value) in values)
        {
            using var document = JsonDocument.Parse(JsonSerializer.Serialize(value));
            inner[alias] = document.RootElement.Clone();
        }

        return new ContentNode(
            key,
            parent,
            docType,
            name,
            published,
            new Dictionary<string, IReadOnlyDictionary<string, JsonElement>>(StringComparer.Ordinal)
            {
                [string.Empty] = inner,
            });
    }
}
