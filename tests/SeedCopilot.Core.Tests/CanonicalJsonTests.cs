using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SeedCopilot.Core;
using Xunit;

namespace SeedCopilot.Tests;

public class CanonicalJsonTests
{
    private static string Canon(string json)
    {
        using var document = JsonDocument.Parse(json);
        return CanonicalJson.Canonicalize(document.RootElement);
    }

    [Fact]
    public void SortsObjectKeys_AndRemovesWhitespace()
    {
        Assert.Equal("{\"a\":1,\"b\":2}", Canon("{ \"b\": 2, \"a\": 1 }"));
        Assert.Equal("{\"a\":{\"x\":\"y\"},\"z\":[1,2,3]}", Canon("{ \"z\": [1, 2, 3], \"a\": {\"x\": \"y\"} }"));
    }

    [Fact]
    public void Arrays_PreserveOrder()
    {
        Assert.Equal("[3,1,2]", Canon("[ 3, 1, 2 ]"));
    }

    [Fact]
    public void Numbers_PreserveLiteralText()
    {
        Assert.Equal("{\"e\":1e3,\"n\":1.50}", Canon("{ \"n\": 1.50, \"e\": 1e3 }"));
    }

    [Fact]
    public void Strings_UseMinimalEscaping()
    {
        Assert.Equal("{\"s\":\"a\\\"b\\\\c\\n<script>&\"}", Canon("{\"s\":\"a\\\"b\\\\c\\n<script>&\"}"));
    }

    [Fact]
    public void DuplicateKeys_AreRejected()
    {
        var exception = Assert.Throws<SeedCopilotException>(() => Canon("{\"a\":1,\"a\":2}"));

        Assert.Equal(ErrorCodes.InvalidValue, exception.Code);
    }

    [Fact]
    public void ObjectKeyOrder_DoesNotChangeChecksum()
    {
        using var first = JsonDocument.Parse("{\"b\":2,\"a\":1}");
        using var second = JsonDocument.Parse("{ \"a\" : 1 , \"b\" : 2 }");

        Assert.Equal(CanonicalJson.Checksum(first.RootElement), CanonicalJson.Checksum(second.RootElement));
    }

    [Fact]
    public void Checksum_MatchesGoldenVectors()
    {
        Assert.Equal("015abd7f5cc57a2dd94b7590f04ad8084273905ee33ec5cebeae62276a97f862", CanonicalJson.Checksum(Canon("{\"a\":1}")));
        Assert.Equal("b2840b24ebf7c28bd617366b0bc987d211337a45b6e4afe2ec6ff694c41750f8", CanonicalJson.Checksum(Canon("{\"b\":[true,false,null,\"x\"],\"a\":1}")));
    }

    [Fact]
    public void Checksum_IsLowercaseHexSha256()
    {
        var checksum = CanonicalJson.Checksum(Canon("{\"a\":1}"));

        Assert.Equal(64, checksum.Length);
        Assert.Matches("^[0-9a-f]{64}$", checksum);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("{\"a\":1}"))), checksum);
    }
}
