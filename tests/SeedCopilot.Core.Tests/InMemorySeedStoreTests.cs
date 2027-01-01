using SeedCopilot.Core;
using SeedCopilot.Tests.Fakes;
using Xunit;

namespace SeedCopilot.Tests;

public class InMemorySeedStoreTests
{
    [Fact]
    public async Task FailAsync_DiscardsWritesWhenRollbackCapable()
    {
        var store = new InMemorySeedStore(TestSchema.CreateSchema(), TestData.InitialNodes(), rollback: true);
        await using (var session = await store.BeginApplyAsync(CancellationToken.None))
        {
            await session.EnsureNodeAsync(
                new EnsureNodeRequest(TestKeys.Banner, TestKeys.SettingsFolder, "bannerSettings", "Banner Settings", true),
                CancellationToken.None);
            await session.FailAsync(
                new SeedHistoryRecord("seed-r", "c", SeedStatuses.Failed, null, null, null, null, "boom"),
                CancellationToken.None);
        }

        Assert.Null(await store.FindByKeyAsync(TestKeys.Banner, CancellationToken.None));
        Assert.Equal(SeedStatuses.Failed, (await store.GetHistoryAsync("seed-r", CancellationToken.None))!.Status);
    }

    [Fact]
    public async Task FailAsync_KeepsWritesWhenRollbackUnsupported()
    {
        var store = new InMemorySeedStore(TestSchema.CreateSchema(), TestData.InitialNodes(), rollback: false);
        await using (var session = await store.BeginApplyAsync(CancellationToken.None))
        {
            await session.EnsureNodeAsync(
                new EnsureNodeRequest(TestKeys.Banner, TestKeys.SettingsFolder, "bannerSettings", "Banner Settings", true),
                CancellationToken.None);
            await session.FailAsync(
                new SeedHistoryRecord("seed-n", "c", SeedStatuses.Failed, null, null, null, "[0]", "boom"),
                CancellationToken.None);
        }

        Assert.NotNull(await store.FindByKeyAsync(TestKeys.Banner, CancellationToken.None));
        Assert.Equal(SeedStatuses.Failed, (await store.GetHistoryAsync("seed-n", CancellationToken.None))!.Status);
    }
}
