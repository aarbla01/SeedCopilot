using System.Security.Cryptography;
using SeedCopilot.Core;
using SeedCopilot.Demo;
using Xunit;

namespace SeedCopilot.Tests;

public class ReadonlyAndDemoSeedTests
{
    [Fact]
    public async Task E4_ReadonlyMode_LeavesDatabaseFileByteIdentical()
    {
        using var harness = EngineHarness.Create("sqlite", writeMode: SeedCopilotOptions.WriteModeReadOnly);
        harness.WriteSeed("2027-01-01-banner-settings", TestSeeds.BannerSeedJson());
        var beforeHash = Sha256(harness.DatabasePath!);

        await harness.Engine.PlanAsync(new PlanRequest(null), CancellationToken.None);
        await harness.Engine.StatusAsync(new StatusRequest(IncludeDrift: true), CancellationToken.None);
        await harness.Query.GetAsync(new ContentQueryRequest(null, null, null, true, 20, null), CancellationToken.None);
        await harness.Verifier.VerifyAsync(CancellationToken.None);

        Assert.Equal(beforeHash, Sha256(harness.DatabasePath!));

        var exception = await Assert.ThrowsAsync<SeedCopilotException>(
            () => harness.Engine.ApplyAsync(new ApplyRequest(null, null), CancellationToken.None));
        Assert.Equal(ErrorCodes.WriteModeReadonly, exception.Code);
        Assert.Equal(beforeHash, Sha256(harness.DatabasePath!));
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
    public async Task SampleSeedsInRepository_ApplyAndVerifyPass_OnFreshDemoDatabase()
    {
        using var harness = EngineHarness.Create("sqlite");
        foreach (var file in Directory.GetFiles(Path.Combine(RepoRoot(), "content-seeds"), "*.json"))
        {
            File.Copy(file, Path.Combine(harness.SeedsDir, Path.GetFileName(file)));
        }

        var plan = await harness.Engine.PlanAsync(new PlanRequest(null), CancellationToken.None);
        Assert.Equal(2, plan.Seeds.Count);
        Assert.Empty(plan.Errors);
        Assert.All(plan.Seeds, seed => Assert.Equal("pending", seed.Status));

        var apply = await harness.Engine.ApplyAsync(new ApplyRequest(null, "demo sample seeds"), CancellationToken.None);
        Assert.Null(apply.Failed);
        Assert.Equal(2, apply.Applied.Count);

        var verify = await harness.Verifier.VerifyAsync(CancellationToken.None);
        Assert.Equal("pass", verify.Overall);

        var status = await harness.Engine.StatusAsync(new StatusRequest(IncludeDrift: true), CancellationToken.None);
        Assert.Equal(2, status.Totals.Applied);
        Assert.Equal(0, status.Totals.Pending);
        Assert.Empty(status.Drift);
    }

    private static string Sha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private static string RepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "SeedCopilot.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Repo root not found.");
    }
}
