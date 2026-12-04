using System.Windows;
using System.Windows.Media;

namespace PopGlot.Windows.Services;

internal sealed record BrandVisual(
    Geometry Icon,
    Brush IconForeground,
    Brush IconBackground);

internal static class BrandVisualCatalog
{
    private static readonly Dictionary<string, string> BrandIconKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["openai"] = "IconBrandOpenAi",
        ["claude"] = "IconBrandClaude",
        ["gemini"] = "IconBrandGemini",
        ["deepseek"] = "IconBrandDeepSeek",
        ["ollama"] = "IconBrandOllama",
        ["lm-studio"] = "IconBrandLmStudio",
        ["siliconflow"] = "IconBrandSiliconFlow",
        ["zhipu"] = "IconBrandZhipu",
        ["groq"] = "IconBrandGroq",
        ["openrouter"] = "IconBrandOpenRouter",
        ["litellm"] = "IconBrandLiteLlm",
        ["codex"] = "IconBrandCodex",
        ["omp"] = "IconBrandOmp",
        ["route:auto"] = "IconRouteAuto",
        ["route:bing"] = "IconRouteBing",
        ["route:youdao"] = "IconRouteYoudao",
        ["route:mymemory"] = "IconRouteMyMemory",
        ["route:yandex"] = "IconRouteYandex",
        ["route:tencent"] = "IconRouteTencent",
        ["route:volcengine"] = "IconRouteVolcengine",
        ["route:google"] = "IconRouteGoogle",
        ["route:deepl"] = "IconRouteDeepL",
        ["route:libre"] = "IconRouteLibre",
        ["route:caiyun"] = "IconRouteCustomApi",
        ["custom"] = "IconRouteCustomApi",
    };

    private static Brush ResolveResourceBrush(string key, Brush fallback) =>
        Application.Current?.TryFindResource(key) as Brush ?? fallback;

    internal static BrandVisual Resolve(string key, bool highlight = false)
    {
        var iconKey = BrandIconKeys.TryGetValue(key, out var found)
            ? found
            : BrandIconKeys["custom"];
        var geo = Application.Current?.TryFindResource(iconKey) as Geometry
            ?? Geometry.Empty;
        var fg = highlight
            ? ResolveResourceBrush("AccentBrush", Brushes.CornflowerBlue)
            : ResolveResourceBrush("TextSecondaryBrush", Brushes.Gray);
        var bg = highlight
            ? ResolveResourceBrush("AccentSoftBrush", Brushes.Transparent)
            : ResolveResourceBrush("SurfaceRaisedBrush", Brushes.Transparent);
        return new BrandVisual(geo, fg, bg);
    }
}
