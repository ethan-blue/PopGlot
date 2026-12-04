namespace PopGlot.Windows.Services;

/// <summary>
/// Which reading of the current source the result pane is showing.
/// Translation already carries its own explanation. A summary is a second
/// reading of the same source and must not erase the translation.
/// </summary>
internal enum ReadingMode
{
    Translation,
    Summary,
}

/// <summary>
/// Immutable identity of a summary (or text task) request.
/// Distinguishes not just source text, but target language, engine, model and configuration version.
/// </summary>
internal sealed record SummaryRequestIdentity(
    string Source,
    string SourceLanguage,
    string TargetLanguage,
    TextTaskKind TaskKind,
    string? EngineProfileId,
    string? ModelName,
    int ConfigVersion,
    string? PromptTemplateId = null,
    ulong? PromptTemplateRevision = null,
    // 生成参数改变输出本身：思考程度/输出上限不同即视为不同请求，缓存不得复用。
    string ReasoningLevel = "auto",
    uint ContextTokens = 0,
    uint OutputTokens = 0);

/// <summary>
/// Snapshot tying a request identity to a specific UI generation.
/// </summary>
internal sealed record SummaryRequestSnapshot(
    SummaryRequestIdentity Identity,
    long Generation,
    PromptAnchorSnapshot? PreferenceAnchor = null);

/// <summary>
/// Status lines for the summary reading. A summary is its own request:
/// it must not sound like it replaced the translation.
/// </summary>
internal static class ReadingRequestCopy
{
    public const string NeedSource = "请先输入原文";

    public const string Preparing = "整理中…";

    public const string SummaryReadyHint = "要点";

    public const string SummaryCancelled = "已取消要点";

    public const string Cached = "上次要点";

    public static string Finished(ulong elapsedMs) =>
        TranslationElapsedText.ForMilliseconds(elapsedMs);
}

/// <summary>
/// Remembers the translation and, separately, a summary of one source.
/// Switching readings never throws the other one away.
/// </summary>
internal sealed class ReadingModeState
{
    public const int DefaultMaxCachedSummaries = 16;
    public const long DefaultMaxCachedBytes = 512 * 1024;

    private readonly int _maxCachedEntries;
    private readonly long _maxCachedBytes;
    private long _totalCachedBytes;

    public ReadingModeState()
        : this(DefaultMaxCachedSummaries, DefaultMaxCachedBytes)
    {
    }

    internal ReadingModeState(int maxCachedEntries, long maxCachedBytes)
    {
        _maxCachedEntries = Math.Max(1, maxCachedEntries);
        _maxCachedBytes = Math.Max(1024, maxCachedBytes);
    }

    public ReadingMode Mode { get; private set; } = ReadingMode.Translation;

    public string TranslationText { get; private set; } = string.Empty;

    public string TranslationNote { get; private set; } = string.Empty;

    public string SummaryText { get; private set; } = string.Empty;

    public string SummaryNote { get; private set; } = string.Empty;

    public SummaryRequestIdentity? CurrentSummaryIdentity { get; private set; }

    internal int CachedSummaryCount => _summaryCache.Count;

    internal long CachedSummaryBytes => _totalCachedBytes;

    internal sealed record CachedSummary(
        string Text,
        string Note,
        ulong ElapsedMs,
        string EngineLabel);

    private sealed record CacheEntry(
        SummaryRequestIdentity Identity,
        CachedSummary Summary,
        long EstimatedBytes);

    private readonly Dictionary<SummaryRequestIdentity, LinkedListNode<CacheEntry>> _summaryCache = new();
    private readonly LinkedList<CacheEntry> _lruList = new();

    public void CaptureTranslation(string? text, string? note)
    {
        TranslationText = text ?? string.Empty;
        TranslationNote = note ?? string.Empty;
    }

    public void ShowTranslation() => Mode = ReadingMode.Translation;

    public bool HasSummary(SummaryRequestIdentity identity)
    {
        if (!_summaryCache.TryGetValue(identity, out var node))
        {
            return false;
        }
        TouchNode(node);
        return node.Value.Summary.Text.Length > 0;
    }

    public bool HasSummary(string source) =>
        CurrentSummaryIdentity is not null &&
        string.Equals(CurrentSummaryIdentity.Source, source, StringComparison.Ordinal) &&
        SummaryText.Length > 0;

    public bool TryGetSummary(SummaryRequestIdentity identity, out CachedSummary summary)
    {
        if (_summaryCache.TryGetValue(identity, out var node))
        {
            TouchNode(node);
            summary = node.Value.Summary;
            return true;
        }
        summary = null!;
        return false;
    }

    public bool ShowSummary(SummaryRequestIdentity identity)
    {
        if (_summaryCache.TryGetValue(identity, out var node))
        {
            TouchNode(node);
            var item = node.Value.Summary;
            CurrentSummaryIdentity = identity;
            SummaryText = item.Text;
            SummaryNote = item.Note;
            Mode = ReadingMode.Summary;
            return true;
        }
        return false;
    }

    public void RememberSummary(
        SummaryRequestIdentity identity,
        string? text,
        string? note,
        bool show = true,
        ulong elapsedMs = 0,
        string? engineLabel = null)
    {
        var safeText = text ?? string.Empty;
        var safeNote = note ?? string.Empty;
        var summary = new CachedSummary(
            safeText,
            safeNote,
            elapsedMs,
            engineLabel ?? string.Empty);

        if (_summaryCache.TryGetValue(identity, out var existing))
        {
            _summaryCache.Remove(identity);
            _lruList.Remove(existing);
            _totalCachedBytes -= existing.Value.EstimatedBytes;
        }

        var entryBytes = EstimateBytes(identity, summary);
        if (entryBytes <= _maxCachedBytes)
        {
            EvictForBudget(entryBytes);
            var entry = new CacheEntry(identity, summary, entryBytes);
            var node = _lruList.AddLast(entry);
            _summaryCache[identity] = node;
            _totalCachedBytes += entryBytes;
        }
        else
        {
            // Keep cache strictly within its byte budget by not pinning entries
            // larger than the entire budget once the active display clears.
            EvictToLimit(_maxCachedEntries - 1, 0);
        }

        if (show || CurrentSummaryIdentity is null || CurrentSummaryIdentity.Equals(identity))
        {
            CurrentSummaryIdentity = identity;
            SummaryText = safeText;
            SummaryNote = safeNote;
        }
        if (show)
        {
            Mode = ReadingMode.Summary;
        }
    }

    public void RememberSummary(string source, string? text, string? note, bool show = true)
    {
        var identity = new SummaryRequestIdentity(source, string.Empty, string.Empty, TextTaskKind.Summarize, null, null, 0);
        RememberSummary(identity, text, note, show);
    }

    public void ClearSummaryDisplay()
    {
        CurrentSummaryIdentity = null;
        SummaryText = string.Empty;
        SummaryNote = string.Empty;
        Mode = ReadingMode.Translation;
    }

    private void TouchNode(LinkedListNode<CacheEntry> node)
    {
        if (!ReferenceEquals(_lruList.Last, node))
        {
            _lruList.Remove(node);
            _lruList.AddLast(node);
        }
    }

    private void EvictForBudget(long incomingBytes) =>
        EvictToLimit(_maxCachedEntries - 1, _maxCachedBytes - incomingBytes);

    private void EvictToLimit(int maxEntriesAllowed, long maxBytesAllowed)
    {
        while (_lruList.First is { } oldest &&
               (_summaryCache.Count > maxEntriesAllowed || _totalCachedBytes > maxBytesAllowed))
        {
            _lruList.RemoveFirst();
            _summaryCache.Remove(oldest.Value.Identity);
            _totalCachedBytes -= oldest.Value.EstimatedBytes;
        }
        if (_totalCachedBytes < 0)
        {
            _totalCachedBytes = 0;
        }
    }

    private static long EstimateBytes(SummaryRequestIdentity identity, CachedSummary summary)
    {
        long chars = (identity.Source?.Length ?? 0)
            + (identity.SourceLanguage?.Length ?? 0)
            + (identity.TargetLanguage?.Length ?? 0)
            + (identity.EngineProfileId?.Length ?? 0)
            + (identity.ModelName?.Length ?? 0)
            + (identity.PromptTemplateId?.Length ?? 0)
            + summary.Text.Length
            + summary.Note.Length
            + summary.EngineLabel.Length;
        return Math.Max(64L, chars * sizeof(char));
    }
}
