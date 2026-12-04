using System.Text;

namespace PopGlot.Windows.Services;

/// <summary>
/// Script detection and echo guard for keyless public translation endpoints.
/// Adapted with MIT attribution from nicearrack/dsh-translator (src/free-translate.js,
/// commit 4975676b2d1be6d5aa96264e00bace780ec2506b), refined so legitimate identical
/// code, URLs, proper nouns, and same-language pairs are preserved.
/// </summary>
internal static class PublicTranslationEchoGuard
{
    internal enum ScriptKind
    {
        None = 0,
        Kana,
        Hangul,
        Han,
        Cyrillic,
        Arabic,
        Devanagari,
        Thai,
        Latin,
    }

    internal static ScriptKind DetectDominantScript(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return ScriptKind.None;
        }

        // Order matters: Japanese text often mixes kana and kanji (Han), so kana wins whenever present.
        // For all other scripts, pick the dominant script by actual letter count so mixed UI labels
        // (e.g. "Click the “保存” button.") are classified by their prose script, not by 2 stray chars.
        var kana = 0;
        var hangul = 0;
        var han = 0;
        var cyrillic = 0;
        var arabic = 0;
        var devanagari = 0;
        var thai = 0;
        var latin = 0;

        foreach (var rune in text.EnumerateRunes())
        {
            var value = rune.Value;
            if (value is (>= 0x3040 and <= 0x30FF) or (>= 0x31F0 and <= 0x31FF))
            {
                kana++;
            }
            else if (value is (>= 0x1100 and <= 0x11FF) or (>= 0x3130 and <= 0x318F) or (>= 0xAC00 and <= 0xD7AF))
            {
                hangul++;
            }
            else if (value is (>= 0x3400 and <= 0x4DBF) or (>= 0x4E00 and <= 0x9FFF) or (>= 0xF900 and <= 0xFAFF))
            {
                han++;
            }
            else if (value is (>= 0x0400 and <= 0x052F))
            {
                cyrillic++;
            }
            else if (value is (>= 0x0600 and <= 0x06FF) or (>= 0x0750 and <= 0x077F))
            {
                arabic++;
            }
            else if (value is (>= 0x0900 and <= 0x097F))
            {
                devanagari++;
            }
            else if (value is (>= 0x0E00 and <= 0x0E7F))
            {
                thai++;
            }
            else if (IsLatinLetter(value))
            {
                latin++;
            }
        }

        if (kana > 0) return ScriptKind.Kana;
        var bestScript = ScriptKind.None;
        var bestCount = 0;
        void Consider(ScriptKind kind, int count)
        {
            if (count > bestCount)
            {
                bestCount = count;
                bestScript = kind;
            }
        }
        Consider(ScriptKind.Hangul, hangul);
        Consider(ScriptKind.Han, han);
        Consider(ScriptKind.Cyrillic, cyrillic);
        Consider(ScriptKind.Arabic, arabic);
        Consider(ScriptKind.Devanagari, devanagari);
        Consider(ScriptKind.Thai, thai);
        Consider(ScriptKind.Latin, latin);
        return bestScript;
    }

    internal static bool LooksLikeEcho(
        string sourceText,
        string translatedText,
        string sourceLanguage,
        string targetLanguage)
    {
        var sourceTrimmed = sourceText?.Trim() ?? string.Empty;
        var outTrimmed = translatedText?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(sourceTrimmed) || string.IsNullOrEmpty(outTrimmed))
        {
            return false;
        }

        var normalizedSource = LanguageCatalog.Normalize(sourceLanguage);
        var normalizedTarget = LanguageCatalog.Normalize(targetLanguage);
        if (normalizedTarget == LanguageCatalog.Auto)
        {
            normalizedTarget = "zh-CN";
        }

        // Same-language requests (including zh-CN <-> zh-TW) may legitimately return identical text.
        if (normalizedSource != LanguageCatalog.Auto &&
            string.Equals(normalizedSource.Split('-')[0], normalizedTarget.Split('-')[0], StringComparison.Ordinal))
        {
            return false;
        }

        // Preserve code snippets, URLs, markup, and machine syntax untouched.
        var proseSource = LanguageText.Prose(sourceTrimmed);
        if (string.IsNullOrEmpty(proseSource))
        {
            return false;
        }

        var proseOut = LanguageText.Prose(outTrimmed);
        var effectiveOutProse = string.IsNullOrEmpty(proseOut) ? outTrimmed : proseOut;
        var producedScript = DetectDominantScript(effectiveOutProse);
        if (producedScript == ScriptKind.None)
        {
            return false;
        }

        var sourceScript = DetectDominantScript(proseSource);
        if (sourceScript == ScriptKind.None)
        {
            return false;
        }

        if (TargetExpectsScript(normalizedTarget, producedScript))
        {
            return false;
        }

        // Mixed-script legitimate translations that added real target-script prose
        // (e.g. translating "Open GitHub Settings" -> "打开 GitHub Settings 页面" where
        // Latin brand words outnumber Han chars) must not be rejected as echoes.
        var targetLettersOut = CountExpectedTargetLetters(normalizedTarget, effectiveOutProse);
        var targetLettersIn = CountExpectedTargetLetters(normalizedTarget, proseSource);
        if (targetLettersOut > targetLettersIn)
        {
            return false;
        }

        var identical = string.Equals(outTrimmed, sourceTrimmed, StringComparison.Ordinal);
        if (!identical)
        {
            var normOut = NormalizeForEchoCompare(proseOut);
            var normSource = NormalizeForEchoCompare(proseSource);
            var isNormalizedEcho = string.Equals(normOut, normSource, StringComparison.Ordinal) ||
                (!string.IsNullOrEmpty(normOut) &&
                 normOut.Length >= 4 &&
                 normSource.Contains(normOut, StringComparison.Ordinal) &&
                 CountScriptLetters(effectiveOutProse, producedScript) >= 2 &&
                 CountScriptLetters(proseSource, producedScript) >= 2);
            if (!isNormalizedEcho)
            {
                return false;
            }
        }

        if (producedScript == ScriptKind.Latin)
        {
            return IsLatinProseEcho(identical ? proseSource : proseOut, identical);
        }

        var scriptLetters = CountScriptLetters(identical ? proseSource : effectiveOutProse, producedScript);
        return identical ? scriptLetters >= 2 : scriptLetters >= 2;
    }

    private static int CountExpectedTargetLetters(string normalizedTarget, string text) => normalizedTarget switch
    {
        "zh-CN" or "zh-TW" => CountScriptLetters(text, ScriptKind.Han),
        "ja" => CountScriptLetters(text, ScriptKind.Kana) + CountScriptLetters(text, ScriptKind.Han),
        "ko" => CountScriptLetters(text, ScriptKind.Hangul),
        "ru" => CountScriptLetters(text, ScriptKind.Cyrillic),
        "ar" => CountScriptLetters(text, ScriptKind.Arabic),
        "hi" => CountScriptLetters(text, ScriptKind.Devanagari),
        "th" => CountScriptLetters(text, ScriptKind.Thai),
        _ => CountLatinLetters(text),
    };

    private static int CountLatinLetters(string text)
    {
        var count = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if (IsLatinLetter(rune.Value))
            {
                count++;
            }
        }
        return count;
    }

    private static string NormalizeForEchoCompare(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(char.ToLowerInvariant(ch));
            }
        }
        return sb.ToString();
    }

    private static bool TargetExpectsScript(string normalizedTarget, ScriptKind script) => normalizedTarget switch
    {
        "zh-CN" or "zh-TW" => script == ScriptKind.Han,
        "ja" => script is ScriptKind.Kana or ScriptKind.Han,
        "ko" => script == ScriptKind.Hangul,
        "ru" => script == ScriptKind.Cyrillic,
        "ar" => script == ScriptKind.Arabic,
        "hi" => script == ScriptKind.Devanagari,
        "th" => script == ScriptKind.Thai,
        _ => script == ScriptKind.Latin,
    };

    private static bool IsLatinProseEcho(string proseSource, bool identical)
    {
        var tokens = proseSource.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var alphaTokens = new List<string>(tokens.Length);
        foreach (var token in tokens)
        {
            if (token.Any(c => char.IsAsciiLetter(c) || (c >= '\u00C0' && c <= '\u024F')))
            {
                alphaTokens.Add(token);
            }
        }

        // Single identifier / brand / acronym (e.g. "GitHub", "OpenAI", "API", "ping 1") may stay unchanged.
        if (alphaTokens.Count <= 1)
        {
            return false;
        }

        // Short multi-word proper nouns / titles without sentence punctuation (e.g. "Visual Studio", "GitHub Actions").
        var hasSentencePunctuation = proseSource.IndexOfAny(['.', '!', '?', ',', ';', ':', '。', '！', '？', '，']) >= 0;
        var hasLowercaseWord = alphaTokens.Any(IsLowercaseOrSentenceWord);
        if (!hasSentencePunctuation && alphaTokens.Count <= 3 && !hasLowercaseWord)
        {
            return false;
        }

        if (identical)
        {
            return true;
        }

        return alphaTokens.Count >= 4 || (hasSentencePunctuation && alphaTokens.Count >= 2);
    }

    private static bool IsLowercaseOrSentenceWord(string token)
    {
        var hasUpper = false;
        var hasLower = false;
        var startsUpperThenAllLower = false;
        var index = 0;
        foreach (var ch in token)
        {
            if (!char.IsLetter(ch))
            {
                continue;
            }
            if (index == 0)
            {
                startsUpperThenAllLower = char.IsUpper(ch);
            }
            else if (char.IsUpper(ch))
            {
                startsUpperThenAllLower = false;
            }
            if (char.IsUpper(ch)) hasUpper = true;
            if (char.IsLower(ch)) hasLower = true;
            index++;
        }

        if (!hasUpper && hasLower)
        {
            return true;
        }
        // Only treat an all-lowercase token as lowercase word; TitleCase ("Visual") stays proper-noun-eligible.
        return !startsUpperThenAllLower && hasLower && !hasUpper;
    }

    private static int CountScriptLetters(string text, ScriptKind script)
    {
        var count = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            var value = rune.Value;
            var matches = script switch
            {
                ScriptKind.Kana => value is (>= 0x3040 and <= 0x30FF) or (>= 0x31F0 and <= 0x31FF),
                ScriptKind.Hangul => value is (>= 0x1100 and <= 0x11FF) or (>= 0x3130 and <= 0x318F) or (>= 0xAC00 and <= 0xD7AF),
                ScriptKind.Han => value is (>= 0x3400 and <= 0x4DBF) or (>= 0x4E00 and <= 0x9FFF) or (>= 0xF900 and <= 0xFAFF),
                ScriptKind.Cyrillic => value is (>= 0x0400 and <= 0x052F),
                ScriptKind.Arabic => value is (>= 0x0600 and <= 0x06FF) or (>= 0x0750 and <= 0x077F),
                ScriptKind.Devanagari => value is (>= 0x0900 and <= 0x097F),
                ScriptKind.Thai => value is (>= 0x0E00 and <= 0x0E7F),
                _ => false,
            };
            if (matches)
            {
                count++;
            }
        }
        return count;
    }

    private static bool IsLatinLetter(int value) => value is
        >= 0x0041 and <= 0x005A or >= 0x0061 and <= 0x007A or
        >= 0x00C0 and <= 0x02E4 or >= 0x1D00 and <= 0x1D7F or
        >= 0x1D80 and <= 0x1DBF or >= 0x1E00 and <= 0x1EFF;
}
