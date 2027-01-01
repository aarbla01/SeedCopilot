using SeedCopilot.Core;
using Xunit;

namespace SeedCopilot.Tests;

public class OptionsTests
{
    private static SeedCopilotOptions Parse(Dictionary<string, string?>? env = null) =>
        SeedCopilotOptions.FromEnvironment(key =>
            env is not null && env.TryGetValue(key, out var value) ? value : null);

    [Fact]
    public void Defaults_MatchLockedDecisions()
    {
        var options = Parse();

        Assert.Equal(Path.GetFullPath("./content-seeds"), options.SeedsDirectory);
        Assert.Equal(SeedCopilotOptions.WriteModeReadOnly, options.WriteMode);
        Assert.False(options.WriteFreeze);
        Assert.Equal(new[] { "bannerSettings", "navigationRoot", "siteSettings" }, options.AllowedDocTypes.Order().ToArray());
        Assert.Equal(new[] { "bannerSettings", "siteSettings" }, options.RequiredDocTypes.Order().ToArray());
    }

    [Fact]
    public void ParsesOverrides_AndTrimsLists()
    {
        var options = Parse(new Dictionary<string, string?>
        {
            ["SEEDCOPILOT_SEEDS_DIR"] = "custom-seeds",
            ["SEEDCOPILOT_WRITE_MODE"] = "apply",
            ["SEEDCOPILOT_WRITE_FREEZE"] = "true",
            ["SEEDCOPILOT_ALLOWED_TYPES"] = " siteSettings , bannerSettings ",
            ["SEEDCOPILOT_REQUIRED_TYPES"] = "siteSettings",
        });

        Assert.Equal(Path.GetFullPath("custom-seeds"), options.SeedsDirectory);
        Assert.Equal(SeedCopilotOptions.WriteModeApply, options.WriteMode);
        Assert.True(options.WriteFreeze);
        Assert.Equal(new[] { "bannerSettings", "siteSettings" }, options.AllowedDocTypes.Order().ToArray());
        Assert.Equal(new[] { "siteSettings" }, options.RequiredDocTypes.ToArray());
    }

    [Theory]
    [InlineData("SEEDCOPILOT_WRITE_MODE", "admin")]
    [InlineData("SEEDCOPILOT_WRITE_FREEZE", "maybe")]
    public void InvalidValues_ThrowConfigInvalid(string key, string value)
    {
        var exception = Assert.Throws<SeedCopilotException>(() =>
            Parse(new Dictionary<string, string?> { [key] = value }));

        Assert.Equal(ErrorCodes.ConfigInvalid, exception.Code);
    }
}
