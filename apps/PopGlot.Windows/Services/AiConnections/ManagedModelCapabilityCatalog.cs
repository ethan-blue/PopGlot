using System.Text.Json.Serialization;

namespace PopGlot.Windows.Services.AiConnections;

/// <summary>
/// Persisted and runtime capability metadata for one managed CLI model
/// (Codex App Server or OMP RPC), used across discovery, UI display,
/// validation/testing, save, and runtime execution.
/// </summary>
internal sealed record ManagedModelCapability
{
    public string ModelId { get; init; } = string.Empty;

    /// <summary>OMP only: upstream provider identifier paired with ModelId.</summary>
    public string Provider { get; init; } = string.Empty;

    /// <summary>
    /// Normalized effort values reported by Codex (e.g. "none", "low",
    /// "medium", "high"). Empty means the server explicitly reported zero
    /// supported levels; null means not reported / unknown.
    /// </summary>
    public string[]? SupportedLevels { get; init; }

    /// <summary>
    /// Explicit thinking capability boolean reported by OMP, or null when
    /// unknown / not applicable.
    /// </summary>
    public bool? SupportsThinking { get; init; }

    public string? DefaultLevel { get; init; }

    public ManagedModelCapability()
    {
    }

    public ManagedModelCapability(ManagedModelCapability source)
    {
        ArgumentNullException.ThrowIfNull(source);
        ModelId = source.ModelId;
        Provider = source.Provider;
        SupportedLevels = source.SupportedLevels is null ? null : [.. source.SupportedLevels];
        SupportsThinking = source.SupportsThinking;
        DefaultLevel = source.DefaultLevel;
    }

    [JsonIgnore]
    public bool IsKnown => SupportedLevels is not null || SupportsThinking.HasValue;

    public static ManagedModelCapability FromCliModel(CliModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        string[]? levels = model.SupportedEfforts is null
            ? null
            : model.SupportedEfforts
                .Where(static item => !string.IsNullOrWhiteSpace(item))
                .Select(static item => item.Trim().ToLowerInvariant())
                .Distinct(StringComparer.Ordinal)
                .ToArray();

        return new ManagedModelCapability
        {
            ModelId = model.Id.Trim(),
            Provider = model.Provider?.Trim() ?? string.Empty,
            SupportedLevels = levels,
            SupportsThinking = model.SupportsThinking,
            DefaultLevel = string.IsNullOrWhiteSpace(model.DefaultEffort)
                ? null
                : model.DefaultEffort.Trim().ToLowerInvariant(),
        };
    }

    public bool MatchesTarget(EngineExecutionKind kind, string? modelId, string? upstreamProviderId)
    {
        if (string.IsNullOrWhiteSpace(modelId) ||
            !string.Equals(ModelId, modelId.Trim(), StringComparison.Ordinal))
        {
            return false;
        }

        if (kind == EngineExecutionKind.OmpRpc && !string.IsNullOrWhiteSpace(upstreamProviderId))
        {
            if (!string.IsNullOrWhiteSpace(Provider) &&
                !string.Equals(Provider, upstreamProviderId.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>
/// Thread-safe runtime cache of managed model capability metadata, scoped by
/// backend kind and canonical executable path so capabilities from one CLI binary
/// or stale model never bleed into another binary or switched model.
/// </summary>
internal static class ManagedModelCapabilityCatalog
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, ScopeCache> Scopes = new(StringComparer.Ordinal);

    private sealed class ScopeCache
    {
        public Dictionary<string, ManagedModelCapability> ByExactKey { get; } = new(StringComparer.Ordinal);
        public List<ManagedModelCapability> AllEntries { get; } = [];
    }

    public static string NormalizeExecutableScope(string? executablePath)
    {
        var trimmed = (executablePath ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return string.Empty;
        }

        try
        {
            return Path.GetFullPath(trimmed).ToLowerInvariant();
        }
        catch
        {
            return trimmed.ToLowerInvariant();
        }
    }

    private static string BuildScopeKey(EngineExecutionKind kind, string? executablePath) =>
        $"{kind}|{NormalizeExecutableScope(executablePath)}";

    private static string BuildEntryKey(EngineExecutionKind kind, string? provider, string modelId) =>
        kind == EngineExecutionKind.OmpRpc
            ? $"{(provider ?? string.Empty).Trim().ToLowerInvariant()}\u001f{modelId.Trim()}"
            : modelId.Trim();

    public static void ReplaceScope(
        EngineExecutionKind kind,
        string? executablePath,
        IEnumerable<ManagedModelCapability> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var scopeKey = BuildScopeKey(kind, executablePath);
        var next = new ScopeCache();
        foreach (var entry in entries)
        {
            if (string.IsNullOrWhiteSpace(entry.ModelId))
            {
                continue;
            }

            var copy = new ManagedModelCapability(entry);
            var key = BuildEntryKey(kind, copy.Provider, copy.ModelId);
            next.ByExactKey[key] = copy;
            next.AllEntries.Add(copy);
        }

        lock (Gate)
        {
            Scopes[scopeKey] = next;
        }
    }

    public static ManagedModelCapability? TryGet(
        EngineExecutionKind kind,
        string? executablePath,
        string? upstreamProviderId,
        string? modelId)
    {
        if (string.IsNullOrWhiteSpace(modelId))
        {
            return null;
        }

        var trimmedModel = modelId.Trim();
        var scopeKey = BuildScopeKey(kind, executablePath);
        lock (Gate)
        {
            if (!Scopes.TryGetValue(scopeKey, out var scope))
            {
                return null;
            }

            if (kind == EngineExecutionKind.OmpRpc)
            {
                var trimmedProvider = upstreamProviderId?.Trim() ?? string.Empty;
                if (!string.IsNullOrEmpty(trimmedProvider))
                {
                    var key = BuildEntryKey(kind, trimmedProvider, trimmedModel);
                    return scope.ByExactKey.TryGetValue(key, out var exact) ? new ManagedModelCapability(exact) : null;
                }

                ManagedModelCapability? uniqueMatch = null;
                foreach (var entry in scope.AllEntries)
                {
                    if (!string.Equals(entry.ModelId, trimmedModel, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (uniqueMatch is not null)
                    {
                        return null;
                    }
                    uniqueMatch = entry;
                }

                return uniqueMatch is null ? null : new ManagedModelCapability(uniqueMatch);
            }

            return scope.ByExactKey.TryGetValue(trimmedModel, out var codex)
                ? new ManagedModelCapability(codex)
                : null;
        }
    }

    public static ManagedModelCapability? TryResolve(
        EngineExecutionKind kind,
        CliConnectionSettings? connection,
        string? requestedModelId = null)
    {
        var modelId = !string.IsNullOrWhiteSpace(requestedModelId)
            ? requestedModelId.Trim()
            : connection?.ModelId?.Trim();
        if (string.IsNullOrWhiteSpace(modelId))
        {
            return null;
        }

        var provider = connection?.UpstreamProviderId?.Trim();
        var live = TryGet(kind, connection?.ExecutablePath, provider, modelId);
        if (live is not null)
        {
            return live;
        }

        var saved = connection?.ModelCapability;
        if (saved is not null && saved.MatchesTarget(kind, modelId, provider))
        {
            return new ManagedModelCapability(saved);
        }

        return null;
    }

    public static ManagedModelCapability? ResolveForModelChange(
        EngineExecutionKind kind,
        CliConnectionSettings? connection,
        string targetModelId) =>
        TryResolve(kind, connection, targetModelId);

    public static void ClearForTests()
    {
        lock (Gate)
        {
            Scopes.Clear();
        }
    }
}
