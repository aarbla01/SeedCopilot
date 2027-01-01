using Microsoft.Extensions.DependencyInjection;
using SeedCopilot.Core;

namespace SeedCopilot.Mcp;

public static class SeedCopilotMcpApp
{
    public const string AdapterSqliteDemo = "sqlite-demo";

    public static (SeedCopilotOptions Options, string Adapter) LoadConfiguration(Func<string, string?>? getEnvironment = null)
    {
        getEnvironment ??= Environment.GetEnvironmentVariable;
        var adapter = ResolveAdapter(getEnvironment);
        var options = SeedCopilotOptions.FromEnvironment(getEnvironment);
        return (options, adapter);
    }

    public static string ResolveAdapter(Func<string, string?>? getEnvironment = null)
    {
        getEnvironment ??= Environment.GetEnvironmentVariable;
        var raw = getEnvironment("SEEDCOPILOT_ADAPTER");
        var adapter = string.IsNullOrWhiteSpace(raw) ? AdapterSqliteDemo : raw.Trim().ToLowerInvariant();
        if (adapter != AdapterSqliteDemo)
        {
            throw new SeedCopilotException(
                ErrorCodes.ConfigInvalid,
                $"Unknown SEEDCOPILOT_ADAPTER '{raw}'.",
                $"v1 supports only '{AdapterSqliteDemo}'. Set SEEDCOPILOT_ADAPTER={AdapterSqliteDemo} or unset it.");
        }

        return adapter;
    }

    public static string ResolveDatabasePath(Func<string, string?>? getEnvironment = null)
    {
        getEnvironment ??= Environment.GetEnvironmentVariable;
        var raw = getEnvironment("SEEDCOPILOT_DB");
        return Path.GetFullPath(string.IsNullOrWhiteSpace(raw) ? "./demo/site.db" : raw);
    }

    public static void AddSeedCopilot(this IServiceCollection services, SeedCopilotOptions options, ISeedDataStore store)
    {
        services.AddSingleton(options);
        services.AddSingleton(store);
        services.AddSingleton<SeedEngine>();
        services.AddSingleton<SeedScaffolder>();
        services.AddSingleton<ContentQuery>();
        services.AddSingleton<ReleaseVerifier>();
        services.AddSingleton<SeedCopilotTools>();
        services.AddSingleton<SeedCopilotResources>();
        services.AddSingleton<SeedCopilotPrompts>();
    }
}
