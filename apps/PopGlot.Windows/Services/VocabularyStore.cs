using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Unicode;
using System.Threading.Channels;

namespace PopGlot.Windows.Services;

public sealed record VocabularyWord(
    Guid Id,
    DateTimeOffset CreatedAt,
    string Word,
    string Translation,
    string Phonetic,
    string Explanation,
    string SourceLanguage,
    string TargetLanguage,
    List<string> Tags);

/// <summary>Outcome of a wordbook mutation; a star that was not persisted is never reported as success.</summary>
internal enum VocabularySaveStatus
{
    Persisted,
    WriteFailed,
    EntryTooLarge,
    StoreFull,
    FileTooLarge,
    /// <summary>C02: the file on disk could not be safely read, so mutations are refused to protect it.</summary>
    StoreUnreadable,
}

/// <summary>C02: how the last load of the storage file ended.</summary>
internal enum VocabularyLoadState
{
    /// <summary>File read and parsed (or absent — a fresh store).</summary>
    Ok,
    /// <summary>File exceeds MaxFileBytes; never deserialized, never overwritten.</summary>
    TooLarge,
    /// <summary>File locked by another process; contents unknown, mutations blocked.</summary>
    Locked,
    /// <summary>Access denied; contents unknown, mutations blocked.</summary>
    NoAccess,
    /// <summary>Unparseable content; quarantined as .corrupt-*, store continues empty.</summary>
    Corrupt,
}

internal sealed record VocabularySaveResult(bool Persisted, bool Starred, VocabularySaveStatus Status)
{
    public static VocabularySaveResult Saved(bool starred) =>
        new(true, starred, VocabularySaveStatus.Persisted);

    /// <summary>One agreed wording for every star surface, naming the actual reason.</summary>
    public string DescribeFailureZh() => Status switch
    {
        VocabularySaveStatus.EntryTooLarge =>
            "未保存到本机：单条原文/译文最多 8000 字符，请缩短后重试。",
        VocabularySaveStatus.StoreFull =>
            "未保存到本机：生词本已达 10000 条上限，请先导出并清理。",
        VocabularySaveStatus.FileTooLarge =>
            "未保存到本机：生词本文件超过 32MiB 上限，请先导出并清理。",
        VocabularySaveStatus.StoreUnreadable =>
            "未保存到本机：生词本文件无法安全读取（超过 32MiB 上限或被其他程序占用），已进入只读保护，新收藏不会写入。请在本机数据目录中清理该文件后重试。",
        _ => "未保存到本机，请重试。",
    };
}

/// <summary>
/// Local persistent wordbook / vocabulary store for starred words and translations.
/// Supports Anki TSV export, CSV, and Markdown.
///
/// Star identity is word + language pair (case preserved: <c>Foo</c> and
/// <c>foo</c> stay distinct code identifiers). Mutations commit to disk first
/// and only then swap the in-memory snapshot, so a failed write never shows a
/// fake star; capacity and length limits reject explicitly instead of silently
/// dropping older entries.
/// </summary>
internal sealed class VocabularyStore : IVocabularyRepository
{
    internal const int MaxEntries = 10_000;
    internal const int MaxEntryCharacters = 8_000;
    internal const int MaxFileBytes = 32 * 1024 * 1024;
    internal static readonly TimeSpan DefaultPersistTimeout = TimeSpan.FromSeconds(5);

    // Resolve lazily; a cached path can escape an isolation root when the CLR
    // eagerly runs static field initializers before the test bootstrap.
    private static string DefaultStoragePath => StoragePaths.Vocabulary;

    private enum VocabOpKind
    {
        ToggleStar,
        TryTake,
        Remove,
        Clear,
        InsertMissing,
        RestoreWords,
        Flush,
    }

    private const int StatePending = 0;
    private const int StateExecuting = 1;
    private const int StateCompleted = 2;
    private const int StateCancelled = 3;
    private const int StateTimedOutDuringExecution = 4;

    private sealed record VocabOpOutcome(
        bool Succeeded,
        VocabularySaveResult? SaveResult = null,
        VocabularyWord? RemovedWord = null,
        IReadOnlyList<VocabularyWord>? ClearedWords = null,
        int InsertedCount = 0,
        IReadOnlyList<VocabularyWord>? RemainingItems = null);

    private sealed class VocabPersistRequest
    {
        public int State = StatePending;
        public required VocabOpKind Kind { get; init; }
        public string? Word { get; init; }
        public string? Translation { get; init; }
        public string? Phonetic { get; init; }
        public string? Explanation { get; init; }
        public string SourceLang { get; init; } = "auto";
        public string TargetLang { get; init; } = "zh-CN";
        public List<string>? Tags { get; init; }
        public Guid TargetId { get; init; }
        public IReadOnlyList<VocabularyWord>? Items { get; init; }
        public List<VocabularyWord>? RestoreSnapshot { get; init; }
        public TaskCompletionSource<VocabOpOutcome> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly string _storagePath;
    private readonly TimeSpan _persistTimeout;
    private readonly Func<string, byte[], bool>? _writeBytesOverride;
    private readonly Lock _gate = new();
    private List<VocabularyWord> _words = [];
    private List<VocabularyWord> _lastPersistedWords = [];

    private readonly Channel<VocabPersistRequest> _persistChannel = Channel.CreateUnbounded<VocabPersistRequest>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
    private readonly Task _writerTask;

    /// <summary>A08: strict UTF-8 — silently-decoded garbage is corruption.</summary>
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    // UTF-16 with an explicit BOM (Notepad "Unicode" / "Unicode big endian")
    // is a declared encoding, not garbage: decode it strictly in its own
    // encoding, exactly like ShellSettingsStore.Load does for settings.
    private static readonly UnicodeEncoding StrictUtf16Le = new(bigEndian: false, byteOrderMark: true, throwOnInvalidBytes: true);
    private static readonly UnicodeEncoding StrictUtf16Be = new(bigEndian: true, byteOrderMark: true, throwOnInvalidBytes: true);
    private static readonly JsonSerializerOptions WriteJsonOptions = new() { WriteIndented = true };
    private static readonly byte[] Utf8Bom = [0xEF, 0xBB, 0xBF];
    private static readonly byte[] Utf16LeBom = [0xFF, 0xFE];
    private static readonly byte[] Utf16BeBom = [0xFE, 0xFF];

    /// <summary>C02: how the last load ended; drives the read-only protection.</summary>
    public VocabularyLoadState LoadState { get; private set; } = VocabularyLoadState.Ok;

    /// <summary>
    /// P03: revision of the in-memory data, incremented at every successful
    /// mutation (star toggle / take / clear / insert-missing / restore /
    /// retry-load / rollback). Consumers converge on this number instead of
    /// rebuilding identical lists.
    /// </summary>
    public long Revision { get; private set; }

    /// <summary>
    /// A08: true when a corrupt file was copied aside AND the copy was
    /// verified byte-identical, so the original content is recoverable
    /// elsewhere even though the live file stays read-only.
    /// </summary>
    public bool QuarantinedSafely { get; private set; }

    /// <summary>
    /// True when the file holds (or may hold) data this process could not
    /// read — including corrupt files, whose default fate is read-only
    /// (A08). Mutations stay blocked so a later save can never replace the
    /// unreadable original with an empty or one-entry snapshot.
    /// </summary>
    private bool LoadBlocked =>
        LoadState is VocabularyLoadState.TooLarge or VocabularyLoadState.Locked
            or VocabularyLoadState.NoAccess or VocabularyLoadState.Corrupt;

    public VocabularyStore(string? customPath = null)
        : this(customPath, null, null)
    {
    }

    internal VocabularyStore(
        string? customPath,
        TimeSpan? persistTimeout,
        Func<string, byte[], bool>? writeBytesOverride = null)
    {
        _storagePath = customPath ?? DefaultStoragePath;
        _persistTimeout = persistTimeout ?? DefaultPersistTimeout;
        _writeBytesOverride = writeBytesOverride;
        Load();
        Revision = 1;
        _writerTask = Task.Run(ProcessPersistenceQueueAsync);
    }

    public string? LastPersistError { get; private set; }

    private async Task ProcessPersistenceQueueAsync()
    {
        var reader = _persistChannel.Reader;
        try
        {
            while (await reader.WaitToReadAsync().ConfigureAwait(false))
            {
                while (reader.TryRead(out var request))
                {
                    if (Interlocked.CompareExchange(ref request.State, StateExecuting, StatePending) != StatePending)
                    {
                        continue;
                    }

                    if (request.Kind == VocabOpKind.Flush)
                    {
                        Interlocked.Exchange(ref request.State, StateCompleted);
                        request.Completion.TrySetResult(new VocabOpOutcome(true));
                        continue;
                    }

                    try
                    {
                        ProcessSingleRequest(request);
                    }
                    catch (Exception exception)
                    {
                        // Guard per-request so an unexpected failure never kills
                        // the single-writer loop for subsequent mutations.
                        DiagnosticsLog.Log(exception, DiagnosticsLog.DiagnosticsStage.Vocabulary);
                        LastPersistError = exception.Message;
                        Interlocked.Exchange(ref request.State, StateCompleted);
                        request.Completion.TrySetResult(TimedOutOutcome(request));
                    }
                }
            }
        }
        catch
        {
        }
    }

    private void ProcessSingleRequest(VocabPersistRequest request)
    {
        var precheckOk = true;
        var needsDiskIo = false;
        List<VocabularyWord>? next = null;
        VocabOpOutcome? precheckOutcome = null;
        VocabOpOutcome successOutcome = new(false);
        VocabOpOutcome failedOutcome = TimedOutOutcome(request);
        bool toggleWillBeStarred = false;

        lock (_gate)
        {
            switch (request.Kind)
            {
                case VocabOpKind.ToggleStar:
                {
                    if (LoadBlocked)
                    {
                        precheckOk = false;
                        precheckOutcome = new VocabOpOutcome(
                            false,
                            SaveResult: new VocabularySaveResult(false, false, VocabularySaveStatus.StoreUnreadable));
                        break;
                    }

                    var trimmed = request.Word!;
                    var existing = _words.FirstOrDefault(
                        w => SameIdentity(w, trimmed, request.SourceLang, request.TargetLang));
                    if (existing is not null)
                    {
                        toggleWillBeStarred = false;
                        next = _words.Where(w => !ReferenceEquals(w, existing)).ToList();
                    }
                    else
                    {
                        toggleWillBeStarred = true;
                        if (trimmed.Length > MaxEntryCharacters ||
                            (request.Translation?.Length ?? 0) > MaxEntryCharacters)
                        {
                            precheckOk = false;
                            precheckOutcome = new VocabOpOutcome(
                                false,
                                SaveResult: new VocabularySaveResult(false, false, VocabularySaveStatus.EntryTooLarge));
                            break;
                        }
                        if (_words.Count >= MaxEntries)
                        {
                            // Never silently drop the oldest entry to make room.
                            precheckOk = false;
                            precheckOutcome = new VocabOpOutcome(
                                false,
                                SaveResult: new VocabularySaveResult(false, false, VocabularySaveStatus.StoreFull));
                            break;
                        }
                        next =
                        [
                            new VocabularyWord(
                                Guid.NewGuid(),
                                DateTimeOffset.UtcNow,
                                trimmed,
                                request.Translation?.Trim() ?? string.Empty,
                                request.Phonetic?.Trim() ?? string.Empty,
                                request.Explanation?.Trim() ?? string.Empty,
                                request.SourceLang,
                                request.TargetLang,
                                request.Tags ?? []),
                            .. _words,
                        ];
                    }

                    needsDiskIo = true;
                    successOutcome = new VocabOpOutcome(
                        true,
                        SaveResult: VocabularySaveResult.Saved(toggleWillBeStarred));
                    failedOutcome = new VocabOpOutcome(
                        false,
                        SaveResult: new VocabularySaveResult(false, !toggleWillBeStarred, VocabularySaveStatus.WriteFailed));
                    break;
                }
                case VocabOpKind.TryTake:
                {
                    if (LoadBlocked)
                    {
                        precheckOk = false;
                        precheckOutcome = new VocabOpOutcome(false);
                        break;
                    }
                    var hit = _words.FirstOrDefault(word => word.Id == request.TargetId);
                    if (hit is null)
                    {
                        precheckOk = false;
                        precheckOutcome = new VocabOpOutcome(false);
                        break;
                    }
                    next = _words.Where(word => word.Id != request.TargetId).ToList();
                    needsDiskIo = true;
                    successOutcome = new VocabOpOutcome(true, RemovedWord: hit);
                    failedOutcome = new VocabOpOutcome(false);
                    break;
                }
                case VocabOpKind.Remove:
                {
                    // C02: refuse to persist while the on-disk file is unreadable.
                    if (LoadBlocked)
                    {
                        precheckOk = false;
                        precheckOutcome = new VocabOpOutcome(false);
                        break;
                    }
                    if (_words.All(w => w.Id != request.TargetId))
                    {
                        needsDiskIo = false;
                        precheckOk = true;
                        precheckOutcome = new VocabOpOutcome(true);
                        break;
                    }
                    next = _words.Where(w => w.Id != request.TargetId).ToList();
                    needsDiskIo = true;
                    successOutcome = new VocabOpOutcome(true);
                    failedOutcome = new VocabOpOutcome(false);
                    break;
                }
                case VocabOpKind.Clear:
                {
                    // C02: clearing must never be the operation that destroys an
                    // unreadable file full of unknown entries.
                    if (LoadBlocked)
                    {
                        precheckOk = false;
                        precheckOutcome = new VocabOpOutcome(false, ClearedWords: []);
                        break;
                    }
                    if (_words.Count == 0)
                    {
                        needsDiskIo = false;
                        precheckOk = true;
                        precheckOutcome = new VocabOpOutcome(true, ClearedWords: []);
                        break;
                    }
                    var previous = _words;
                    next = [];
                    needsDiskIo = true;
                    successOutcome = new VocabOpOutcome(true, ClearedWords: previous);
                    failedOutcome = new VocabOpOutcome(false, ClearedWords: []);
                    break;
                }
                case VocabOpKind.InsertMissing:
                {
                    if (LoadBlocked)
                    {
                        precheckOk = false;
                        precheckOutcome = new VocabOpOutcome(false, InsertedCount: 0, RemainingItems: []);
                        break;
                    }

                    var ids = _words.Select(word => word.Id).ToHashSet();
                    var adding = new List<VocabularyWord>();
                    var deferred = new List<VocabularyWord>();
                    foreach (var item in request.Items!)
                    {
                        if (item is null || string.IsNullOrWhiteSpace(item.Word) || ids.Contains(item.Id))
                        {
                            continue;
                        }
                        if (item.Word.Length > MaxEntryCharacters ||
                            (item.Translation?.Length ?? 0) > MaxEntryCharacters)
                        {
                            deferred.Add(item);
                            continue;
                        }
                        if (_words.Count + adding.Count >= MaxEntries)
                        {
                            deferred.Add(item);
                            continue;
                        }
                        adding.Add(item);
                        ids.Add(item.Id);
                    }

                    if (adding.Count == 0)
                    {
                        needsDiskIo = false;
                        precheckOk = true;
                        precheckOutcome = new VocabOpOutcome(true, InsertedCount: 0, RemainingItems: deferred);
                        break;
                    }

                    next = adding.Concat(_words).ToList();
                    needsDiskIo = true;
                    successOutcome = new VocabOpOutcome(true, InsertedCount: adding.Count, RemainingItems: deferred);
                    failedOutcome = new VocabOpOutcome(false, InsertedCount: 0, RemainingItems: deferred);
                    break;
                }
                case VocabOpKind.RestoreWords:
                {
                    if (LoadBlocked)
                    {
                        precheckOk = false;
                        precheckOutcome = new VocabOpOutcome(false);
                        break;
                    }
                    next = request.RestoreSnapshot!;
                    needsDiskIo = true;
                    successOutcome = new VocabOpOutcome(true);
                    failedOutcome = new VocabOpOutcome(false);
                    break;
                }
            }
        }

        if (!precheckOk || !needsDiskIo)
        {
            Interlocked.Exchange(ref request.State, StateCompleted);
            request.Completion.TrySetResult(precheckOutcome ?? failedOutcome);
            return;
        }

        // Serialize directly to UTF-8 bytes off the UI thread and outside _gate.
        byte[] bytes;
        try
        {
            bytes = JsonSerializer.SerializeToUtf8Bytes(next!, WriteJsonOptions);
        }
        catch (Exception exception)
        {
            LastPersistError = exception.Message;
            Interlocked.Exchange(ref request.State, StateCompleted);
            request.Completion.TrySetResult(failedOutcome);
            return;
        }

        if (bytes.Length > MaxFileBytes)
        {
            Interlocked.Exchange(ref request.State, StateCompleted);
            var fileTooLargeOutcome = request.Kind == VocabOpKind.ToggleStar
                ? new VocabOpOutcome(
                    false,
                    SaveResult: new VocabularySaveResult(false, !toggleWillBeStarred, VocabularySaveStatus.FileTooLarge))
                : failedOutcome;
            request.Completion.TrySetResult(fileTooLargeOutcome);
            return;
        }

        var diskExistedBefore = File.Exists(_storagePath);
        var ok = WriteSnapshotToDisk(bytes);

        var prevState = Interlocked.CompareExchange(ref request.State, StateCompleted, StateExecuting);
        if (prevState == StateExecuting)
        {
            if (ok)
            {
                lock (_gate)
                {
                    _words = next!;
                    _lastPersistedWords = next!;
                    Revision++;
                    LastPersistError = null;
                }
                request.Completion.TrySetResult(successOutcome);
            }
            else
            {
                // Commit-on-success: _words was never mutated, so concurrent
                // readers never observe a fake star or rolled-back state.
                request.Completion.TrySetResult(failedOutcome);
            }
            return;
        }

        // Caller timed out while disk I/O was already in flight.
        if (ok)
        {
            List<VocabularyWord> rollbackSnapshot;
            lock (_gate)
            {
                rollbackSnapshot = _lastPersistedWords;
            }
            var compensated = false;
            try
            {
                if (rollbackSnapshot.Count == 0 && !diskExistedBefore && _writeBytesOverride is null)
                {
                    if (File.Exists(_storagePath))
                    {
                        File.Delete(_storagePath);
                    }
                    compensated = true;
                }
                else
                {
                    var rollbackBytes = JsonSerializer.SerializeToUtf8Bytes(rollbackSnapshot, WriteJsonOptions);
                    compensated = WriteSnapshotToDisk(rollbackBytes);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                LastPersistError = exception.Message;
                compensated = false;
            }

            if (!compensated)
            {
                // Disk could not be reverted; reconcile memory to the actual
                // on-disk snapshot so memory and disk never diverge.
                lock (_gate)
                {
                    _words = next!;
                    _lastPersistedWords = next!;
                    Revision++;
                    LastPersistError = null;
                }
            }
        }

        request.Completion.TrySetResult(failedOutcome);
    }

    private VocabOpOutcome TimedOutOutcome(VocabPersistRequest request) => request.Kind switch
    {
        VocabOpKind.ToggleStar => new VocabOpOutcome(
            false,
            SaveResult: new VocabularySaveResult(
                false,
                !string.IsNullOrWhiteSpace(request.Word) &&
                IsStarred(request.Word!, request.SourceLang, request.TargetLang),
                VocabularySaveStatus.WriteFailed)),
        VocabOpKind.Clear => new VocabOpOutcome(false, ClearedWords: []),
        VocabOpKind.InsertMissing => new VocabOpOutcome(false, InsertedCount: 0, RemainingItems: request.Items ?? []),
        _ => new VocabOpOutcome(false),
    };

    private async Task<VocabOpOutcome> ExecuteAsync(VocabPersistRequest request)
    {
        if (!_persistChannel.Writer.TryWrite(request))
        {
            return TimedOutOutcome(request);
        }

        try
        {
            return await request.Completion.Task.WaitAsync(_persistTimeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            var prev = Interlocked.CompareExchange(ref request.State, StateCancelled, StatePending);
            if (prev == StatePending)
            {
                lock (_gate)
                {
                    LastPersistError = "生词本写入超时，已取消排队写入。";
                }
                return TimedOutOutcome(request);
            }

            if (prev == StateExecuting)
            {
                var prevExec = Interlocked.CompareExchange(
                    ref request.State, StateTimedOutDuringExecution, StateExecuting);
                if (prevExec == StateExecuting)
                {
                    lock (_gate)
                    {
                        LastPersistError = "生词本写入超时，后台将保持内存与磁盘一致。";
                    }
                    return TimedOutOutcome(request);
                }
                if (prevExec == StateCompleted)
                {
                    return await request.Completion.Task.ConfigureAwait(false);
                }
            }
            else if (prev == StateCompleted)
            {
                return await request.Completion.Task.ConfigureAwait(false);
            }

            return TimedOutOutcome(request);
        }
    }

    private VocabOpOutcome ExecuteAndWait(VocabPersistRequest request)
    {
        if (!_persistChannel.Writer.TryWrite(request))
        {
            return TimedOutOutcome(request);
        }

        if (request.Completion.Task.Wait(_persistTimeout))
        {
            return request.Completion.Task.Result;
        }

        var prev = Interlocked.CompareExchange(ref request.State, StateCancelled, StatePending);
        if (prev == StatePending)
        {
            lock (_gate)
            {
                LastPersistError = "生词本写入超时，已取消排队写入。";
            }
            return TimedOutOutcome(request);
        }

        if (prev == StateExecuting)
        {
            var prevExec = Interlocked.CompareExchange(
                ref request.State, StateTimedOutDuringExecution, StateExecuting);
            if (prevExec == StateExecuting)
            {
                lock (_gate)
                {
                    LastPersistError = "生词本写入超时，后台将保持内存与磁盘一致。";
                }
                return TimedOutOutcome(request);
            }
            if (prevExec == StateCompleted)
            {
                return request.Completion.Task.GetAwaiter().GetResult();
            }
        }
        else if (prev == StateCompleted)
        {
            return request.Completion.Task.GetAwaiter().GetResult();
        }

        return TimedOutOutcome(request);
    }

    /// <summary>
    /// Blocks until all pending writes in the background persistence queue
    /// are committed to disk. Safe for testing and application exit.
    /// </summary>
    public void Flush(int timeoutMs = 5000)
    {
        var request = new VocabPersistRequest { Kind = VocabOpKind.Flush };
        if (_persistChannel.Writer.TryWrite(request))
        {
            request.Completion.Task.Wait(timeoutMs);
        }
    }

    internal string StoragePath => _storagePath;

    public IReadOnlyList<VocabularyWord> GetAll()
    {
        lock (_gate)
        {
            return _words.OrderByDescending(w => w.CreatedAt).ToList();
        }
    }

    public bool IsStarred(string word, string sourceLang = "auto", string targetLang = "zh-CN")
    {
        if (string.IsNullOrWhiteSpace(word)) return false;
        lock (_gate)
        {
            return _words.Any(w => SameIdentity(w, word.Trim(), sourceLang, targetLang));
        }
    }

    public VocabularySaveResult ToggleStar(
        string word,
        string translation,
        string phonetic = "",
        string explanation = "",
        string sourceLang = "auto",
        string targetLang = "zh-CN",
        List<string>? tags = null)
    {
        if (string.IsNullOrWhiteSpace(word))
        {
            return new VocabularySaveResult(false, false, VocabularySaveStatus.WriteFailed);
        }

        var outcome = ExecuteAndWait(new VocabPersistRequest
        {
            Kind = VocabOpKind.ToggleStar,
            Word = word.Trim(),
            Translation = translation,
            Phonetic = phonetic,
            Explanation = explanation,
            SourceLang = sourceLang,
            TargetLang = targetLang,
            Tags = tags,
        });
        return outcome.SaveResult ?? new VocabularySaveResult(false, false, VocabularySaveStatus.WriteFailed);
    }

    public async Task<VocabularySaveResult> ToggleStarAsync(
        string word,
        string translation,
        string phonetic = "",
        string explanation = "",
        string sourceLang = "auto",
        string targetLang = "zh-CN",
        List<string>? tags = null)
    {
        if (string.IsNullOrWhiteSpace(word))
        {
            return new VocabularySaveResult(false, false, VocabularySaveStatus.WriteFailed);
        }

        var outcome = await ExecuteAsync(new VocabPersistRequest
        {
            Kind = VocabOpKind.ToggleStar,
            Word = word.Trim(),
            Translation = translation,
            Phonetic = phonetic,
            Explanation = explanation,
            SourceLang = sourceLang,
            TargetLang = targetLang,
            Tags = tags,
        }).ConfigureAwait(false);
        return outcome.SaveResult ?? new VocabularySaveResult(false, false, VocabularySaveStatus.WriteFailed);
    }

    public bool TryTake(Guid id, out VocabularyWord? removed)
    {
        var outcome = ExecuteAndWait(new VocabPersistRequest
        {
            Kind = VocabOpKind.TryTake,
            TargetId = id,
        });
        removed = outcome.Succeeded ? outcome.RemovedWord : null;
        return outcome.Succeeded;
    }

    public bool Remove(Guid id)
    {
        var outcome = ExecuteAndWait(new VocabPersistRequest
        {
            Kind = VocabOpKind.Remove,
            TargetId = id,
        });
        return outcome.Succeeded;
    }

    public bool Clear() => TryClear(out _);

    public bool TryClear(out IReadOnlyList<VocabularyWord> removed)
    {
        var outcome = ExecuteAndWait(new VocabPersistRequest
        {
            Kind = VocabOpKind.Clear,
        });
        removed = outcome.Succeeded ? (outcome.ClearedWords ?? []) : [];
        return outcome.Succeeded;
    }

    /// <summary>
    /// Restores only ids that are not already in the wordbook. Existing rows
    /// are not replaced.
    /// </summary>
    public bool InsertMissing(IReadOnlyList<VocabularyWord> items, out int inserted)
        => InsertMissing(items, out inserted, out _);

    public bool InsertMissing(IReadOnlyList<VocabularyWord> items, out int inserted,
        out IReadOnlyList<VocabularyWord> remaining)
    {
        ArgumentNullException.ThrowIfNull(items);
        var outcome = ExecuteAndWait(new VocabPersistRequest
        {
            Kind = VocabOpKind.InsertMissing,
            Items = items,
        });
        inserted = outcome.Succeeded ? outcome.InsertedCount : 0;
        remaining = outcome.RemainingItems ?? [];
        return outcome.Succeeded;
    }

    /// <summary>
    /// Replaces the current wordbook entries with the supplied words,
    /// after checking entry limits and budgets. Queues persistence snapshot.
    /// Returns true when successfully committed to disk.
    /// </summary>
    public bool RestoreWords(IEnumerable<VocabularyWord> words)
    {
        ArgumentNullException.ThrowIfNull(words);
        var valid = new List<VocabularyWord>();
        foreach (var word in words)
        {
            if (word is null) continue;
            if (string.IsNullOrWhiteSpace(word.Word)) continue;
            if (word.Word.Length > MaxEntryCharacters || (word.Translation?.Length ?? 0) > MaxEntryCharacters) continue;
            valid.Add(word);
        }
        var capped = valid.Take(MaxEntries).ToList();

        var outcome = ExecuteAndWait(new VocabPersistRequest
        {
            Kind = VocabOpKind.RestoreWords,
            RestoreSnapshot = capped,
        });
        return outcome.Succeeded;
    }

    /// <summary>Word equality is case-sensitive (code identifiers); language tags compare loosely.</summary>
    private static bool SameIdentity(VocabularyWord entry, string word, string sourceLang, string targetLang) =>
        string.Equals(entry.Word, word, StringComparison.Ordinal) &&
        string.Equals(entry.SourceLanguage, sourceLang, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(entry.TargetLanguage, targetLang, StringComparison.OrdinalIgnoreCase);

    public string ExportToCsv()
    {
        var sb = new StringBuilder();
        sb.AppendLine("Id,CreatedAt,Word,Translation,Phonetic,Explanation,SourceLanguage,TargetLanguage,Tags");
        lock (_gate)
        {
            foreach (var w in _words)
            {
                var tags = string.Join(";", w.Tags);
                sb.AppendLine($"{w.Id},{w.CreatedAt:O},{CsvEscape(w.Word)},{CsvEscape(w.Translation)},{CsvEscape(w.Phonetic)},{CsvEscape(w.Explanation)},{CsvEscape(w.SourceLanguage)},{CsvEscape(w.TargetLanguage)},{CsvEscape(tags)}");
            }
        }
        return sb.ToString();
    }

    /// <summary>Exports to Anki TSV format (Front, Back, Phonetic, Explanation, Tags)</summary>
    public string ExportToAnkiTsv()
    {
        var sb = new StringBuilder();
        sb.AppendLine("#separator:tab");
        sb.AppendLine("#html:true");
        sb.AppendLine("#tags column:5");

        lock (_gate)
        {
            foreach (var w in _words)
            {
                var front = EscapeAnki(w.Word);
                var back = EscapeAnki(w.Translation);
                var phonetic = EscapeAnki(string.IsNullOrEmpty(w.Phonetic) ? "" : $"[{w.Phonetic}]");
                var note = EscapeAnki(w.Explanation);
                var tags = string.Join(" ", w.Tags.Select(t => t.Replace(" ", "_")));
                sb.AppendLine($"{front}\t{back}\t{phonetic}\t{note}\t{tags}");
            }
        }
        return sb.ToString();
    }

    /// <summary>Exports to readable Markdown table</summary>
    public string ExportToMarkdown()
    {
        var sb = new StringBuilder();
        sb.AppendLine("# PopGlot 生词本与收藏夹\n");
        sb.AppendLine("| 原文 | 译文 | 音标 | 解释 / 笔记 | 收藏时间 |");
        sb.AppendLine("| :--- | :--- | :--- | :--- | :--- |");

        lock (_gate)
        {
            foreach (var w in _words)
            {
                var word = w.Word.Replace("|", "\\|").Replace("\n", " ");
                var trans = w.Translation.Replace("|", "\\|").Replace("\n", " ");
                var phon = string.IsNullOrEmpty(w.Phonetic) ? "-" : $"[{w.Phonetic}]";
                var exp = string.IsNullOrEmpty(w.Explanation) ? "-" : w.Explanation.Replace("|", "\\|").Replace("\n", " ");
                var time = w.CreatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
                sb.AppendLine($"| **{word}** | {trans} | {phon} | {exp} | {time} |");
            }
        }
        return sb.ToString();
    }

    /// <summary>
    /// CSV quoting plus spreadsheet-formula protection: a field whose first
    /// meaningful character (skipping leading controls/spaces) is =, +, - or @
    /// gains a leading apostrophe, the standard Excel neutralizer. Default
    /// exports are safe; a raw mode would have to be a deliberate opt-in.
    /// </summary>
    private static string CsvEscape(string? value)
    {
        var text = value ?? string.Empty;
        // The neutralizer goes INSIDE the quoted field: Excel treats a
        // leading apostrophe as text-marker, and quoting stays structurally
        // correct (an apostrophe outside the quotes would shift the columns).
        var safe = IsFormulaPrefixed(text) ? "'" + text : text;
        return $"\"{safe.Replace("\"", "\"\"")}\"";
    }

    private static bool IsFormulaPrefixed(string text)
    {
        foreach (var ch in text)
        {
            if (char.IsControl(ch) || ch == ' ')
            {
                continue;
            }
            return ch is '=' or '+' or '-' or '@';
        }
        return false;
    }

    /// <summary>Anki headers declare #html:true, so HTML-significant characters must be escaped.</summary>
    private static string EscapeAnki(string text) =>
        text.Replace("&", "&amp;")
            .Replace("<", "&lt;")
            .Replace(">", "&gt;")
            .Replace("\t", " ")
            .Replace("\n", "<br>")
            .Replace("\"", "&quot;");

    private void Load()
    {
        var (state, quarantinedSafely, words) = LoadSnapshotFromDisk(_storagePath);
        LoadState = state;
        QuarantinedSafely = quarantinedSafely;
        if (state == VocabularyLoadState.Ok)
        {
            _words = words;
            _lastPersistedWords = words;
        }
    }

    /// <summary>
    /// Side-effect-free disk loader shared by startup <see cref="Load"/> and
    /// <see cref="RetryLoad"/> so retrying never allocates a throwaway
    /// <see cref="VocabularyStore"/> instance or leaks a background writer task.
    /// </summary>
    private static (VocabularyLoadState State, bool QuarantinedSafely, List<VocabularyWord> Words)
        LoadSnapshotFromDisk(string storagePath)
    {
        try
        {
            if (!File.Exists(storagePath))
            {
                return (VocabularyLoadState.Ok, false, []);
            }
            // A08: ONE handle, cumulatively bounded — a stat-then-read race
            // (file growing between check and read) can no longer pull an
            // unbounded payload into memory, and strict UTF-8 decoding means
            // silently-decoded garbage counts as corruption.
            var payload = ReadBounded(storagePath, MaxFileBytes);
            if (payload is null)
            {
                return (VocabularyLoadState.TooLarge, false, []);
            }
            var words = ParseStorageBytes(payload);
            return (VocabularyLoadState.Ok, false, words);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // The file could not be READ, but it may still hold valid data
            // (locked by a sync client, permission denied). Mutations are
            // blocked so the unreadable original is never overwritten.
            var state = exception is IOException
                ? VocabularyLoadState.Locked
                : VocabularyLoadState.NoAccess;
            return (state, false, []);
        }
        catch (Exception exception)
        {
            DiagnosticsLog.Log(exception, DiagnosticsLog.DiagnosticsStage.Vocabulary);
            // A08: corrupt content defaults to read-only. The original is
            // quarantined and the copy VERIFIED before anything may treat
            // the store as empty-and-writable again (via RetryLoad plus an
            // explicit user choice to start fresh).
            return (VocabularyLoadState.Corrupt, TryQuarantine(storagePath), []);
        }
    }

    /// <summary>
    /// Single-pass UTF-8 deserialization directly from raw bytes (avoiding an
    /// intermediate UTF-16 string copy and full JsonDocument DOM allocation on
    /// large wordbooks). UTF-8 BOM is stripped before strict UTF-8 validation;
    /// UTF-16 LE/BE BOMs are strictly decoded in their declared encoding so odd
    /// byte counts or unpaired surrogates still fail closed as corruption.
    /// </summary>
    private static List<VocabularyWord> ParseStorageBytes(byte[] payload)
    {
        var span = payload.AsSpan();
        if (span.StartsWith(Utf8Bom))
        {
            var utf8Span = span[Utf8Bom.Length..];
            if (!Utf8.IsValid(utf8Span))
            {
                throw new DecoderFallbackException("Invalid UTF-8 bytes in vocabulary store.");
            }
            return ParseUtf8Json(utf8Span);
        }
        if (span.StartsWith(Utf16LeBom))
        {
            var decoded = StrictUtf16Le.GetString(span[Utf16LeBom.Length..]);
            return ParseUtf8Json(StrictUtf8.GetBytes(decoded));
        }
        if (span.StartsWith(Utf16BeBom))
        {
            var decoded = StrictUtf16Be.GetString(span[Utf16BeBom.Length..]);
            return ParseUtf8Json(StrictUtf8.GetBytes(decoded));
        }
        if (!Utf8.IsValid(span))
        {
            throw new DecoderFallbackException("Invalid UTF-8 bytes in vocabulary store.");
        }
        return ParseUtf8Json(span);
    }

    private static List<VocabularyWord> ParseUtf8Json(ReadOnlySpan<byte> utf8Json)
    {
        var reader = new Utf8JsonReader(utf8Json);
        if (!reader.Read())
        {
            throw new JsonException("Vocabulary payload is empty.");
        }
        List<VocabularyWord>? items = reader.TokenType switch
        {
            JsonTokenType.StartArray => JsonSerializer.Deserialize<List<VocabularyWord>>(utf8Json),
            // Older builds persisted the first starred entry as one JSON
            // object. That is valid user data, not corruption. The next
            // real mutation will migrate it atomically to the array format.
            JsonTokenType.StartObject =>
                JsonSerializer.Deserialize<VocabularyWord>(utf8Json) is { } legacy
                    ? [legacy]
                    : null,
            _ => throw new JsonException("Vocabulary root must be an array or a legacy word object."),
        };
        if (items is null)
        {
            throw new JsonException("Vocabulary payload could not be deserialized.");
        }
        // A JSON array may contain null entries; they are not data.
        return items.Where(item => item is not null).ToList();
    }

    /// <summary>
    /// A08: a single-handle read with a hard cumulative cap. Returns null
    /// when the file exceeds the cap — before or during the read — so the
    /// payload can never exceed the budget.
    /// </summary>
    private static byte[]? ReadBounded(string path, long cap)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > cap)
        {
            return null;
        }
        var payload = new byte[stream.Length];
        var total = 0;
        int read;
        while (total < payload.Length &&
               (read = stream.Read(payload, total, (int)Math.Min(payload.Length - total, 64 * 1024))) > 0)
        {
            total += read;
            if (total > cap)
            {
                return null;
            }
        }
        if (total < payload.Length)
        {
            Array.Resize(ref payload, total);
        }
        return payload;
    }

    /// <summary>
    /// A08: copies the unreadable file aside and verifies the copy byte for
    /// byte (hash) before claiming the content is preserved anywhere.
    /// </summary>
    /// <remarks>
    /// Why backups used to pile up: every start quarantined the same corrupt
    /// bytes again. One verified copy is enough for one unchanged payload, so
    /// an existing <c>.corrupt-*</c> file with the same SHA-256 is reused
    /// instead of writing another. The copy target is also made unique per
    /// call: two DIFFERENT corrupt payloads landing in the same millisecond
    /// used to overwrite each other (File.Copy overwrite), losing one of them.
    /// </remarks>
    private static bool TryQuarantine(string storagePath)
    {
        try
        {
            if (!File.Exists(storagePath))
            {
                return false;
            }
            byte[] originalHash;
            using (var original = File.OpenRead(storagePath))
            {
                originalHash = SHA256.HashData(original);
            }

            var directory = Path.GetDirectoryName(storagePath) ?? ".";
            var prefix = Path.GetFileName(storagePath) + ".corrupt-";
            var identical = FindIdenticalQuarantine(directory, prefix, originalHash);
            if (identical is not null)
            {
                // Already preserved byte-for-byte by an earlier run.
                return true;
            }

            var corruptPath = NextFreeQuarantinePath(storagePath);
            File.Copy(storagePath, corruptPath, overwrite: false);
            byte[] backupHash;
            using (var backup = File.OpenRead(corruptPath))
            {
                backupHash = SHA256.HashData(backup);
            }
            return originalHash.AsSpan().SequenceEqual(backupHash);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>An existing <paramref name="prefix"/>* file whose bytes hash to <paramref name="hash"/>, or null.</summary>
    private static string? FindIdenticalQuarantine(string directory, string prefix, ReadOnlySpan<byte> hash)
    {
        foreach (var existing in Directory.EnumerateFiles(directory, prefix + "*"))
        {
            try
            {
                using var candidate = File.OpenRead(existing);
                if (SHA256.HashData(candidate).AsSpan().SequenceEqual(hash))
                {
                    return existing;
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // An unreadable old copy is not evidence; create a new one.
            }
        }
        return null;
    }

    /// <summary><c>{file}.corrupt-{utc yyyyMMddHHmmssfff}</c>, with a -N suffix if that exact name is taken.</summary>
    private static string NextFreeQuarantinePath(string storagePath)
    {
        var basePath = $"{storagePath}.corrupt-{DateTimeOffset.UtcNow:yyyyMMddHHmmssfff}";
        var path = basePath;
        for (var suffix = 2; File.Exists(path); suffix++)
        {
            path = $"{basePath}-{suffix}";
        }
        return path;
    }

    /// <summary>
    /// A08/V04: re-runs the read-only disk load and commits the snapshot ONLY
    /// when it reads healthy, clearing the read-only state without spawning a
    /// throwaway store instance or background writer task. A failed retry
    /// changes nothing on disk, keeps the previously valid in-memory snapshot
    /// and the failure reason visible — it never blanks the content the user
    /// is looking at.
    /// </summary>
    public bool RetryLoad()
    {
        Flush();
        lock (_gate)
        {
            var (state, quarantinedSafely, loadedWords) = LoadSnapshotFromDisk(_storagePath);
            if (state == VocabularyLoadState.Ok)
            {
                LoadState = VocabularyLoadState.Ok;
                QuarantinedSafely = false;
                _words = loadedWords;
                _lastPersistedWords = _words;
                Revision++;
                return true;
            }
            // V04: keep the previous valid snapshot; only the state metadata
            // follows the fresh read so the UI shows the current reason.
            LoadState = state;
            QuarantinedSafely = quarantinedSafely;
            return false;
        }
    }

    /// <summary>
    /// Writes the snapshot atomically (temp file → flush → replace) on the background single-writer task.
    /// </summary>
    private bool WriteSnapshotToDisk(byte[] bytes)
    {
        try
        {
            if (_writeBytesOverride is not null)
            {
                var ok = _writeBytesOverride(_storagePath, bytes);
                LastPersistError = ok ? null : "生词本写入被测试钩子拒绝。";
                return ok;
            }

            var bakPath = _storagePath + ".bak";
            if (File.Exists(_storagePath))
            {
                File.Copy(_storagePath, bakPath, overwrite: true);
            }
            AtomicFileWriter.WriteBytes(_storagePath, bytes);
            LastPersistError = null;
            return true;
        }
        catch (Exception exception)
        {
            LastPersistError = exception.Message;
            return false;
        }
    }
}
