using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using SeedCopilot.Core;
using SeedCopilot.Demo;
using SeedCopilot.Mcp;
using SeedCopilot.Tests.Fakes;
using Xunit;

namespace SeedCopilot.Tests;

public class ContractTests
{
    private static readonly string[] ExpectedTools =
    [
        "apply_seeds",
        "get_content",
        "plan_seeds",
        "scaffold_seed",
        "seed_status",
        "verify_release",
    ];

    [Fact]
    public async Task Contract_ToolsResourcesPrompts_HaveExpectedShape()
    {
        await using var server = await ServerConnection.ConnectAsync(SeedCopilotOptions.WriteModeReadOnly);

        var tools = (await server.Client.ListToolsAsync()).OrderBy(t => t.Name, StringComparer.Ordinal).ToList();
        Assert.Equal(ExpectedTools, tools.Select(t => t.Name).ToArray());
        foreach (var tool in tools)
        {
            Assert.False(string.IsNullOrWhiteSpace(tool.Description), $"{tool.Name} has no description");
            Assert.Equal(JsonValueKind.Object, tool.ProtocolTool.InputSchema.ValueKind);
            Assert.NotNull(tool.ProtocolTool.Annotations);
            Assert.False(tool.ProtocolTool.Annotations!.DestructiveHint, $"{tool.Name} must not be destructive");
            Assert.False(tool.ProtocolTool.Annotations.OpenWorldHint, $"{tool.Name} must not be open-world");
            var readOnlyExpected = tool.Name is "plan_seeds" or "seed_status" or "get_content" or "verify_release";
            Assert.Equal(readOnlyExpected, tool.ProtocolTool.Annotations.ReadOnlyHint);
        }

        var resources = await server.Client.ListResourcesAsync();
        Assert.Equal(2, resources.Count);
        Assert.Contains(resources, r => r.Uri == "seed://history");
        Assert.Contains(resources, r => r.Uri == "schema://content-model");

        var prompts = await server.Client.ListPromptsAsync();
        var prompt = Assert.Single(prompts);
        Assert.Equal("post-deploy-runbook", prompt.Name);
    }

    [Fact]
    public async Task Contract_CallsWorkEndToEnd_OverStdio()
    {
        await using var server = await ServerConnection.ConnectAsync(SeedCopilotOptions.WriteModeApply);
        server.WriteSeed("2027-01-01-banner-settings", TestSeeds.BannerSeedJson());
        server.WriteSeed("2027-01-01-site-settings", TestSeeds.SiteSettingsSeedJson());

        var plan = await server.Client.CallToolAsync("plan_seeds", new Dictionary<string, object?>());
        Assert.False(plan.IsError ?? false);
        var planText = Text(plan);
        Assert.Contains("2027-01-01-banner-settings", planText);
        Assert.Contains("pending", planText);

        var apply = await server.Client.CallToolAsync("apply_seeds", new Dictionary<string, object?> { ["reason"] = "contract test" });
        Assert.False(apply.IsError ?? false);
        Assert.Contains("applied 2027-01-01-banner-settings", Text(apply));
        Assert.Contains("applied 2027-01-01-site-settings", Text(apply));

        var status = await server.Client.CallToolAsync("seed_status", new Dictionary<string, object?> { ["includeDrift"] = true });
        Assert.False(status.IsError ?? false);
        Assert.Contains("Applied: 2", Text(status));

        var verify = await server.Client.CallToolAsync("verify_release", new Dictionary<string, object?>());
        Assert.False(verify.IsError ?? false);
        Assert.Contains("Release verification: PASS", Text(verify));

        var content = await server.Client.CallToolAsync("get_content", new Dictionary<string, object?>
        {
            ["path"] = "/site/settings/banner-settings",
            ["includeValues"] = true,
        });
        Assert.False(content.IsError ?? false);
        var contentText = Text(content);
        Assert.Contains("untrusted data", contentText);
        Assert.Contains("Welcome", contentText);

        var scaffold = await server.Client.CallToolAsync("scaffold_seed", new Dictionary<string, object?>
        {
            ["id"] = "2027-04-01-fourth-banner",
            ["description"] = "Scaffolded via MCP contract test",
            ["docType"] = "bannerSettings",
            ["parentPath"] = "/site/settings",
            ["name"] = "Fourth Banner",
            ["values"] = new Dictionary<string, object?> { ["title"] = "Scaffolded" },
            ["mode"] = "setOnce",
        });
        Assert.False(scaffold.IsError ?? false);
        Assert.Contains("# Seed scaffolded", Text(scaffold));
        Assert.True(File.Exists(Path.Combine(server.SeedsDirectory, "2027-04-01-fourth-banner.json")));

        var traversal = await server.Client.CallToolAsync("scaffold_seed", new Dictionary<string, object?>
        {
            ["id"] = "../escape",
            ["description"] = "nope",
            ["docType"] = "bannerSettings",
            ["parentPath"] = "/site/settings",
            ["name"] = "Escape",
            ["values"] = new Dictionary<string, object?> { ["title"] = "x" },
            ["mode"] = "setOnce",
        });
        Assert.True(traversal.IsError ?? false);
        Assert.Equal(ErrorCodes.InvalidId, ErrorCode(traversal));
        Assert.False(File.Exists(Path.Combine(server.Directory, "escape.json")));
    }

    [Fact]
    public async Task Contract_Refusals_AreStructuredIsErrorResults()
    {
        await using var server = await ServerConnection.ConnectAsync(SeedCopilotOptions.WriteModeReadOnly);
        server.WriteSeed("2027-01-01-banner-settings", TestSeeds.BannerSeedJson());

        var apply = await server.Client.CallToolAsync("apply_seeds", new Dictionary<string, object?>());
        Assert.True(apply.IsError ?? false);
        Assert.Equal(ErrorCodes.WriteModeReadonly, ErrorCode(apply));

        var missing = await server.Client.CallToolAsync("get_content", new Dictionary<string, object?> { ["path"] = "/site/missing" });
        Assert.True(missing.IsError ?? false);
        Assert.Equal(ErrorCodes.UnknownPath, ErrorCode(missing));

        var unknownSeed = await server.Client.CallToolAsync("plan_seeds", new Dictionary<string, object?>
        {
            ["seedIds"] = new[] { "does-not-exist" },
        });
        Assert.True(unknownSeed.IsError ?? false);
        Assert.Equal(ErrorCodes.UnknownSeed, ErrorCode(unknownSeed));

        var status = await server.Client.CallToolAsync("seed_status", new Dictionary<string, object?>());
        Assert.False(status.IsError ?? false);
        Assert.Contains("Applied: 0", Text(status));
    }

    [Fact]
    public async Task Contract_ResourcesAndPrompt_ReturnContent()
    {
        await using var server = await ServerConnection.ConnectAsync(SeedCopilotOptions.WriteModeReadOnly);
        server.WriteSeed("2027-01-01-banner-settings", TestSeeds.BannerSeedJson());

        var history = await server.Client.ReadResourceAsync(new Uri("seed://history"));
        Assert.Contains("Seed history", FirstText(history));
        var schema = await server.Client.ReadResourceAsync(new Uri("schema://content-model"));
        Assert.Contains("bannerSettings", FirstText(schema));

        var prompt = await server.Client.GetPromptAsync("post-deploy-runbook");
        var promptText = string.Join("\n", prompt.Messages.Select(m => m.Content is TextContentBlock textBlock ? textBlock.Text : string.Empty));
        Assert.Contains("verify_release", promptText);
        Assert.Contains("untrusted", promptText);
    }

    [Fact]
    public async Task Contract_ToolSurface_MatchesSnapshot()
    {
        await using var server = await ServerConnection.ConnectAsync(SeedCopilotOptions.WriteModeReadOnly);
        var tools = (await server.Client.ListToolsAsync()).OrderBy(t => t.Name, StringComparer.Ordinal).ToList();

        var builder = new System.Text.StringBuilder();
        foreach (var tool in tools)
        {
            builder.AppendLine($"tool: {tool.Name}");
            builder.AppendLine($"description: {tool.Description}");
            builder.AppendLine(
                $"annotations: readOnly={tool.ProtocolTool.Annotations?.ReadOnlyHint} destructive={tool.ProtocolTool.Annotations?.DestructiveHint} idempotent={tool.ProtocolTool.Annotations?.IdempotentHint} openWorld={tool.ProtocolTool.Annotations?.OpenWorldHint}");
            builder.AppendLine($"schema: {CanonicalJson.Canonicalize(tool.ProtocolTool.InputSchema)}");
            builder.AppendLine();
        }

        var actual = builder.ToString().Replace("\r\n", "\n");
        var snapshotPath = Path.Combine(RepoRoot(), "tests", "SeedCopilot.Mcp.Tests", "Snapshots", "tool-surface.snapshot.txt");
        if (Environment.GetEnvironmentVariable("UPDATE_SNAPSHOTS") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(snapshotPath)!);
            File.WriteAllText(snapshotPath, actual);
        }

        Assert.True(File.Exists(snapshotPath), $"Tool surface snapshot missing: {snapshotPath}. Run tests with UPDATE_SNAPSHOTS=1.");
        Assert.Equal(File.ReadAllText(snapshotPath).Replace("\r\n", "\n"), actual);
    }

    [Fact]
    public async Task Contract_ToolHandlers_WorkAgainstInMemoryFakeStore_ThroughTheSameDiSeam()
    {
        var options = new SeedCopilotOptions(
            Path.Combine(Path.GetTempPath(), "seedcopilot-tests", Guid.NewGuid().ToString("n")),
            SeedCopilotOptions.WriteModeApply,
            WriteFreeze: false,
            new HashSet<string>(StringComparer.Ordinal) { "siteSettings", "bannerSettings", "navigationRoot" },
            new HashSet<string>(StringComparer.Ordinal) { "siteSettings", "bannerSettings" });
        Directory.CreateDirectory(options.SeedsDirectory);
        var fake = new InMemorySeedStore(TestSchema.CreateSchema(), TestData.InitialNodes());
        try
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSeedCopilot(options, fake);
            await using var provider = services.BuildServiceProvider();
            var tools = provider.GetRequiredService<SeedCopilotTools>();
            File.WriteAllText(Path.Combine(options.SeedsDirectory, "2027-01-01-banner-settings.json"), TestSeeds.BannerSeedJson());

            var plan = await tools.PlanSeeds();
            Assert.False(plan.IsError ?? false);
            Assert.Contains("2027-01-01-banner-settings", Text(plan));

            var apply = await tools.ApplySeeds(reason: "fake seam test");
            Assert.False(apply.IsError ?? false);
            Assert.Contains("applied 2027-01-01-banner-settings", Text(apply));

            var node = await fake.FindByKeyAsync(TestKeys.Banner, CancellationToken.None);
            Assert.NotNull(node);
            Assert.Equal("Welcome", node!.Values[""]["title"].GetString());

            var status = await tools.SeedStatus(includeDrift: true);
            Assert.Contains("Applied: 1", Text(status));
            var verify = await tools.VerifyRelease();
            Assert.Contains("Release verification: FAIL", Text(verify));
            Assert.Contains("required_types", Text(verify));
        }
        finally
        {
            if (Directory.Exists(options.SeedsDirectory))
            {
                Directory.Delete(options.SeedsDirectory, recursive: true);
            }
        }
    }

    [Theory]
    [InlineData("SEEDCOPILOT_ADAPTER", "umbraco")]
    [InlineData("SEEDCOPILOT_WRITE_MODE", "admin")]
    [InlineData("SEEDCOPILOT_WRITE_FREEZE", "maybe")]
    public async Task E6_StartupConfigErrors_ExitNonZero_WithStderrOnly(string envKey, string envValue)
    {
        var startInfo = new ProcessStartInfo("dotnet", $"\"{McpDllPath()}\"")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        startInfo.Environment[envKey] = envValue;
        using var process = Process.Start(startInfo)!;
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();

        var exited = process.WaitForExit(15000);
        if (!exited)
        {
            process.Kill(entireProcessTree: true);
        }

        Assert.True(exited, "Server did not exit on invalid configuration.");
        Assert.NotEqual(0, process.ExitCode);
        Assert.Equal(string.Empty, await stdoutTask);
        Assert.Contains(ErrorCodes.ConfigInvalid, await stderrTask);
    }

    private static string Text(CallToolResult result) =>
        string.Join("\n", result.Content.OfType<TextContentBlock>().Select(block => block.Text));

    private static string FirstText(ReadResourceResult result) =>
        string.Join("\n", result.Contents.OfType<TextResourceContents>().Select(contents => contents.Text));

    private static string ErrorCode(CallToolResult result)
    {
        using var document = JsonDocument.Parse(Text(result));
        return document.RootElement.GetProperty("code").GetString()!;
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

    private static string McpDllPath()
    {
        var configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        return Path.Combine(RepoRoot(), "src", "SeedCopilot.Mcp", "bin", configuration, "net10.0", "SeedCopilot.Mcp.dll");
    }

    private sealed class ServerConnection : IAsyncDisposable
    {
        private ServerConnection(string directory, string seedsDirectory, McpClient client)
        {
            Directory = directory;
            SeedsDirectory = seedsDirectory;
            Client = client;
        }

        public string Directory { get; }

        public string SeedsDirectory { get; }

        public McpClient Client { get; }

        public static async Task<ServerConnection> ConnectAsync(string writeMode)
        {
            var directory = Path.Combine(Path.GetTempPath(), "seedcopilot-tests", Guid.NewGuid().ToString("n"));
            var seedsDirectory = Path.Combine(directory, "seeds");
            System.IO.Directory.CreateDirectory(seedsDirectory);
            var dbPath = Path.Combine(directory, "site.db");
            DemoDatabase.CreateFresh(dbPath);

            var transport = new StdioClientTransport(new StdioClientTransportOptions
            {
                Name = "SeedCopilot.Tests",
                Command = "dotnet",
                Arguments = [McpDllPath()],
                InheritEnvironmentVariables = true,
                EnvironmentVariables = new Dictionary<string, string?>
                {
                    ["SEEDCOPILOT_ADAPTER"] = "sqlite-demo",
                    ["SEEDCOPILOT_DB"] = dbPath,
                    ["SEEDCOPILOT_SEEDS_DIR"] = seedsDirectory,
                    ["SEEDCOPILOT_WRITE_MODE"] = writeMode,
                    ["SEEDCOPILOT_WRITE_FREEZE"] = "false",
                },
            });
            var client = await McpClient.CreateAsync(transport);
            return new ServerConnection(directory, seedsDirectory, client);
        }

        public void WriteSeed(string id, string json) =>
            File.WriteAllText(Path.Combine(SeedsDirectory, id + ".json"), json);

        public async ValueTask DisposeAsync()
        {
            await Client.DisposeAsync();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try
            {
                if (System.IO.Directory.Exists(Directory))
                {
                    System.IO.Directory.Delete(Directory, recursive: true);
                }
            }
            catch (IOException)
            {
            }
        }
    }
}
