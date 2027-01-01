using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;
using SeedCopilot.Core;
using SeedCopilot.Mcp;
using SeedCopilot.Tests.Fakes;
using Xunit;

namespace SeedCopilot.Tests;

public class McpErrorBoundaryTests
{
    [Fact]
    public async Task NonDomainAdapterFailure_ReturnsStructuredInternalError_WithoutLeakingDetails()
    {
        var options = new SeedCopilotOptions(
            Path.Combine(Path.GetTempPath(), "seedcopilot-tests", Guid.NewGuid().ToString("n")),
            SeedCopilotOptions.WriteModeApply,
            WriteFreeze: false,
            new HashSet<string>(StringComparer.Ordinal) { "bannerSettings" },
            new HashSet<string>(StringComparer.Ordinal) { "bannerSettings" });
        Directory.CreateDirectory(options.SeedsDirectory);
        try
        {
            var store = new ThrowingSeedStore(new InMemorySeedStore(TestSchema.CreateSchema(), TestData.InitialNodes()));
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSeedCopilot(options, store);
            await using var provider = services.BuildServiceProvider();
            var tools = provider.GetRequiredService<SeedCopilotTools>();

            var status = await tools.SeedStatus();
            AssertStructuredInternalError(status);

            var content = await tools.GetContent();
            AssertStructuredInternalError(content);
        }
        finally
        {
            if (Directory.Exists(options.SeedsDirectory))
            {
                Directory.Delete(options.SeedsDirectory, recursive: true);
            }
        }
    }

    private static void AssertStructuredInternalError(CallToolResult result)
    {
        Assert.True(result.IsError ?? false);
        var text = string.Join("\n", result.Content.OfType<TextContentBlock>().Select(block => block.Text));
        using var document = JsonDocument.Parse(text);
        Assert.Equal(ErrorCodes.InternalError, document.RootElement.GetProperty("code").GetString());
        Assert.False(string.IsNullOrWhiteSpace(document.RootElement.GetProperty("hint").GetString()));
        Assert.DoesNotContain("secret", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("customer.db", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("InvalidOperationException", text, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class ThrowingSeedStore : ISeedDataStore
    {
        private readonly InMemorySeedStore _inner;

        public ThrowingSeedStore(InMemorySeedStore inner) => _inner = inner;

        public ApplyCapabilities Capabilities => _inner.Capabilities;

        public Task<ContentSchema> GetSchemaAsync(CancellationToken ct) => _inner.GetSchemaAsync(ct);

        public Task<bool> PingAsync(CancellationToken ct) => _inner.PingAsync(ct);

        public Task<bool> IsWriteFrozenAsync(CancellationToken ct) => _inner.IsWriteFrozenAsync(ct);

        public Task<ContentNode?> FindByKeyAsync(Guid key, CancellationToken ct) => _inner.FindByKeyAsync(key, ct);

        public Task<IReadOnlyList<ContentNode>> FindChildrenAsync(Guid? parentKey, CancellationToken ct) =>
            throw new InvalidOperationException("adapter crashed while reading C:\\secret\\customer.db");

        public Task<IReadOnlyList<ContentNode>> FindByParentAndTypeAsync(Guid? parentKey, string docTypeAlias, CancellationToken ct) =>
            _inner.FindByParentAndTypeAsync(parentKey, docTypeAlias, ct);

        public Task<IReadOnlyList<ContentNode>> FindByTypeAsync(string docTypeAlias, CancellationToken ct) =>
            _inner.FindByTypeAsync(docTypeAlias, ct);

        public Task<SeedHistoryRecord?> GetHistoryAsync(string seedId, CancellationToken ct) => _inner.GetHistoryAsync(seedId, ct);

        public Task<IReadOnlyList<SeedHistoryRecord>> ListHistoryAsync(CancellationToken ct) =>
            throw new InvalidOperationException("corrupt SQLite file at C:\\secret\\customer.db");

        public Task<IApplySession> BeginApplyAsync(CancellationToken ct) => _inner.BeginApplyAsync(ct);
    }
}
