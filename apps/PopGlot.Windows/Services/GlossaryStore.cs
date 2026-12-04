using System.IO;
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

    internal static int Revision => Volatile.Read(ref _revision);

    internal static string FilePath => Path.Combine(StoragePaths.CoreConfigDirectory, "glossary.json");

    internal static void InvalidateCacheForTests()
    {
        lock (Gate)
        {
            _cachedPath = null;
            _cachedLastWriteUtc = default;
            _cachedLength = long.MinValue;
            _cachedEntries = null;
            Interlocked.Increment(ref _revision);
        }
    }

    public static IReadOnlyList<GlossaryEntry> Load() => ReadEntries(strict: false);

    internal static IReadOnlyList<GlossaryEntry> ReadEntries(bool strict)
    {
        lock (Gate)
        {
            var path = FilePath;
            if (!File.Exists(path))
            {
                if (_cachedEntries is not null &&
                    string.Equals(_cachedPath, path, StringComparison.OrdinalIgnoreCase) &&
                    _cachedLength == -1)
                {
                    return _cachedEntries;
                }

                _cachedPath = path;
                _cachedLastWriteUtc = default;
                _cachedLength = -1;
                _cachedEntries = Array.Empty<GlossaryEntry>();
                Interlocked.Increment(ref _revision);
                return _cachedEntries;
            }

            try
            {
                var info = new FileInfo(path);
                var lastWriteUtc = info.LastWriteTimeUtc;
                var length = info.Length;
                if (_cachedEntries is not null &&
                    string.Equals(_cachedPath, path, StringComparison.OrdinalIgnoreCase) &&
                    _cachedLastWriteUtc == lastWriteUtc &&
                    _cachedLength == length)
                {
                    return _cachedEntries;
                }

                var json = File.ReadAllText(path);
                var items = JsonSerializer.Deserialize<List<GlossaryEntry>>(json, JsonOptions);
                var normalized = NormalizeEntries(items).AsReadOnly();
                _cachedPath = path;
                _cachedLastWriteUtc = lastWriteUtc;
                _cachedLength = length;
                _cachedEntries = normalized;
                Interlocked.Increment(ref _revision);
                return normalized;
            }
            catch (Exception ex) when (!strict && (ex is IOException or UnauthorizedAccessException or JsonException))
            {
                return [];
            }
        }
    }

    public static IReadOnlyList<GlossaryEntry> Save(IEnumerable<GlossaryEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        lock (Gate)
        {
            var path = FilePath;
            ReadEntries(strict: true);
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
