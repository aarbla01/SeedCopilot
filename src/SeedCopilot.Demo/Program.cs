using SeedCopilot.Demo;

if (args.Length == 0 || !string.Equals(args[0], "init", StringComparison.Ordinal))
{
    Console.Error.WriteLine("Usage: SeedCopilot.Demo init [dbPath]");
    Console.Error.WriteLine("Creates a fresh demo SQLite database (default: demo/site.db).");
    return 1;
}

var dbPath = args.Length > 1 ? args[1] : Path.Combine("demo", "site.db");
DemoDatabase.CreateFresh(dbPath);
Console.Error.WriteLine($"Demo database created: {Path.GetFullPath(dbPath)}");
return 0;
