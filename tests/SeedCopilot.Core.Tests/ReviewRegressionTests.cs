using System.Text.Json;
using SeedCopilot.Core;
using Xunit;

namespace SeedCopilot.Tests;

public class ReviewRegressionTests
{
    private static ScaffoldRequest BannerScaffold() => new(
        "2027-04-01-promo-banner",
        "Scaffold regression fixture",
        "bannerSettings",
        "/site/settings",
        "Promo Banner",
        new Dictionary<string, JsonElement> { ["title"] = TestSeeds.Json("\"Hello\"") },
        "setOnce",
        null);

    [Fact]
    public async Task Status_SurfacesInvalidSeedFiles()
    {
        using var harness = EngineHarness.Create();
        File.WriteAllText(Path.Combine(harness.SeedsDir, "broken.json"), "{ not json");

        var status = await harness.Engine.StatusAsync(new StatusRequest(false), CancellationToken.None);

        var error = Assert.Single(status.SeedErrors);
        Assert.Contains("broken.json", error);
        Assert.Contains(ErrorCodes.InvalidSeed, error);
        var rendered = SeedRenderer.RenderStatus(status, includeDrift: false);
        Assert.Contains("Seed file errors: 1", rendered);
    }

    [Fact]
    public async Task Scaffold_RefusedInReadonlyMode_AndWhenFrozen()
    {
        using (var readonlyHarness = EngineHarness.Create(writeMode: SeedCopilotOptions.WriteModeReadOnly))
        {
            var exception = await Assert.ThrowsAsync<SeedCopilotException>(
                () => readonlyHarness.Scaffolder.ScaffoldAsync(BannerScaffold(), CancellationToken.None));
            Assert.Equal(ErrorCodes.WriteModeReadonly, exception.Code);
            Assert.Empty(Directory.GetFiles(readonlyHarness.SeedsDir));
        }

        using (var frozenHarness = EngineHarness.Create())
        {
            frozenHarness.SetStoreFrozen(true);
            var exception = await Assert.ThrowsAsync<SeedCopilotException>(
                () => frozenHarness.Scaffolder.ScaffoldAsync(BannerScaffold(), CancellationToken.None));
            Assert.Equal(ErrorCodes.WriteFrozen, exception.Code);
            Assert.Empty(Directory.GetFiles(frozenHarness.SeedsDir));
        }
    }

    [Fact]
    public async Task Apply_ConcurrentCalls_AreSerialized_SecondSkips()
    {
        using var harness = EngineHarness.Create("fake-rollback");
        harness.Fake!.ReadDelayMs = 100;
        harness.WriteSeed("2027-01-01-banner-settings", TestSeeds.BannerSeedJson());

        var first = harness.Engine.ApplyAsync(new ApplyRequest(null, "first"), CancellationToken.None);
        var second = harness.Engine.ApplyAsync(new ApplyRequest(null, "second"), CancellationToken.None);
        var results = await Task.WhenAll(first, second);

        Assert.Single(results, result => result.Applied.Count == 1);
        Assert.Single(results, result => result.Skipped.Count == 1);
        Assert.All(results, result => Assert.Null(result.Failed));
        var history = await harness.Store.ListHistoryAsync(CancellationToken.None);
        Assert.Equal(SeedStatuses.Applied, Assert.Single(history).Status);
        Assert.Equal(1, await harness.CountChildrenNamedAsync(TestKeys.SettingsFolder, "Banner Settings"));
    }

    [Fact]
    public void NodeTree_PathOf_ThrowsStructuredError_OnParentCycle()
    {
        var first = TestKeys.Banner;
        var second = Guid.NewGuid();
        var nodes = new[]
        {
            new ContentNode(first, second, "bannerSettings", "First", true, new Dictionary<string, IReadOnlyDictionary<string, JsonElement>>()),
            new ContentNode(second, first, "bannerSettings", "Second", true, new Dictionary<string, IReadOnlyDictionary<string, JsonElement>>()),
        };
        var tree = new NodeTree(nodes);

        var exception = Assert.Throws<SeedCopilotException>(() => tree.PathOf(first));

        Assert.Equal(ErrorCodes.StoreUnavailable, exception.Code);
    }

    [Fact]
    public void Slugify_NormalizesUnicodeComposition()
    {
        Assert.Equal("caf\u00e9", PathTools.Slugify("Cafe\u0301"));
        Assert.Equal(PathTools.Slugify("Cafe\u0301"), PathTools.Slugify("Caf\u00e9"));
    }

    [Fact]
    public void SeedLoader_LoadFile_OnUnreadablePath_ThrowsInvalidSeed()
    {
        var directory = Path.Combine(Path.GetTempPath(), "seedcopilot-tests", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(directory);
        try
        {
            var exception = Assert.Throws<SeedCopilotException>(() => SeedLoader.LoadFile(directory));
            Assert.Equal(ErrorCodes.InvalidSeed, exception.Code);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
