using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace PopGlot.Windows.Services;

/// <summary>
/// Independent HTTP protocol adapter for Tencent Interactive Translation's keyless web endpoint
/// (<c>transmart.qq.com/api/imt</c>). Distinct from Tencent Cloud official signed API / Hunyuan LLM.
/// Protocol details cross-checked against nicearrack/dsh-translator (<c>src/free-translate.js</c>,
/// commit <c>4975676b2d1be6d5aa96264e00bace780ec2506b</c>, MIT).
/// </summary>
internal static class TencentPublicTranslation
{
    private static readonly string ProcessClientKey =
        $"browser-chrome-131.0.0-Win32-{Guid.NewGuid():N}-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}";

    internal static string LanguageCode(string language, bool source)
    {
        var normalized = LanguageCatalog.Normalize(language);
        if (normalized == LanguageCatalog.Auto)
        {
            return source ? "auto" : "zh";
        }

        return normalized switch
        {
            "zh-CN" => "zh",
            "zh-TW" => "zh-tw",
            "en" => "en",
            "ja" => "ja",
            "ko" => "ko",
            "ru" => "ru",
            _ => throw new FreeTranslateException(
                FreeTranslateFailureKind.Unavailable,
                "腾讯交互翻译公共接口当前仅支持简体中文、繁体中文、英语、日语、韩语和俄语互译；其他语种请切换其他线路。"),
        };
    }

    internal static HttpRequestMessage BuildRequest(string source, string target, string text)
    {
        var from = LanguageCode(source, source: true);
        var to = LanguageCode(target, source: false);

        var payload = JsonSerializer.Serialize(new
        {
            header = new
            {
                fn = "auto_translation",
                client_key = ProcessClientKey,
            },
            type = "plain",
            model_category = "normal",
            source = new
            {
                lang = from,
                text_list = new[] { text },
            },
            target = new
            {
                lang = to,
            },
        });

        var request = new HttpRequestMessage(HttpMethod.Post, FreeEndpointCatalog.TencentTranslateUrl)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json"),
        };
        request.Headers.Referrer = new UriBuilder(FreeEndpointCatalog.TencentTranslateUrl)
        {
            Path = "/zh-CN/index",
            Query = string.Empty,
        }.Uri;
        return request;
    }

    internal static (string Translated, string Phonetic) ParseResponse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            return (string.Empty, string.Empty);
        }

        if (!root.TryGetProperty("header", out var header) || header.ValueKind != JsonValueKind.Object ||
            !header.TryGetProperty("ret_code", out var retCode) || retCode.ValueKind != JsonValueKind.String ||
            !string.Equals(retCode.GetString(), "succ", StringComparison.Ordinal))
        {
            return (string.Empty, string.Empty);
        }

        if (!root.TryGetProperty("auto_translation", out var translations) ||
            translations.ValueKind != JsonValueKind.Array ||
            translations.GetArrayLength() == 0)
        {
            return (string.Empty, string.Empty);
        }

        var parts = new List<string>();
        foreach (var item in translations.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                return (string.Empty, string.Empty);
            }
            var line = item.GetString() ?? string.Empty;
            parts.Add(line);
        }

        var combined = string.Join("\n", parts).Trim();
        return string.IsNullOrWhiteSpace(combined)
            ? (string.Empty, string.Empty)
            : (combined, string.Empty);
    }
}
