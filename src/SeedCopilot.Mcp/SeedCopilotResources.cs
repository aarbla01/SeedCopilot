using System.ComponentModel;
using ModelContextProtocol.Server;
using SeedCopilot.Core;

namespace SeedCopilot.Mcp;

[McpServerResourceType]
public sealed class SeedCopilotResources
{
    private readonly ISeedDataStore _store;
    private readonly SeedCopilotOptions _options;

    public SeedCopilotResources(ISeedDataStore store, SeedCopilotOptions options)
    {
        _store = store;
        _options = options;
    }

    [McpServerResource(UriTemplate = "seed://history", Name = "seed_history", Title = "Seed ledger history", MimeType = "text/markdown")]
    [Description("Ledger rows: seed id, status, appliedUtc, checksum prefix, error.")]
    public async Task<string> History(CancellationToken cancellationToken = default) =>
        SeedRenderer.RenderHistory(await _store.ListHistoryAsync(cancellationToken));

    [McpServerResource(UriTemplate = "schema://content-model", Name = "content_model", Title = "Content model", MimeType = "text/markdown")]
    [Description("Doc types, properties, data types, locales, allowed and required seed types.")]
    public async Task<string> ContentModel(CancellationToken cancellationToken = default) =>
        SeedRenderer.RenderSchema(await _store.GetSchemaAsync(cancellationToken), _options);
}
