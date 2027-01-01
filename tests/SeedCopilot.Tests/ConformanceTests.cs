using System.Text.Json;
using SeedCopilot.Core;
using SeedCopilot.Demo;
using Xunit;

namespace SeedCopilot.Tests;

public class ConformanceTests
{
    private const string Sqlite = "sqlite";
    private const string FakeRollback = "fake-rollback";
    private const string FakeNoRollback = "fake-norollback";

    private static readonly Guid BannerKey = DemoFixture.BannerSettingsSeedKey;
    private static readonly Guid SiteSettingsKey = DemoFixture.SiteSettingsSeedKey;
    private static readonly Guid SettingsFolderKey = DemoFixture.SettingsKey;
    private static readonly Guid ThirdKey = Guid.Parse("66666666-6666-6666-6666-666666666666");

    private static TheoryData<string> AllKinds() => new() { Sqlite, FakeRollback, FakeNoRollback };

    public static TheoryData<string> Kinds => AllKinds();

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task C1_ApplyPendingSeed_CreatesNodeValuesAndAppliedLedgerRow(string kind)
    {
        using var harness = EngineHarness.Create(kind);
        harness.WriteSeed("2027-01-01-banner-settings", EngineHarness.BannerSeedJson());

        var result = await harness.Engine.ApplyAsync(new ApplyRequest(null, "test apply"), CancellationToken.None);

        var applied = Assert.Single(result.Applied);
        Assert.Equal("2027-01-01-banner-settings", applied.Id);
        Assert.Null(result.Failed);
        Assert.NotEmpty(applied.NodeKeys);

        var node = await harness.FindNodeAsync(BannerKey);
        Assert.NotNull(node);
        Assert.True(node!.Published);
        Assert.Equal("Banner Settings", node.Name);
        Assert.Equal("Welcome", node.Values[""]["title"].GetString());
        Assert.True(node.Values[""]["isEnabled"].GetBoolean());
        Assert.Equal(3, node.Values[""]["maxItems"].GetInt32());

        var history = await harness.Store.GetHistoryAsync("2027-01-01-banner-settings", CancellationToken.None);
        Assert.NotNull(history);
        Assert.Equal(SeedStatuses.Applied, history!.Status);
        Assert.Equal("test apply", history.Reason);
        Assert.NotNull(history.AppliedUtc);
        Assert.NotNull(history.WrittenJson);
        Assert.Contains("\"title\":\"Welcome\"", history.WrittenJson);

        var plan = await harness.Engine.PlanAsync(new PlanRequest(null), CancellationToken.None);
        Assert.Empty(plan.Seeds);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task C2_ReRunApply_IsNoOp(string kind)
    {
        using var harness = EngineHarness.Create(kind);
        harness.WriteSeed("2027-01-01-banner-settings", EngineHarness.BannerSeedJson());
        await harness.Engine.ApplyAsync(new ApplyRequest(null, null), CancellationToken.None);
        var before = await harness.SnapshotAsync();

        var result = await harness.Engine.ApplyAsync(new ApplyRequest(null, null), CancellationToken.None);

        Assert.Empty(result.Applied);
        Assert.Null(result.Failed);
        Assert.Equal(new[] { "2027-01-01-banner-settings" }, result.Skipped.ToArray());
        Assert.Equal(before, await harness.SnapshotAsync());
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task C3_EditorEditAfterApply_IsPreserved(string kind)
    {
        using var harness = EngineHarness.Create(kind);
        harness.WriteSeed("2027-01-01-banner-settings", EngineHarness.BannerSeedJson());
        await harness.Engine.ApplyAsync(new ApplyRequest(null, null), CancellationToken.None);

        await harness.MutateValueAsync(BannerKey, string.Empty, "title", "\"Edited by editor\"");

        var result = await harness.Engine.ApplyAsync(new ApplyRequest(null, null), CancellationToken.None);

        Assert.Empty(result.Applied);
        var node = await harness.FindNodeAsync(BannerKey);
        Assert.Equal("Edited by editor", node!.Values[""]["title"].GetString());
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task C4_DefaultIfEmpty_SetsEmptyProperties_LeavesPopulated(string kind)
    {
        using var harness = EngineHarness.Create(kind);
        await harness.SeedNodeAsync(BannerKey, SettingsFolderKey, "bannerSettings", "Banner Settings", true, ("title", "\"Editor Title\""));
        harness.WriteSeed("2027-01-01-defaults", """
            {
              "id": "2027-01-01-defaults",
              "description": "defaultIfEmpty behaviour",
              "operations": [
                {"op":"ensureNode","key":"8f14e45f-ceea-467a-9f9b-2f6f5c9b0a11","docType":"bannerSettings","name":"Banner Settings","parent":"/site/settings","published":true},
                {"op":"defaultIfEmpty","target":"/site/settings/banner-settings","culture":null,"values":{"maxItems":3,"title":"Seed Title","subheading":"Seed Subheading"}}
              ]
            }
            """);

        var result = await harness.Engine.ApplyAsync(new ApplyRequest(null, null), CancellationToken.None);

        Assert.Null(result.Failed);
        var node = await harness.FindNodeAsync(BannerKey);
        Assert.Equal("Editor Title", node!.Values[""]["title"].GetString());
        Assert.Equal(3, node.Values[""]["maxItems"].GetInt32());
        Assert.Equal("Seed Subheading", node.Values[""]["subheading"].GetString());
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task C4b_DefaultIfEmpty_IsPerCulture(string kind)
    {
        using var harness = EngineHarness.Create(kind);
        harness.WriteSeed("2027-01-01-culture", """
            {
              "id": "2027-01-01-culture",
              "description": "culture specific default",
              "operations": [
                {"op":"ensureNode","key":"8f14e45f-ceea-467a-9f9b-2f6f5c9b0a11","docType":"bannerSettings","name":"Banner Settings","parent":"/site/settings","published":true},
                {"op":"defaultIfEmpty","target":"/site/settings/banner-settings","culture":"en-US","values":{"title":"English Banner"}}
              ]
            }
            """);

        var result = await harness.Engine.ApplyAsync(new ApplyRequest(null, null), CancellationToken.None);

        Assert.Null(result.Failed);
        var node = await harness.FindNodeAsync(BannerKey);
        Assert.Equal("English Banner", node!.Values["en-US"]["title"].GetString());
        Assert.False(node.Values.TryGetValue(string.Empty, out var invariant) && invariant.ContainsKey("title"));
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task C5_InjectionRiskyValue_RoundTripsLiterally(string kind)
    {
        using var harness = EngineHarness.Create(kind);
        var payload = "Robert'); DROP TABLE ContentNodes;--\n``` <script>alert(\"x\")</script> " + new string('x', 4000) + "\u0000\u001f";
        var titleJson = JsonSerializer.Serialize(payload);
        harness.WriteSeed("2027-01-01-banner-settings", EngineHarness.BannerSeedJson(titleJson));

        var result = await harness.Engine.ApplyAsync(new ApplyRequest(null, null), CancellationToken.None);

        Assert.Null(result.Failed);
        var node = await harness.FindNodeAsync(BannerKey);
        Assert.NotNull(node);
        Assert.Equal(payload, node!.Values[""]["title"].GetString());
        Assert.NotNull(await harness.FindNodeAsync(DemoFixture.HomeKey));
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task C6_FailedSeed_RollsBack_RecordsFailed_AndRetrySucceeds(string kind)
    {
        using var harness = EngineHarness.Create(kind);
        harness.WriteSeed("2027-01-01-bad-parent", BadParentSeed("2027-01-01-bad-parent", "/site/missing"));

        var failedRun = await harness.Engine.ApplyAsync(new ApplyRequest(null, "first try"), CancellationToken.None);

        Assert.Empty(failedRun.Applied);
        Assert.NotNull(failedRun.Failed);
        Assert.Equal("2027-01-01-bad-parent", failedRun.Failed!.Id);
        Assert.Equal(ErrorCodes.UnknownPath, failedRun.Failed.Code);
        Assert.Null(await harness.FindNodeAsync(ThirdKey));
        var failedRow = await harness.Store.GetHistoryAsync("2027-01-01-bad-parent", CancellationToken.None);
        Assert.Equal(SeedStatuses.Failed, failedRow!.Status);
        Assert.Contains(ErrorCodes.UnknownPath, failedRow.Error);
        Assert.Null(failedRow.WrittenJson);
        if (kind == FakeNoRollback)
        {
            Assert.Equal("[]", failedRow.WrittenOpsJson);
        }
        else
        {
            Assert.Null(failedRow.WrittenOpsJson);
        }

        harness.WriteSeed("2027-01-01-bad-parent", BadParentSeed("2027-01-01-bad-parent", "/site/settings"));
        var retryRun = await harness.Engine.ApplyAsync(new ApplyRequest(null, "retry"), CancellationToken.None);

        Assert.Null(retryRun.Failed);
        Assert.Equal("2027-01-01-bad-parent", Assert.Single(retryRun.Applied).Id);
        Assert.NotNull(await harness.FindNodeAsync(ThirdKey));
        Assert.Equal(1, await harness.CountChildrenNamedAsync(SettingsFolderKey, "Third Settings"));
        var history = await harness.Store.ListHistoryAsync(CancellationToken.None);
        var row = Assert.Single(history);
        Assert.Equal(SeedStatuses.Applied, row.Status);
        Assert.Null(row.Error);
    }

    [Fact]
    public async Task C6b_NonRollbackPartialFailure_RecordsWrittenOps_RetryProducesNoDuplicates()
    {
        using var harness = EngineHarness.Create(FakeNoRollback);
        harness.Fake!.FailSetValuesKey = BannerKey;
        harness.WriteSeed("2027-01-01-banner-settings", EngineHarness.BannerSeedJson());

        var failedRun = await harness.Engine.ApplyAsync(new ApplyRequest(null, null), CancellationToken.None);

        Assert.NotNull(failedRun.Failed);
        Assert.Equal(new[] { 0 }, failedRun.Failed!.WrittenOps!.ToArray());
        var failedRow = await harness.Store.GetHistoryAsync("2027-01-01-banner-settings", CancellationToken.None);
        Assert.Equal(SeedStatuses.Failed, failedRow!.Status);
        Assert.Equal("[0]", failedRow.WrittenOpsJson);
        Assert.NotNull(await harness.FindNodeAsync(BannerKey));

        harness.Fake.FailSetValuesKey = null;
        var retryRun = await harness.Engine.ApplyAsync(new ApplyRequest(null, null), CancellationToken.None);

        Assert.Null(retryRun.Failed);
        Assert.Equal(1, await harness.CountChildrenNamedAsync(SettingsFolderKey, "Banner Settings"));
        var node = await harness.FindNodeAsync(BannerKey);
        Assert.Equal("Welcome", node!.Values[""]["title"].GetString());
        var history = await harness.Store.ListHistoryAsync(CancellationToken.None);
        Assert.Equal(SeedStatuses.Applied, Assert.Single(history).Status);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task C7a_Readonly_RefusesApply_WithZeroChanges(string kind)
    {
        using var harness = EngineHarness.Create(kind, writeMode: SeedCopilotOptions.WriteModeReadOnly);
        harness.WriteSeed("2027-01-01-banner-settings", EngineHarness.BannerSeedJson());
        var before = await harness.SnapshotAsync();

        var exception = await Assert.ThrowsAsync<SeedCopilotException>(
            () => harness.Engine.ApplyAsync(new ApplyRequest(null, null), CancellationToken.None));

        Assert.Equal(ErrorCodes.WriteModeReadonly, exception.Code);
        Assert.Equal(before, await harness.SnapshotAsync());
        Assert.Empty(await harness.Store.ListHistoryAsync(CancellationToken.None));
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task C7b_WriteFreeze_RefusesApply_WithZeroChanges(string kind)
    {
        using var harness = EngineHarness.Create(kind);
        harness.WriteSeed("2027-01-01-banner-settings", EngineHarness.BannerSeedJson());
        harness.SetStoreFrozen(true);
        var before = await harness.SnapshotAsync();

        var exception = await Assert.ThrowsAsync<SeedCopilotException>(
            () => harness.Engine.ApplyAsync(new ApplyRequest(null, null), CancellationToken.None));

        Assert.Equal(ErrorCodes.WriteFrozen, exception.Code);
        Assert.Equal(before, await harness.SnapshotAsync());
        Assert.Empty(await harness.Store.ListHistoryAsync(CancellationToken.None));
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task C7c_DisallowedDocType_RefusesApply_WithZeroChanges(string kind)
    {
        using var harness = EngineHarness.Create(kind);
        harness.WriteSeed("2027-01-02-home-page", """
            {
              "id": "2027-01-02-home-page",
              "description": "editorial content is not seedable",
              "operations": [
                {"op":"ensureNode","key":"99999999-9999-9999-9999-999999999999","docType":"homePage","name":"New Home","parent":"/site","published":false}
              ]
            }
            """);
        var before = await harness.SnapshotAsync();

        var exception = await Assert.ThrowsAsync<SeedCopilotException>(
            () => harness.Engine.ApplyAsync(new ApplyRequest(null, null), CancellationToken.None));

        Assert.Equal(ErrorCodes.DisallowedDocType, exception.Code);
        Assert.Equal(before, await harness.SnapshotAsync());
        Assert.Empty(await harness.Store.ListHistoryAsync(CancellationToken.None));
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task C7d_ChecksumMismatch_RefusesApply_WithZeroChanges(string kind)
    {
        using var harness = EngineHarness.Create(kind);
        harness.WriteSeed("2027-01-01-banner-settings", EngineHarness.BannerSeedJson());
        await harness.Engine.ApplyAsync(new ApplyRequest(null, null), CancellationToken.None);
        var before = await harness.SnapshotAsync();

        harness.WriteSeed("2027-01-01-banner-settings", EngineHarness.BannerSeedJson("\"Tampered\""));
        var exception = await Assert.ThrowsAsync<SeedCopilotException>(
            () => harness.Engine.ApplyAsync(new ApplyRequest(null, null), CancellationToken.None));

        Assert.Equal(ErrorCodes.ChecksumMismatch, exception.Code);
        Assert.Equal(before, await harness.SnapshotAsync());
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task C8a_EnsureNode_AdoptsExistingNodeMatchedByParentDocTypeAndName(string kind)
    {
        using var harness = EngineHarness.Create(kind);
        var existingKey = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
        await harness.SeedNodeAsync(existingKey, SettingsFolderKey, "bannerSettings", "Banner Settings", true);
        harness.WriteSeed("2027-01-01-banner-settings", EngineHarness.BannerSeedJson());

        var result = await harness.Engine.ApplyAsync(new ApplyRequest(null, null), CancellationToken.None);

        Assert.Null(result.Failed);
        Assert.Equal(1, await harness.CountChildrenNamedAsync(SettingsFolderKey, "Banner Settings"));
        var adopted = await harness.FindNodeAsync(existingKey);
        Assert.NotNull(adopted);
        Assert.Equal("Welcome", adopted!.Values[""]["title"].GetString());
        Assert.Null(await harness.FindNodeAsync(BannerKey));
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task C8b_EnsureNode_KeyConflict_FailsSeed(string kind)
    {
        using var harness = EngineHarness.Create(kind);
        await harness.SeedNodeAsync(BannerKey, DemoFixture.SiteKey, "bannerSettings", "Wrong Parent", true);
        harness.WriteSeed("2027-01-01-banner-settings", EngineHarness.BannerSeedJson());

        var result = await harness.Engine.ApplyAsync(new ApplyRequest(null, null), CancellationToken.None);

        Assert.NotNull(result.Failed);
        Assert.Equal(ErrorCodes.KeyConflict, result.Failed!.Code);
        var node = await harness.FindNodeAsync(BannerKey);
        Assert.Equal(DemoFixture.SiteKey, node!.ParentKey);
        Assert.Equal("Wrong Parent", node.Name);
    }

    [Fact]
    public async Task C8c_EnsureNode_PublishedFalse_UnpublishesExistingNode()
    {
        using var harness = EngineHarness.Create(Sqlite);
        await harness.SeedNodeAsync(BannerKey, SettingsFolderKey, "bannerSettings", "Banner Settings", true);
        harness.WriteSeed("2027-01-01-unpublish", """
            {
              "id": "2027-01-01-unpublish",
              "description": "unpublish existing banner settings",
              "operations": [
                {"op":"ensureNode","key":"8f14e45f-ceea-467a-9f9b-2f6f5c9b0a11","docType":"bannerSettings","name":"Banner Settings","parent":"/site/settings","published":false}
              ]
            }
            """);

        var result = await harness.Engine.ApplyAsync(new ApplyRequest(null, null), CancellationToken.None);

        Assert.Null(result.Failed);
        var node = await harness.FindNodeAsync(BannerKey);
        Assert.False(node!.Published);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task C9_Ordering_BatchFailureStopsAtFailingSeed_AndIsRetryable(string kind)
    {
        using var harness = EngineHarness.Create(kind);
        harness.WriteSeed("2027-01-01-banner-settings", EngineHarness.BannerSeedJson());
        harness.WriteSeed("2027-01-01-site-settings", EngineHarness.SiteSettingsSeedJson());
        harness.WriteSeed("2027-01-02-bad-parent", BadParentSeed("2027-01-02-bad-parent", "/site/missing"));

        var result = await harness.Engine.ApplyAsync(new ApplyRequest(null, null), CancellationToken.None);

        Assert.Equal(new[] { "2027-01-01-banner-settings", "2027-01-01-site-settings" }, result.Applied.Select(a => a.Id).ToArray());
        Assert.Equal("2027-01-02-bad-parent", result.Failed!.Id);
        Assert.NotNull(await harness.FindNodeAsync(SiteSettingsKey));
        Assert.NotNull(await harness.FindNodeAsync(BannerKey));
        Assert.Null(await harness.FindNodeAsync(ThirdKey));

        harness.WriteSeed("2027-01-02-bad-parent", BadParentSeed("2027-01-02-bad-parent", "/site/settings"));
        var retry = await harness.Engine.ApplyAsync(new ApplyRequest(null, null), CancellationToken.None);

        Assert.Null(retry.Failed);
        Assert.Equal(new[] { "2027-01-02-bad-parent" }, retry.Applied.Select(a => a.Id).ToArray());
        Assert.Equal(new[] { "2027-01-01-banner-settings", "2027-01-01-site-settings" }, retry.Skipped.ToArray());
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task C10_Plan_PerformsZeroStoreWrites_AndReportsActions(string kind)
    {
        using var harness = EngineHarness.Create(kind);
        harness.WriteSeed("2027-01-01-banner-settings", EngineHarness.BannerSeedJson());
        var before = await harness.SnapshotAsync();

        var plan = await harness.Engine.PlanAsync(new PlanRequest(null), CancellationToken.None);

        Assert.Equal(before, await harness.SnapshotAsync());
        var seed = Assert.Single(plan.Seeds);
        Assert.Equal("pending", seed.Status);
        Assert.Equal("create", seed.Operations[0].Action);
        Assert.Equal("update", seed.Operations[1].Action);
        Assert.Equal("update", seed.Operations[2].Action);
        Assert.Equal("/site/settings/banner-settings", seed.Operations[1].TargetPath);
        Assert.Contains(seed.Operations[1].Changed, c => c.Alias == "title" && c.New == "\"Welcome\"");
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task C11_Drift_DetectsEditorChangesAndDeletedNodes_WithoutReverting(string kind)
    {
        using var harness = EngineHarness.Create(kind);
        harness.WriteSeed("2027-01-01-banner-settings", EngineHarness.BannerSeedJson());
        await harness.Engine.ApplyAsync(new ApplyRequest(null, null), CancellationToken.None);

        await harness.MutateValueAsync(BannerKey, string.Empty, "title", "\"Edited\"");

        var status = await harness.Engine.StatusAsync(new StatusRequest(IncludeDrift: true), CancellationToken.None);

        var changed = Assert.Single(status.Drift, d => d.Kind == "changed");
        Assert.Equal("title", changed.Alias);
        Assert.Equal("\"Welcome\"", changed.Expected);
        Assert.Equal("\"Edited\"", changed.Actual);
        Assert.Equal("Edited", (await harness.FindNodeAsync(BannerKey))!.Values[""]["title"].GetString());

        harness.DeleteNode(BannerKey);
        var afterDelete = await harness.Engine.StatusAsync(new StatusRequest(IncludeDrift: true), CancellationToken.None);
        Assert.Contains(afterDelete.Drift, d => d.Kind == "node_missing" && d.NodeKey == BannerKey);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task C12_ChangedAppliedSeed_IsFlaggedAndNeverExecutedAgain(string kind)
    {
        using var harness = EngineHarness.Create(kind);
        harness.WriteSeed("2027-01-01-banner-settings", EngineHarness.BannerSeedJson());
        await harness.Engine.ApplyAsync(new ApplyRequest(null, null), CancellationToken.None);
        var before = await harness.SnapshotAsync();

        harness.WriteSeed("2027-01-01-banner-settings", EngineHarness.BannerSeedJson("\"Changed on disk\""));

        var exception = await Assert.ThrowsAsync<SeedCopilotException>(
            () => harness.Engine.ApplyAsync(new ApplyRequest(null, null), CancellationToken.None));
        Assert.Equal(ErrorCodes.ChecksumMismatch, exception.Code);
        Assert.Equal(before, await harness.SnapshotAsync());

        var plan = await harness.Engine.PlanAsync(new PlanRequest(null), CancellationToken.None);
        var planSeed = Assert.Single(plan.Seeds);
        Assert.Equal("checksum_mismatch", planSeed.Status);
        Assert.Contains(planSeed.Warnings, w => w.Contains(ErrorCodes.ChecksumMismatch));

        var status = await harness.Engine.StatusAsync(new StatusRequest(false), CancellationToken.None);
        Assert.Equal("2027-01-01-banner-settings", Assert.Single(status.ChecksumMismatches).Id);
    }

    private static string BadParentSeed(string id, string parentPath) => """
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
