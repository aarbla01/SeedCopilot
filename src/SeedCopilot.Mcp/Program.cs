using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SeedCopilot.Core;
using SeedCopilot.Demo;
using SeedCopilot.Mcp;

try
{
    var builder = Host.CreateApplicationBuilder(args);

    // Configure all logs to go to stderr (stdout is used for the MCP protocol messages).
    builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);

    var (options, adapter) = SeedCopilotMcpApp.LoadConfiguration();
    var databasePath = SeedCopilotMcpApp.ResolveDatabasePath();
    var store = new SqliteDemoStore(databasePath, options.WritesAllowed);
    Console.Error.WriteLine(
        $"[seedcopilot] adapter={adapter} db={databasePath} seeds={options.SeedsDirectory} writeMode={options.WriteMode} writeFreeze={options.WriteFreeze}");

    builder.Services.AddSeedCopilot(options, store);
    builder.Services
        .AddMcpServer()
        .WithStdioServerTransport()
        .WithTools<SeedCopilotTools>()
        .WithResources<SeedCopilotResources>()
        .WithPrompts<SeedCopilotPrompts>();

    await builder.Build().RunAsync();
    return 0;
}
catch (SeedCopilotException exception)
{
    Console.Error.WriteLine($"[seedcopilot] {exception.Code}: {exception.Message} {exception.Hint}");
    return 1;
}
