using System.Windows;
using System.Windows.Media;
using PopGlot.Windows.Services;
using PopGlot.Windows.Services.AiConnections;

namespace PopGlot.Windows;

public partial class TranslationPanelWindow
{
    internal static void ApplyCompactThemeTokensTo(ResourceDictionary resources)
    {
        var isHc = ThemeService.HighContrastTestOverride ?? SystemParameters.HighContrast;
        var isDark = ThemeService.IsDark;

        if (isHc)
        {
            var win = System.Windows.SystemColors.WindowColor;
            var text = System.Windows.SystemColors.WindowTextColor;
            var hi = System.Windows.SystemColors.HighlightColor;
            var hiText = System.Windows.SystemColors.HighlightTextColor;
            var gray = System.Windows.SystemColors.GrayTextColor;
            var hot = System.Windows.SystemColors.HotTrackColor;

            SetBrush(resources, "CpCanvasBrush", win);
            SetBrush(resources, "CpRailBrush", win);
            SetBrush(resources, "CpSurfaceBrush", win);
            SetBrush(resources, "CpSubtleBrush", win);
            SetBrush(resources, "CpHoverBrush", win);
            SetBrush(resources, "CpBorderBrush", text);
            SetBrush(resources, "CpBorderStrongBrush", text);
            SetBrush(resources, "CpFgBrush", text);
            SetBrush(resources, "CpFgMutedBrush", text);
            SetBrush(resources, "CpFgDimBrush", gray);
            SetBrush(resources, "CpAccentBrush", hi);
            SetBrush(resources, "CpAccentSoftBrush", win);
            SetBrush(resources, "CpAccentBorderBrush", hi);
            SetBrush(resources, "CpPrimaryBrush", hi);
            SetBrush(resources, "CpPrimaryHoverBrush", hi);
            SetBrush(resources, "CpPrimaryFgBrush", hiText);
            SetBrush(resources, "CpOkBrush", hi);
            SetBrush(resources, "CpWarnBrush", hot);
            SetBrush(resources, "CpDangerBrush", hot);
            SetBrush(resources, "CpKbdBgBrush", win);
            return;
        }

        if (isDark)
        {
            SetBrush(resources, "CpCanvasBrush", "#1B1B1B");
            SetBrush(resources, "CpRailBrush", "#1E1E1E");
            SetBrush(resources, "CpSurfaceBrush", "#242424");
            SetBrush(resources, "CpSubtleBrush", "#2A2A2A");
            SetBrush(resources, "CpHoverBrush", "#333333");
            SetBrush(resources, "CpBorderBrush", "#363636");
            SetBrush(resources, "CpBorderStrongBrush", "#505050");
            SetBrush(resources, "CpFgBrush", "#EFEFEF");
            SetBrush(resources, "CpFgMutedBrush", "#B0B0B0");
            SetBrush(resources, "CpFgDimBrush", "#949494");
            SetBrush(resources, "CpAccentBrush", "#6EA8E5");
            SetBrush(resources, "CpAccentSoftBrush", Color.FromArgb(33, 110, 168, 229));
            SetBrush(resources, "CpAccentBorderBrush", Color.FromArgb(92, 110, 168, 229));
            SetBrush(resources, "CpPrimaryBrush", "#2563B8");
            SetBrush(resources, "CpPrimaryHoverBrush", "#1E54A0");
            SetBrush(resources, "CpPrimaryFgBrush", "#FFFFFF");
            SetBrush(resources, "CpOkBrush", "#5DAE7C");
            SetBrush(resources, "CpWarnBrush", "#CCA04B");
            SetBrush(resources, "CpDangerBrush", "#DF707A");
            SetBrush(resources, "CpKbdBgBrush", "#2B2B2B");
        }
        else
        {
            SetBrush(resources, "CpCanvasBrush", "#F3F5F8");
            SetBrush(resources, "CpRailBrush", "#ECEFF4");
            SetBrush(resources, "CpSurfaceBrush", "#FFFFFF");
            SetBrush(resources, "CpSubtleBrush", "#F7F9FB");
            SetBrush(resources, "CpHoverBrush", "#E7ECF2");
            SetBrush(resources, "CpBorderBrush", "#D5DCE5");
            SetBrush(resources, "CpBorderStrongBrush", "#98A3B3");
            SetBrush(resources, "CpFgBrush", "#181B20");
            SetBrush(resources, "CpFgMutedBrush", "#495260");
            SetBrush(resources, "CpFgDimBrush", "#5D6777");
            SetBrush(resources, "CpAccentBrush", "#185ABD");
            SetBrush(resources, "CpAccentSoftBrush", Color.FromArgb(20, 24, 90, 189));
            SetBrush(resources, "CpAccentBorderBrush", Color.FromArgb(82, 24, 90, 189));
            SetBrush(resources, "CpPrimaryBrush", "#185ABD");
            SetBrush(resources, "CpPrimaryHoverBrush", "#124799");
            SetBrush(resources, "CpPrimaryFgBrush", "#FFFFFF");
            SetBrush(resources, "CpOkBrush", "#1E7A46");
            SetBrush(resources, "CpWarnBrush", "#946108");
            SetBrush(resources, "CpDangerBrush", "#B42732");
            SetBrush(resources, "CpKbdBgBrush", "#EAEEF3");
        }
    }

    private void ApplyCompactThemeTokens() => ApplyCompactThemeTokensTo(Resources);

    private static void SetBrush(ResourceDictionary resources, string key, string hex) =>
        SetBrush(resources, key, (Color)ColorConverter.ConvertFromString(hex)!);

    private static void SetBrush(ResourceDictionary resources, string key, Color color)
    {
        if (resources[key] is SolidColorBrush existing && !existing.IsFrozen)
        {
            existing.Color = color;
            return;
        }
        resources[key] = new SolidColorBrush(color);
    }

    internal static Geometry ResolveCompactBrandGeometry(string brandKey, Geometry fallback)
    {
        var pathData = brandKey switch
        {
            "openai" => "M12 2.4a4.5 4.5 0 0 1 3.9 2.2 4.5 4.5 0 0 1 4.5 4 4.5 4.5 0 0 1-1.2 5.3 4.5 4.5 0 0 1-3.9 5.2 4.5 4.5 0 0 1-5.5-1.1 4.5 4.5 0 0 1-5-4.1 4.5 4.5 0 0 1 1.3-5.3 4.5 4.5 0 0 1 5.9-6.2zm0 6.1L9 10.2v3.6l3 1.7 3-1.7v-3.6z",
            "claude" => "M12 2 13.5 8.6 19.2 4.8 15.4 10.5 22 12l-6.6 1.5 3.8 5.7-5.7-3.8L12 22l-1.5-6.6-5.7 3.8 3.8-5.7L2 12l6.6-1.5-3.8-5.7 5.7 3.8z",
            "deepseek" => "M2.6 14.2c1.6-1.1 2.5-3.1 2.1-5.2 2 .8 3.4 1.9 4.4 2.9 2-4.2 6.9-5.4 10.7-2.9 1.7 1.1 2.4 3.2 1.5 5.4-1.5 3.7-6.2 5.5-11 4.7-3.2-.6-5.9-2.4-7.7-4.9zm14.2-2.4a1.1 1.1 0 1 0 0 2.2 1.1 1.1 0 0 0 0-2.2z",
            "gemini" => "M12 2c.7 5.6 4.4 9.3 10 10-5.6.7-9.3 4.4-10 10-.7-5.6-4.4-9.3-10-10 5.6-.7 9.3-4.4 10-10z",
            "qwen" => "M12 2.5 20.5 7.4v9.2L12 21.5 3.5 16.6V7.4zM12 6l-5.4 3.1v5.8L12 18l5.4-3.1V9.1zm0 3a3 3 0 1 1 0 6 3 3 0 0 1 0-6z",
            "kimi" => "M14.8 3.2a8.8 8.8 0 1 0 6 14.2A7.2 7.2 0 0 1 14.8 3.2zm2.7 3.3 1 2.2 2.2 1-2.2 1-1 2.2-1-2.2-2.2-1 2.2-1z",
            "doubao" => "M12 3.5c4.8 0 8.5 3.5 8.5 8.2 0 4.9-3.7 8.8-8.5 8.8s-8.5-3.9-8.5-8.8C3.5 7 7.2 3.5 12 3.5zm-3 6.5a1.4 1.4 0 1 0 0 2.8 1.4 1.4 0 0 0 0-2.8zm6 0a1.4 1.4 0 1 0 0 2.8 1.4 1.4 0 0 0 0-2.8z",
            "route:deepl" or "deepl" => "M12 2.5 20 7v10l-8 4.5L4 17V7zm0 4L7.5 9.1 12 11.7l4.5-2.6zm0 6.9-4.5 2.6L12 18.6l4.5-2.6z",
            "route:bing" or "bing" => "m7 3.5 3.6 2.3v5.4l6.9 3v4L10.6 21 7 18.8zm3.6 9.3v4.6l4.2-1.6z",
            "ollama" => "m7.5 3.5 2.5 4.5h4l2.5-4.5 1.5 6c1.2 1.3 1.5 3.3 1 5.5-.7 3.2-3.5 5.5-7 5.5s-6.3-2.3-7-5.5c-.5-2.2-.2-4.2 1-5.5z",
            "mistral" => "M4 5h4v4H4zm12 0h4v4h-4zM4 9h6v4H4zm10 0h6v4h-6zM8 13h8v3H8zM4 16h4v4H4zm12 0h4v4h-4z",
            "grok" => "M5 19 19 5h-3.2L5 15.8zm3.8 0L19 8.8V19h-2.5v-4.2L12.3 19z",
            "route:caiyun" or "caiyun" => "M7.5 18.5h9.2a4.3 4.3 0 0 0 .6-8.5A6 6 0 0 0 6 11.2 3.8 3.8 0 0 0 7.5 18.5z",
            "route:google" or "google" => "M12.2 10.6h8.4c.2.7.3 1.5.3 2.3 0 4.9-3.4 8.1-8.7 8.1A9 9 0 1 1 12.2 3c2.5 0 4.6.9 6.2 2.4L15.9 7.8c-1-.9-2.2-1.4-3.7-1.4a5.6 5.6 0 1 0 0 11.2c2.9 0 4.7-1.4 5.2-3.7h-5.2z",
            "route:tencent" or "tencent" => "M5 5h14v3.2h-5.3v11.3h-3.4V8.2H5z",
            "route:volcengine" or "volcengine" => "M3.5 19 9.8 7.5 13 13.2 15.2 9.5 20.5 19zm8.5-15.5 1.5 3h-3z",
            _ => null,
        };
        if (pathData is null)
        {
            return fallback;
        }
        var geo = Geometry.Parse(pathData);
        geo.Freeze();
        return geo;
    }

    internal static string ResolveCurrentSingleBrandKey()
    {
        try
        {
            var config = ProfileManager.Load();
            var shell = ShellSettingsStore.Load();
            if (!config.PreferFreeEngine && config.TryGetActiveProfile() is { } activeProfile)
            {
                return ResolveBrandKeyForProfile(activeProfile);
            }
            if (shell.FreeEngineProvider == FreeEngineProvider.Custom)
            {
                var custom = CustomTranslationApi.LoadActive(shell.ActiveCustomTranslationApiId);
                return ResolveBrandKeyForCustomApi(custom.Name, custom.Endpoint);
            }
            return ResolveBrandKeyForFreeProvider(shell.FreeEngineProvider);
        }
        catch
        {
            return "custom";
        }
    }
}
