using System.Text.Json;
using Microsoft.Data.Sqlite;
using SeedCopilot.Core;
using SeedCopilot.Demo;
using SeedCopilot.Tests.Fakes;
using Xunit;

namespace SeedCopilot.Tests;

public class SqliteDemoStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "seedcopilot-tests", Guid.NewGuid().ToString("n"));
    private readonly string _dbPath;

    public SqliteDemoStoreTests()
    {
        Directory.CreateDirectory(_directory);
        _dbPath = Path.Combine(_directory, "site.db");
        DemoDatabase.CreateFresh(_dbPath);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    private SqliteDemoStore CreateStore(bool writesAllowed = false) => new(_dbPath, writesAllowed);

    private void ExecuteSql(string sql)
    {
        using var connection = new SqliteConnection($"Data Source={_dbPath};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static JsonElement Json(string raw)
    {
        using var document = JsonDocument.Parse(raw);
        return document.RootElement.Clone();
    }

    [Fact]
    public async Task CreateFresh_BuildsSchemaAndFixtureContent()
    {
        var store = CreateStore();
        var schema = await store.GetSchemaAsync(CancellationToken.None);

        Assert.NotNull(schema.FindDocType("bannerSettings"));
        Assert.NotNull(schema.FindDocType("siteSettings"));
        Assert.NotNull(schema.FindProperty("siteSettings", "siteName"));
        Assert.True(schema.FindProperty("siteSettings", "siteName")!.Mandatory);
        Assert.False(schema.FindProperty("bannerSettings", "title")!.Mandatory);
        Assert.True(schema.HasLocale("en-US"));

        var roots = await store.FindChildrenAsync(null, CancellationToken.None);
        var site = Assert.Single(roots);
        Assert.Equal(DemoFixture.SiteKey, site.Key);

        var children = await store.FindChildrenAsync(DemoFixture.SiteKey, CancellationToken.None);
        Assert.Equal(new[] { "Help", "Home", "Settings" }, children.Select(c => c.Name).ToArray());

        var home = await store.FindByKeyAsync(DemoFixture.HomeKey, CancellationToken.None);
        Assert.NotNull(home);
        Assert.True(home!.Published);
        Assert.Equal("Welcome to the Demo", home.Values[""]["heading"].GetString());

        var homePages = await store.FindByTypeAsync("homePage", CancellationToken.None);
        Assert.Equal(DemoFixture.HomeKey, Assert.Single(homePages).Key);

        var empty = await store.FindByParentAndTypeAsync(DemoFixture.SettingsKey, "bannerSettings", CancellationToken.None);
        Assert.Empty(empty);
    }

    [Fact]
    public async Task MissingDatabase_IsStoreUnavailable_AndNeverCreated()
    {
        var missingPath = Path.Combine(_directory, "does-not-exist.db");
        var store = new SqliteDemoStore(missingPath, writesAllowed: false);

        Assert.False(await store.PingAsync(CancellationToken.None));
        var exception = await Assert.ThrowsAsync<SeedCopilotException>(
            () => store.FindByKeyAsync(DemoFixture.HomeKey, CancellationToken.None));
        Assert.Equal(ErrorCodes.StoreUnavailable, exception.Code);
        Assert.False(File.Exists(missingPath));
    }

    [Fact]
    public async Task ReadonlyStore_BeginApply_ThrowsWriteModeReadonly()
    {
        var store = CreateStore(writesAllowed: false);

        var exception = await Assert.ThrowsAsync<SeedCopilotException>(() => store.BeginApplyAsync(CancellationToken.None));

        Assert.Equal(ErrorCodes.WriteModeReadonly, exception.Code);
    }

    [Fact]
    public async Task Session_Commit_PersistsNodeValuesPublishAndLedgerRow()
    {
        var store = CreateStore(writesAllowed: true);
        await using (var session = await store.BeginApplyAsync(CancellationToken.None))
        {
            var created = await session.EnsureNodeAsync(
                new EnsureNodeRequest(DemoFixture.BannerSettingsSeedKey, DemoFixture.SettingsKey, "bannerSettings", "Banner Settings", Published: false),
                CancellationToken.None);
            Assert.Equal(DemoFixture.BannerSettingsSeedKey, created.Key);

            var uncommitted = await session.FindByKeyAsync(DemoFixture.BannerSettingsSeedKey, CancellationToken.None);
            Assert.NotNull(uncommitted);

            await session.SetValuesAsync(
                DemoFixture.BannerSettingsSeedKey,
                culture: null,
                new Dictionary<string, JsonElement> { ["title"] = Json("\"Welcome\""), ["maxItems"] = Json("3") },
                CancellationToken.None);
            await session.PublishAsync(DemoFixture.BannerSettingsSeedKey, CancellationToken.None);

            var applied = new SeedHistoryRecord(
                "seed-a", "abc", SeedStatuses.Applied, DateTimeOffset.Parse("2027-01-01T00:00:00Z"), "test reason", "{}", null, null);
            await session.CommitAsync(applied, CancellationToken.None);
        }

        var verifier = CreateStore();
        var node = await verifier.FindByKeyAsync(DemoFixture.BannerSettingsSeedKey, CancellationToken.None);
        Assert.NotNull(node);
        Assert.True(node!.Published);
        Assert.Equal("Welcome", node.Values[""]["title"].GetString());
        Assert.Equal(3, node.Values[""]["maxItems"].GetInt32());

        var history = await verifier.GetHistoryAsync("seed-a", CancellationToken.None);
        Assert.NotNull(history);
        Assert.Equal(SeedStatuses.Applied, history!.Status);
        Assert.Equal("test reason", history.Reason);
        Assert.Equal("abc", history.Checksum);
    }

    [Fact]
    public async Task Session_Fail_RollsBackContent_AndRecordsFailedRow()
    {
        var store = CreateStore(writesAllowed: true);
        await using (var session = await store.BeginApplyAsync(CancellationToken.None))
        {
            await session.EnsureNodeAsync(
                new EnsureNodeRequest(DemoFixture.BannerSettingsSeedKey, DemoFixture.SettingsKey, "bannerSettings", "Banner Settings", Published: true),
                CancellationToken.None);
            await session.FailAsync(
                new SeedHistoryRecord("seed-b", "xyz", SeedStatuses.Failed, null, null, null, "[0]", "UNKNOWN_PROPERTY: bad"),
                CancellationToken.None);
        }

        var verifier = CreateStore();
        Assert.Null(await verifier.FindByKeyAsync(DemoFixture.BannerSettingsSeedKey, CancellationToken.None));
        var history = await verifier.GetHistoryAsync("seed-b", CancellationToken.None);
        Assert.NotNull(history);
        Assert.Equal(SeedStatuses.Failed, history!.Status);
        Assert.Equal("UNKNOWN_PROPERTY: bad", history.Error);
        Assert.Equal("[0]", history.WrittenOpsJson);
    }

    [Fact]
    public async Task FailedThenRetry_UpsertsSingleAppliedRow()
    {
        var store = CreateStore(writesAllowed: true);
        await using (var session = await store.BeginApplyAsync(CancellationToken.None))
        {
            await session.FailAsync(
                new SeedHistoryRecord("seed-c", "v1", SeedStatuses.Failed, null, null, null, null, "boom"),
                CancellationToken.None);
        }

        await using (var session = await store.BeginApplyAsync(CancellationToken.None))
        {
            await session.CommitAsync(
                new SeedHistoryRecord("seed-c", "v2", SeedStatuses.Applied, DateTimeOffset.UtcNow, "retry", "{}", null, null),
                CancellationToken.None);
        }

        var history = await store.ListHistoryAsync(CancellationToken.None);
        var row = Assert.Single(history);
        Assert.Equal("seed-c", row.SeedId);
        Assert.Equal(SeedStatuses.Applied, row.Status);
        Assert.Equal("v2", row.Checksum);
        Assert.Null(row.Error);
    }

    [Fact]
    public async Task WriteFreeze_ReflectsSettingsRow()
    {
        var store = CreateStore();
        Assert.False(await store.IsWriteFrozenAsync(CancellationToken.None));

        ExecuteSql("UPDATE Settings SET Value = 'true' WHERE Key = 'writeFreeze'");

        Assert.True(await store.IsWriteFrozenAsync(CancellationToken.None));
    }

    [Fact]
    public async Task InMemoryStore_FailAsync_DiscardsWritesWhenRollbackCapable()
    {
        var store = new InMemorySeedStore(DemoFixture.CreateSchema(), DemoFixture.CreateInitialNodes(), rollback: true);
        await using (var session = await store.BeginApplyAsync(CancellationToken.None))
        {
            await session.EnsureNodeAsync(
                new EnsureNodeRequest(DemoFixture.BannerSettingsSeedKey, DemoFixture.SettingsKey, "bannerSettings", "Banner Settings", true),
                CancellationToken.None);
            await session.FailAsync(
                new SeedHistoryRecord("seed-r", "c", SeedStatuses.Failed, null, null, null, null, "boom"),
                CancellationToken.None);
        }

        Assert.Null(await store.FindByKeyAsync(DemoFixture.BannerSettingsSeedKey, CancellationToken.None));
        Assert.Equal(SeedStatuses.Failed, (await store.GetHistoryAsync("seed-r", CancellationToken.None))!.Status);
    }

    [Fact]
    public async Task InMemoryStore_FailAsync_KeepsWritesWhenRollbackUnsupported()
    {
        var store = new InMemorySeedStore(DemoFixture.CreateSchema(), DemoFixture.CreateInitialNodes(), rollback: false);
        await using (var session = await store.BeginApplyAsync(CancellationToken.None))
        {
            await session.EnsureNodeAsync(
                new EnsureNodeRequest(DemoFixture.BannerSettingsSeedKey, DemoFixture.SettingsKey, "bannerSettings", "Banner Settings", true),
                CancellationToken.None);
            await session.FailAsync(
                new SeedHistoryRecord("seed-n", "c", SeedStatuses.Failed, null, null, null, "[0]", "boom"),
                CancellationToken.None);
        }

        Assert.NotNull(await store.FindByKeyAsync(DemoFixture.BannerSettingsSeedKey, CancellationToken.None));
        Assert.Equal(SeedStatuses.Failed, (await store.GetHistoryAsync("seed-n", CancellationToken.None))!.Status);
    }
}
