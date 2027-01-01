using System.Security.Cryptography;
using System.Text.Json.Nodes;
using SeedCopilot.Core;
using SeedCopilot.Demo;
using SeedCopilot.Tests.Fakes;
using Xunit;

namespace SeedCopilot.Tests;

public class EngineTests
{
    [Fact]
    public async Task E1_Scaffold_WritesCanonicalSeedThatPlansCleanly_AndNeverTouchesTheStore()
    {
        using var harness = EngineHarness.Create("sqlite");
        var before = await harness.SnapshotAsync();

        var result = await harness.Scaffolder.ScaffoldAsync(
            new ScaffoldRequest(
                "2027-02-01-secondary-banner",
                "Secondary banner for the demo",
                "bannerSettings",
                "/site/settings",
                "Secondary Banner",
                new Dictionary<string, System.Text.Json.JsonElement>
                {
                    ["title"] = EngineHarness.Json("\"Hello\""),
                    ["isEnabled"] = EngineHarness.Json("false"),
                },
                "setOnce",
                Culture: null),
            CancellationToken.None);

        Assert.True(File.Exists(result.FilePath));
        Assert.Equal("2027-02-01-secondary-banner", result.SeedId);
        Assert.Equal(before, await harness.SnapshotAsync());

        var loaded = SeedLoader.LoadDirectory(harness.SeedsDir);
        Assert.Empty(loaded.Errors);
        var seed = Assert.Single(loaded.Seeds);
        Assert.Equal(result.CanonicalJson, seed.CanonicalJson);

        var plan = await harness.Engine.PlanAsync(new PlanRequest(null), CancellationToken.None);
        var planned = Assert.Single(plan.Seeds);
        Assert.Equal("pending", planned.Status);
        Assert.Empty(planned.Warnings);
        Assert.Equal("create", planned.Operations[0].Action);
        Assert.Equal("update", planned.Operations[1].Action);
        Assert.Equal("/site/settings/secondary-banner", planned.Operations[1].TargetPath);
        Assert.Equal(before, await harness.SnapshotAsync());
    }

    [Fact]
    public async Task E1_Scaffold_RefusesExistingIdOnDisk_AndInLedger()
    {
        using var harness = EngineHarness.Create("sqlite");
        harness.WriteSeed("2027-01-01-banner-settings", EngineHarness.BannerSeedJson());
        var request = new ScaffoldRequest(
            "2027-01-01-banner-settings", "d", "bannerSettings", "/site/settings", "Banner Settings",
            new Dictionary<string, System.Text.Json.JsonElement> { ["title"] = EngineHarness.Json("\"x\"") }, "setOnce", null);

        var onDisk = await Assert.ThrowsAsync<SeedCopilotException>(() => harness.Scaffolder.ScaffoldAsync(request, CancellationToken.None));
        Assert.Equal(ErrorCodes.SeedExists, onDisk.Code);

        await harness.Engine.ApplyAsync(new ApplyRequest(null, null), CancellationToken.None);
        File.Delete(Path.Combine(harness.SeedsDir, "2027-01-01-banner-settings.json"));
        var inLedger = await Assert.ThrowsAsync<SeedCopilotException>(() => harness.Scaffolder.ScaffoldAsync(request, CancellationToken.None));
        Assert.Equal(ErrorCodes.SeedExists, inLedger.Code);
    }

    [Theory]
    [InlineData("..")]
    [InlineData("../escape")]
    [InlineData("a/b")]
    [InlineData("Upper")]
    [InlineData("-leading")]
    [InlineData("has space")]
    public async Task E1_Scaffold_RefusesUnsafeIds_AndWritesNothing(string id)
    {
        using var harness = EngineHarness.Create(FakeNoRollback());
        var before = Directory.GetFiles(harness.Directory, "*", SearchOption.AllDirectories).Length;

        var exception = await Assert.ThrowsAsync<SeedCopilotException>(() => harness.Scaffolder.ScaffoldAsync(
            new ScaffoldRequest(id, "d", "bannerSettings", "/site/settings", "Name",
                new Dictionary<string, System.Text.Json.JsonElement> { ["title"] = EngineHarness.Json("\"x\"") }, "setOnce", null),
            CancellationToken.None));

        Assert.Equal(ErrorCodes.InvalidId, exception.Code);
        Assert.Equal(before, Directory.GetFiles(harness.Directory, "*", SearchOption.AllDirectories).Length);
        Assert.False(File.Exists(Path.Combine(harness.Directory, "escape.json")));
    }

    [Fact]
    public async Task E1_Scaffold_ValidatesAllowlistPropertiesValuesAndMode()
    {
        using var harness = EngineHarness.Create("sqlite");

        var disallowed = await Assert.ThrowsAsync<SeedCopilotException>(() => harness.Scaffolder.ScaffoldAsync(
            new ScaffoldRequest("seed-a", "d", "homePage", "/site", "Home Two",
                new Dictionary<string, System.Text.Json.JsonElement> { ["heading"] = EngineHarness.Json("\"x\"") }, "setOnce", null),
            CancellationToken.None));
        Assert.Equal(ErrorCodes.DisallowedDocType, disallowed.Code);

        var unknownProperty = await Assert.ThrowsAsync<SeedCopilotException>(() => harness.Scaffolder.ScaffoldAsync(
            new ScaffoldRequest("seed-b", "d", "bannerSettings", "/site/settings", "Banner Two",
                new Dictionary<string, System.Text.Json.JsonElement> { ["nope"] = EngineHarness.Json("1") }, "setOnce", null),
            CancellationToken.None));
        Assert.Equal(ErrorCodes.UnknownProperty, unknownProperty.Code);

        var invalidValue = await Assert.ThrowsAsync<SeedCopilotException>(() => harness.Scaffolder.ScaffoldAsync(
            new ScaffoldRequest("seed-c", "d", "bannerSettings", "/site/settings", "Banner Two",
                new Dictionary<string, System.Text.Json.JsonElement> { ["isEnabled"] = EngineHarness.Json("\"yes\"") }, "setOnce", null),
            CancellationToken.None));
        Assert.Equal(ErrorCodes.InvalidValue, invalidValue.Code);

        var invalidMode = await Assert.ThrowsAsync<SeedCopilotException>(() => harness.Scaffolder.ScaffoldAsync(
            new ScaffoldRequest("seed-d", "d", "bannerSettings", "/site/settings", "Banner Two",
                new Dictionary<string, System.Text.Json.JsonElement> { ["title"] = EngineHarness.Json("\"x\"") }, "append", null),
            CancellationToken.None));
        Assert.Equal(ErrorCodes.InvalidValue, invalidMode.Code);
        Assert.Empty(Directory.GetFiles(harness.SeedsDir));
    }

    [Fact]
    public async Task E2_Verify_FreshDemo_FailsMissingRequiredTypes()
    {
        using var harness = EngineHarness.Create("sqlite");

        var result = await harness.Verifier.VerifyAsync(CancellationToken.None);

        Assert.Equal("fail", result.Overall);
        Assert.Equal("pass", result.Checks.Single(c => c.Name == "store_reachable").Status);
        Assert.Equal("fail", result.Checks.Single(c => c.Name == "required_types").Status);
        Assert.Contains("write mode: apply", result.Checks.Single(c => c.Name == "write_state").Detail);
    }

    [Fact]
    public async Task E2_Verify_PendingWarns_ApplyPasses_DriftWarns_FailedAndMismatchFail()
    {
        using var harness = EngineHarness.Create("sqlite", requiredTypes: Array.Empty<string>());
        harness.WriteSeed("2027-01-01-banner-settings", EngineHarness.BannerSeedJson());

        var pending = await harness.Verifier.VerifyAsync(CancellationToken.None);
        Assert.Equal("warn", pending.Overall);
        Assert.Equal("warn", pending.Checks.Single(c => c.Name == "pending_seeds").Status);

        await harness.Engine.ApplyAsync(new ApplyRequest(null, "verify test"), CancellationToken.None);
        var healthy = await harness.Verifier.VerifyAsync(CancellationToken.None);
        Assert.Equal("pass", healthy.Overall);
        Assert.Contains("write mode: apply", healthy.Checks.Single(c => c.Name == "write_state").Detail);

        await harness.MutateValueAsync(DemoFixture.BannerSettingsSeedKey, string.Empty, "title", "\"Edited\"");
        var drifted = await harness.Verifier.VerifyAsync(CancellationToken.None);
        Assert.Equal("warn", drifted.Overall);
        Assert.Equal("warn", drifted.Checks.Single(c => c.Name == "drift").Status);

        harness.WriteSeed("2027-01-01-banner-settings", EngineHarness.BannerSeedJson("\"Tampered\""));
        var mismatch = await harness.Verifier.VerifyAsync(CancellationToken.None);
        Assert.Equal("fail", mismatch.Overall);
        Assert.Equal("fail", mismatch.Checks.Single(c => c.Name == "checksum_mismatches").Status);
    }

    [Fact]
    public async Task E2_Verify_FailedSeedFailsVerification()
    {
        using var harness = EngineHarness.Create("sqlite", requiredTypes: Array.Empty<string>());
        harness.WriteSeed("2027-01-02-bad", """
            {
              "id": "2027-01-02-bad",
              "description": "bad parent",
              "operations": [
                {"op":"ensureNode","docType":"bannerSettings","name":"Banner","parent":"/site/missing","published":true}
              ]
            }
            """);
        await harness.Engine.ApplyAsync(new ApplyRequest(null, null), CancellationToken.None);

        var result = await harness.Verifier.VerifyAsync(CancellationToken.None);

        Assert.Equal("fail", result.Overall);
        Assert.Equal("fail", result.Checks.Single(c => c.Name == "failed_seeds").Status);
    }

    [Fact]
    public async Task E3_PlanAndStatusOutputs_StayUnderCaps_ForFiveSeedFixture()
    {
        using var harness = EngineHarness.Create("sqlite", requiredTypes: Array.Empty<string>());
        for (var index = 1; index <= 5; index++)
        {
            var id = $"2027-03-0{index}-banner-{index}";
            harness.WriteSeed(id, MakeBannerSeed(id, Guid.Parse($"00000000-0000-0000-0000-{index:D12}"), $"Banner {index}", $"Title {index}"));
        }

        var plan = await harness.Engine.PlanAsync(new PlanRequest(null), CancellationToken.None);
        var planText = SeedRenderer.RenderPlan(plan);
        Assert.True(planText.Length <= SeedRenderer.PlanCap, $"plan length {planText.Length}");
        for (var index = 1; index <= 5; index++)
        {
            Assert.Contains($"2027-03-0{index}-banner-{index}", planText);
        }

        await harness.Engine.ApplyAsync(new ApplyRequest(null, null), CancellationToken.None);
        await harness.MutateValueAsync(Guid.Parse("00000000-0000-0000-0000-000000000001"), string.Empty, "title", "\"Editor edit\"");
        var status = await harness.Engine.StatusAsync(new StatusRequest(IncludeDrift: true), CancellationToken.None);
        var statusText = SeedRenderer.RenderStatus(status, includeDrift: true);
        Assert.True(statusText.Length <= SeedRenderer.StatusCap, $"status length {statusText.Length}");
        Assert.Contains("Drift: 1", statusText);
        Assert.True(SeedRenderer.Cap(new string('x', 20000), 12000).Length <= 12000);
    }

    [Fact]
    public async Task E3_GetContent_Paginates25Nodes_WithoutOverlap_AndTruncatesLongValues()
    {
        var initial = DemoFixture.CreateInitialNodes().ToList();
        var longTitle = new string('L', 600);
        for (var index = 1; index <= 25; index++)
        {
            var title = index == 1 ? longTitle : $"Title {index}";
            using var document = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(title));
            initial.Add(new ContentNode(
                Guid.Parse($"00000000-0000-0000-0000-{index:D12}"),
                DemoFixture.SettingsKey,
                "bannerSettings",
                $"Banner {index:D2}",
                true,
                new Dictionary<string, IReadOnlyDictionary<string, System.Text.Json.JsonElement>>(StringComparer.Ordinal)
                {
                    [string.Empty] = new Dictionary<string, System.Text.Json.JsonElement>(StringComparer.Ordinal)
                    {
                        ["title"] = document.RootElement.Clone(),
                    },
                }));
        }

        var store = new InMemorySeedStore(DemoFixture.CreateSchema(), initial);
        var query = new ContentQuery(store);

        var collected = new List<Guid>();
        string? cursor = null;
        var firstPageKeys = new List<Guid>();
        do
        {
            var page = await query.GetAsync(new ContentQueryRequest(null, null, "bannerSettings", false, 10, cursor), CancellationToken.None);
            if (cursor is null)
            {
                firstPageKeys = page.Nodes.Select(n => n.Key).ToList();
                Assert.Equal(10, page.Nodes.Count);
            }

            collected.AddRange(page.Nodes.Select(n => n.Key));
            cursor = page.NextCursor;
        }
        while (cursor is not null);

        Assert.Equal(25, collected.Count);
        Assert.Equal(25, collected.Distinct().Count());
        var again = await query.GetAsync(new ContentQueryRequest(null, null, "bannerSettings", false, 10, null), CancellationToken.None);
        Assert.Equal(firstPageKeys, again.Nodes.Select(n => n.Key).ToList());

        var withValues = await query.GetAsync(
            new ContentQueryRequest(null, Guid.Parse("00000000-0000-0000-0000-000000000001"), null, true, 20, null), CancellationToken.None);
        var view = Assert.Single(withValues.Nodes);
        Assert.True(withValues.Truncated);
        Assert.Contains("...(truncated)", view.Values![""]["title"]);
        Assert.True(view.Values[""]["title"].Length <= SeedRenderer.ValueCap + 16);
        Assert.True(SeedRenderer.RenderContent(withValues).Length <= SeedRenderer.ContentCap);
    }

    [Fact]
    public async Task E3_RenderContent_ExtendsFenceForBacktickPayloads_AndGetContentHandlesErrors()
    {
        var result = new ContentQueryResult(
            new[]
            {
                new ContentNodeView(Guid.NewGuid(), "/x", "bannerSettings", "evil ``` name", true, null),
            },
            null,
            false);
        var rendered = SeedRenderer.RenderContent(result);

        Assert.Contains("````json", rendered);
        Assert.Contains("````", rendered);

        var store = new InMemorySeedStore(DemoFixture.CreateSchema(), DemoFixture.CreateInitialNodes());
        var query = new ContentQuery(store);
        var missing = await Assert.ThrowsAsync<SeedCopilotException>(
            () => query.GetAsync(new ContentQueryRequest("/site/nope", null, null, false, 20, null), CancellationToken.None));
        Assert.Equal(ErrorCodes.UnknownPath, missing.Code);

        var badCursor = await Assert.ThrowsAsync<SeedCopilotException>(
            () => query.GetAsync(new ContentQueryRequest(null, null, null, false, 20, "not-a-cursor"), CancellationToken.None));
        Assert.Equal(ErrorCodes.InvalidValue, badCursor.Code);

        var byKey = await query.GetAsync(
            new ContentQueryRequest(null, DemoFixture.HomeKey, null, true, 5, null), CancellationToken.None);
        Assert.Equal("/site/home", Assert.Single(byKey.Nodes).Path);
    }

    [Fact]
    public async Task E4_ReadonlyMode_LeavesDatabaseFileByteIdentical()
    {
        using var harness = EngineHarness.Create("sqlite", writeMode: SeedCopilotOptions.WriteModeReadOnly);
        harness.WriteSeed("2027-01-01-banner-settings", EngineHarness.BannerSeedJson());
        var beforeHash = Sha256(harness.DbPath);

        await harness.Engine.PlanAsync(new PlanRequest(null), CancellationToken.None);
        await harness.Engine.StatusAsync(new StatusRequest(IncludeDrift: true), CancellationToken.None);
        await harness.Query.GetAsync(new ContentQueryRequest(null, null, null, true, 20, null), CancellationToken.None);
        await harness.Verifier.VerifyAsync(CancellationToken.None);

        Assert.Equal(beforeHash, Sha256(harness.DbPath));

        var exception = await Assert.ThrowsAsync<SeedCopilotException>(
            () => harness.Engine.ApplyAsync(new ApplyRequest(null, null), CancellationToken.None));
        Assert.Equal(ErrorCodes.WriteModeReadonly, exception.Code);
        Assert.Equal(beforeHash, Sha256(harness.DbPath));
    }

    [Fact]
    public async Task E4_Verify_MissingDatabase_FailsWithoutCreatingFile()
    {
        var directory = Path.Combine(Path.GetTempPath(), "seedcopilot-tests", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(directory);
        try
        {
            var missingPath = Path.Combine(directory, "missing.db");
            var store = new SqliteDemoStore(missingPath, writesAllowed: false);
            var options = new SeedCopilotOptions(
                Path.Combine(directory, "seeds"), SeedCopilotOptions.WriteModeApply, false,
                new HashSet<string> { "bannerSettings" }, new HashSet<string>());
            var engine = new SeedEngine(store, options);
            var verifier = new ReleaseVerifier(store, options, engine);

            var result = await verifier.VerifyAsync(CancellationToken.None);

            Assert.Equal("fail", result.Overall);
            Assert.Equal("fail", Assert.Single(result.Checks).Status);
            Assert.Equal("store_reachable", result.Checks[0].Name);
            Assert.False(File.Exists(missingPath));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task E5_MalformedSeedFile_IsReportedInPlan_AndBlocksBulkApply_ButNotExplicitValidSeed()
    {
        using var harness = EngineHarness.Create("sqlite");
        harness.WriteSeed("2027-01-01-banner-settings", EngineHarness.BannerSeedJson());
        harness.WriteSeed("broken", "{ not json");
        var before = await harness.SnapshotAsync();

        var plan = await harness.Engine.PlanAsync(new PlanRequest(null), CancellationToken.None);
        Assert.Single(plan.Seeds);
        var error = Assert.Single(plan.Errors);
        Assert.Contains("INVALID_SEED", error);
        Assert.Equal(before, await harness.SnapshotAsync());

        var blocked = await Assert.ThrowsAsync<SeedCopilotException>(
            () => harness.Engine.ApplyAsync(new ApplyRequest(null, null), CancellationToken.None));
        Assert.Equal(ErrorCodes.InvalidSeed, blocked.Code);
        Assert.Equal(before, await harness.SnapshotAsync());

        var applied = await harness.Engine.ApplyAsync(
            new ApplyRequest(new[] { "2027-01-01-banner-settings" }, null), CancellationToken.None);
        Assert.Single(applied.Applied);
        Assert.Null(applied.Failed);
    }

    [Fact]
    public async Task E5_UnknownSeedIds_ThrowUnknownSeed()
    {
        using var harness = EngineHarness.Create("sqlite");

        var plan = await Assert.ThrowsAsync<SeedCopilotException>(
            () => harness.Engine.PlanAsync(new PlanRequest(new[] { "missing-seed" }), CancellationToken.None));
        Assert.Equal(ErrorCodes.UnknownSeed, plan.Code);

        var apply = await Assert.ThrowsAsync<SeedCopilotException>(
            () => harness.Engine.ApplyAsync(new ApplyRequest(new[] { "missing-seed" }, null), CancellationToken.None));
        Assert.Equal(ErrorCodes.UnknownSeed, apply.Code);
    }

    private static string FakeNoRollback() => "fake-norollback";

    private static string Sha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private static string MakeBannerSeed(string id, Guid key, string name, string title)
    {
        var values = new JsonObject { ["title"] = title };
        var document = new JsonObject
        {
            ["id"] = id,
            ["description"] = "budget fixture seed",
            ["operations"] = new JsonArray
            {
                new JsonObject
                {
                    ["op"] = "ensureNode",
                    ["key"] = key.ToString("D"),
                    ["docType"] = "bannerSettings",
                    ["name"] = name,
                    ["parent"] = "/site/settings",
                    ["published"] = true,
                },
                new JsonObject
                {
                    ["op"] = "setOnce",
                    ["target"] = "/site/settings/" + PathTools.Slugify(name),
                    ["culture"] = null,
                    ["values"] = values,
                },
            },
        };
        return document.ToJsonString();
    }
}
