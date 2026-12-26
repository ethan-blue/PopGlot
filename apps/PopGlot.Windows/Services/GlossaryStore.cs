using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace PopGlot.Windows.Services;

internal sealed record GlossaryEntry(
    string SourceTerm,
    string TargetTerm,
    bool KeepOriginal = false,
    bool Enabled = true);

internal static class GlossaryStore
{
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private static string? _cachedPath;
    private static DateTime _cachedLastWriteUtc;
    private static long _cachedLength = long.MinValue;
    private static IReadOnlyList<GlossaryEntry>? _cachedEntries;
    private static int _revision;

    // ---- Watcher-assisted dirty flag (Wave 1B) ----------------------------
    // Every UI render of the library page and every translation prompt asks
    // for the glossary; the previous stat-per-call (File.Exists + FileInfo →
    // two syscalls each) was the only remaining filesystem traffic on that
    // path. A FileSystemWatcher on the config directory now marks the cached
    // snapshot dirty when glossary.json changes, so a clean Load returns the
    // in-memory list with ZERO syscalls. The stat check runs only when the
    // flag is dirty, the watcher could not be created, or the path moved
    // (root override swap in tests) — exactly the cases where the stat was
    // doing real work. Watcher errors also mark dirty: a lost notification
    // costs one re-read, never a stale glossary.
    private static volatile bool _dirty = true;
    private static FileSystemWatcher? _watcher;
    private static string? _watcherPath;
    private static string? _watcherDirectory;

    /// <summary>How many times the watcher (or a save) marked the snapshot dirty (test/diagnostic seam).</summary>
    internal static int DirtyMarkCount => Volatile.Read(ref _dirtyMarkCount);

    private static int _dirtyMarkCount;

    internal static int Revision => Volatile.Read(ref _revision);

    /// <summary>Path of the most recent corrupt glossary.json backup, if any.</summary>
    internal static string? LastQuarantinePath { get; private set; }

    internal static string FilePath => Path.Combine(StoragePaths.CoreConfigDirectory, "glossary.json");

    internal static void InvalidateCacheForTests()
    {
        lock (Gate)
        {
            _cachedPath = null;
            _cachedLastWriteUtc = default;
            _cachedLength = long.MinValue;
            _cachedEntries = null;
            LastQuarantinePath = null;
            DisposeWatcherUnlocked();
            MarkDirty();
            Interlocked.Increment(ref _revision);
        }
    }

    private static void MarkDirty()
    {
        // Under Gate for the same reason as ShellSettingsStore.MarkHotPathDirty:
        // ReadEntries clears the flag under Gate; an unlocked set from a
        // watcher thread could land mid-read and be wiped by that reset.
        // Serialised, a delete/rename mark can never be lost.
        lock (Gate)
        {
            Interlocked.Increment(ref _dirtyMarkCount);
            _dirty = true;
        }
    }

    /// <summary>
    /// Arms (or re-arms) the watcher for <paramref name="path"/>. Returns
    /// true when a watcher is live for exactly that path. Callers hold Gate.
    /// </summary>
    private static bool EnsureWatcherUnlocked(string path)
    {
        if (_watcher is not null &&
            string.Equals(_watcherPath, path, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        DisposeWatcherUnlocked();
        try
        {
            var directory = Path.GetDirectoryName(path);
            if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
            {
                return false;
            }
            var watcher = new FileSystemWatcher(directory, Path.GetFileName(path))
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.CreationTime,
                IncludeSubdirectories = false,
            };
            watcher.Changed += static (_, _) => MarkDirty();
            watcher.Created += static (_, _) => MarkDirty();
            watcher.Deleted += static (_, _) => MarkDirty();
            watcher.Renamed += static (_, _) => MarkDirty();
            watcher.Error += static (_, _) => MarkDirty();
            watcher.EnableRaisingEvents = true;
            _watcher = watcher;
            _watcherDirectory = directory;
            _watcherPath = path;
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // No watcher possible: fall back to the stat check on every call.
            _watcher = null;
            _watcherPath = null;
            _watcherDirectory = null;
            return false;
        }
    }

    private static void DisposeWatcherUnlocked()
    {
        if (_watcher is null)
        {
            return;
        }
        try
        {
            _watcher.EnableRaisingEvents = false;
            _watcher.Dispose();
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException)
        {
        }
        finally
        {
            _watcher = null;
            _watcherPath = null;
            _watcherDirectory = null;
        }
    }

    // ---- /Watcher-assisted dirty flag -------------------------------------

    public static IReadOnlyList<GlossaryEntry> Load() => ReadEntries(strict: false);

    /// <summary>
    /// <paramref name="strict"/> selects both error handling (throw vs. return
    /// empty) and freshness policy: strict reads are the mutation path
    /// (Save/Upsert/Remove) and always verify the on-disk identity with one
    /// stat before anything is written, so a file edited outside this process
    /// is never clobbered from a stale snapshot. Non-strict reads (the UI
    /// render / prompt hot path) trust the watcher-assisted snapshot.
    /// </summary>
    internal static IReadOnlyList<GlossaryEntry> ReadEntries(bool strict, bool recoverCorrupt = false)
    {
        lock (Gate)
        {
            var path = FilePath;
            var samePath = _cachedEntries is not null &&
                string.Equals(_cachedPath, path, StringComparison.OrdinalIgnoreCase);

            // Zero-syscall fast path: unchanged file under a live watcher.
            // (The missing-file case caches Length == -1 and is served here too.)
            if (!strict && !_dirty && samePath && _watcher is not null &&
                string.Equals(_watcherPath, path, StringComparison.OrdinalIgnoreCase))
            {
                return _cachedEntries!;
            }

            if (!File.Exists(path))
            {
                if (samePath && _cachedLength == -1)
                {
                    // Already cached as missing; just re-arm and go clean.
                    if (EnsureWatcherUnlocked(path))
                    {
                        _dirty = false;
                    }
                    return _cachedEntries!;
                }

                _cachedPath = path;
                _cachedLastWriteUtc = default;
                _cachedLength = -1;
                _cachedEntries = Array.Empty<GlossaryEntry>();
                EnsureWatcherUnlocked(path);
                _dirty = false;
                Interlocked.Increment(ref _revision);
                return _cachedEntries;
            }

            try
            {
                var info = new FileInfo(path);
                var lastWriteUtc = info.LastWriteTimeUtc;
                var length = info.Length;
                if (samePath &&
                    _cachedLastWriteUtc == lastWriteUtc &&
                    _cachedLength == length)
                {
                    // Stat says unchanged: the dirty flag came from our own
                    // Save's echo, a re-armed watcher, or a watcher-less
                    // fallback. Re-arm and go clean.
                    if (EnsureWatcherUnlocked(path))
                    {
                        _dirty = false;
                    }
                    return _cachedEntries!;
                }

                var json = File.ReadAllText(path);
                var items = JsonSerializer.Deserialize<List<GlossaryEntry>>(json, JsonOptions);
                var normalized = NormalizeEntries(items).AsReadOnly();
                _cachedPath = path;
                _cachedLastWriteUtc = lastWriteUtc;
                _cachedLength = length;
                _cachedEntries = normalized;
                EnsureWatcherUnlocked(path);
                _dirty = false;
                Interlocked.Increment(ref _revision);
                return normalized;
            }
            catch (JsonException)
            {
                QuarantineCorruptFileLocked(path);
                if (!strict || recoverCorrupt)
                {
                    return [];
                }
                throw;
            }
            catch (Exception ex) when (!strict && (ex is IOException or UnauthorizedAccessException))
            {
                return [];
            }
        }
    }

    private static void QuarantineCorruptFileLocked(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return;
            }
            byte[] originalHash;
            using (var original = File.OpenRead(path))
            {
                originalHash = SHA256.HashData(original);
            }
            var directory = Path.GetDirectoryName(path) ?? ".";
            var prefix = Path.GetFileName(path) + ".corrupt-";
            foreach (var existing in Directory.EnumerateFiles(directory, prefix + "*"))
            {
                try
                {
                    using var candidate = File.OpenRead(existing);
                    if (SHA256.HashData(candidate).AsSpan().SequenceEqual(originalHash))
                    {
                        LastQuarantinePath = existing;
                        return;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
            var basePath = $"{path}.corrupt-{DateTimeOffset.UtcNow:yyyyMMddHHmmssfff}";
            var quarantinePath = basePath;
            for (var suffix = 2; File.Exists(quarantinePath); suffix++)
            {
                quarantinePath = $"{basePath}-{suffix}";
            }
            File.Copy(path, quarantinePath, overwrite: false);
            LastQuarantinePath = quarantinePath;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    public static IReadOnlyList<GlossaryEntry> Save(IEnumerable<GlossaryEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        lock (Gate)
        {
            var path = FilePath;
            ReadEntries(strict: true, recoverCorrupt: true);
            var normalized = NormalizeEntries(entries).AsReadOnly();
            var json = JsonSerializer.Serialize(normalized, JsonOptions);
            AtomicFileWriter.WriteText(path, json);
            try
            {
                var info = new FileInfo(path);
                _cachedPath = path;
                _cachedLastWriteUtc = info.LastWriteTimeUtc;
                _cachedLength = info.Length;
                _cachedEntries = normalized;
            }
            catch (IOException)
            {
                _cachedEntries = null;
            }
            // The snapshot we just cached IS the file: a Load right after Save
            // (the usual UI sequence) must be free. The watcher's own echo
            // will re-dirty asynchronously and cost one stat on the next
            // Load, which then finds the identity unchanged and goes clean.
            if (_cachedEntries is not null && EnsureWatcherUnlocked(path))
            {
                _dirty = false;
            }
            Interlocked.Increment(ref _revision);
            return normalized;
        }
    }

    public static IReadOnlyList<GlossaryEntry> Upsert(GlossaryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var normalizedTerm = entry.SourceTerm?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(normalizedTerm))
        {
            throw new ArgumentException("SourceTerm cannot be empty.", nameof(entry));
        }

        var cleanEntry = entry with
        {
            SourceTerm = normalizedTerm,
            TargetTerm = entry.TargetTerm?.Trim() ?? string.Empty,
        };

        lock (Gate)
        {
            var items = ReadEntries(strict: true).ToList();
            var index = items.FindIndex(item =>
                string.Equals(item.SourceTerm, cleanEntry.SourceTerm, StringComparison.OrdinalIgnoreCase));
            if (index >= 0)
            {
                items[index] = cleanEntry;
            }
            else
            {
                items.Add(cleanEntry);
            }
            return Save(items);
        }
    }

    public static bool Remove(string sourceTerm)
    {
        if (string.IsNullOrWhiteSpace(sourceTerm))
        {
            return false;
        }

        var trimmed = sourceTerm.Trim();
        lock (Gate)
        {
            var items = ReadEntries(strict: true).ToList();
            var removed = items.RemoveAll(item =>
                string.Equals(item.SourceTerm, trimmed, StringComparison.OrdinalIgnoreCase)) > 0;
            if (removed)
            {
                Save(items);
            }
            return removed;
        }
    }

    /// <summary>
    /// On-demand glossary matcher: emits a concise constraint string ONLY for
    /// enabled terms that actually appear in <paramref name="sourceText"/>.
    /// Returns <c>null</c> when nothing matches so zero extra tokens are spent.
    /// </summary>
    public static string? BuildPromptInstructionForSource(
        string? sourceText,
        IReadOnlyList<GlossaryEntry>? entries = null)
    {
        if (string.IsNullOrWhiteSpace(sourceText))
        {
            return null;
        }

        var list = entries ?? Load();
        if (list.Count == 0)
        {
            return null;
        }

        var matched = new List<string>();
        foreach (var entry in list)
        {
            if (!entry.Enabled || string.IsNullOrWhiteSpace(entry.SourceTerm))
            {
                continue;
            }
            if (!entry.KeepOriginal && string.IsNullOrWhiteSpace(entry.TargetTerm))
            {
                continue;
            }
            if (!ContainsTerm(sourceText, entry.SourceTerm))
            {
                continue;
            }

            matched.Add(entry.KeepOriginal
                ? $"{entry.SourceTerm} -> 保留原文"
                : $"{entry.SourceTerm} -> {entry.TargetTerm}");
        }

        return matched.Count == 0
            ? null
            : $"术语约束（严格遵守）：{string.Join("；", matched)}";
    }

    private static List<GlossaryEntry> NormalizeEntries(IEnumerable<GlossaryEntry>? entries)
    {
        if (entries is null)
        {
            return [];
        }

        var map = new Dictionary<string, GlossaryEntry>(StringComparer.OrdinalIgnoreCase);
        var order = new List<string>();
        foreach (var raw in entries)
        {
            if (raw is null || string.IsNullOrWhiteSpace(raw.SourceTerm))
            {
                continue;
            }

            var clean = raw with
            {
                SourceTerm = raw.SourceTerm.Trim(),
                TargetTerm = raw.TargetTerm?.Trim() ?? string.Empty,
            };

            if (!map.ContainsKey(clean.SourceTerm))
            {
                order.Add(clean.SourceTerm);
            }
            map[clean.SourceTerm] = clean;
        }

        return order.Select(key => map[key]).ToList();
    }

    private static bool ContainsTerm(string sourceText, string term)
    {
        var checkLeadingBoundary = IsAsciiWordChar(term[0]);
        var checkTrailingBoundary = IsAsciiWordChar(term[^1]);

        var startIndex = 0;
        while (startIndex <= sourceText.Length - term.Length)
        {
            var found = sourceText.IndexOf(term, startIndex, StringComparison.OrdinalIgnoreCase);
            if (found < 0)
            {
                return false;
            }

            var leadingOk = !checkLeadingBoundary || found == 0 || !IsAsciiWordChar(sourceText[found - 1]);
            var end = found + term.Length;
            var trailingOk = !checkTrailingBoundary || end >= sourceText.Length || !IsAsciiWordChar(sourceText[end]);
            if (leadingOk && trailingOk)
            {
                return true;
            }

            startIndex = found + 1;
        }

        return false;
    }

    private static bool IsAsciiWordChar(char ch) =>
        ch is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '_';
}
