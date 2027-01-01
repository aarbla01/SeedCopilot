using System.Text.Json;
using System.Xml.Linq;
using Xunit;

namespace SeedCopilot.Tests;

public class PackagingMetadataTests
{
    private static readonly string RepoRoot = FindRepoRoot();

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "SeedCopilot.sln")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Repo root (SeedCopilot.sln) not found.");
    }

    private static XDocument LoadXml(string relativePath) =>
        XDocument.Load(Path.Combine(RepoRoot, relativePath));

    private static string? Property(XDocument document, string name) =>
        document.Descendants(name).FirstOrDefault()?.Value;

    private static JsonElement ServerJsonPackage()
    {
        using var document = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(RepoRoot, "src", "SeedCopilot.Mcp", ".mcp", "server.json")));
        return document.RootElement.GetProperty("packages").EnumerateArray().Single().Clone();
    }

    [Fact]
    public void Version_ComesFromGitTagOnly_AndServerJsonIsStampedAtPack()
    {
        using var document = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(RepoRoot, "src", "SeedCopilot.Mcp", ".mcp", "server.json")));
        Assert.Equal("__VERSION__", document.RootElement.GetProperty("version").GetString());
        Assert.Equal("__VERSION__", ServerJsonPackage().GetProperty("version").GetString());

        var buildProps = LoadXml("Directory.Build.props");
        Assert.DoesNotContain(buildProps.Descendants(), element => element.Name.LocalName == "Version");
        Assert.Equal("v", Property(buildProps, "MinVerTagPrefix"));
        Assert.Contains(buildProps.Descendants("PackageReference"), element => (string?)element.Attribute("Include") == "MinVer");

        var csproj = LoadXml("src/SeedCopilot.Mcp/SeedCopilot.Mcp.csproj");
        Assert.Contains(csproj.Descendants("None"), element =>
            ((string?)element.Attribute("Include") ?? string.Empty).EndsWith("server.json", StringComparison.Ordinal)
            && ((string?)element.Attribute("Include") ?? string.Empty).Contains("obj", StringComparison.Ordinal)
            && (string?)element.Attribute("Pack") == "true");
        Assert.Contains(csproj.Descendants("StampServerJson"), _ => true);
    }

    [Fact]
    public void ServerJson_Identifier_IsMcpPackage()
    {
        Assert.Equal("SeedCopilot.Mcp", ServerJsonPackage().GetProperty("identifier").GetString());
    }

    [Fact]
    public void Mcp_HasProjectUrlIconAndTrimmedToolPayload()
    {
        var document = LoadXml("src/SeedCopilot.Mcp/SeedCopilot.Mcp.csproj");
        Assert.Equal("https://github.com/aarbla01/SeedCopilot", Property(document, "PackageProjectUrl"));
        Assert.Equal("icon.png", Property(document, "PackageIcon"));
        Assert.Contains(document.Descendants("None"), element =>
            ((string?)element.Attribute("Include") ?? string.Empty).EndsWith("icon.png", StringComparison.Ordinal)
            && (string?)element.Attribute("Pack") == "true");
        Assert.Contains(document.Descendants("Target"), element => (string?)element.Attribute("Name") == "TrimToolPayload");
        Assert.True(File.Exists(Path.Combine(RepoRoot, "icon.png")));
        Assert.Equal("false", Property(LoadXml("src/SeedCopilot.Demo/SeedCopilot.Demo.csproj"), "UseAppHost"));
    }

    [Theory]
    [InlineData("src/SeedCopilot.Core/SeedCopilot.Core.csproj")]
    [InlineData("src/SeedCopilot.Demo/SeedCopilot.Demo.csproj")]
    public void LibraryProjects_AreNotPackable(string relativePath)
    {
        Assert.Equal("false", Property(LoadXml(relativePath), "IsPackable"));
    }

    [Fact]
    public void Mcp_IsPackAsTool_WithCommandName()
    {
        var document = LoadXml("src/SeedCopilot.Mcp/SeedCopilot.Mcp.csproj");

        Assert.Equal("true", Property(document, "PackAsTool"));
        Assert.Equal("McpServer", Property(document, "PackageType"));
        Assert.Equal("seedcopilot", Property(document, "ToolCommandName"));
    }

    [Theory]
    [InlineData("README.pack.md", null, "/README.md")]
    [InlineData("PLAN.md", "PLAN.md", "/")]
    public void Mcp_PacksRepositoryDocsReferencedByReadme(string includeSuffix, string? linkName, string packagePath)
    {
        var document = LoadXml("src/SeedCopilot.Mcp/SeedCopilot.Mcp.csproj");

        Assert.Equal("README.md", Property(document, "PackageReadmeFile"));
        Assert.Contains(document.Descendants("None"), element =>
            (string?)element.Attribute("Pack") == "true"
            && ((string?)element.Attribute("Include") ?? string.Empty).EndsWith(includeSuffix, StringComparison.OrdinalIgnoreCase)
            && (string?)element.Attribute("Link") == linkName
            && (string?)element.Attribute("PackagePath") == packagePath);
    }

    [Fact]
    public void PackageReadme_IsTransformedFromRelativeLinksAtPackTime()
    {
        var csproj = LoadXml("src/SeedCopilot.Mcp/SeedCopilot.Mcp.csproj");
        Assert.Contains(csproj.Descendants("Target"), element => (string?)element.Attribute("Name") == "PreparePackageReadme");
        Assert.Contains(csproj.Descendants("TransformPackageReadme"), _ => true);

        var readme = File.ReadAllText(Path.Combine(RepoRoot, "README.md"));
        Assert.Contains("(docs/demo-preview.gif)", readme);
        Assert.True(File.Exists(Path.Combine(RepoRoot, "docs", "demo-preview.gif")));
        Assert.DoesNotContain("](PLAN.md)", readme);
        Assert.DoesNotContain("](evals/RESULTS.md)", readme);
    }

    [Fact]
    public void Core_HasNoPackageReferences()
    {
        var document = LoadXml("src/SeedCopilot.Core/SeedCopilot.Core.csproj");

        Assert.Empty(document.Descendants("PackageReference"));
    }

    [Fact]
    public void Mcp_HasNoDirectSqliteOrUmbracoPackageReferences()
    {
        var document = LoadXml("src/SeedCopilot.Mcp/SeedCopilot.Mcp.csproj");
        var packageReferences = document.Descendants("PackageReference")
            .Select(element => (string?)element.Attribute("Include") ?? string.Empty)
            .ToList();

        Assert.DoesNotContain(packageReferences,
            name => name.Contains("Sqlite", StringComparison.OrdinalIgnoreCase)
                 || name.Contains("Umbraco", StringComparison.OrdinalIgnoreCase));
    }
}
