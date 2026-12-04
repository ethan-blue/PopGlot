using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace PopGlot.Windows.Services;

/// <summary>
/// Independent HTTP protocol adapter for Volcengine's keyless browser-extension translation endpoint
/// (<c>translate.volcengine.com/crx/translate/v1/</c>). Distinct from Volcengine Ark / Doubao LLM
/// and Volcengine OpenAPI signed translation.
/// Protocol details cross-checked against nicearrack/dsh-translator (<c>src/free-translate.js</c>,
/// commit <c>4975676b2d1be6d5aa96264e00bace780ec2506b</c>, MIT).
/// </summary>
internal static class VolcenginePublicTranslation
{
    internal static string TargetLanguageCode(string language)
    {
        var normalized = LanguageCatalog.Normalize(language);
        if (normalized == LanguageCatalog.Auto)
        {
            return "zh";
        }

        return MapSupportedCode(normalized) ?? throw new FreeTranslateException(
            FreeTranslateFailureKind.Unavailable,
            "火山翻译公共接口暂不支持所选目标语言；请切换 Google 或其他支持该语种的线路。");
    }

    internal static string SourceLanguageCode(string source, string text)
    {
        var normalized = LanguageCatalog.Normalize(source);
        if (normalized != LanguageCatalog.Auto)
        {
            return MapSupportedCode(normalized) ?? throw new FreeTranslateException(
                FreeTranslateFailureKind.Unavailable,
                "火山翻译公共接口暂不支持所选源语言；请切换其他线路或改用自动检测。");
        }

        // Volcengine's crx endpoint silently echoes zh->en input unchanged when source_language is "auto".
        // Resolve the dominant script locally so Chinese, Japanese, Korean, Russian, and Latin inputs
        // declare an explicit source language family, matching dsh-translator's SCRIPT_LANGS behavior.
        return PublicTranslationEchoGuard.DetectDominantScript(text) switch
        {
            PublicTranslationEchoGuard.ScriptKind.Kana => "ja",
            PublicTranslationEchoGuard.ScriptKind.Hangul => "ko",
            PublicTranslationEchoGuard.ScriptKind.Han => "zh",
            PublicTranslationEchoGuard.ScriptKind.Cyrillic => "ru",
            PublicTranslationEchoGuard.ScriptKind.Arabic => "ar",
            PublicTranslationEchoGuard.ScriptKind.Devanagari => "hi",
            PublicTranslationEchoGuard.ScriptKind.Thai => "th",
            PublicTranslationEchoGuard.ScriptKind.Latin => "auto",
            _ => "auto",
        };
    }

    private static string? MapSupportedCode(string normalized) => normalized switch
    {
        "zh-CN" => "zh",
        "zh-TW" => "zh-Hant",
        "en" or "ja" or "ko" or "fr" or "de" or "es" or "pt" or "ru" or "it" or "ar" or "hi" or "th" or "vi" => normalized,
        _ => null,
    };

    internal static HttpRequestMessage BuildRequest(string source, string target, string text)
    {
        var from = SourceLanguageCode(source, text);
        var to = TargetLanguageCode(target);

        var payload = JsonSerializer.Serialize(new
        {
            source_language = from,
            target_language = to,
            text,
        });

        return new HttpRequestMessage(HttpMethod.Post, FreeEndpointCatalog.VolcengineTranslateUrl)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json"),
        };
    }

    internal static (string Translated, string Phonetic) ParseResponse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            return (string.Empty, string.Empty);
        }

        if (root.TryGetProperty("base_resp", out var baseResp) &&
            baseResp.ValueKind == JsonValueKind.Object &&
            baseResp.TryGetProperty("status_code", out var statusCode) &&
            statusCode.ValueKind == JsonValueKind.Number &&
            statusCode.TryGetInt32(out var code) &&
            code != 0)
        {
            return (string.Empty, string.Empty);
        }

        if (!root.TryGetProperty("translation", out var translation) ||
            translation.ValueKind != JsonValueKind.String)
        {
            return (string.Empty, string.Empty);
        }

        var result = translation.GetString()?.Trim() ?? string.Empty;
        return string.IsNullOrWhiteSpace(result)
            ? (string.Empty, string.Empty)
            : (result, string.Empty);
    }
}
