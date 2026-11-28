namespace PopGlot.Windows.Services;

internal static class DictionaryLookupFormatter
{
    private static readonly char[] CodeOrMarkupChars =
        ['`', '{', '}', ';', '[', ']', '<', '>', '=', '\\', '|', '^', '~'];

    private static readonly char[] SentenceEndOrClauseChars =
        ['.', '!', '?', '。', '！', '？', ',', '，', '、', ':', '：', '"', '“', '”', '(', ')', '（', '）'];

    /// <summary>
    /// Identifies a single word, a 2-word English phrase, or a short CJK term,
    /// while excluding full sentences, URLs, file paths, and code snippets.
    /// </summary>
    public static bool IsSingleWordOrShortPhrase(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim();
        if (trimmed.Length > 40 || trimmed.IndexOfAny(['\r', '\n', '\t']) >= 0)
        {
            return false;
        }

        if (LooksLikeUrlOrPath(trimmed) || trimmed.IndexOfAny(CodeOrMarkupChars) >= 0)
        {
            return false;
        }

        if (trimmed.IndexOfAny(SentenceEndOrClauseChars) >= 0)
        {
            return false;
        }

        if (QuickSearchLivePolicy.ContainsCjk(trimmed))
        {
            var cjkTokens = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (cjkTokens.Length > 2)
            {
                return false;
            }
            var compactLength = trimmed.Replace(" ", string.Empty, StringComparison.Ordinal).Length;
            return compactLength is >= 1 and <= 8;
        }

        var words = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length is < 1 or > 2)
        {
            return false;
        }

        foreach (var word in words)
        {
            if (!IsLookupWordToken(word))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Builds a structured dictionary prompt/display guide for single-word or
    /// short-phrase lookups when using an AI engine.
    /// </summary>
    public static string? BuildDictionaryPreferenceNote(string? text, string? targetLang)
    {
        if (!IsSingleWordOrShortPhrase(text))
        {
            return null;
        }

        var targetDisplay = string.IsNullOrWhiteSpace(targetLang)
            ? "简体中文"
            : LanguageCatalog.DisplayName(targetLang);

        return $"词典模式（目标语言：{targetDisplay}）：请以精炼词典格式输出：\n" +
               "1. 音标：提供英式与美式音标（如适用）；\n" +
               "2. 释义：按词性（n. / v. / adj. 等）分行列出核心释义；\n" +
               "3. 变形：列出常见词形变化（复数、过去式/分词、比较级等，无则省略）；\n" +
               "4. 例句：附 1-2 句简明双语例句。";
    }

    private static bool LooksLikeUrlOrPath(string trimmed) =>
        trimmed.Contains("://", StringComparison.Ordinal) ||
        trimmed.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ||
        trimmed.StartsWith("/", StringComparison.Ordinal) ||
        trimmed.StartsWith("./", StringComparison.Ordinal) ||
        trimmed.StartsWith("../", StringComparison.Ordinal) ||
        trimmed.StartsWith("--", StringComparison.Ordinal) ||
        trimmed.StartsWith('$') ||
        trimmed.Contains("//", StringComparison.Ordinal);

    private static bool IsLookupWordToken(string token)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 28)
        {
            return false;
        }

        var hasLetter = false;
        for (var i = 0; i < token.Length; i++)
        {
            var ch = token[i];
            if (char.IsLetter(ch))
            {
                hasLetter = true;
                continue;
            }
            if ((ch == '-' || ch == '\'') && i > 0 && i < token.Length - 1)
            {
                continue;
            }
            return false;
        }

        return hasLetter;
    }
}
