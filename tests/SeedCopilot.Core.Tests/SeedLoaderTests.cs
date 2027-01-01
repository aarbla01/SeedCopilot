using SeedCopilot.Core;
using Xunit;

namespace SeedCopilot.Tests;

public class SeedLoaderTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "seedcopilot-tests", Guid.NewGuid().ToString("n"));

    public SeedLoaderTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    private string WriteSeed(string fileName, string content)
    {
        var path = Path.Combine(_directory, fileName);
        File.WriteAllText(path, content);
        return path;
    }

    private const string ValidSeed = """
        {
          "id": "2027-01-01-banner-settings",
          "description": "Banner settings node for the demo microsite",
          "operations": [
            {
              "op": "ensureNode",
              "key": "8f14e45f-ceea-467a-9f9b-2f6f5c9b0a11",
              "docType": "bannerSettings",
              "name": "Banner Settings",
              "parent": "/site/settings",
              "published": true
            },
            {
              "op": "setOnce",
              "target": "/site/settings/banner-settings",
              "culture": null,
              "values": { "title": "Welcome", "isEnabled": true }
            },
            {
              "op": "defaultIfEmpty",
              "target": "/site/settings/banner-settings",
              "culture": null,
              "values": { "maxItems": 3 }
            }
          ]
        }
        """;

    [Fact]
    public void LoadsValidSeed_WithAllOperationKinds()
    {
        WriteSeed("2027-01-01-banner-settings.json", ValidSeed);

        var result = SeedLoader.LoadDirectory(_directory);

        Assert.Empty(result.Errors);
        var seed = Assert.Single(result.Seeds);
        Assert.Equal("2027-01-01-banner-settings", seed.Id);
        Assert.Equal("Banner settings node for the demo microsite", seed.Description);
        Assert.Equal(3, seed.Operations.Count);

        var ensure = Assert.IsType<EnsureNodeOperation>(seed.Operations[0]);
        Assert.Equal(Guid.Parse("8f14e45f-ceea-467a-9f9b-2f6f5c9b0a11"), ensure.Key);
        Assert.Equal("bannerSettings", ensure.DocType);
        Assert.Equal("Banner Settings", ensure.Name);
        Assert.Equal("/site/settings", ensure.Parent);
        Assert.True(ensure.Published);

        var setOnce = Assert.IsType<SetValuesOperation>(seed.Operations[1]);
        Assert.Equal(ValueMode.SetOnce, setOnce.Mode);
        Assert.Equal("/site/settings/banner-settings", setOnce.Target);
        Assert.Null(setOnce.Culture);
        Assert.Equal(2, setOnce.Values.Count);

        var defaultIfEmpty = Assert.IsType<SetValuesOperation>(seed.Operations[2]);
        Assert.Equal(ValueMode.DefaultIfEmpty, defaultIfEmpty.Mode);
        Assert.Equal(3, defaultIfEmpty.Values["maxItems"].GetInt32());
        Assert.Matches("^[0-9a-f]{64}$", seed.Checksum);
    }

    [Fact]
    public void Checksum_IgnoresFormatting_ButChangesWithContent()
    {
        WriteSeed("2027-01-01-banner-settings.json", ValidSeed);
        var first = SeedLoader.LoadDirectory(_directory).Seeds.Single();

        var reformatted = ValidSeed.Replace("{\n  \"id\"", "{ \"id\"");
        WriteSeed("2027-01-01-banner-settings.json", reformatted);
        var second = SeedLoader.LoadDirectory(_directory).Seeds.Single();

        Assert.Equal(first.Checksum, second.Checksum);

        WriteSeed("2027-01-01-banner-settings.json", ValidSeed.Replace("Welcome", "Changed"));
        var third = SeedLoader.LoadDirectory(_directory).Seeds.Single();

        Assert.NotEqual(first.Checksum, third.Checksum);
    }

    [Fact]
    public void ParsesDefaults_WhenOptionalFieldsOmitted()
    {
        WriteSeed("minimal.json", """
            {"id":"minimal","description":"d","operations":[
              {"op":"ensureNode","docType":"bannerSettings","name":"Banner"},
              {"op":"setOnce","target":"/x","values":{"title":"Welcome"}}
            ]}
            """);

        var result = SeedLoader.LoadDirectory(_directory);

        var seed = Assert.Single(result.Seeds);
        var ensure = Assert.IsType<EnsureNodeOperation>(seed.Operations[0]);
        Assert.Null(ensure.Key);
        Assert.Null(ensure.Parent);
        Assert.False(ensure.Published);
        var setOnce = Assert.IsType<SetValuesOperation>(seed.Operations[1]);
        Assert.Null(setOnce.Culture);
    }

    [Fact]
    public void FilenameMismatch_IsInvalidSeedError()
    {
        WriteSeed("other-name.json", ValidSeed);

        var result = SeedLoader.LoadDirectory(_directory);

        Assert.Empty(result.Seeds);
        var error = Assert.Single(result.Errors);
        Assert.Equal("other-name", error.SeedId);
        Assert.Equal(ErrorCodes.InvalidSeed, error.Code);
    }

    [Fact]
    public void InvalidId_IsInvalidSeedError()
    {
        WriteSeed("Bad_Id.json", """{"id":"Bad_Id","description":"d","operations":[]}""");

        var result = SeedLoader.LoadDirectory(_directory);

        Assert.Empty(result.Seeds);
        Assert.Equal(ErrorCodes.InvalidSeed, Assert.Single(result.Errors).Code);
    }

    [Fact]
    public void MalformedJson_IsInvalidSeedError()
    {
        WriteSeed("broken.json", "{ not json");

        var result = SeedLoader.LoadDirectory(_directory);

        Assert.Empty(result.Seeds);
        Assert.Equal(ErrorCodes.InvalidSeed, Assert.Single(result.Errors).Code);
    }

    [Fact]
    public void UnknownOperation_IsInvalidSeedError()
    {
        WriteSeed("bad-op.json", """{"id":"bad-op","description":"d","operations":[{"op":"deleteNode","target":"/x"}]}""");

        var result = SeedLoader.LoadDirectory(_directory);

        Assert.Empty(result.Seeds);
        Assert.Equal(ErrorCodes.InvalidSeed, Assert.Single(result.Errors).Code);
    }

    [Theory]
    [InlineData("""{"id":"bad","description":"d","operations":[{"op":"ensureNode","name":"No doc type"}]}""")]
    [InlineData("""{"id":"bad","description":"d","operations":[{"op":"setOnce","target":"/x"}]}""")]
    [InlineData("""{"id":"bad","description":"d","operations":[{"op":"ensureNode","docType":"t","name":"n","key":"not-a-guid"}]}""")]
    [InlineData("""{"id":"bad","description":"d","operations":[{"op":"setOnce","target":"/x","values":"nope"}]}""")]
    [InlineData("""{"id":"bad","description":42,"operations":[]}""")]
    public void MissingOrMalformedFields_AreInvalidSeedErrors(string json)
    {
        WriteSeed("bad.json", json);

        var result = SeedLoader.LoadDirectory(_directory);

        Assert.Empty(result.Seeds);
        Assert.Equal(ErrorCodes.InvalidSeed, Assert.Single(result.Errors).Code);
    }

    [Fact]
    public void DuplicateJsonKeys_InSeedFile_AreInvalidSeedErrors()
    {
        WriteSeed("dup.json", """{"id":"dup","id":"dup","description":"d","operations":[]}""");

        var result = SeedLoader.LoadDirectory(_directory);

        Assert.Empty(result.Seeds);
        Assert.Equal(ErrorCodes.InvalidSeed, Assert.Single(result.Errors).Code);
    }

    [Fact]
    public void MissingDirectory_YieldsEmptyResult()
    {
        var result = SeedLoader.LoadDirectory(Path.Combine(_directory, "does-not-exist"));

        Assert.Empty(result.Seeds);
        Assert.Empty(result.Errors);
    }

    [Theory]
    [InlineData("a", true)]
    [InlineData("2027-01-01-banner-settings", true)]
    [InlineData("seed_1.2", true)]
    [InlineData("Upper", false)]
    [InlineData("-start", false)]
    [InlineData("", false)]
    [InlineData("has space", false)]
    [InlineData("a/b", false)]
    [InlineData("..", false)]
    public void IdValidation_EnforcesRegex(string id, bool expected)
    {
        Assert.Equal(expected, SeedLoader.IsValidId(id));
    }
}
