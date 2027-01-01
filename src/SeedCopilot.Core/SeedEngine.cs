using System.Text.Json;
using System.Text.Json.Nodes;

namespace SeedCopilot.Core;

public sealed class SeedEngine
{
    private readonly ISeedDataStore _store;
    private readonly SeedCopilotOptions _options;
    private readonly TimeProvider _clock;
    private readonly SemaphoreSlim _applyGate = new(1, 1);

    public SeedEngine(ISeedDataStore store, SeedCopilotOptions options, TimeProvider? clock = null)
    {
        _store = store;
        _options = options;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<PlanResult> PlanAsync(PlanRequest request, CancellationToken ct)
    {
        var load = SeedLoader.LoadDirectory(_options.SeedsDirectory);
        var (seeds, errors) = SelectForPlan(load, request.SeedIds);
        var history = (await _store.ListHistoryAsync(ct)).ToDictionary(r => r.SeedId, StringComparer.Ordinal);
        var schema = await _store.GetSchemaAsync(ct);
        var tree = await NodeTree.LoadAsync(_store, ct);

        var plans = new List<SeedPlan>();
        foreach (var seed in seeds)
        {
            if (history.TryGetValue(seed.Id, out var row))
            {
                if (row.Status == SeedStatuses.Applied)
                {
                    if (string.Equals(row.Checksum, seed.Checksum, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    plans.Add(new SeedPlan(seed.Id, seed.Checksum, "checksum_mismatch", Array.Empty<PlannedOperation>(),
                        new[] { $"{ErrorCodes.ChecksumMismatch}: applied seed changed on disk; it will never be re-run. Add a new seed instead." }));
                    continue;
                }

                var failedWarnings = new List<string>();
                var failedOps = SimulateSeed(seed, tree, schema, _options, failedWarnings);
                plans.Add(new SeedPlan(seed.Id, seed.Checksum, SeedStatuses.Failed, failedOps, failedWarnings));
                continue;
            }

            var warnings = new List<string>();
            var planned = SimulateSeed(seed, tree, schema, _options, warnings);
            plans.Add(new SeedPlan(seed.Id, seed.Checksum, "pending", planned, warnings));
        }

        return new PlanResult(plans, errors);
    }

    public async Task<ApplyResult> ApplyAsync(ApplyRequest request, CancellationToken ct)
    {
        // Apply is one-shot and ledger-gated: serialize concurrent calls in this process so the
        // second caller re-reads the ledger after the first commits and skips already-applied seeds.
        await _applyGate.WaitAsync(ct);
        try
        {
            return await ApplyCoreAsync(request, ct);
        }
        finally
        {
            _applyGate.Release();
        }
    }

    private async Task<ApplyResult> ApplyCoreAsync(ApplyRequest request, CancellationToken ct)
    {
        await Validation.EnsureWritableAsync(_store, _options, ct);
        var load = SeedLoader.LoadDirectory(_options.SeedsDirectory);
        var seeds = SelectForApply(load, request.SeedIds);
        var history = (await _store.ListHistoryAsync(ct)).ToDictionary(r => r.SeedId, StringComparer.Ordinal);
        var schema = await _store.GetSchemaAsync(ct);

        var skipped = new List<string>();
        var pending = new List<SeedFile>();
        foreach (var seed in seeds)
        {
            if (history.TryGetValue(seed.Id, out var row) && row.Status == SeedStatuses.Applied)
            {
                if (string.Equals(row.Checksum, seed.Checksum, StringComparison.Ordinal))
                {
                    skipped.Add(seed.Id);
                    continue;
                }

                throw new SeedCopilotException(
                    ErrorCodes.ChecksumMismatch,
                    $"Applied seed '{seed.Id}' changed on disk (checksum mismatch).",
                    "Applied seeds are immutable; add a new seed instead of editing an applied one.");
            }

            pending.Add(seed);
        }

        await PreflightAllowlistAsync(pending, schema, ct);

        var applied = new List<AppliedSeed>();
        foreach (var seed in pending)
        {
            var builder = new WrittenSnapshotBuilder();
            var writtenOps = new List<int>();
            await using var session = await _store.BeginApplyAsync(ct);
            try
            {
                if (!_store.Capabilities.Rollback)
                {
                    var validationTree = await NodeTree.LoadAsync(session, ct);
                    foreach (var operation in seed.Operations)
                    {
                        _ = SimulateOperation(operation, validationTree, schema, _options, new List<string>());
                    }
                }

                foreach (var operation in seed.Operations)
                {
                    await ExecuteOperationAsync(session, operation, schema, builder, writtenOps, ct);
                }

                var appliedRecord = new SeedHistoryRecord(
                    seed.Id,
                    seed.Checksum,
                    SeedStatuses.Applied,
                    _clock.GetUtcNow(),
                    request.Reason,
                    builder.ToCanonicalJson(),
                    null,
                    null);
                await session.CommitAsync(appliedRecord, ct);
                applied.Add(new AppliedSeed(seed.Id, builder.NodeKeys, builder.WrittenCount));
            }
            catch (SeedCopilotException exception)
            {
                var writtenOpsJson = _store.Capabilities.Rollback ? null : "[" + string.Join(",", writtenOps) + "]";
                var failedRecord = new SeedHistoryRecord(
                    seed.Id,
                    seed.Checksum,
                    SeedStatuses.Failed,
                    null,
                    request.Reason,
                    null,
                    writtenOpsJson,
                    $"{exception.Code}: {exception.Message}");
                await session.FailAsync(failedRecord, ct);
                return new ApplyResult(
                    applied,
                    new FailedSeed(seed.Id, exception.Code, exception.Message, _store.Capabilities.Rollback ? null : writtenOps.ToList()),
                    skipped);
            }
        }

        return new ApplyResult(applied, null, skipped);
    }

    public async Task<StatusResult> StatusAsync(StatusRequest request, CancellationToken ct)
    {
        var load = SeedLoader.LoadDirectory(_options.SeedsDirectory);
        var seeds = load.Seeds.ToDictionary(s => s.Id, StringComparer.Ordinal);
        var history = await _store.ListHistoryAsync(ct);
        var schema = await _store.GetSchemaAsync(ct);

        var applied = history.Count(row => row.Status == SeedStatuses.Applied);
        var failed = history.Count(row => row.Status == SeedStatuses.Failed);
        var historyIds = history.Select(row => row.SeedId).ToHashSet(StringComparer.Ordinal);
        var pending = load.Seeds.Count(seed => !historyIds.Contains(seed.Id));

        var mismatches = new List<ChecksumMismatch>();
        var missingSeedFiles = new List<string>();
        foreach (var row in history.Where(row => row.Status == SeedStatuses.Applied))
        {
            if (!seeds.TryGetValue(row.SeedId, out var seed))
            {
                missingSeedFiles.Add(row.SeedId);
                continue;
            }

            if (!string.Equals(seed.Checksum, row.Checksum, StringComparison.Ordinal))
            {
                mismatches.Add(new ChecksumMismatch(row.SeedId, row.Checksum, seed.Checksum));
            }
        }

        var seedErrors = load.Errors
            .Select(error => $"{Path.GetFileName(error.FilePath)}: {error.Code}: {error.Message}")
            .ToList();
        var drift = request.IncludeDrift ? await ComputeDriftAsync(history, schema, ct) : new List<DriftEntry>();
        var lastApply = history
            .Where(row => row.Status == SeedStatuses.Applied)
            .OrderByDescending(row => row.AppliedUtc ?? DateTimeOffset.MinValue)
            .ThenBy(row => row.SeedId, StringComparer.Ordinal)
            .FirstOrDefault();
        return new StatusResult(
            new StatusTotals(applied, pending, failed), mismatches, drift, lastApply, missingSeedFiles, seedErrors);
    }

    internal async Task<List<DriftEntry>> ComputeDriftAsync(IReadOnlyList<SeedHistoryRecord> history, ContentSchema schema, CancellationToken ct)
    {
        var tree = await NodeTree.LoadAsync(_store, ct);
        var entries = new List<DriftEntry>();
        foreach (var row in history.Where(row => row.Status == SeedStatuses.Applied && !string.IsNullOrEmpty(row.WrittenJson)))
        {
            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(row.WrittenJson!);
            }
            catch (JsonException)
            {
                continue;
            }

            using (document)
            {
                if (!document.RootElement.TryGetProperty("nodes", out var nodes) || nodes.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                foreach (var nodeProperty in nodes.EnumerateObject())
                {
                    if (!Guid.TryParse(nodeProperty.Name, out var key))
                    {
                        continue;
                    }

                    var node = tree.Find(key);
                    if (node is null)
                    {
                        entries.Add(new DriftEntry(key, null, null, "node_missing", null, null));
                        continue;
                    }

                    var path = tree.PathOf(key);
                    if (!nodeProperty.Value.TryGetProperty("values", out var cultures) || cultures.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    foreach (var cultureProperty in cultures.EnumerateObject())
                    {
                        if (cultureProperty.Value.ValueKind != JsonValueKind.Object)
                        {
                            continue;
                        }

                        foreach (var valueProperty in cultureProperty.Value.EnumerateObject())
                        {
                            var alias = valueProperty.Name;
                            var property = schema.FindProperty(node.DocTypeAlias, alias);
                            if (property is null)
                            {
                                entries.Add(new DriftEntry(key, path, alias, "property_removed", Validation.Display(CanonicalJson.Canonicalize(valueProperty.Value)), null));
                                continue;
                            }

                            var expected = Validation.CanonicalValue(property, valueProperty.Value);
                            var current = Validation.GetValue(node, cultureProperty.Name, alias);
                            var actual = current is { } element ? Validation.CanonicalValue(property, element) : null;
                            if (!string.Equals(expected, actual, StringComparison.Ordinal))
                            {
                                entries.Add(new DriftEntry(
                                    key, path, alias, "changed", Validation.Display(expected), actual is null ? null : Validation.Display(actual)));
                            }
                        }
                    }
                }
            }
        }

        return entries
            .OrderBy(entry => entry.Path ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(entry => entry.NodeKey.ToString("D"), StringComparer.Ordinal)
            .ThenBy(entry => entry.Alias ?? string.Empty, StringComparer.Ordinal)
            .ToList();
    }

    private static List<PlannedOperation> SimulateSeed(
        SeedFile seed, NodeTree tree, ContentSchema schema, SeedCopilotOptions options, List<string> warnings)
    {
        var planned = new List<PlannedOperation>();
        foreach (var operation in seed.Operations)
        {
            try
            {
                planned.Add(SimulateOperation(operation, tree, schema, options, warnings));
            }
            catch (SeedCopilotException exception)
            {
                warnings.Add($"{exception.Code}: {exception.Message}");
                planned.Add(new PlannedOperation(operation.Index, OpName(operation), string.Empty, "conflict", Array.Empty<ChangedValue>()));
            }
        }

        return planned;
    }

    private static PlannedOperation SimulateOperation(
        SeedOperation operation, NodeTree tree, ContentSchema schema, SeedCopilotOptions options, List<string> warnings)
    {
        return operation switch
        {
            EnsureNodeOperation ensure => SimulateEnsureNode(ensure, tree, schema, options, warnings),
            SetValuesOperation setValues => SimulateSetValues(setValues, tree, schema, options, warnings),
            _ => throw new SeedCopilotException(ErrorCodes.InvalidSeed, "Unsupported operation.", "Use ensureNode, setOnce or defaultIfEmpty."),
        };
    }

    private static PlannedOperation SimulateEnsureNode(
        EnsureNodeOperation operation, NodeTree tree, ContentSchema schema, SeedCopilotOptions options, List<string> warnings)
    {
        Validation.RequireDocType(schema, operation.DocType);
        if (!options.AllowedDocTypes.Contains(operation.DocType))
        {
            warnings.Add($"{ErrorCodes.DisallowedDocType}: document type '{operation.DocType}' is not in the allowlist; apply_seeds will refuse this seed.");
        }

        var parentKey = tree.ResolveParent(operation.Parent);
        ContentNode? existing = null;
        if (operation.Key is { } declaredKey)
        {
            var byKey = tree.Find(declaredKey);
            if (byKey is not null)
            {
                if (byKey.ParentKey != parentKey || !string.Equals(byKey.DocTypeAlias, operation.DocType, StringComparison.Ordinal))
                {
                    throw new SeedCopilotException(
                        ErrorCodes.KeyConflict,
                        $"Node with key '{declaredKey}' exists with a different parent or document type.",
                        "Use a different key or fix parent/docType; moves and doc type changes are not allowed.");
                }

                existing = byKey;
            }
        }

        existing ??= tree.Children(parentKey).FirstOrDefault(node =>
            string.Equals(node.DocTypeAlias, operation.DocType, StringComparison.Ordinal)
            && string.Equals(node.Name, operation.Name, StringComparison.Ordinal));

        if (existing is null)
        {
            var newKey = operation.Key ?? Guid.NewGuid();
            var parentPath = parentKey is null ? string.Empty : tree.PathOf(parentKey.Value);
            var created = new ContentNode(
                newKey, parentKey, operation.DocType, operation.Name, operation.Published,
                new Dictionary<string, IReadOnlyDictionary<string, JsonElement>>(StringComparer.Ordinal));
            tree.Set(created);
            return new PlannedOperation(
                operation.Index,
                "ensureNode",
                parentPath + "/" + PathTools.Slugify(operation.Name),
                "create",
                new[]
                {
                    new ChangedValue("name", null, JsonSerializer.Serialize(operation.Name)),
                    new ChangedValue("published", null, operation.Published ? "true" : "false"),
                });
        }

        var changed = new List<ChangedValue>();
        if (!string.Equals(existing.Name, operation.Name, StringComparison.Ordinal))
        {
            changed.Add(new ChangedValue("name", JsonSerializer.Serialize(existing.Name), JsonSerializer.Serialize(operation.Name)));
        }

        if (existing.Published != operation.Published)
        {
            changed.Add(new ChangedValue("published", existing.Published ? "true" : "false", operation.Published ? "true" : "false"));
        }

        if (changed.Count > 0)
        {
            tree.Set(existing with { Name = operation.Name, Published = operation.Published });
        }

        return new PlannedOperation(operation.Index, "ensureNode", tree.PathOf(existing.Key), changed.Count > 0 ? "update" : "noop", changed);
    }

    private static PlannedOperation SimulateSetValues(
        SetValuesOperation operation, NodeTree tree, ContentSchema schema, SeedCopilotOptions options, List<string> warnings)
    {
        var node = tree.ResolveTarget(operation.Target);
        if (!options.AllowedDocTypes.Contains(node.DocTypeAlias))
        {
            warnings.Add($"{ErrorCodes.DisallowedDocType}: target document type '{node.DocTypeAlias}' is not in the allowlist; apply_seeds will refuse this seed.");
        }

        Validation.NormalizeCulture(schema, operation.Culture);
        var culture = operation.Culture ?? string.Empty;
        var temp = new List<(string Alias, PropertySchema Property, JsonElement Value)>();
        foreach (var (alias, value) in operation.Values)
        {
            var property = Validation.RequireProperty(schema, node.DocTypeAlias, alias);
            Validation.RequireValidValue(property, alias, value);
            temp.Add((alias, property, value));
        }

        var changed = new List<ChangedValue>();
        var writes = new List<(string Alias, JsonElement Value)>();
        foreach (var (alias, property, value) in temp)
        {
            var newCanonical = Validation.CanonicalValue(property, value);
            var current = Validation.GetValue(node, culture, alias);
            if (current is { } currentElement)
            {
                if (operation.Mode == ValueMode.DefaultIfEmpty && !property.IsEmpty(property.NormalizeValue(currentElement)))
                {
                    continue;
                }

                var currentCanonical = Validation.CanonicalValue(property, currentElement);
                if (string.Equals(currentCanonical, newCanonical, StringComparison.Ordinal))
                {
                    continue;
                }

                changed.Add(new ChangedValue(alias, Validation.Display(currentCanonical), Validation.Display(newCanonical)));
            }
            else
            {
                changed.Add(new ChangedValue(alias, null, Validation.Display(newCanonical)));
            }

            writes.Add((alias, value));
        }

        foreach (var (alias, value) in writes)
        {
            node = tree.WithValue(node.Key, culture, alias, value);
        }

        return new PlannedOperation(
            operation.Index, OpName(operation), tree.PathOf(node), writes.Count > 0 ? "update" : "noop", changed);
    }

    private async Task PreflightAllowlistAsync(List<SeedFile> seeds, ContentSchema schema, CancellationToken ct)
    {
        var tree = await NodeTree.LoadAsync(_store, ct);
        foreach (var seed in seeds)
        {
            foreach (var operation in seed.Operations)
            {
                try
                {
                    switch (operation)
                    {
                        case EnsureNodeOperation ensure:
                            Validation.RequireAllowedDocType(_options, ensure.DocType);
                            break;
                        case SetValuesOperation set:
                            var node = tree.ResolveTarget(set.Target);
                            Validation.RequireAllowedDocType(_options, node.DocTypeAlias);
                            break;
                    }

                    _ = SimulateOperation(operation, tree, schema, _options, new List<string>());
                }
                catch (SeedCopilotException exception) when (exception.Code == ErrorCodes.DisallowedDocType)
                {
                    throw;
                }
                catch (SeedCopilotException)
                {
                    // Non-policy problems are execution failures handled when the seed runs.
                }
            }
        }
    }

    private async Task ExecuteOperationAsync(
        IApplySession session, SeedOperation operation, ContentSchema schema, WrittenSnapshotBuilder builder, List<int> writtenOps, CancellationToken ct)
    {
        switch (operation)
        {
            case EnsureNodeOperation ensure:
                await ExecuteEnsureNodeAsync(session, ensure, schema, builder, writtenOps, ct);
                break;
            case SetValuesOperation setValues:
                await ExecuteSetValuesAsync(session, setValues, schema, builder, writtenOps, ct);
                break;
            default:
                throw new SeedCopilotException(ErrorCodes.InvalidSeed, "Unsupported operation.", "Use ensureNode, setOnce or defaultIfEmpty.");
        }
    }

    private async Task ExecuteEnsureNodeAsync(
        IApplySession session, EnsureNodeOperation operation, ContentSchema schema, WrittenSnapshotBuilder builder, List<int> writtenOps, CancellationToken ct)
    {
        Validation.RequireDocType(schema, operation.DocType);
        Validation.RequireAllowedDocType(_options, operation.DocType);
        var tree = await NodeTree.LoadAsync(session, ct);
        var parentKey = tree.ResolveParent(operation.Parent);

        ContentNode? existing = null;
        if (operation.Key is { } declaredKey)
        {
            var byKey = tree.Find(declaredKey);
            if (byKey is not null && (byKey.ParentKey != parentKey || !string.Equals(byKey.DocTypeAlias, operation.DocType, StringComparison.Ordinal)))
            {
                throw new SeedCopilotException(
                    ErrorCodes.KeyConflict,
                    $"Node with key '{declaredKey}' exists with a different parent or document type.",
                    "Use a different key or fix parent/docType; moves and doc type changes are not allowed.");
            }

            existing = byKey;
        }

        existing ??= tree.Children(parentKey).FirstOrDefault(node =>
            string.Equals(node.DocTypeAlias, operation.DocType, StringComparison.Ordinal)
            && string.Equals(node.Name, operation.Name, StringComparison.Ordinal));

        if (existing is null)
        {
            var created = await session.EnsureNodeAsync(
                new EnsureNodeRequest(operation.Key, parentKey, operation.DocType, operation.Name, operation.Published), ct);
            if (operation.Published)
            {
                await session.PublishAsync(created.Key, ct);
            }

            builder.AddField(created.Key, "name", operation.Name);
            builder.AddField(created.Key, "published", operation.Published);
            writtenOps.Add(operation.Index);
            return;
        }

        var nameChanged = !string.Equals(existing.Name, operation.Name, StringComparison.Ordinal);
        var publishedChanged = existing.Published != operation.Published;
        if (!nameChanged && !publishedChanged)
        {
            return;
        }

        var updated = await session.EnsureNodeAsync(
            new EnsureNodeRequest(existing.Key, existing.ParentKey, operation.DocType, operation.Name, operation.Published), ct);
        if (operation.Published)
        {
            await session.PublishAsync(updated.Key, ct);
        }

        if (nameChanged)
        {
            builder.AddField(existing.Key, "name", operation.Name);
        }

        if (publishedChanged)
        {
            builder.AddField(existing.Key, "published", operation.Published);
        }

        writtenOps.Add(operation.Index);
    }

    private async Task ExecuteSetValuesAsync(
        IApplySession session, SetValuesOperation operation, ContentSchema schema, WrittenSnapshotBuilder builder, List<int> writtenOps, CancellationToken ct)
    {
        var tree = await NodeTree.LoadAsync(session, ct);
        var node = tree.ResolveTarget(operation.Target);
        Validation.RequireAllowedDocType(_options, node.DocTypeAlias);
        var cultureNormalized = Validation.NormalizeCulture(schema, operation.Culture);
        var culture = cultureNormalized ?? string.Empty;

        var toWrite = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var (alias, value) in operation.Values)
        {
            var property = Validation.RequireProperty(schema, node.DocTypeAlias, alias);
            Validation.RequireValidValue(property, alias, value);
            var current = Validation.GetValue(node, culture, alias);
            if (current is { } currentElement)
            {
                if (operation.Mode == ValueMode.DefaultIfEmpty && !property.IsEmpty(property.NormalizeValue(currentElement)))
                {
                    continue;
                }

                var currentCanonical = Validation.CanonicalValue(property, currentElement);
                var newCanonical = Validation.CanonicalValue(property, value);
                if (string.Equals(currentCanonical, newCanonical, StringComparison.Ordinal))
                {
                    continue;
                }
            }

            toWrite[alias] = value;
        }

        if (toWrite.Count == 0)
        {
            return;
        }

        await session.SetValuesAsync(node.Key, cultureNormalized, toWrite, ct);
        writtenOps.Add(operation.Index);
        foreach (var (alias, value) in toWrite)
        {
            builder.AddValue(node.Key, culture, alias, value);
        }

        if (node.Published)
        {
            await session.PublishAsync(node.Key, ct);
        }
    }

    private (List<SeedFile> Seeds, List<string> Errors) SelectForPlan(SeedLoadResult load, IReadOnlyList<string>? seedIds)
    {
        if (seedIds is null)
        {
            var errors = load.Errors
                .Select(error => $"{Path.GetFileName(error.FilePath)}: {error.Code}: {error.Message}")
                .ToList();
            return (load.Seeds.OrderBy(seed => seed.Id, StringComparer.Ordinal).ToList(), errors);
        }

        var selected = new List<SeedFile>();
        foreach (var id in seedIds.Distinct(StringComparer.Ordinal))
        {
            var seed = load.Seeds.FirstOrDefault(candidate => string.Equals(candidate.Id, id, StringComparison.Ordinal));
            if (seed is not null)
            {
                selected.Add(seed);
                continue;
            }

            var error = load.Errors.FirstOrDefault(candidate => string.Equals(candidate.SeedId, id, StringComparison.Ordinal));
            if (error is not null)
            {
                throw new SeedCopilotException(ErrorCodes.InvalidSeed, error.Message, "Fix the seed file before planning it.");
            }

            throw new SeedCopilotException(
                ErrorCodes.UnknownSeed,
                $"No seed file found for id '{id}'.",
                "Use seed_status to list pending seeds, or omit seedIds.");
        }

        return (selected.OrderBy(seed => seed.Id, StringComparer.Ordinal).ToList(), new List<string>());
    }

    private static List<SeedFile> SelectForApply(SeedLoadResult load, IReadOnlyList<string>? seedIds)
    {
        if (seedIds is null)
        {
            if (load.Errors.Count > 0)
            {
                var first = load.Errors[0];
                throw new SeedCopilotException(
                    ErrorCodes.InvalidSeed,
                    $"{Path.GetFileName(first.FilePath)}: {first.Message}",
                    "Fix or remove invalid seed files, or pass seedIds to apply only specific seeds.");
            }

            return load.Seeds.OrderBy(seed => seed.Id, StringComparer.Ordinal).ToList();
        }

        var selected = new List<SeedFile>();
        foreach (var id in seedIds.Distinct(StringComparer.Ordinal))
        {
            var seed = load.Seeds.FirstOrDefault(candidate => string.Equals(candidate.Id, id, StringComparison.Ordinal));
            if (seed is not null)
            {
                selected.Add(seed);
                continue;
            }

            var error = load.Errors.FirstOrDefault(candidate => string.Equals(candidate.SeedId, id, StringComparison.Ordinal));
            if (error is not null)
            {
                throw new SeedCopilotException(ErrorCodes.InvalidSeed, error.Message, "Fix the seed file before applying it.");
            }

            throw new SeedCopilotException(
                ErrorCodes.UnknownSeed,
                $"No seed file found for id '{id}'.",
                "Use seed_status to list pending seeds, or omit seedIds.");
        }

        return selected.OrderBy(seed => seed.Id, StringComparer.Ordinal).ToList();
    }

    private static string OpName(SeedOperation operation) => operation switch
    {
        EnsureNodeOperation => "ensureNode",
        SetValuesOperation { Mode: ValueMode.SetOnce } => "setOnce",
        SetValuesOperation => "defaultIfEmpty",
        _ => "unknown",
    };
}

internal sealed class WrittenSnapshotBuilder
{
    private sealed class NodeEntry
    {
        public JsonObject Fields { get; } = new();

        public Dictionary<string, JsonObject> Values { get; } = new(StringComparer.Ordinal);
    }

    private readonly Dictionary<Guid, NodeEntry> _nodes = new();

    public int WrittenCount { get; private set; }

    public IReadOnlyList<Guid> NodeKeys => _nodes.Keys.OrderBy(key => key.ToString("D"), StringComparer.Ordinal).ToList();

    public void AddField(Guid key, string field, string value)
    {
        Entry(key).Fields[field] = JsonValue.Create(value);
        WrittenCount++;
    }

    public void AddField(Guid key, string field, bool value)
    {
        Entry(key).Fields[field] = JsonValue.Create(value);
        WrittenCount++;
    }

    public void AddValue(Guid key, string culture, string alias, JsonElement value)
    {
        var entry = Entry(key);
        if (!entry.Values.TryGetValue(culture, out var cultureObject))
        {
            cultureObject = new JsonObject();
            entry.Values[culture] = cultureObject;
        }

        cultureObject[alias] = JsonNode.Parse(value.GetRawText());
        WrittenCount++;
    }

    public string ToCanonicalJson()
    {
        var nodesObject = new JsonObject();
        foreach (var key in NodeKeys)
        {
            var entry = _nodes[key];
            var nodeObject = new JsonObject();
            if (entry.Fields.Count > 0)
            {
                nodeObject["fields"] = entry.Fields;
            }

            if (entry.Values.Count > 0)
            {
                var valuesObject = new JsonObject();
                foreach (var culture in entry.Values.Keys.OrderBy(c => c, StringComparer.Ordinal))
                {
                    valuesObject[culture] = entry.Values[culture];
                }

                nodeObject["values"] = valuesObject;
            }

            nodesObject[key.ToString("D")] = nodeObject;
        }

        var root = new JsonObject { ["nodes"] = nodesObject };
        return CanonicalJson.Canonicalize(JsonSerializer.SerializeToElement(root));
    }

    private NodeEntry Entry(Guid key)
    {
        if (!_nodes.TryGetValue(key, out var entry))
        {
            entry = new NodeEntry();
            _nodes[key] = entry;
        }

        return entry;
    }
}
