using SeedCopilot.Core;
using Xunit;

namespace SeedCopilot.Tests;

public class NonRollbackPartialFailureTests
{
    [Fact]
    public async Task C6b_NonRollbackPartialFailure_RecordsWrittenOps_RetryProducesNoDuplicates()
    {
        using var harness = EngineHarness.Create("fake-norollback");
        harness.Fake!.FailSetValuesKey = TestKeys.Banner;
        harness.WriteSeed("2027-01-01-banner-settings", TestSeeds.BannerSeedJson());

        var failedRun = await harness.Engine.ApplyAsync(new ApplyRequest(null, null), CancellationToken.None);

        Assert.NotNull(failedRun.Failed);
        Assert.Equal(new[] { 0 }, failedRun.Failed!.WrittenOps!.ToArray());
        var failedRow = await harness.Store.GetHistoryAsync("2027-01-01-banner-settings", CancellationToken.None);
        Assert.Equal(SeedStatuses.Failed, failedRow!.Status);
        Assert.Equal("[0]", failedRow.WrittenOpsJson);
        Assert.NotNull(await harness.FindNodeAsync(TestKeys.Banner));

        harness.Fake.FailSetValuesKey = null;
        var retryRun = await harness.Engine.ApplyAsync(new ApplyRequest(null, null), CancellationToken.None);

        Assert.Null(retryRun.Failed);
        Assert.Equal(1, await harness.CountChildrenNamedAsync(TestKeys.SettingsFolder, "Banner Settings"));
        var node = await harness.FindNodeAsync(TestKeys.Banner);
        Assert.Equal("Welcome", node!.Values[""]["title"].GetString());
        var history = await harness.Store.ListHistoryAsync(CancellationToken.None);
        Assert.Equal(SeedStatuses.Applied, Assert.Single(history).Status);
    }
}
