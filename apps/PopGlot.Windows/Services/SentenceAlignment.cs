namespace PopGlot.Windows.Services;

/// <summary>
/// Conservative paragraph-and-sentence alignment helper used by the WebView2
/// workbench to offer sentence-by-sentence comparison only when source and
/// translation structure match cleanly.
/// </summary>
internal static class SentenceAlignment
{
    internal static bool TryBuildSafeSentencePairs(
        string? source,
        string? target,
        out IReadOnlyList<(string Source, string Target)> pairs,
        out int sourceCount,
        out int targetCount)
    {
        pairs = [];
        sourceCount = 0;
        targetCount = 0;
        if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(target))
        {
            return false;
        }
        var srcTrimmed = source.Trim();
        var dstTrimmed = target.Trim();
        if (ContainsStructuredMarkdownOrCode(srcTrimmed) || ContainsStructuredMarkdownOrCode(dstTrimmed))
        {
            return false;
        }

        var srcParas = SplitParagraphs(srcTrimmed);
        var dstParas = SplitParagraphs(dstTrimmed);
        if (srcParas.Count != dstParas.Count)
        {
            sourceCount = srcParas.Sum(p => SplitSafeSentences(p).Count);
            targetCount = dstParas.Sum(p => SplitSafeSentences(p).Count);
            return false;
        }

        var allSrc = new List<string>();
        var allDst = new List<string>();
        var paragraphsMatch = true;
        for (var i = 0; i < srcParas.Count; i++)
        {
            var s = SplitSafeSentences(srcParas[i]);
            var d = SplitSafeSentences(dstParas[i]);
            paragraphsMatch &= s.Count == d.Count;
            allSrc.AddRange(s);
            allDst.AddRange(d);
        }

        sourceCount = allSrc.Count;
        targetCount = allDst.Count;
        if (!paragraphsMatch || allSrc.Count < 2 || allSrc.Count > 24)
        {
            return false;
        }

        var paired = new List<(string Source, string Target)>(allSrc.Count);
        for (var i = 0; i < allSrc.Count; i++)
        {
            paired.Add((allSrc[i], allDst[i]));
        }
        pairs = paired;
        return true;

        static bool ContainsStructuredMarkdownOrCode(string text)
        {
            if (text.Contains("```", StringComparison.Ordinal) || text.Contains('\t'))
            {
                return true;
            }
            var lines = text.Split('\n');
            foreach (var rawLine in lines)
            {
                var line = rawLine.TrimStart();
                if (line.StartsWith('#') ||
                    line.StartsWith('>') ||
                    line.StartsWith("- ", StringComparison.Ordinal) ||
                    line.StartsWith("* ", StringComparison.Ordinal) ||
                    line.StartsWith("+ ", StringComparison.Ordinal) ||
                    System.Text.RegularExpressions.Regex.IsMatch(line, @"^\d+[.)]\s"))
                {
                    return true;
                }
            }
            return false;
        }

        static List<string> SplitParagraphs(string text) =>
            text.Replace("\r\n", "\n").Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

        static List<string> SplitSafeSentences(string paragraph)
        {
            var normalized = paragraph.Replace("\r\n", " ").Replace('\n', ' ').Trim();
            var result = new List<string>();
            if (string.IsNullOrEmpty(normalized))
            {
                return result;
            }
            var start = 0;
            for (var i = 0; i < normalized.Length; i++)
            {
                var c = normalized[i];
                var isEnd = c is '。' or '！' or '？' or '!' or '?' or '.';
                if (!isEnd)
                {
                    continue;
                }
                if (c == '.')
                {
                    if (i > 0 && i + 1 < normalized.Length && char.IsDigit(normalized[i - 1]) && char.IsDigit(normalized[i + 1]))
                    {
                        continue;
                    }
                    if (i + 1 < normalized.Length && normalized[i + 1] == '.')
                    {
                        continue;
                    }
                    if (IsKnownAbbreviation(normalized, i))
                    {
                        continue;
                    }
                    if (i + 1 < normalized.Length && !char.IsWhiteSpace(normalized[i + 1]) && normalized[i + 1] is not ('"' or '\'' or ')' or '”' or '’' or '）'))
                    {
                        continue;
                    }
                }
                while (i + 1 < normalized.Length && normalized[i + 1] is '"' or '\'' or '”' or '’' or ')' or '）')
                {
                    i++;
                }
                var segment = normalized[start..(i + 1)].Trim();
                if (!string.IsNullOrEmpty(segment))
                {
                    result.Add(segment);
                }
                start = i + 1;
            }
            if (start < normalized.Length)
            {
                var tail = normalized[start..].Trim();
                if (!string.IsNullOrEmpty(tail))
                {
                    result.Add(tail);
                }
            }
            return result;
        }

        static bool IsKnownAbbreviation(string text, int dotIndex)
        {
            var tokenStart = dotIndex;
            while (tokenStart > 0 && (char.IsLetterOrDigit(text[tokenStart - 1]) || text[tokenStart - 1] == '.'))
            {
                tokenStart--;
            }
            var token = text[tokenStart..(dotIndex + 1)];
            return token.Equals("e.g.", StringComparison.OrdinalIgnoreCase) ||
                   token.Equals("i.e.", StringComparison.OrdinalIgnoreCase) ||
                   token.Equals("etc.", StringComparison.OrdinalIgnoreCase) ||
                   token.Equals("vs.", StringComparison.OrdinalIgnoreCase) ||
                   token.Equals("Dr.", StringComparison.OrdinalIgnoreCase) ||
                   token.Equals("Mr.", StringComparison.OrdinalIgnoreCase) ||
                   token.Equals("Mrs.", StringComparison.OrdinalIgnoreCase) ||
                   token.Equals("Ms.", StringComparison.OrdinalIgnoreCase) ||
                   token.Equals("Prof.", StringComparison.OrdinalIgnoreCase);
        }
    }
}
