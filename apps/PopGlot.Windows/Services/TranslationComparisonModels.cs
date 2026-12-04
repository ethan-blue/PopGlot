using System.Text.Json.Serialization;

namespace PopGlot.Windows.Services;

[JsonConverter(typeof(JsonStringEnumConverter))]
internal enum ComparisonEngineKind
{
    Profile = 0,
    FreeProvider = 1,
    CustomApi = 2,
}

internal enum ComparisonSlotStage
{
    Waiting = 0,
    Streaming = 1,
    Completed = 2,
    Partial = 3,
    Failed = 4,
    Blocked = 5,
    Cancelled = 6,
    Standby = 7,
}

internal sealed record ComparisonEngineRef(
    ComparisonEngineKind Kind,
    string Id,
    bool AutoExpand = true)
{
    internal string CanonicalKey => Kind == ComparisonEngineKind.FreeProvider
        ? $"{Kind}:{Id.Trim().ToLowerInvariant()}"
        : $"{Kind}:{Id.Trim()}";

    internal static bool IsSupportedFreeProvider(FreeEngineProvider provider) =>
        provider is FreeEngineProvider.Auto
            or FreeEngineProvider.Google
            or FreeEngineProvider.Bing

            or FreeEngineProvider.MyMemory
            or FreeEngineProvider.Yandex
            or FreeEngineProvider.Tencent
            or FreeEngineProvider.Volcengine;

    internal static ComparisonEngineRef? TryNormalize(
        ComparisonEngineKind kind,
        string? rawId,
        bool autoExpand = true)
    {
        if (!Enum.IsDefined(kind) || string.IsNullOrWhiteSpace(rawId))
        {
            return null;
        }

        var trimmed = rawId.Trim();
        switch (kind)
        {
            case ComparisonEngineKind.FreeProvider:
                if (!Enum.TryParse<FreeEngineProvider>(trimmed, ignoreCase: true, out var provider) ||
                    !IsSupportedFreeProvider(provider))
                {
                    return null;
                }
                return new ComparisonEngineRef(ComparisonEngineKind.FreeProvider, provider.ToString(), autoExpand);

            case ComparisonEngineKind.Profile:
            case ComparisonEngineKind.CustomApi:
                return new ComparisonEngineRef(kind, trimmed, autoExpand);

            default:
                return null;
        }
    }

    internal ComparisonEngineRef? Normalize() => TryNormalize(Kind, Id, AutoExpand);

    internal static ComparisonEngineRef ForProfile(string profileId, bool autoExpand = true) =>
        new(ComparisonEngineKind.Profile, profileId.Trim(), autoExpand);

    internal static ComparisonEngineRef ForFreeProvider(FreeEngineProvider provider, bool autoExpand = true)
    {
        if (!IsSupportedFreeProvider(provider))
        {
            throw new ArgumentOutOfRangeException(nameof(provider), provider, "Unsupported free engine for comparison.");
        }
        return new(ComparisonEngineKind.FreeProvider, provider.ToString(), autoExpand);
    }

    internal static ComparisonEngineRef ForCustomApi(string customApiId, bool autoExpand = true) =>
        new(ComparisonEngineKind.CustomApi, customApiId.Trim(), autoExpand);
}

internal sealed record ComparisonSettings(
    bool Enabled = false,
    IReadOnlyList<ComparisonEngineRef>? Engines = null)
{
    public const int MinActiveEngines = 2;
    public const int MaxEngines = 6;

    public static ComparisonSettings Empty { get; } = new(false, []);

    [JsonIgnore]
    public bool IsComparisonActive => Normalize().IsActiveNormalized;

    [JsonIgnore]
    private bool IsActiveNormalized => Enabled && (Engines?.Count ?? 0) >= MinActiveEngines;

    public ComparisonSettings Normalize()
    {
        var list = NormalizeList(Engines);
        var enabled = Enabled && list.Count >= MinActiveEngines;
        return new ComparisonSettings(enabled, list);
    }

    public ComparisonSettings PruneUnavailable(Func<ComparisonEngineRef, bool> isAvailable)
    {
        ArgumentNullException.ThrowIfNull(isAvailable);
        var normalized = Normalize();
        var filtered = (normalized.Engines ?? []).Where(isAvailable).ToList();
        return new ComparisonSettings(normalized.Enabled, filtered).Normalize();
    }

    public static ComparisonSettings NormalizeOrEmpty(ComparisonSettings? value) =>
        value is null ? Empty : value.Normalize();

    /// <summary>
    /// Normalizes comparison settings for persistence, collapsing empty disabled configs to null
    /// so record equality against <see cref="ShellSettings.Default"/> remains consistent.
    /// </summary>
    public static ComparisonSettings? NormalizeForPersistence(ComparisonSettings? value)
    {
        var normalized = NormalizeOrEmpty(value);
        return normalized.Enabled || (normalized.Engines?.Count ?? 0) > 0
            ? normalized
            : null;
    }

    private static IReadOnlyList<ComparisonEngineRef> NormalizeList(IEnumerable<ComparisonEngineRef>? raw)
    {
        if (raw is null)
        {
            return [];
        }

        var result = new List<ComparisonEngineRef>(MaxEngines);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var candidate in raw)
        {
            if (candidate is null)
            {
                continue;
            }
            var normalized = candidate.Normalize();
            if (normalized is null)
            {
                continue;
            }
            if (seen.Add(normalized.CanonicalKey))
            {
                result.Add(normalized);
                if (result.Count >= MaxEngines)
                {
                    break;
                }
            }
        }
        return result;
    }
}

internal sealed record ComparisonRouteSnapshot(
    int Index,
    ComparisonEngineRef Reference,
    string DisplayName,
    string FullName,
    string ShortDetail,
    bool IsMissing,
    bool IsDisabled,
    bool SupportsSummary,
    ProviderProfile? Profile = null,
    string? CredentialTarget = null,
    FreeEngineProvider? FreeProvider = null,
    CustomTranslationApiOptions? CustomApi = null,
    TranslationError? BlockError = null,
    bool OutboundPossible = false)
{
    public bool CanExecute => BlockError is null && !IsMissing && !IsDisabled;
}

internal sealed record ComparisonSlotUpdate(
    long Epoch,
    int SlotIndex,
    long AttemptId,
    ComparisonEngineRef Reference,
    ComparisonSlotStage Stage,
    TranslationStreamUpdate? StreamUpdate = null,
    TranslationSession? TerminalSession = null);

internal sealed record ComparisonBatchResult(
    long Epoch,
    string SourceText,
    string SourceLanguage,
    string TargetLanguage,
    TranslationInputSource InputSource,
    ulong OcrElapsedMs,
    IReadOnlyList<ComparisonRouteSnapshot> Routes,
    IReadOnlyList<TranslationSession?> SlotSessions,
    bool HistoryCommitted);
