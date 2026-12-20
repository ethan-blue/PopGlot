using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using PopGlot.Windows.Services;

namespace PopGlot.Windows;

internal sealed record TranslationHistoryEntry(
    Guid Id,
    DateTimeOffset CreatedAt,
    string SourceKind,
    string Source,
    string Translation,
    string Explanation,
    IReadOnlyList<string> ProtectedTerms,
    string SourceLanguage = "auto",
    string TargetLanguage = "zh-CN",
    // Identity-only prompt template provenance (id/name/revision, never the
    // instruction body). Optional with defaults so existing constructors and
    // snapshots written before these fields existed keep round-tripping.
    string? PromptTemplateId = null,
    string? PromptTemplateName = null,
    ulong? PromptTemplateRevision = null,
    string? EngineName = null);

internal enum HistoryAddResult
{
    Stored,
    Disabled,
    SkippedSensitiveOrLarge,
    Failed,
}

internal enum HistoryLoadState
{
    Ok,
    Locked,
    NoAccess,
    TooLarge,
    Corrupt,
}

internal sealed partial class HistoryStore : IHistoryRepository
{
    private const int MaxEntries = 200;
    private const int MaxSourceCharacters = 4_000;
    private const int MaxTranslationCharacters = 8_000;
    private const int MaxFileBytes = 4 * 1024 * 1024;
    private static readonly TimeSpan MaxAge = TimeSpan.FromDays(90);
    internal static readonly TimeSpan DefaultPersistTimeout = TimeSpan.FromSeconds(5);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private enum PersistOpKind
    {
        Add,
        Remove,
        Clear,
        InsertMissing,
        Restore,
        Flush,
    }

    private const int StatePending = 0;
    private const int StateExecuting = 1;
    private const int StateCompleted = 2;
    private const int StateCancelled = 3;
    private const int StateTimedOutDuringExecution = 4;

    private sealed record PersistOpOutcome(
        bool Succeeded,
        HistoryAddResult AddResult = HistoryAddResult.Failed,
        TranslationHistoryEntry? RemovedEntry = null,
        IReadOnlyList<TranslationHistoryEntry>? ClearedEntries = null,
        int InsertedCount = 0,
        IReadOnlyList<TranslationHistoryEntry>? RemainingItems = null);

    private sealed class HistoryPersistRequest
    {
        public int State = StatePending;
        public required PersistOpKind Kind { get; init; }
        public TranslationHistoryEntry? AddEntry { get; init; }
        public Guid RemoveId { get; init; }
        public IReadOnlyList<TranslationHistoryEntry>? Items { get; init; }
        public List<TranslationHistoryEntry>? RestoreSnapshot { get; init; }
        public TaskCompletionSource<PersistOpOutcome> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    // Snapshot bytes are plain UTF-8 with no BOM so the file is byte-stable
    // across writers and parsers never see a stray EF BB BF prefix.
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly byte[] Utf8Bom = [0xEF, 0xBB, 0xBF];

    private readonly string _path;
    private readonly TimeSpan _persistTimeout;
    private readonly Func<string, byte[], bool>? _writeBytesOverride;
    private readonly Func<string, bool>? _deleteFileOverride;
    private readonly Lock _gate = new();
    private List<TranslationHistoryEntry> _entries = [];
    private List<TranslationHistoryEntry> _lastPersistedEntries = [];
    private readonly Channel<HistoryPersistRequest> _persistChannel = Channel.CreateUnbounded<HistoryPersistRequest>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
    private readonly Task _writerTask;

    /// <summary>
    /// Path of the most recent corrupt/oversized backup created by a load, if
    /// any. Surfaced so the library can tell the user their data was
    /// quarantined instead of silently replaced.
    /// </summary>
    internal string? LastQuarantinePath { get; private set; }

    /// <summary>How the last disk load ended; Locked/NoAccess block overwriting unknown disk history.</summary>
    internal HistoryLoadState LoadState { get; private set; } = HistoryLoadState.Ok;

    internal string? LastPersistError { get; private set; }

    private bool LoadBlockedByAccess =>
        LoadState is HistoryLoadState.Locked or HistoryLoadState.NoAccess;

    /// <summary>
    /// P03: revision of the in-memory data, incremented at every successful
    /// mutation (add / remove / clear / insert-missing / rollback). Consumers
    /// converge on this number instead of rebuilding identical lists; equal
    /// counts with different content can never masquerade as "unchanged".
    /// </summary>
    public long Revision { get; private set; }

    public HistoryStore(string? path = null)
        : this(path, null, null, null)
    {
    }

    internal HistoryStore(
        string? path,
        TimeSpan? persistTimeout,
        Func<string, byte[], bool>? writeBytesOverride = null,
        Func<string, bool>? deleteFileOverride = null)
    {
        _path = path ?? StoragePaths.History;
        _persistTimeout = persistTimeout ?? DefaultPersistTimeout;
        _writeBytesOverride = writeBytesOverride;
        _deleteFileOverride = deleteFileOverride;
        lock (_gate)
        {
            var (state, loaded) = LoadUnlocked();
            LoadState = state;
            _entries = loaded.ToList();
            _lastPersistedEntries = _entries;
            Revision = 1;
        }
        _writerTask = Task.Run(ProcessPersistenceQueueAsync);
    }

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

                    if (request.Kind == PersistOpKind.Flush)
                    {
                        Interlocked.Exchange(ref request.State, StateCompleted);
                        request.Completion.TrySetResult(new PersistOpOutcome(true));
                        continue;
                    }

                    ProcessSingleRequest(request);
                }
            }
        }
        catch
        {
        }
    }

    private void ProcessSingleRequest(HistoryPersistRequest request)
    {
        var precheckOk = true;
        var needsDiskIo = false;
        var isDelete = false;
        string? json = null;
        List<TranslationHistoryEntry>? next = null;
        PersistOpOutcome? precheckOutcome = null;
        PersistOpOutcome successOutcome = new(false);
        PersistOpOutcome failedOutcome = TimedOutOutcome(request.Kind, request.Items);

        lock (_gate)
        {
            try
            {
                switch (request.Kind)
                {
                    case PersistOpKind.Add:
                    {
                        if (!TryReloadPendingUnlocked())
                        {
                            LastPersistError = "历史记录文件当前被占用或无法读取，暂无法保存新记录。";
                            precheckOk = false;
                            precheckOutcome = new PersistOpOutcome(false, HistoryAddResult.Failed);
                            break;
                        }
                        var entry = request.AddEntry!;
                        var cutoff = DateTimeOffset.UtcNow - MaxAge;
                        var existing = _entries
                            .Where(item => item.CreatedAt >= cutoff
                                && !(item.Source == entry.Source && item.SourceLanguage == entry.SourceLanguage
                                    && item.TargetLanguage == entry.TargetLanguage))
                            .Take(MaxEntries - 1);
                        next = new List<TranslationHistoryEntry> { entry };
                        next.AddRange(existing);
                        json = JsonSerializer.Serialize(next, JsonOptions);
                        if (Encoding.UTF8.GetByteCount(json) > MaxFileBytes)
                        {
                            precheckOk = false;
                            precheckOutcome = new PersistOpOutcome(false, HistoryAddResult.Failed);
                            break;
                        }
                        needsDiskIo = true;
                        successOutcome = new PersistOpOutcome(true, HistoryAddResult.Stored);
                        failedOutcome = new PersistOpOutcome(false, HistoryAddResult.Failed);
                        break;
                    }
                    case PersistOpKind.Remove:
                    {
                        if (!TryReloadPendingUnlocked())
                        {
                            precheckOk = false;
                            precheckOutcome = new PersistOpOutcome(false);
                            break;
                        }
                        var hit = _entries.FirstOrDefault(entry => entry.Id == request.RemoveId);
                        if (hit is null)
                        {
                            precheckOk = false;
                            precheckOutcome = new PersistOpOutcome(false);
                            break;
                        }
                        next = _entries.Where(entry => entry.Id != request.RemoveId).ToList();
                        json = JsonSerializer.Serialize(next, JsonOptions);
                        needsDiskIo = true;
                        successOutcome = new PersistOpOutcome(true, RemovedEntry: hit);
                        failedOutcome = new PersistOpOutcome(false);
                        break;
                    }
                    case PersistOpKind.Clear:
                    {
                        if (!TryReloadPendingUnlocked())
                        {
                            precheckOk = false;
                            precheckOutcome = new PersistOpOutcome(false, ClearedEntries: []);
                            break;
                        }
                        if (_entries.Count == 0)
                        {
                            needsDiskIo = false;
                            precheckOk = true;
                            precheckOutcome = new PersistOpOutcome(true, ClearedEntries: []);
                            break;
                        }
                        var previous = _entries;
                        next = [];
                        isDelete = true;
                        needsDiskIo = true;
                        successOutcome = new PersistOpOutcome(true, ClearedEntries: previous);
                        failedOutcome = new PersistOpOutcome(false, ClearedEntries: []);
                        break;
                    }
                    case PersistOpKind.InsertMissing:
                    {
                        var items = request.Items!;
                        if (!TryReloadPendingUnlocked())
                        {
                            precheckOk = false;
                            precheckOutcome = new PersistOpOutcome(false, InsertedCount: 0, RemainingItems: items);
                            break;
                        }
                        var ids = _entries.Select(entry => entry.Id).ToHashSet();
                        var adding = new List<TranslationHistoryEntry>();
                        var deferred = new List<TranslationHistoryEntry>();
                        foreach (var item in items)
                        {
                            if (item is null || ids.Contains(item.Id))
                            {
                                continue;
                            }
                            if (!CanPersist(item) || _entries.Count + adding.Count >= MaxEntries)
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
                            precheckOutcome = new PersistOpOutcome(true, InsertedCount: 0, RemainingItems: deferred);
                            break;
                        }
                        next = _entries.Concat(adding).OrderByDescending(entry => entry.CreatedAt).ToList();
                        json = JsonSerializer.Serialize(next, JsonOptions);
                        if (Encoding.UTF8.GetByteCount(json) > MaxFileBytes)
                        {
                            var notPresent = items.Where(item => !_entries.Any(entry => entry.Id == item.Id)).ToArray();
                            precheckOk = false;
                            precheckOutcome = new PersistOpOutcome(false, InsertedCount: 0, RemainingItems: notPresent);
                            break;
                        }
                        needsDiskIo = true;
                        successOutcome = new PersistOpOutcome(true, InsertedCount: adding.Count, RemainingItems: deferred);
                        failedOutcome = new PersistOpOutcome(false, InsertedCount: 0, RemainingItems: items);
                        break;
                    }
                    case PersistOpKind.Restore:
                    {
                        next = request.RestoreSnapshot!;
                        json = JsonSerializer.Serialize(next, JsonOptions);
                        if (Encoding.UTF8.GetByteCount(json) > MaxFileBytes)
                        {
                            precheckOk = false;
                            precheckOutcome = new PersistOpOutcome(false);
                            break;
                        }
                        needsDiskIo = true;
                        successOutcome = new PersistOpOutcome(true);
                        failedOutcome = new PersistOpOutcome(false);
                        break;
                    }
                }
            }
            catch (Exception exception)
            {
                LastPersistError = exception.Message;
                precheckOk = false;
                precheckOutcome = failedOutcome;
            }
        }

        if (!precheckOk || !needsDiskIo)
        {
            Interlocked.Exchange(ref request.State, StateCompleted);
            request.Completion.TrySetResult(precheckOutcome ?? failedOutcome);
            return;
        }

        var diskExistedBefore = File.Exists(_path);
        var ok = false;
        try
        {
            ok = isDelete ? DeleteDiskFile() : WriteSnapshotToDisk(json!);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            LastPersistError = exception.Message;
            ok = false;
        }

        var prevState = Interlocked.CompareExchange(ref request.State, StateCompleted, StateExecuting);
        if (prevState == StateExecuting)
        {
            if (ok)
            {
                lock (_gate)
                {
                    _entries = next!;
                    _lastPersistedEntries = next!;
                    Revision++;
                    LoadState = HistoryLoadState.Ok;
                    LastPersistError = null;
                }
                request.Completion.TrySetResult(successOutcome);
            }
            else
            {
                request.Completion.TrySetResult(failedOutcome);
            }
            return;
        }

        // Caller timed out while disk I/O was already in flight.
        if (ok)
        {
            List<TranslationHistoryEntry> rollbackSnapshot;
            lock (_gate)
            {
                rollbackSnapshot = _lastPersistedEntries;
            }
            var compensated = false;
            try
            {
                if (rollbackSnapshot.Count == 0 && !diskExistedBefore && !isDelete)
                {
                    compensated = DeleteDiskFile();
                }
                else
                {
                    var rollbackJson = JsonSerializer.Serialize(rollbackSnapshot, JsonOptions);
                    compensated = WriteSnapshotToDisk(rollbackJson);
                }
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
                LastPersistError = exception.Message;
                compensated = false;
            }

            if (!compensated)
            {
                // Disk could not be reverted to rollbackSnapshot; reconcile memory
                // to the actual on-disk snapshot so memory and disk never diverge.
                lock (_gate)
                {
                    _entries = next!;
                    _lastPersistedEntries = next!;
                    Revision++;
                    LoadState = HistoryLoadState.Ok;
                    LastPersistError = null;
                }
            }
        }

        request.Completion.TrySetResult(failedOutcome);
    }

    private static PersistOpOutcome TimedOutOutcome(
        PersistOpKind kind,
        IReadOnlyList<TranslationHistoryEntry>? items) => kind switch
    {
        PersistOpKind.Add => new PersistOpOutcome(false, HistoryAddResult.Failed),
        PersistOpKind.Clear => new PersistOpOutcome(false, ClearedEntries: []),
        PersistOpKind.InsertMissing => new PersistOpOutcome(false, InsertedCount: 0, RemainingItems: items ?? []),
        _ => new PersistOpOutcome(false),
    };

    private PersistOpOutcome ExecuteAndWait(HistoryPersistRequest request)
    {
        if (!_persistChannel.Writer.TryWrite(request))
        {
            return TimedOutOutcome(request.Kind, request.Items);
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
                LastPersistError = "历史记录写入超时，已取消排队写入。";
            }
            return TimedOutOutcome(request.Kind, request.Items);
        }

        if (prev == StateExecuting)
        {
            var prevExec = Interlocked.CompareExchange(
                ref request.State, StateTimedOutDuringExecution, StateExecuting);
            if (prevExec == StateExecuting)
            {
                lock (_gate)
                {
                    LastPersistError = "历史记录写入超时，后台将保持内存与磁盘一致。";
                }
                return TimedOutOutcome(request.Kind, request.Items);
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

        return TimedOutOutcome(request.Kind, request.Items);
    }

    private bool DeleteDiskFile()
    {
        try
        {
            if (_deleteFileOverride is not null)
            {
                if (!_deleteFileOverride(_path))
                {
                    return false;
                }
                LastPersistError = null;
                return true;
            }

            if (File.Exists(_path))
            {
                File.Delete(_path);
            }

            LastPersistError = null;
            return true;
        }
        catch (IOException exception)
        {
            LastPersistError = exception.Message;
            return false;
        }
        catch (UnauthorizedAccessException exception)
        {
            LastPersistError = exception.Message;
            return false;
        }
    }

    private bool WriteSnapshotToDisk(string json)
    {
        try
        {
            var payload = Utf8NoBom.GetBytes(json);
            if (_writeBytesOverride is not null)
            {
                if (!_writeBytesOverride(_path, payload))
                {
                    return false;
                }
                LastPersistError = null;
                return true;
            }

            AtomicFileWriter.WriteBytes(_path, payload);
            LastPersistError = null;
            return true;
        }
        catch (IOException exception)
        {
            LastPersistError = exception.Message;
            return false;
        }
        catch (UnauthorizedAccessException exception)
        {
            LastPersistError = exception.Message;
            return false;
        }
    }

    /// <summary>
    /// Blocks until all pending writes in the background persistence queue
    /// are committed to disk. Safe for testing and application exit.
    /// </summary>
    public void Flush(int timeoutMs = 5000)
    {
        var request = new HistoryPersistRequest { Kind = PersistOpKind.Flush };
        if (_persistChannel.Writer.TryWrite(request))
        {
            request.Completion.Task.Wait(timeoutMs);
        }
    }

    public IReadOnlyList<TranslationHistoryEntry> Load()
    {
        lock (_gate)
        {
            TryReloadPendingUnlocked();
            return _entries.ToList();
        }
    }

    /// <summary>Returns the most recent history entries up to count.</summary>
    public IReadOnlyList<TranslationHistoryEntry> GetRecent(int count = 10)
    {
        lock (_gate)
        {
            TryReloadPendingUnlocked();
            return _entries.Take(count).ToList();
        }
    }

    /// <summary>Searches recent history entries for source or translation containing query.</summary>
    public IReadOnlyList<TranslationHistoryEntry> Search(string query, int maxResults = 5)
    {
        if (string.IsNullOrWhiteSpace(query)) return [];
        var q = query.Trim();
        lock (_gate)
        {
            TryReloadPendingUnlocked();
            return _entries
                .Where(e => e.Source.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                            e.Translation.Contains(q, StringComparison.OrdinalIgnoreCase))
                .Take(maxResults)
                .ToList();
        }
    }

    private bool TryReloadPendingUnlocked()
    {
        if (!LoadBlockedByAccess)
        {
            return true;
        }

        var (state, loaded) = LoadUnlocked();
        LoadState = state;
        if (state == HistoryLoadState.Ok)
        {
            _entries = loaded.ToList();
            _lastPersistedEntries = _entries;
            Revision++;
            return true;
        }
        if (state is HistoryLoadState.Corrupt or HistoryLoadState.TooLarge)
        {
            _entries = [];
            _lastPersistedEntries = [];
            Revision++;
            return true;
        }
        return false;
    }

    private (HistoryLoadState State, IReadOnlyList<TranslationHistoryEntry> Entries) LoadUnlocked()
    {
        try
        {
            if (!File.Exists(_path))
            {
                return (HistoryLoadState.Ok, []);
            }
            var payload = ReadBounded(_path, MaxFileBytes);
            if (payload is null)
            {
                // Oversized is treated as unreadable, but the bytes are the
                // user's history: quarantine before a later save replaces them.
                QuarantineUnlocked();
                return (HistoryLoadState.TooLarge, []);
            }
            var offset = payload.AsSpan().StartsWith(Utf8Bom) ? Utf8Bom.Length : 0;
            var json = StrictUtf8.GetString(payload, offset, payload.Length - offset);
            var entries = JsonSerializer.Deserialize<List<TranslationHistoryEntry>>(json, JsonOptions) ?? [];
            var cutoff = DateTimeOffset.UtcNow - MaxAge;
            var normalized = entries
                .Where(entry => entry is not null && CanPersist(entry))
                .Where(entry => entry.CreatedAt >= cutoff)
                .OrderByDescending(entry => entry.CreatedAt)
                .Take(MaxEntries)
                .Select(entry => entry with
                {
                    Explanation = entry.Explanation ?? string.Empty,
                    ProtectedTerms = entry.ProtectedTerms ?? [],
                })
                .ToArray();
            return (HistoryLoadState.Ok, normalized);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // Transient lock or access denial: never quarantine or overwrite unknown history.
            return (exception is IOException ? HistoryLoadState.Locked : HistoryLoadState.NoAccess, []);
        }
        catch (Exception exception) when (
            exception is JsonException or DecoderFallbackException)
        {
            // Corrupt file preservation: back it up so the next save cannot
            // destroy the only copy of the user's history.
            QuarantineUnlocked();
            return (HistoryLoadState.Corrupt, []);
        }
    }

    private static byte[]? ReadBounded(string path, int cap)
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
               (read = stream.Read(payload, total, Math.Min(payload.Length - total, 64 * 1024))) > 0)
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

    private void QuarantineUnlocked()
    {
        try
        {
            if (File.Exists(_path))
            {
                byte[] originalHash;
                using (var original = File.OpenRead(_path))
                {
                    originalHash = SHA256.HashData(original);
                }

                // Wave 1B storage hardening: one verified copy is enough for one
                // unchanged payload. Every HistoryStore constructed over the
                // same corrupt bytes (app start + each retry/reload) used to
                // write another identical .corrupt-* file; reuse the existing
                // one when its bytes match, and point the UI at it.
                var directory = Path.GetDirectoryName(_path) ?? ".";
                var prefix = Path.GetFileName(_path) + ".corrupt-";
                var identical = FindIdenticalQuarantine(directory, prefix, originalHash);
                if (identical is not null)
                {
                    LastQuarantinePath = identical;
                    return;
                }

                // Unique target: two different payloads in the same millisecond
                // must never overwrite each other (the old overwrite:true did).
                var basePath = $"{_path}.corrupt-{DateTimeOffset.UtcNow:yyyyMMddHHmmssfff}";
                var quarantinePath = basePath;
                for (var suffix = 2; File.Exists(quarantinePath); suffix++)
                {
                    quarantinePath = $"{basePath}-{suffix}";
                }
                File.Copy(_path, quarantinePath, overwrite: false);
                LastQuarantinePath = quarantinePath;
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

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

    public HistoryAddResult TryAdd(TranslationHistoryEntry entry, bool enabled)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (!enabled)
        {
            return HistoryAddResult.Disabled;
        }
        if (!CanPersist(entry))
        {
            return HistoryAddResult.SkippedSensitiveOrLarge;
        }

        var outcome = ExecuteAndWait(new HistoryPersistRequest
        {
            Kind = PersistOpKind.Add,
            AddEntry = entry,
        });
        return outcome.AddResult;
    }

    public bool Remove(Guid id) => TryRemove(id, out _);

    /// <summary>
    /// Removes one entry and waits for the disk write. On failure the in-memory
    /// list is restored and <paramref name="removed"/> is null.
    /// </summary>
    public bool TryRemove(Guid id, out TranslationHistoryEntry? removed)
    {
        var outcome = ExecuteAndWait(new HistoryPersistRequest
        {
            Kind = PersistOpKind.Remove,
            RemoveId = id,
        });
        removed = outcome.Succeeded ? outcome.RemovedEntry : null;
        return outcome.Succeeded;
    }

    internal string FilePath => _path;

    public bool Clear() => TryClear(out _);

    /// <summary>
    /// Clears history and waits for the file delete. A failed delete restores
    /// the previous entries and does not report them as removed.
    /// </summary>
    public bool TryClear(out IReadOnlyList<TranslationHistoryEntry> removed)
    {
        var outcome = ExecuteAndWait(new HistoryPersistRequest
        {
            Kind = PersistOpKind.Clear,
        });
        removed = outcome.Succeeded ? (outcome.ClearedEntries ?? []) : [];
        return outcome.Succeeded;
    }

    /// <summary>
    /// Puts back entries whose ids are absent. Rows already present, including
    /// ones added or edited after the delete, are left as they are.
    /// </summary>
    public bool InsertMissing(IReadOnlyList<TranslationHistoryEntry> items, out int inserted)
        => InsertMissing(items, out inserted, out _);

    public bool InsertMissing(
        IReadOnlyList<TranslationHistoryEntry> items,
        out int inserted,
        out IReadOnlyList<TranslationHistoryEntry> remaining)
    {
        ArgumentNullException.ThrowIfNull(items);
        var outcome = ExecuteAndWait(new HistoryPersistRequest
        {
            Kind = PersistOpKind.InsertMissing,
            Items = items,
        });
        inserted = outcome.InsertedCount;
        remaining = outcome.RemainingItems ?? [];
        return outcome.Succeeded;
    }

    /// <summary>
    /// Replaces all history entries with the provided valid entries.
    /// Filters expired, sensitive or oversized entries, and writes snapshot to disk.
    /// </summary>
    public bool RestoreEntries(IEnumerable<TranslationHistoryEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var cutoff = DateTimeOffset.UtcNow - MaxAge;
        var valid = new List<TranslationHistoryEntry>();
        foreach (var entry in entries)
        {
            if (entry is null || entry.CreatedAt < cutoff)
            {
                continue;
            }
            if (!CanPersist(entry))
            {
                continue;
            }
            valid.Add(entry);
        }
        var next = valid
            .OrderByDescending(e => e.CreatedAt)
            .Take(MaxEntries)
            .ToList();

        var outcome = ExecuteAndWait(new HistoryPersistRequest
        {
            Kind = PersistOpKind.Restore,
            RestoreSnapshot = next,
        });
        return outcome.Succeeded;
    }

    public string ExportToCsv()
    {
        var sb = new StringBuilder();
        sb.AppendLine("Id,CreatedAt,SourceKind,SourceLanguage,TargetLanguage,Source,Translation,Explanation");
        lock (_gate)
        {
            TryReloadPendingUnlocked();
            foreach (var e in _entries)
            {
                sb.AppendLine($"{e.Id},{e.CreatedAt:O},{CsvEscape(e.SourceKind)},{CsvEscape(e.SourceLanguage)},{CsvEscape(e.TargetLanguage)},{CsvEscape(e.Source)},{CsvEscape(e.Translation)},{CsvEscape(e.Explanation)}");
            }
        }
        return sb.ToString();
    }

    public string ExportToMarkdown()
    {
        var sb = new StringBuilder();
        sb.AppendLine("# PopGlot 翻译历史记录\n");
        sb.AppendLine("| 时间 | 方式 | 语言对 | 原文 | 译文 |");
        sb.AppendLine("| :--- | :--- | :--- | :--- | :--- |");
        lock (_gate)
        {
            TryReloadPendingUnlocked();
            foreach (var e in _entries)
            {
                var time = e.CreatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
                var pair = $"{e.SourceLanguage} → {e.TargetLanguage}";
                var src = e.Source.Replace("|", "\\|").Replace("\n", " ");
                var tr = e.Translation.Replace("|", "\\|").Replace("\n", " ");
                sb.AppendLine($"| {time} | {e.SourceKind} | {pair} | {src} | {tr} |");
            }
        }
        return sb.ToString();
    }

    private static string CsvEscape(string? value)
    {
        var text = value ?? string.Empty;
        // Same spreadsheet-formula contract as the vocabulary export: a field
        // starting with =,+,-,@ (after leading controls/spaces) gains an
        // in-quote apostrophe so Excel never executes it as a formula.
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

    internal static bool CanPersist(TranslationHistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.Source is null || entry.Translation is null ||
            entry.Source.Length > MaxSourceCharacters ||
            entry.Translation.Length > MaxTranslationCharacters)
        {
            return false;
        }
        var sensitive = SensitiveContentRegex();
        if (sensitive.IsMatch(entry.Source) || sensitive.IsMatch(entry.Translation) ||
            (entry.Explanation is not null && sensitive.IsMatch(entry.Explanation)))
        {
            return false;
        }
        if (entry.ProtectedTerms is not null)
        {
            foreach (var term in entry.ProtectedTerms)
            {
                if (term is null || sensitive.IsMatch(term))
                {
                    return false;
                }
            }
        }
        return true;
    }

    [GeneratedRegex(
        @"(?i)(-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----|(?<![A-Za-z0-9_])[""']?(?:password|passwd|api[_-]?key|apikey|access[_-]?token|refresh[_-]?token|id[_-]?token|auth[_-]?token|session[_-]?token|client[_-]?secret|private[_-]?key|secret|token|authorization)[""']?\s*[:=]\s*[""']?[^\s,;}\""'\]]+|\bBearer\s+[A-Za-z0-9._\-]{8,}|(?:https?|socks5h?)://[^\s:/@]+:[^\s/@]+@[^\s/]+|[?&](?:key|api_key|apikey|token|access_token|refresh_token|sig|signature|secret)=[^&\s""']+|\bsk-[a-z0-9_-]{12,}|\bAIza[a-z0-9_-]{16,}|\bgh[pousr]_[a-zA-Z0-9]{16,}|\bgithub_pat_[a-zA-Z0-9_]{20,}|\bxox[baprs]-[a-zA-Z0-9\-]{10,})",
        RegexOptions.CultureInvariant)]
    private static partial Regex SensitiveContentRegex();
}
