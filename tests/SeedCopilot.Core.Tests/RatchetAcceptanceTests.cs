using SeedCopilot.Core;
using Xunit;

namespace SeedCopilot.Tests;

public class RatchetAcceptanceTests
{
    [Fact]
    public void RenderStatus_ShortLedgerChecksum_RendersMismatch()
    {
        var status = new StatusResult(
            new StatusTotals(1, 0, 0),
            [new ChecksumMismatch("s", "abc", "0123456789abcdef")],
            [],
            null,
            [],
            []);

        var rendered = SeedRenderer.RenderStatus(status, includeDrift: false);

        Assert.Contains("Checksum mismatches: 1", rendered);
        Assert.Contains("ledger abc", rendered);
        Assert.Contains("file 0123456789ab", rendered);
    }

    [Fact]
    public void RenderStatus_ShortFileChecksum_RendersMismatch()
    {
        var status = new StatusResult(
            new StatusTotals(1, 0, 0),
            [new ChecksumMismatch("s", "0123456789abcdef", "xyz")],
            [],
            null,
            [],
            []);

        var rendered = SeedRenderer.RenderStatus(status, includeDrift: false);

        Assert.Contains("Checksum mismatches: 1", rendered);
        Assert.Contains("ledger 0123456789ab", rendered);
        Assert.Contains("file xyz", rendered);
    }
}
