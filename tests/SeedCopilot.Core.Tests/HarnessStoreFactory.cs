using System.Text.Json;
using SeedCopilot.Core;
using SeedCopilot.Tests.Fakes;
using Xunit;

namespace SeedCopilot.Tests;

internal static class HarnessStoreFactory
{
    public static TheoryData<string> ConformanceKinds() => new() { "fake-rollback", "fake-norollback" };

    public static IStoreDriver CreateDriver(string kind, string directory, string writeMode)
    {
        var rollback = kind switch
        {
            "fake-rollback" => true,
            "fake-norollback" => false,
            _ => throw new InvalidOperationException($"SeedCopilot.Core.Tests does not host store kind '{kind}'. Use fake-rollback or fake-norollback."),
        };
        return new FakeStoreDriver(new InMemorySeedStore(TestSchema.CreateSchema(), TestData.InitialNodes(), rollback));
    }
}

internal sealed class FakeStoreDriver : IStoreDriver
{
    private readonly InMemorySeedStore _store;

    public FakeStoreDriver(InMemorySeedStore store) => _store = store;

    public ISeedDataStore Store => _store;

    public string? DatabasePath => null;

    public Task SeedNodeAsync(Guid key, Guid? parentKey, string docType, string name, bool published, params (string Alias, string Json)[] values)
    {
        var inner = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var (alias, json) in values)
        {
            inner[alias] = TestSeeds.Json(json);
        }

        _store.SeedNode(new ContentNode(
            key, parentKey, docType, name, published,
            new Dictionary<string, IReadOnlyDictionary<string, JsonElement>>(StringComparer.Ordinal) { [string.Empty] = inner }));
        return Task.CompletedTask;
    }

    public Task MutateValueAsync(Guid key, string culture, string alias, string json)
    {
        _store.EditValue(key, culture, alias, TestSeeds.Json(json));
        return Task.CompletedTask;
    }

    public void DeleteNode(Guid key) => _store.DeleteNode(key);

    public void SetStoreFrozen(bool frozen) => _store.Frozen = frozen;

    public void Dispose()
    {
    }
}
