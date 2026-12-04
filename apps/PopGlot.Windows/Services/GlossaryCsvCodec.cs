using System.Text;

namespace PopGlot.Windows.Services;

internal enum GlossaryDuplicatePolicy
{
    Skip,
    Overwrite,
}

internal sealed record GlossaryCsvParseResult(
    bool Ok,
    string Summary,
    string? ErrorDetail,
    IReadOnlyList<GlossaryEntry> ValidEntries,
    int InvalidRowCount,
    int InternalDuplicateCount);

/// <summary>
/// Pure validation and RFC-4180 CSV import/export helpers for the glossary store.
/// </summary>
internal static class GlossaryCsvCodec
{
    private const int MaxGlossarySourceChars = 200;
    private const int MaxGlossaryTargetChars = 300;
    private const int MaxGlossaryEntries = 5_000;

    internal static string? ValidateGlossaryDraft(
        string? rawSource,
        string? rawTarget,
        bool keepOriginal,
        IReadOnlyList<GlossaryEntry> existing,
        string? editingOriginalSource)
    {
        var source = (rawSource ?? string.Empty).Trim();
        var target = (rawTarget ?? string.Empty).Trim();

        if (string.IsNullOrEmpty(source))
        {
            return "请输入原文术语。";
        }
        if (source.Length > MaxGlossarySourceChars)
        {
            return $"原文术语不能超过 {MaxGlossarySourceChars} 个字符。";
        }
        if (ContainsDisallowedControlChars(source))
        {
            return "原文术语不能包含换行或控制字符。";
        }

        if (!keepOriginal)
        {
            if (string.IsNullOrEmpty(target))
            {
                return "请输入指定译法，或勾选「保留原文」。";
            }
            if (target.Length > MaxGlossaryTargetChars)
            {
                return $"指定译法不能超过 {MaxGlossaryTargetChars} 个字符。";
            }
            if (ContainsDisallowedControlChars(target))
            {
                return "指定译法不能包含换行或控制字符。";
            }
        }

        var collision = existing.Any(item =>
            string.Equals(item.SourceTerm, source, StringComparison.OrdinalIgnoreCase) &&
            (editingOriginalSource is null ||
             !string.Equals(item.SourceTerm, editingOriginalSource, StringComparison.OrdinalIgnoreCase)));

        if (collision)
        {
            return editingOriginalSource is null
                ? $"术语「{source}」已存在，请在下方列表中编辑。"
                : $"术语「{source}」已存在，无法重复命名。";
        }

        if (editingOriginalSource is null && existing.Count >= MaxGlossaryEntries)
        {
            return $"术语表已达 {MaxGlossaryEntries} 条上限，请先导出并清理后再添加。";
        }

        return null;
    }

    internal static string BuildGlossaryCsv(IEnumerable<GlossaryEntry> entries)
    {
        var sb = new StringBuilder();
        sb.AppendLine("SourceTerm,TargetTerm,KeepOriginal,Enabled,PopGlotCsvEscaped");
        foreach (var entry in entries)
        {
            sb.Append(GlossaryCsvEscape(entry.SourceTerm, out var sourceEscaped));
            sb.Append(',');
            sb.Append(GlossaryCsvEscape(entry.KeepOriginal ? string.Empty : entry.TargetTerm, out var targetEscaped));
            sb.Append(',');
            sb.Append(entry.KeepOriginal ? "true" : "false");
            sb.Append(',');
            sb.Append(entry.Enabled ? "true" : "false");
            sb.Append(',');
            sb.AppendLine((sourceEscaped, targetEscaped) switch
            {
                (true, true) => "both",
                (true, false) => "source",
                (false, true) => "target",
                _ => string.Empty,
            });
        }
        return sb.ToString();
    }

    internal static GlossaryCsvParseResult ParseGlossaryCsv(string csvText)
    {
        if (string.IsNullOrWhiteSpace(csvText))
        {
            return new GlossaryCsvParseResult(false, "CSV 内容为空。", "未修改现有术语表。", [], 0, 0);
        }

        if (!TryParseRfc4180Rows(csvText, out var rawRows, out var syntaxError))
        {
            return new GlossaryCsvParseResult(false, $"CSV 格式无效：{syntaxError}", "现有术语表及正在编辑的词条均保持不变。", [], 0, 0);
        }

        var nonEmptyRows = rawRows
            .Select((cols, idx) => (LineNumber: idx + 1, Columns: cols))
            .Where(r => r.Columns.Any(c => !string.IsNullOrWhiteSpace(c)))
            .ToList();

        if (nonEmptyRows.Count == 0)
        {
            return new GlossaryCsvParseResult(false, "CSV 未包含任何术语行。", "未修改现有术语表。", [], 0, 0);
        }

        var startRow = 0;
        var srcCol = 0;
        var tgtCol = 1;
        var keepCol = 2;
        var enabledCol = 3;
        var escapedCol = -1;

        if (TryDetectHeaderColumns(nonEmptyRows[0].Columns, out var detected))
        {
            srcCol = detected.SourceCol;
            tgtCol = detected.TargetCol;
            keepCol = detected.KeepCol;
            enabledCol = detected.EnabledCol;
            escapedCol = detected.EscapedCol;
            startRow = 1;
        }

        var entries = new List<GlossaryEntry>();
        var seenInCsv = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var invalidCount = 0;
        var duplicateCount = 0;
        string? firstRowError = null;

        for (var i = startRow; i < nonEmptyRows.Count; i++)
        {
            var (lineNo, cols) = nonEmptyRows[i];
            if (cols.Count < 2 && (keepCol < 0 || keepCol >= cols.Count))
            {
                invalidCount++;
                firstRowError ??= $"第 {lineNo} 行列数不足（至少需要原文与译法两列）。";
                continue;
            }

            var rawSrc = srcCol >= 0 && srcCol < cols.Count ? cols[srcCol] : string.Empty;
            var rawTgt = tgtCol >= 0 && tgtCol < cols.Count ? cols[tgtCol] : string.Empty;
            if (escapedCol >= 0 && escapedCol < cols.Count)
            {
                var escaped = cols[escapedCol].Trim();
                if ((escaped is "source" or "both") && rawSrc.StartsWith('\'') && IsCsvFormulaPrefixed(rawSrc[1..]))
                    rawSrc = rawSrc[1..];
                if ((escaped is "target" or "both") && rawTgt.StartsWith('\'') && IsCsvFormulaPrefixed(rawTgt[1..]))
                    rawTgt = rawTgt[1..];
            }
            var keepOriginal = keepCol >= 0 && keepCol < cols.Count && TryParseBool(cols[keepCol], out var parsedKeep) && parsedKeep;
            var enabled = true;
            if (enabledCol >= 0 && enabledCol < cols.Count && !string.IsNullOrWhiteSpace(cols[enabledCol]))
            {
                if (!TryParseBool(cols[enabledCol], out enabled))
                {
                    invalidCount++;
                    firstRowError ??= $"第 {lineNo} 行启用状态「{cols[enabledCol]}」无法识别（请用 true/false）。";
                    continue;
                }
            }

            var rowError = ValidateGlossaryDraft(rawSrc, rawTgt, keepOriginal, [], editingOriginalSource: null);
            if (rowError is not null)
            {
                invalidCount++;
                firstRowError ??= $"第 {lineNo} 行：{rowError}";
                continue;
            }

            var clean = new GlossaryEntry(
                SourceTerm: rawSrc.Trim(),
                TargetTerm: keepOriginal ? string.Empty : rawTgt.Trim(),
                KeepOriginal: keepOriginal,
                Enabled: enabled);

            if (!seenInCsv.Add(clean.SourceTerm))
            {
                duplicateCount++;
                var existingIdx = entries.FindIndex(e => string.Equals(e.SourceTerm, clean.SourceTerm, StringComparison.OrdinalIgnoreCase));
                if (existingIdx >= 0) entries[existingIdx] = clean;
                continue;
            }

            entries.Add(clean);
            if (entries.Count >= MaxGlossaryEntries)
            {
                break;
            }
        }

        if (entries.Count == 0)
        {
            return new GlossaryCsvParseResult(
                false,
                "未解析到可导入的有效术语。",
                firstRowError ?? "请检查 CSV 列格式（SourceTerm,TargetTerm,KeepOriginal,Enabled）。",
                [],
                invalidCount,
                duplicateCount);
        }

        var detailParts = new List<string>();
        if (duplicateCount > 0) detailParts.Add($"文件内去重 {duplicateCount} 条");
        if (invalidCount > 0) detailParts.Add($"跳过无效行 {invalidCount} 条（{firstRowError}）");
        return new GlossaryCsvParseResult(
            true,
            $"已解析 {entries.Count} 条有效术语，确认后写入术语表。",
            detailParts.Count > 0 ? string.Join(" · ", detailParts) : null,
            entries,
            invalidCount,
            duplicateCount);
    }

    private static bool ContainsDisallowedControlChars(string value)
    {
        foreach (var ch in value)
        {
            if (ch is '\r' or '\n' or '\0' || (char.IsControl(ch) && ch != '\t'))
            {
                return true;
            }
        }
        return false;
    }

    private static string GlossaryCsvEscape(string? value, out bool escaped)
    {
        var text = value ?? string.Empty;
        escaped = IsCsvFormulaPrefixed(text);
        var safe = escaped ? "'" + text : text;
        return $"\"{safe.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
    }

    private static bool IsCsvFormulaPrefixed(string text)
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

    private static bool TryParseRfc4180Rows(string input, out List<List<string>> rows, out string? error)
    {
        rows = [];
        error = null;
        var currentRow = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;
        var fieldStart = true;

        for (var i = 0; i < input.Length; i++)
        {
            var ch = input[i];
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < input.Length && input[i + 1] == '"')
                    {
                        field.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    field.Append(ch);
                }
            }
            else
            {
                if (ch == '"')
                {
                    if (!fieldStart)
                    {
                        error = $"第 {rows.Count + 1} 行存在未转义引号。";
                        return false;
                    }
                    inQuotes = true;
                    fieldStart = false;
                }
                else if (ch == ',')
                {
                    currentRow.Add(field.ToString());
                    field.Clear();
                    fieldStart = true;
                }
                else if (ch == '\r' || ch == '\n')
                {
                    if (ch == '\r' && i + 1 < input.Length && input[i + 1] == '\n')
                    {
                        i++;
                    }
                    currentRow.Add(field.ToString());
                    rows.Add(currentRow);
                    currentRow = [];
                    field.Clear();
                    fieldStart = true;
                    if (rows.Count > MaxGlossaryEntries + 500)
                    {
                        error = $"行数超过单次导入上限（{MaxGlossaryEntries} 条）。";
                        return false;
                    }
                }
                else
                {
                    field.Append(ch);
                    fieldStart = false;
                }
            }
        }

        if (inQuotes)
        {
            error = $"第 {rows.Count + 1} 行引号未闭合。";
            return false;
        }

        if (field.Length > 0 || currentRow.Count > 0)
        {
            currentRow.Add(field.ToString());
            rows.Add(currentRow);
        }

        return true;
    }

    private static bool TryDetectHeaderColumns(
        IReadOnlyList<string> headerRow,
        out (int SourceCol, int TargetCol, int KeepCol, int EnabledCol, int EscapedCol) map)
    {
        var src = -1;
        var tgt = -1;
        var keep = -1;
        var enabled = -1;
        var escaped = -1;

        for (var i = 0; i < headerRow.Count; i++)
        {
            var h = headerRow[i].Trim().ToLowerInvariant();
            if (h is "sourceterm" or "source" or "src" or "原文" or "原文术语") src = i;
            else if (h is "targetterm" or "target" or "tgt" or "译法" or "指定译法" or "译文") tgt = i;
            else if (h is "keeporiginal" or "keep" or "保留原文") keep = i;
            else if (h is "enabled" or "启用" or "状态") enabled = i;
            else if (h == "popglotcsvescaped") escaped = i;
        }

        if (src >= 0 && tgt >= 0)
        {
            map = (src, tgt, keep, enabled, escaped);
            return true;
        }

        map = (0, 1, 2, 3, -1);
        return false;
    }

    private static bool TryParseBool(string? raw, out bool value)
    {
        var s = (raw ?? string.Empty).Trim().ToLowerInvariant();
        if (s is "true" or "1" or "yes" or "y" or "是" or "启用" or "已启用")
        {
            value = true;
            return true;
        }
        if (s is "false" or "0" or "no" or "n" or "否" or "停用" or "已停用")
        {
            value = false;
            return true;
        }
        value = false;
        return false;
    }
}
