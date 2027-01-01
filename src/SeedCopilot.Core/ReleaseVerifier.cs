namespace SeedCopilot.Core;

public sealed class ReleaseVerifier
{
    private readonly ISeedDataStore _store;
    private readonly SeedCopilotOptions _options;
    private readonly SeedEngine _engine;

    public ReleaseVerifier(ISeedDataStore store, SeedCopilotOptions options, SeedEngine engine)
    {
        _store = store;
        _options = options;
        _engine = engine;
    }

    public async Task<VerifyResult> VerifyAsync(CancellationToken ct)
    {
        var checks = new List<VerifyCheck>();
        bool reachable;
        try
        {
            reachable = await _store.PingAsync(ct);
        }
        catch (Exception)
        {
            reachable = false;
        }

        if (!reachable)
        {
            checks.Add(new VerifyCheck("store_reachable", "fail", "store unreachable or database missing (STORE_UNAVAILABLE)"));
            return new VerifyResult("fail", checks);
        }

        checks.Add(new VerifyCheck("store_reachable", "pass", "store reachable"));

        var load = SeedLoader.LoadDirectory(_options.SeedsDirectory);
        checks.Add(load.Errors.Count == 0
            ? new VerifyCheck("valid_seeds", "pass", $"{load.Seeds.Count} valid seed file(s)")
            : new VerifyCheck("valid_seeds", "fail",
                $"{load.Errors.Count} invalid seed file(s): {Path.GetFileName(load.Errors[0].FilePath)}: {load.Errors[0].Message}"));

        var history = await _store.ListHistoryAsync(ct);
        var schema = await _store.GetSchemaAsync(ct);
        var historyIds = history.Select(row => row.SeedId).ToHashSet(StringComparer.Ordinal);
        var pending = load.Seeds.Count(seed => !historyIds.Contains(seed.Id));
        checks.Add(pending > 0
            ? new VerifyCheck("pending_seeds", "warn", $"{pending} pending seed(s)")
            : new VerifyCheck("pending_seeds", "pass", "no pending seeds"));

        var failed = history.Count(row => row.Status == SeedStatuses.Failed);
        checks.Add(failed > 0
            ? new VerifyCheck("failed_seeds", "fail", $"{failed} failed seed(s)")
            : new VerifyCheck("failed_seeds", "pass", "no failed seeds"));

        var seeds = load.Seeds.ToDictionary(seed => seed.Id, StringComparer.Ordinal);
        var mismatches = history.Count(row =>
            row.Status == SeedStatuses.Applied
            && seeds.TryGetValue(row.SeedId, out var seed)
            && !string.Equals(seed.Checksum, row.Checksum, StringComparison.Ordinal));
        checks.Add(mismatches > 0
            ? new VerifyCheck("checksum_mismatches", "fail", $"{mismatches} applied seed(s) changed on disk")
            : new VerifyCheck("checksum_mismatches", "pass", "checksums match ledger"));

        var missingApplied = history
            .Where(row => row.Status == SeedStatuses.Applied && !seeds.ContainsKey(row.SeedId))
            .Select(row => row.SeedId)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToList();
        checks.Add(missingApplied.Count > 0
            ? new VerifyCheck("missing_applied_seeds", "fail", $"applied seed file(s) missing for ledger row(s): {string.Join(", ", missingApplied)}")
            : new VerifyCheck("missing_applied_seeds", "pass", "all applied seeds have source files"));

        var missing = new List<string>();
        foreach (var required in _options.RequiredDocTypes.Order(StringComparer.Ordinal))
        {
            var matches = await _store.FindByTypeAsync(required, ct);
            if (!matches.Any(node => node.Published))
            {
                missing.Add(required);
            }
        }

        checks.Add(missing.Count > 0
            ? new VerifyCheck("required_types", "fail", $"missing or unpublished required type(s): {string.Join(", ", missing)}")
            : new VerifyCheck("required_types", "pass",
                $"required types present and published: {string.Join(", ", _options.RequiredDocTypes.Order(StringComparer.Ordinal))}"));

        var frozen = _options.WriteFreeze || await _store.IsWriteFrozenAsync(ct);
        checks.Add(new VerifyCheck("write_state", "pass", $"write mode: {_options.WriteMode}; write freeze: {(frozen ? "true" : "false")}"));

        var drift = await _engine.ComputeDriftAsync(history, schema, ct);
        checks.Add(drift.Count > 0
            ? new VerifyCheck("drift", "warn", $"{drift.Count} drifted value(s)")
            : new VerifyCheck("drift", "pass", "no drift"));

        var overall = checks.Any(check => check.Status == "fail")
            ? "fail"
            : checks.Any(check => check.Status == "warn") ? "warn" : "pass";
        return new VerifyResult(overall, checks);
    }
}
