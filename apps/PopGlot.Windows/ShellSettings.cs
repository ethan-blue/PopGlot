using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Security.Cryptography;
using System.Windows.Input;
using PopGlot.Windows.Services;

namespace PopGlot.Windows;

internal enum HotkeyAction
{
    TranslateSelection,
    CaptureScreen,
    ClosePanel,
    ShowWindow,
    QuickSearch,
    CaptureFixedRegion,
}

internal enum ThemePreference
{
    System,
    Light,
    Dark,
}

internal enum LiveTranslateScope
{
    FreeEngineOnly,
    AllEngines,
}

internal enum QuickSearchWindowMode
{
    Compact,
    Expanded,
}

internal enum NetworkProxyMode
{
    System,
    Direct,
    Custom,
}

/// <summary>
/// A factory default global hotkey that was safely disabled to avoid conflict
/// with system/external applications or user-customized shortcuts.
/// </summary>
internal readonly record struct DisabledDefaultHotkey(
    HotkeyAction Action,
    HotkeyBinding Binding,
    string? ConflictReason = null)
{

    public static implicit operator (HotkeyAction Action, HotkeyBinding Binding)(DisabledDefaultHotkey item) =>
        (item.Action, item.Binding);

    public static implicit operator DisabledDefaultHotkey((HotkeyAction Action, HotkeyBinding Binding) item) =>
        new(item.Action, item.Binding);
}

/// <summary>
/// One global hotkey, stored as a portable "Ctrl+Alt+W" string.
/// </summary>
/// <remarks>
/// The previous build offered a fixed list of six combinations, so a user whose
/// combination was taken by another app had no way out. Any modifier + key
/// combination is accepted now, validated the same way Windows validates it.
/// </remarks>
internal sealed record HotkeyBinding(uint Modifiers, uint VirtualKey)
{
    public const uint ModAlt = 0x0001;
    public const uint ModControl = 0x0002;
    public const uint ModShift = 0x0004;
    public const uint ModWin = 0x0008;

    // Conflict-free global hotkey defaults (Ctrl+Alt+Shift+... avoids WeChat/QQ/VS Code/Chrome/IDE/IME defaults).
    public static HotkeyBinding SelectionDefault => new(ModControl | ModAlt | ModShift, 0x44); // Ctrl+Alt+Shift+D
    public static HotkeyBinding ScreenshotDefault => new(ModControl | ModAlt | ModShift, 0x53); // Ctrl+Alt+Shift+S
    public static HotkeyBinding FixedRegionDefault => new(ModControl | ModAlt | ModShift, 0x46); // Ctrl+Alt+Shift+F
    public static HotkeyBinding QuickSearchDefault => new(ModControl | ModAlt | ModShift, 0x51); // Ctrl+Alt+Shift+Q
    public static HotkeyBinding ShowWindowDefault => new(ModControl | ModAlt | ModShift, 0x4F); // Ctrl+Alt+Shift+O
    public static HotkeyBinding CloseDefault => new(ModControl | ModAlt | ModShift, 0x58); // Ctrl+Alt+Shift+X

    // Conflict-free in-app task shortcut defaults (Alt+Shift+... avoids Ctrl+S/R/T/P/L/M/K/1/2 browser & editor conflicts).
    public static HotkeyBinding InterfaceTranslateDefault => new(ModControl, 0x0D); // Ctrl+Enter
    public static HotkeyBinding InterfaceCopyResultDefault => new(ModAlt | ModShift, 0x43); // Alt+Shift+C
    public static HotkeyBinding InterfaceRetryDefault => new(ModAlt | ModShift, 0x52); // Alt+Shift+R
    public static HotkeyBinding InterfaceStarDefault => new(ModAlt | ModShift, 0x42); // Alt+Shift+B
    public static HotkeyBinding InterfaceSpeakDefault => new(ModAlt | ModShift, 0x50); // Alt+Shift+P
    public static HotkeyBinding InterfaceModelDefault => new(ModAlt | ModShift, 0x4D); // Alt+Shift+M
    public static HotkeyBinding InterfaceStyleDefault => new(ModAlt | ModShift, 0x59); // Alt+Shift+Y
    public static HotkeyBinding InterfaceSwapDefault => new(ModAlt | ModShift, 0x4C); // Alt+Shift+L
    public static HotkeyBinding InterfaceClearDefault => new(ModAlt | ModShift, 0x4B); // Alt+Shift+K
    public static HotkeyBinding InterfaceWorkbenchDefault => new(ModAlt | ModShift, 0x31); // Alt+Shift+1
    public static HotkeyBinding InterfaceLibraryDefault => new(ModAlt | ModShift, 0x32); // Alt+Shift+2
    public static HotkeyBinding InterfaceEnginesDefault => new(ModAlt | ModShift, 0x33); // Alt+Shift+3
    public static HotkeyBinding InterfaceSettingsDefault => new(ModAlt | ModShift, 0x34); // Alt+Shift+4
    public static HotkeyBinding InterfaceThemeDefault => new(ModAlt | ModShift, 0x54); // Alt+Shift+T

    /// <summary>
    /// Explicitly unbound: the action keeps working from its UI entry, just
    /// without a keyboard combination. Persisted as the literal "none".
    /// </summary>
    public static HotkeyBinding UnsetBinding => new(0, 0);

    public bool IsUnset => VirtualKey == 0 && Modifiers == 0;


    public string DisplayName
    {
        get
        {
            if (IsUnset)
            {
                return "未设置";
            }
            // Windows writes its own shortcuts Win-first ("Win+Shift+S"), so
            // that order is what users expect to read back.
            var parts = new List<string>(4);
            if ((Modifiers & ModWin) != 0) parts.Add("Win");
            if ((Modifiers & ModControl) != 0) parts.Add("Ctrl");
            if ((Modifiers & ModAlt) != 0) parts.Add("Alt");
            if ((Modifiers & ModShift) != 0) parts.Add("Shift");
            parts.Add(KeyName(VirtualKey));
            return string.Join("+", parts);
        }
    }

    /// <summary>A combination Windows will actually hand back to us.</summary>
    /// <remarks>
    /// Bare keys and Shift-only combinations would swallow ordinary typing
    /// system-wide, so at least one of Ctrl/Alt/Win is required—except
    /// dedicated function/capture keys (F1–F24 and PrintScreen) which do not
    /// interfere with typing and let users capture hover popups without
    /// dismissing menus with Alt.
    /// </remarks>
    public bool IsValid =>
        VirtualKey != 0 &&
        !IsModifierKey(VirtualKey) &&
        ((Modifiers & (ModControl | ModAlt | ModWin)) != 0 || IsStandaloneAllowedKey(VirtualKey));

    public static bool IsStandaloneAllowedKey(uint virtualKey) =>
        virtualKey is (>= 0x70 and <= 0x87) or 0x2C;

    public static bool IsModifierKey(uint virtualKey) => virtualKey is
        0x10 or 0x11 or 0x12 or 0x5B or 0x5C or // Shift, Ctrl, Alt, LWin, RWin
        0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5;

    private static string KeyName(uint virtualKey) => virtualKey switch
    {
        0x20 => "Space",
        0x0D => "Enter",
        0x09 => "Tab",
        0x1B => "Esc",
        0x2C => "PrintScreen",
        0xBC => ",",
        0xBE => ".",
        0xBF => "/",
        0xBA => ";",
        0xDE => "'",
        0xDB => "[",
        0xDD => "]",
        0xDC => "\\",
        0xBD => "-",
        0xBB => "=",
        0xC0 => "`",
        _ => FriendlyKeyName(virtualKey),
    };

    private static string FriendlyKeyName(uint virtualKey)
    {
        var key = KeyInterop.KeyFromVirtualKey((int)virtualKey);
        var name = key.ToString();
        // WPF spells the digit row `D0`..`D9`, which reads as nonsense in a
        // shortcut label.
        if (name.Length == 2 && name[0] == 'D' && char.IsDigit(name[1]))
        {
            return name[1..];
        }
        return name;
    }

    /// <summary>
    /// Parses any user-typed or persisted shortcut string. Accepts both
    /// the new readable syntax ("Ctrl+Alt+W") and the legacy preset ids
    /// ("ctrl-alt-w", "ctrl-shift-t", etc.).
    /// </summary>
    public static HotkeyBinding Parse(string? input, HotkeyBinding fallback)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return fallback;
        }

        var text = input.Trim();
        if (text.Equals("none", StringComparison.OrdinalIgnoreCase) ||
            text.Equals("disabled", StringComparison.OrdinalIgnoreCase) ||
            text == "未设置")
        {
            return UnsetBinding;
        }

        var fromLegacy = ParseLegacyId(text);
        if (fromLegacy is not null)
        {
            return fromLegacy;
        }

        var tokens = text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0)
        {
            return fallback;
        }

        uint modifiers = 0;
        uint virtualKey = 0;
        foreach (var raw in tokens)
        {
            var token = raw.ToLowerInvariant();
            switch (token)
            {
                case "ctrl" or "control":
                    modifiers |= ModControl;
                    break;
                case "alt":
                    modifiers |= ModAlt;
                    break;
                case "shift":
                    modifiers |= ModShift;
                    break;
                case "win" or "windows" or "super":
                    modifiers |= ModWin;
                    break;
                default:
                    virtualKey = ParseKeyName(raw);
                    break;
            }
        }

        var candidate = new HotkeyBinding(modifiers, virtualKey);
        return candidate.IsValid ? candidate : fallback;
    }

    private static uint ParseKeyName(string name)
    {
        var upper = name.Trim().ToUpperInvariant();
        if (upper.Length == 1)
        {
            var ch = upper[0];
            if (ch is >= 'A' and <= 'Z' or >= '0' and <= '9')
            {
                return ch;
            }
            return ch switch
            {
                ' ' => 0x20,
                ',' => 0xBC,
                '.' => 0xBE,
                '/' => 0xBF,
                ';' => 0xBA,
                '\'' => 0xDE,
                '[' => 0xDB,
                ']' => 0xDD,
                '\\' => 0xDC,
                '-' => 0xBD,
                '=' => 0xBB,
                '`' => 0xC0,
                _ => 0,
            };
        }

        return upper switch
        {
            "SPACE" => 0x20,
            "ENTER" or "RETURN" => 0x0D,
            "TAB" => 0x09,
            "ESC" or "ESCAPE" => 0x1B,
            "PRINTSCREEN" or "PRTSC" or "PRINT_SCREEN" or "SNAPSHOT" => 0x2C,
            _ => Enum.TryParse<Key>(upper, ignoreCase: true, out var wpfKey)
                ? (uint)KeyInterop.VirtualKeyFromKey(wpfKey)
                : 0,
        };
    }

    private static HotkeyBinding? ParseLegacyId(string id) => id.ToLowerInvariant() switch
    {
        "ctrl-alt-w" => SelectionDefault,
        "ctrl-alt-space" => ScreenshotDefault,
        "ctrl-alt-x" => CloseDefault,
        "ctrl-alt-o" => ShowWindowDefault,
        "ctrl-alt-q" => QuickSearchDefault,
        "ctrl-shift-f" => new(ModControl | ModShift, 0x46),
        "ctrl-shift-t" => new(ModControl | ModShift, 0x54),
        "ctrl-shift-x" => new(ModControl | ModShift, 0x58),
        _ => null,
    };

    public string Serialize() => IsUnset ? "none" : DisplayName;
}

internal sealed record ShellSettings(
    int SchemaVersion,
    HotkeyBinding SelectionHotkey,
    HotkeyBinding ScreenshotHotkey,
    HotkeyBinding CloseHotkey,
    bool HistoryEnabled,
    ThemePreference Theme,
    // C05/F08: default OFF — focus loss never destroys a panel session;
    // users who want auto-hide opt in explicitly.
    bool ClosePanelOnFocusLoss = false,
    bool CopyTranslationAutomatically = false,
    bool StartWithWindows = false,
    HotkeyBinding? ShowWindowHotkey = null,
    FreeEngineConsent FreeEngineConsent = FreeEngineConsent.Unset,
    bool CloseHintShown = false,
    bool CloudSpeechEnabled = false,
    bool CloseMainWindowToTray = true,
    // 首次引导闸门：只有全新安装（从未有过设置文件）才是 false。升级与
    // 一键同意一样活在表单之外，任何设置保存都不得把老用户拉回引导。
    bool HasCompletedOnboarding = false,
    HotkeyBinding? QuickSearchHotkey = null,
    // Which public text service the free engine may contact. Missing on
    // older files means Google, the only choice those builds had; fresh
    // installs default to Auto.
    FreeEngineProvider FreeEngineProvider = FreeEngineProvider.Auto,
    // 0.1.25 自我迭代：GitHub Issue 诊断上报授权。默认关闭；旧配置文件缺少
    // 该字段时同样读作 false，升级绝不隐式授予上传许可。
    bool IssueUploadConsent = false,
    // Missing interface bindings retain the defaults when upgrading.
    HotkeyBinding? InterfaceModelHotkey = null,
    HotkeyBinding? InterfaceStyleHotkey = null,
    HotkeyBinding? InterfaceSwapHotkey = null,
    HotkeyBinding? InterfaceWorkbenchHotkey = null,
    HotkeyBinding? InterfaceLibraryHotkey = null,
    HotkeyBinding? InterfaceSettingsHotkey = null,
    HotkeyBinding? InterfaceTranslateHotkey = null,
    HotkeyBinding? InterfaceSpeakHotkey = null,
    // 0.1.35：启动时是否静默查一次 GitHub Releases（只提示，不自动下载安装）。
    bool CheckUpdatesEnabled = true,
    // 0.1.43：实时输入翻译、极速查词窗体模式与代理设置。
    bool LiveTranslateEnabled = true,
    int LiveTranslateDelayMs = 500,
    LiveTranslateScope LiveTranslateScope = LiveTranslateScope.FreeEngineOnly,
    QuickSearchWindowMode QuickSearchWindowMode = QuickSearchWindowMode.Compact,
    double QuickSearchExpandedWidth = 660,
    double QuickSearchExpandedHeight = 520,
    NetworkProxyMode NetworkProxyMode = NetworkProxyMode.System,
    string? CustomProxyUrl = null,
    bool ProxyBypassLocal = true,
    bool ProxyBypassDomesticRoutes = true,
    HotkeyBinding? FixedRegionHotkey = null,
    FixedRegionPresetList? FixedCaptureRegions = null,
    string? ActiveFixedRegionId = null,
    IReadOnlyList<string>? DisabledFreeRoutes = null,
    string? ActiveCustomTranslationApiId = null,
    ComparisonSettings? TranslationComparison = null,
    bool FloatingTriggerEnabled = false,
    bool DoubleCopyTranslateEnabled = true,
    HotkeyBinding? InterfaceCopyResultHotkey = null,
    HotkeyBinding? InterfaceRetryHotkey = null,
    HotkeyBinding? InterfaceStarHotkey = null,
    HotkeyBinding? InterfaceClearHotkey = null,
    HotkeyBinding? InterfaceEnginesHotkey = null,
    HotkeyBinding? InterfaceThemeHotkey = null)
{
    public const int DefaultLiveTranslateDelayMs = 500;
    public const double DefaultQuickSearchExpandedWidth = 660;
    public const double DefaultQuickSearchExpandedHeight = 520;

    internal static int NormalizeLiveTranslateDelayMs(int value) => value switch
    {
        <= 400 => 300,
        >= 650 => 800,
        _ => 500,
    };

    internal static double NormalizeQuickSearchExpandedWidth(double value) =>
        double.IsFinite(value) ? Math.Clamp(value, 480, 1200) : DefaultQuickSearchExpandedWidth;

    internal static double NormalizeQuickSearchExpandedHeight(double value) =>
        double.IsFinite(value) ? Math.Clamp(value, 360, 1000) : DefaultQuickSearchExpandedHeight;

    internal static string DisplayProxyUrl(string? raw) =>
        Uri.TryCreate(raw, UriKind.Absolute, out var uri)
            ? new UriBuilder(uri) { UserName = "", Password = "" }.Uri.AbsoluteUri
            : string.Empty;

    internal static string? PreserveProxyCredentials(string? candidate, string? original) =>
        candidate is not null && Uri.TryCreate(candidate, UriKind.Absolute, out var uri) && uri.UserInfo.Length == 0 && DisplayProxyUrl(original) == uri.AbsoluteUri ? original : candidate;
    internal static string? NormalizeCustomProxyUrl(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    internal static (FixedRegionPresetList Regions, string? ActiveId) NormalizeFixedRegions(
        IEnumerable<FixedCaptureRegion>? regions,
        string? activeId) =>
        FixedRegionResolver.Normalize(regions, activeId);

    internal static readonly FreeEngineProvider[] AutoEligibleFreeProviders =
    [
        FreeEngineProvider.Google,
        FreeEngineProvider.Bing,

        FreeEngineProvider.MyMemory,
    ];

    internal bool HasAnyAutoFreeRouteEnabled() =>
        FreeEngineConsent != FreeEngineConsent.Denied &&
        AutoEligibleFreeProviders.Any(fp => !IsConcreteFreeRouteDisabled(fp));

    internal bool IsFreeRouteDisabled(FreeEngineProvider provider) =>
        provider == FreeEngineProvider.Auto
            ? AutoEligibleFreeProviders.All(IsConcreteFreeRouteDisabled)
            : IsConcreteFreeRouteDisabled(provider);

    private bool IsConcreteFreeRouteDisabled(FreeEngineProvider provider) =>
        provider == FreeEngineProvider.Youdao ||
        DisabledFreeRoutes is { Count: > 0 } list &&
        list.Any(item => string.Equals(item, provider.ToString(), StringComparison.OrdinalIgnoreCase));

    internal ShellSettings WithFreeRouteEnabled(FreeEngineProvider provider, bool enabled)
    {
        if (provider == FreeEngineProvider.Auto)
        {
            return this;
        }
        var current = (DisabledFreeRoutes ?? []).ToList();
        var key = provider.ToString();
        current.RemoveAll(x => string.Equals(x, key, StringComparison.OrdinalIgnoreCase));
        if (!enabled)
        {
            current.Add(key);
        }
        var nextComparison = TranslationComparison;
        if (!enabled && nextComparison is not null)
        {
            nextComparison = ComparisonSettings.NormalizeForPersistence(
                nextComparison.PruneUnavailable(r =>
                    r.Kind != ComparisonEngineKind.FreeProvider ||
                    !string.Equals(r.Id, key, StringComparison.OrdinalIgnoreCase)));
        }
        return this with
        {
            DisabledFreeRoutes = current.Count > 0 ? current : null,
            TranslationComparison = nextComparison,
        };
    }

    public HotkeyBinding QuickSearchHotkey { get; init; } =
        QuickSearchHotkey ?? HotkeyBinding.QuickSearchDefault;

    public HotkeyBinding FixedRegionHotkey { get; init; } =
        FixedRegionHotkey ?? HotkeyBinding.FixedRegionDefault;

    public FixedRegionPresetList FixedCaptureRegions { get; init; } =
        FixedCaptureRegions ?? FixedRegionPresetList.Empty;

    [JsonIgnore]
    public FixedCaptureRegion? ActiveFixedRegion
    {
        get
        {
            var regions = FixedCaptureRegions;
            if (regions is null || regions.Count == 0)
            {
                return null;
            }
            if (!string.IsNullOrWhiteSpace(ActiveFixedRegionId))
            {
                for (var i = 0; i < regions.Count; i++)
                {
                    if (string.Equals(regions[i].Id, ActiveFixedRegionId, StringComparison.OrdinalIgnoreCase))
                    {
                        return regions[i];
                    }
                }
            }
            return regions[0];
        }
    }

    public HotkeyBinding ShowWindowHotkey { get; init; } =
        ShowWindowHotkey ?? HotkeyBinding.ShowWindowDefault;

    public HotkeyBinding InterfaceModelHotkey { get; init; } =
        InterfaceModelHotkey ?? HotkeyBinding.InterfaceModelDefault;

    public HotkeyBinding InterfaceStyleHotkey { get; init; } =
        InterfaceStyleHotkey ?? HotkeyBinding.InterfaceStyleDefault;

    public HotkeyBinding InterfaceSwapHotkey { get; init; } =
        InterfaceSwapHotkey ?? HotkeyBinding.InterfaceSwapDefault;

    public HotkeyBinding InterfaceWorkbenchHotkey { get; init; } =
        InterfaceWorkbenchHotkey ?? HotkeyBinding.InterfaceWorkbenchDefault;
    public HotkeyBinding InterfaceLibraryHotkey { get; init; } =
        InterfaceLibraryHotkey ?? HotkeyBinding.InterfaceLibraryDefault;
    public HotkeyBinding InterfaceSettingsHotkey { get; init; } =
        InterfaceSettingsHotkey ?? HotkeyBinding.InterfaceSettingsDefault;
    public HotkeyBinding InterfaceTranslateHotkey { get; init; } =
        InterfaceTranslateHotkey ?? HotkeyBinding.InterfaceTranslateDefault;
    public HotkeyBinding InterfaceSpeakHotkey { get; init; } =
        InterfaceSpeakHotkey ?? HotkeyBinding.InterfaceSpeakDefault;
    public HotkeyBinding InterfaceCopyResultHotkey { get; init; } =
        InterfaceCopyResultHotkey ?? HotkeyBinding.InterfaceCopyResultDefault;
    public HotkeyBinding InterfaceRetryHotkey { get; init; } =
        InterfaceRetryHotkey ?? HotkeyBinding.InterfaceRetryDefault;
    public HotkeyBinding InterfaceStarHotkey { get; init; } =
        InterfaceStarHotkey ?? HotkeyBinding.InterfaceStarDefault;
    public HotkeyBinding InterfaceClearHotkey { get; init; } =
        InterfaceClearHotkey ?? HotkeyBinding.InterfaceClearDefault;
    public HotkeyBinding InterfaceEnginesHotkey { get; init; } =
        InterfaceEnginesHotkey ?? HotkeyBinding.InterfaceEnginesDefault;
    public HotkeyBinding InterfaceThemeHotkey { get; init; } =
        InterfaceThemeHotkey ?? HotkeyBinding.InterfaceThemeDefault;

    public const int CurrentSchemaVersion = 3;

    public static ShellSettings Default => new(
        CurrentSchemaVersion,
        HotkeyBinding.SelectionDefault,
        HotkeyBinding.ScreenshotDefault,
        HotkeyBinding.CloseDefault,
        HistoryEnabled: true,
        ThemePreference.System,
        ClosePanelOnFocusLoss: false,
        CopyTranslationAutomatically: false,
        StartWithWindows: false,
        ShowWindowHotkey: HotkeyBinding.ShowWindowDefault,
        // 0.1.35：内置免费引擎默认允许（Unset 语义同上），用户无需先去设置页授权。
        FreeEngineConsent: FreeEngineConsent.Allowed,
        CloseHintShown: false,
        CloudSpeechEnabled: false,
        CloseMainWindowToTray: true,
        HasCompletedOnboarding: false,
        QuickSearchHotkey: HotkeyBinding.QuickSearchDefault,
        InterfaceModelHotkey: HotkeyBinding.InterfaceModelDefault,
        InterfaceStyleHotkey: HotkeyBinding.InterfaceStyleDefault,
        InterfaceSwapHotkey: HotkeyBinding.InterfaceSwapDefault,
        FixedRegionHotkey: HotkeyBinding.FixedRegionDefault,
        FixedCaptureRegions: FixedRegionPresetList.Empty,
        ActiveFixedRegionId: null);

    public static HotkeyBinding GetDefault(HotkeyAction action) => action switch
    {
        HotkeyAction.TranslateSelection => HotkeyBinding.SelectionDefault,
        HotkeyAction.CaptureScreen => HotkeyBinding.ScreenshotDefault,
        HotkeyAction.ClosePanel => HotkeyBinding.CloseDefault,
        HotkeyAction.ShowWindow => HotkeyBinding.ShowWindowDefault,
        HotkeyAction.QuickSearch => HotkeyBinding.QuickSearchDefault,
        HotkeyAction.CaptureFixedRegion => HotkeyBinding.FixedRegionDefault,
        _ => HotkeyBinding.UnsetBinding,
    };

    public HotkeyBinding GetHotkey(HotkeyAction action) => action switch
    {
        HotkeyAction.TranslateSelection => SelectionHotkey,
        HotkeyAction.CaptureScreen => ScreenshotHotkey,
        HotkeyAction.ClosePanel => CloseHotkey,
        HotkeyAction.ShowWindow => ShowWindowHotkey,
        HotkeyAction.QuickSearch => QuickSearchHotkey,
        HotkeyAction.CaptureFixedRegion => FixedRegionHotkey,
        _ => HotkeyBinding.UnsetBinding,
    };

    public bool IsDefault(HotkeyAction action) =>
        GetHotkey(action) == GetDefault(action);

    public ShellSettings WithHotkey(HotkeyAction action, HotkeyBinding binding) => action switch
    {
        HotkeyAction.TranslateSelection => this with { SelectionHotkey = binding },
        HotkeyAction.CaptureScreen => this with { ScreenshotHotkey = binding },
        HotkeyAction.ClosePanel => this with { CloseHotkey = binding },
        HotkeyAction.ShowWindow => this with { ShowWindowHotkey = binding },
        HotkeyAction.QuickSearch => this with { QuickSearchHotkey = binding },
        HotkeyAction.CaptureFixedRegion => this with { FixedRegionHotkey = binding },
        _ => this,
    };

    /// <summary>
    /// When auto-disabling occupied defaults is enabled (e.g. startup/upgrade),
    /// user customization intent takes priority: any factory default global hotkey
    /// that conflicts with a user-customized global or interface shortcut is safely
    /// disabled (unset).
    /// </summary>
    internal ShellSettings DisableFactoryDefaultsConflictingWithCustom(
        List<DisabledDefaultHotkey>? disabledList = null)
    {
        var current = this;

        var interfaceKeys = new (string Name, HotkeyBinding Binding)[]
        {
            ("切换当前引擎", current.InterfaceModelHotkey),
            ("切换译文风格", current.InterfaceStyleHotkey),
            ("互换源/目标语言", current.InterfaceSwapHotkey),
            ("切换到翻译页", current.InterfaceWorkbenchHotkey),
            ("切换到词库页", current.InterfaceLibraryHotkey),
            ("切换到引擎页", current.InterfaceEnginesHotkey),
            ("打开设置", current.InterfaceSettingsHotkey),
            ("执行翻译", current.InterfaceTranslateHotkey),
            ("朗读译文", current.InterfaceSpeakHotkey),
            ("复制译文", current.InterfaceCopyResultHotkey),
            ("重新翻译", current.InterfaceRetryHotkey),
            ("收藏生词", current.InterfaceStarHotkey),
            ("清空输入", current.InterfaceClearHotkey),
            ("切换深浅主题", current.InterfaceThemeHotkey),
        };

        var allActions = new[]
        {
            HotkeyAction.TranslateSelection,
            HotkeyAction.CaptureScreen,
            HotkeyAction.ClosePanel,
            HotkeyAction.ShowWindow,
            HotkeyAction.QuickSearch,
            HotkeyAction.CaptureFixedRegion,
        };

        foreach (var action in allActions)
        {
            if (!current.IsDefault(action))
            {
                continue;
            }

            var defaultBinding = current.GetHotkey(action);
            if (defaultBinding.IsUnset || !defaultBinding.IsValid)
            {
                continue;
            }

            string? conflictingTarget = null;

            // 1. Check against user-customized global hotkeys
            foreach (var otherAction in allActions)
            {
                if (otherAction == action)
                {
                    continue;
                }
                if (current.IsDefault(otherAction))
                {
                    continue;
                }

                var otherBinding = current.GetHotkey(otherAction);
                if (!otherBinding.IsUnset && otherBinding.IsValid &&
                    (otherBinding == defaultBinding ||
                     string.Equals(otherBinding.DisplayName, defaultBinding.DisplayName, StringComparison.OrdinalIgnoreCase)))
                {
                    conflictingTarget = ActionName(otherAction);
                    break;
                }
            }

            // 2. Check against user-customized interface shortcuts
            if (conflictingTarget is null)
            {
                foreach (var (name, ifaceBinding) in interfaceKeys)
                {
                    if (ifaceBinding.IsUnset || !ifaceBinding.IsValid)
                    {
                        continue;
                    }

                    if (ifaceBinding == defaultBinding ||
                        string.Equals(ifaceBinding.DisplayName, defaultBinding.DisplayName, StringComparison.OrdinalIgnoreCase))
                    {
                        conflictingTarget = name;
                        break;
                    }
                }
            }

            if (conflictingTarget is not null)
            {
                current = current.WithHotkey(action, HotkeyBinding.UnsetBinding);
                disabledList?.Add(new DisabledDefaultHotkey(
                    action,
                    defaultBinding,
                    $"与自定义快捷键“{conflictingTarget}”冲突"));
            }
        }

        return current;
    }

    public IReadOnlyDictionary<HotkeyAction, HotkeyBinding> Hotkeys
    {
        get
        {
            var dict = new Dictionary<HotkeyAction, HotkeyBinding>();
            void Add(HotkeyAction action, HotkeyBinding binding)
            {
                // An unset binding is a legitimate user choice, not an error:
                // it simply does not register and stays reachable from the UI.
                if (binding.IsValid)
                {
                    dict[action] = binding;
                }
            }
            Add(HotkeyAction.TranslateSelection, SelectionHotkey);
            Add(HotkeyAction.CaptureScreen, ScreenshotHotkey);
            Add(HotkeyAction.ClosePanel, CloseHotkey);
            Add(HotkeyAction.QuickSearch, QuickSearchHotkey);
            Add(HotkeyAction.ShowWindow, ShowWindowHotkey);
            Add(HotkeyAction.CaptureFixedRegion, FixedRegionHotkey);
            return dict;
        }
    }

    /// <summary>Returns the first problem with this set, or null when usable.</summary>
    public string? ValidateHotkeys()
    {
        foreach (var (action, binding) in Hotkeys)
        {
            if (!binding.IsValid)
            {
                return $"{ActionName(action)}的快捷键“{binding.DisplayName}”无效：需包含 Ctrl、Alt 或 Win，或使用 F1–F24 / PrintScreen。";
            }
            if (InterfaceKeys.IsFixedAction(binding))
            {
                return $"{ActionName(action)}的快捷键“{binding.DisplayName}”与系统保留快捷键冲突。";
            }
        }

        var duplicate = Hotkeys
            .GroupBy(pair => pair.Value.DisplayName, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicate is not null)
        {
            return $"快捷键 {duplicate.Key} 被重复用于{string.Join("、", duplicate.Select(pair => ActionName(pair.Key)))}。";
        }

        // All interface actions share one collision domain with global hotkeys.
        var interfaceKeys = new (string Name, HotkeyBinding Binding)[]
        {
            ("切换当前引擎", InterfaceModelHotkey),
            ("切换译文风格", InterfaceStyleHotkey),
            ("互换源/目标语言", InterfaceSwapHotkey),
            ("切换到翻译页", InterfaceWorkbenchHotkey),
            ("切换到词库页", InterfaceLibraryHotkey),
            ("切换到引擎页", InterfaceEnginesHotkey),
            ("打开设置", InterfaceSettingsHotkey),
            ("执行翻译", InterfaceTranslateHotkey),
            ("朗读译文", InterfaceSpeakHotkey),
            ("复制译文", InterfaceCopyResultHotkey),
            ("重新翻译", InterfaceRetryHotkey),
            ("收藏生词", InterfaceStarHotkey),
            ("清空输入", InterfaceClearHotkey),
            ("切换深浅主题", InterfaceThemeHotkey),
        };
        foreach (var (name, binding) in interfaceKeys)
        {
            if (binding.IsUnset)
            {
                continue;
            }
            if (!binding.IsValid)
            {
                return $"{name}的快捷键“{binding.DisplayName}”无效：需包含 Ctrl、Alt 或 Win，或使用 F1–F24 / PrintScreen。";
            }
            if (InterfaceKeys.IsReserved(binding))
            {
                return $"{name}的快捷键“{binding.DisplayName}”与固定操作或文本编辑快捷键冲突。";
            }
        }
        // Unset bindings share the display name “未设置”: they collide with
        // nothing (the map above already excludes them) and must never be
        // grouped as a duplicate, or disabling two shortcuts rejects the save.
        var allPairs = Hotkeys.Select(pair => (Label: ActionName(pair.Key), pair.Value))
            .Concat(interfaceKeys
                .Where(entry => !entry.Binding.IsUnset)
                .Select(entry => (Label: entry.Name, entry.Binding)));
        var interfaceDuplicate = allPairs
            .GroupBy(pair => pair.Item2.DisplayName, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(group => group.Count() > 1);
        return interfaceDuplicate is null
            ? null
            : $"快捷键 {interfaceDuplicate.Key} 被重复用于{string.Join("、", interfaceDuplicate.Select(pair => pair.Label))}。";
    }

    internal static string ActionName(HotkeyAction action) => action switch
    {
        HotkeyAction.TranslateSelection => "划词翻译",
        HotkeyAction.CaptureScreen => "截图翻译",
        HotkeyAction.ClosePanel => "关闭浮窗",
        HotkeyAction.ShowWindow => "打开主窗口",
        HotkeyAction.QuickSearch => "极速查词",
        HotkeyAction.CaptureFixedRegion => "固定区域翻译",
        _ => action.ToString(),
    };
}

internal static class ShellSettingsStore
{
    // Resolve lazily so an isolated/test data root installed before use cannot
    // be bypassed by an eager beforefieldinit static initializer.
    private static string DefaultSettingsPath => StoragePaths.ShellSettings;

    private static readonly object CacheLock = new();
    private static ShellSettings? _cachedSettings;
    private static string? _cachedSettingsPath;
    private static DateTime _cachedLastWriteUtc;
    private static long _cachedLength = -1;
    private static byte[]? _cachedHash;

    // ---- Zero-IO hot path (Wave 1B) --------------------------------------
    // `Load()` keeps its byte-identity contract: every call reads the file
    // and hashes it, so an external rewrite that preserves length AND pins
    // the timestamp is still detected. That contract costs a read + SHA-256
    // per call, which is far too much for the paths that run on every
    // translation, every UI render and every HTTP send-boundary re-check
    // (ProxyConfig.FromCurrentSettings, OutboundPolicy, EngineWording…).
    //
    // `Current` serves the last snapshot Load/Save produced with ZERO
    // filesystem work. Freshness comes from two sources instead of polling:
    //   1. Save/Update update the snapshot synchronously under CacheLock; and
    //   2. an optional FileSystemWatcher on the config directory marks the
    //      snapshot dirty the moment another process rewrites, renames or
    //      deletes windows-shell.json (and on any watcher error, so a lost
    //      notification can only cost a re-read, never a stale answer).
    // The watcher fires asynchronously, so a write landing between the write
    // and the notification is still served stale for a few ms — the same
    // window a polling reader has. Any dirty flag forces the next Current to
    // fall through to the full Load() (which re-establishes byte identity).
    private static FileSystemWatcher? _watcher;
    private static string? _watcherDirectory;
    private static string? _watcherPath;
    private static volatile bool _hotPathDirty = true;

    /// <summary>
    /// Zero-IO view of the current settings for hot paths (per-translation,
    /// per-render, per-send). Returns the cached snapshot without touching
    /// disk or computing a hash; falls back to a full <see cref="Load"/>
    /// only when the snapshot is missing, the default path moved (e.g. the
    /// test root override changed) or a watcher marked it dirty.
    /// </summary>
    internal static ShellSettings Current
    {
        get
        {
            var path = DefaultSettingsPath;
            ShellSettings? snapshot;
            bool dirty;
            string? cachedPath;
            lock (CacheLock)
            {
                snapshot = _cachedSettings;
                cachedPath = _cachedSettingsPath;
                dirty = _hotPathDirty;
            }
            if (!dirty && snapshot is not null &&
                string.Equals(cachedPath, path, StringComparison.OrdinalIgnoreCase))
            {
                return snapshot;
            }
            // Cold, dirty, or the path moved: one full (contract-honouring)
            // Load re-establishes the snapshot, then the hot path is clean
            // again until the next change.
            EnsureWatcher(path);
            return Load(path);
        }
    }

    /// <summary>True when <see cref="Current"/> can answer from memory right now.</summary>
    internal static bool IsHotPathCacheClean
    {
        get
        {
            lock (CacheLock)
            {
                return !_hotPathDirty && _cachedSettings is not null &&
                    string.Equals(_cachedSettingsPath, DefaultSettingsPath, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    /// <summary>Number of times the FileSystemWatcher has marked the snapshot dirty (test/diagnostic seam).</summary>
    internal static int HotPathInvalidationCount => Volatile.Read(ref _hotPathInvalidationCount);

    private static int _hotPathInvalidationCount;

    private static void EnsureWatcher(string path)
    {
        // Cheap check first; creating a watcher is rare (once per directory).
        var existing = _watcher;
        if (existing is not null &&
            string.Equals(_watcherPath, path, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        var directory = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(directory))
        {
            return;
        }
        lock (CacheLock)
        {
            if (_watcher is not null &&
                string.Equals(_watcherPath, path, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            // The default path moved (root override swapped): drop the old
            // watcher so a later Current re-arms on the new directory.
            DisposeWatcherUnlocked();
            try
            {
                if (!Directory.Exists(directory))
                {
                    return;
                }
                var watcher = new FileSystemWatcher(directory, Path.GetFileName(path))
                {
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.CreationTime,
                    IncludeSubdirectories = false,
                };
                // AtomicFileWriter saves via temp-file + move, which the
                // watcher reports as Created/Renamed/Deleted on the destination
                // — all echoes of our own write. Every data event therefore
                // goes through the identity check (one stat off the hot path):
                // a real external delete/rename-away makes the stat fail, an
                // external rewrite changes length/timestamp, and only our own
                // freshly cached identity is ignored. Error stays unconditional.
                watcher.Changed += static (_, _) => MarkDirtyUnlessOwnWrite();
                watcher.Created += static (_, _) => MarkDirtyUnlessOwnWrite();
                watcher.Deleted += static (_, _) => MarkDirtyUnlessOwnWrite();
                watcher.Renamed += static (_, _) => MarkDirtyUnlessOwnWrite();
                watcher.Error += static (_, _) => MarkHotPathDirty();
                watcher.EnableRaisingEvents = true;
                _watcher = watcher;
                _watcherDirectory = directory;
                _watcherPath = path;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                // Watcher unavailable (exotic path, no permission): Current
                // degrades to re-reading on every call, exactly like Load.
                _watcher = null;
                _watcherPath = null;
            }
        }
    }

    private static void MarkHotPathDirty()
    {
        // Under CacheLock: Load/Save clear the flag under the same lock. An
        // unlocked set could land in the middle of a Load that had already
        // read the (now deleted/renamed) file and then be wiped by that
        // Load's reset — a lost invalidation and a stale Current forever
        // after. Serialised, the handler's `true` always lands after the
        // Load's `false` (or before the Load even starts, which is fine too).
        lock (CacheLock)
        {
            Interlocked.Increment(ref _hotPathInvalidationCount);
            _hotPathDirty = true;
        }
    }

    /// <summary>
    /// Watcher data-event handler (Changed / Created / Deleted / Renamed).
    /// PopGlot's own Save raises these right after it already refreshed the
    /// snapshot synchronously (AtomicFileWriter's temp-file + move echoes as
    /// Created/Renamed/Deleted on the destination); the notifications are
    /// echoes, not new information. One stat call (off the hot path, on the
    /// watcher thread) tells the two apart: when the file currently exists
    /// with exactly the (LastWriteUtc, Length) of the cached entry, the cache
    /// is still the truth and nothing is dirtied. Any other writer changes
    /// one of those two values (a temp+move always yields a fresh timestamp),
    /// and a delete or rename-away makes the stat fail, so the check can
    /// never mask a real external change — and the next Load still re-hashes
    /// bytes anyway.
    /// </summary>
    private static void MarkDirtyUnlessOwnWrite()
    {
        string path;
        DateTime lastWrite;
        long length;
        // Save updates the cache AFTER the file move, so the watcher can run
        // first; taking the lock here waits for Save's refresh to land before
        // the comparison. The stat stays outside the lock so Load/Current on
        // the hot path are never blocked by a filesystem call.
        lock (CacheLock)
        {
            if (_hotPathDirty)
            {
                return;
            }
            if (_cachedSettings is null || _cachedSettingsPath is null)
            {
                MarkHotPathDirty();
                return;
            }
            path = _cachedSettingsPath!;
            lastWrite = _cachedLastWriteUtc;
            length = _cachedLength;
        }
        try
        {
            var info = new FileInfo(path);
            if (info.Exists && info.LastWriteTimeUtc == lastWrite && info.Length == length)
            {
                return;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Stat failed: be conservative.
        }
        MarkHotPathDirty();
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
            _watcherDirectory = null;
            _watcherPath = null;
        }
    }

    // ---- /Zero-IO hot path -------------------------------------------------

    internal static ShellSettings? CurrentCachedSettings
    {
        get
        {
            lock (CacheLock)
            {
                return _cachedSettings;
            }
        }
    }

    /// <summary>Test seam: clears cached settings snapshot.</summary>
    internal static void InvalidateCache()
    {
        lock (CacheLock)
        {
            _cachedSettings = null;
            _cachedSettingsPath = null;
            _cachedLastWriteUtc = default;
            _cachedLength = -1;
            _cachedHash = null;
            DisposeWatcherUnlocked();
            MarkHotPathDirty();
        }
    }

    /// <summary>
    /// Test seam: reports the cached snapshot for one path without touching
    /// disk, so tests can verify that failure paths never poison the cache.
    /// </summary>
    internal static bool TryPeekCacheForTest(string path, out ShellSettings? settings, out DateTime lastWriteUtc)
    {
        lock (CacheLock)
        {
            if (_cachedSettings is not null &&
                string.Equals(_cachedSettingsPath, path, StringComparison.OrdinalIgnoreCase))
            {
                settings = _cachedSettings;
                lastWriteUtc = _cachedLastWriteUtc;
                return true;
            }
        }
        settings = null;
        lastWriteUtc = default;
        return false;
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    // PopGlot writes plain UTF-8 with no BOM; combined with the
    // flush-to-disk + atomic move below, every persisted file is complete.
    // Files written by other editors may still carry a UTF-8 BOM, which
    // Load tolerates (see the deserialization input there).
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static ShellSettings Load(string? settingsPath = null)
    {
        lock (CacheLock)
        {
            return LoadUnlocked(settingsPath);
        }
    }

    private static ShellSettings LoadUnlocked(string? settingsPath, bool throwOnFailure = false)
    {
        var path = settingsPath ?? DefaultSettingsPath;
        var result = LoadUnlockedCore(path, throwOnFailure);
        // A completed read of the default path re-establishes byte identity,
        // so the zero-IO hot path may serve the snapshot again — but only
        // while a watcher is actually armed for that path AND this read
        // really produced a cache entry for it. Without a watcher there is no
        // invalidation source, and a transient-failure fallback never caches,
        // so in both cases Current must keep re-reading.
        if (_hotPathDirty && _watcher is not null &&
            string.Equals(_watcherPath, path, StringComparison.OrdinalIgnoreCase) &&
            _cachedSettings is not null &&
            string.Equals(_cachedSettingsPath, path, StringComparison.OrdinalIgnoreCase))
        {
            _hotPathDirty = false;
        }
        return result;
    }

    private static ShellSettings LoadUnlockedCore(string path, bool throwOnFailure)
    {
        try
        {
            if (!File.Exists(path))
            {
                var def = ShellSettings.Default;
                lock (CacheLock)
                {
                    _cachedSettings = def;
                    _cachedSettingsPath = path;
                    _cachedLastWriteUtc = default;
                    _cachedLength = -1;
                    _cachedHash = null;
                }
                return def;
            }

            // 【缓存身份契约】命中判定必须跟随文件的原始字节，因此内容哈希
            // 必须参与判定，而哈希依赖读盘 —— 不存在「既保住契约、又省掉命
            // 中路径的读盘与哈希」的写法。
            // 不要用 (路径, LastWriteTimeUtc, Length) 三元组替代哈希：外部
            // 编辑器可以在保持字节长度不变的同时把时间戳钉回原值
            // （SetLastWriteTimeUtc），三元组会误判命中并返回过期快照，
            // 用户改了设置却读到旧值。
            // 0.1.33 曾尝试把命中探针提到读盘之前以省掉这些开销，直接破坏
            // 本契约并导致 3 项 LogicTests 失败（ShellSettingsBomFileLoads
            // UserSettingsAndKeepsBytesCacheIdentity / ShellSettingsUtf16
            // BomFileLoadsUserSettingsAndKeepsBytesCacheIdentity /
            // QuickSearchHotkeyRegistrationSerializationAndDegradation），
            // 已回退。这三个用例刻意构造上述场景锁死本契约，不是测试缺陷。
            // 本方法的命中节省只体现在跳过 JSON 反序列化上。
            var fileInfo = new FileInfo(path);
            var lastWrite = fileInfo.LastWriteTimeUtc;
            var bytes = File.ReadAllBytes(path);
            var length = bytes.LongLength;
            var hash = SHA256.HashData(bytes);
            lock (CacheLock)
            {
                if (_cachedSettings is not null &&
                    string.Equals(_cachedSettingsPath, path, StringComparison.OrdinalIgnoreCase) &&
                    _cachedLastWriteUtc == lastWrite &&
                    _cachedLength == length &&
                    _cachedHash is not null &&
                    hash.AsSpan().SequenceEqual(_cachedHash))
                {
                    return _cachedSettings;
                }
            }

            // JsonSerializer rejects a BOM and only reads UTF-8, but the old
            // File.ReadAllText pipeline autodetected UTF-8/UTF-16 BOMs written
            // by external editors. An exotic prefix used to fail the whole Load
            // into the fallback and silently reset the user's hotkeys/theme.
            // The decoding below shapes the deserialization input ONLY: length
            // + hash above are computed over the full original bytes, so cache
            // identity is unchanged. Malformed payloads still throw inside the
            // deserializer and fail closed through the same catch.
            var jsonBytes = DecodeJsonPayloadForDeserialization(bytes);
            var persisted = JsonSerializer.Deserialize<PersistedShellSettings>(jsonBytes, JsonOptions);
            if (persisted is null)
            {
                var def = ShellSettings.Default;
                lock (CacheLock)
                {
                    _cachedSettings = def;
                    _cachedSettingsPath = path;
                    _cachedLastWriteUtc = lastWrite;
                    _cachedLength = length;
                    _cachedHash = hash;
                }
                return def;
            }

            var defaults = ShellSettings.Default;
            var (normalizedFixedRegions, normalizedActiveFixedRegionId) =
                ShellSettings.NormalizeFixedRegions(persisted.FixedCaptureRegions, persisted.ActiveFixedRegionId);
            var persistedComparison = ComparisonSettings.NormalizeForPersistence(persisted.TranslationComparison);
            var result = new ShellSettings(
                ShellSettings.CurrentSchemaVersion,
                // v1 had a single `ShortcutId`; v2 split it into three ids;
                // v3 stores readable combinations. All three parse here.
                HotkeyBinding.Parse(
                    persisted.SelectionHotkey ?? persisted.SelectionShortcutId,
                    defaults.SelectionHotkey),
                HotkeyBinding.Parse(
                    persisted.ScreenshotHotkey ?? persisted.ScreenshotShortcutId ?? persisted.ShortcutId,
                    defaults.ScreenshotHotkey),
                HotkeyBinding.Parse(
                    persisted.CloseHotkey ?? persisted.CloseShortcutId,
                    defaults.CloseHotkey),
                persisted.HistoryEnabled ?? (persisted.SchemaVersion is not null && persisted.SchemaVersion >= 3 ? defaults.HistoryEnabled : false),
                persisted.Theme ?? defaults.Theme,
                persisted.ClosePanelOnFocusLoss ?? defaults.ClosePanelOnFocusLoss,
                persisted.CopyTranslationAutomatically ?? defaults.CopyTranslationAutomatically,
                persisted.StartWithWindows ?? defaults.StartWithWindows,
                persisted.ShowWindowHotkey is not null
                    ? HotkeyBinding.Parse(persisted.ShowWindowHotkey, defaults.ShowWindowHotkey)
                    : defaults.ShowWindowHotkey,
                persisted.FreeEngineConsent is not null
                    ? Enum.TryParse<FreeEngineConsent>(persisted.FreeEngineConsent, ignoreCase: true, out var consent)
                        ? consent
                        : FreeEngineConsent.Unset
                    : FreeEngineConsent.Unset,
                persisted.CloseHintShown ?? false,
                // Cloud speech (Microsoft voice service) is an independent
                // consent that upgrades never grant implicitly.
                persisted.CloudSpeechEnabled ?? false,
                persisted.CloseMainWindowToTray ?? defaults.CloseMainWindowToTray,
                // 旧配置兼容：该字段出现之前的既有配置文件一律视为已完成引导，
                // 升级路径永远不会给老用户弹首次引导；只有 Default（无文件）
                // 才是 false，全新安装才进入引导。
                persisted.HasCompletedOnboarding ?? true,
                persisted.QuickSearchHotkey is not null
                    ? HotkeyBinding.Parse(persisted.QuickSearchHotkey, defaults.QuickSearchHotkey)
                    : defaults.QuickSearchHotkey,
                persisted.FreeEngineProvider is not null &&
                Enum.TryParse<FreeEngineProvider>(persisted.FreeEngineProvider, ignoreCase: true, out var freeProvider)
                    ? (freeProvider == FreeEngineProvider.Youdao ? FreeEngineProvider.Auto : freeProvider)
                    : FreeEngineProvider.Google,
            // 0.1.25：旧文件没有该字段 → false，默认关闭诊断上传。
            persisted.IssueUploadConsent ?? false,
            // Missing bindings preserve the defaults.
            persisted.InterfaceModelHotkey is not null
                ? HotkeyBinding.Parse(persisted.InterfaceModelHotkey, defaults.InterfaceModelHotkey)
                : defaults.InterfaceModelHotkey,
            persisted.InterfaceStyleHotkey is not null
                ? HotkeyBinding.Parse(persisted.InterfaceStyleHotkey, defaults.InterfaceStyleHotkey)
                : defaults.InterfaceStyleHotkey,
            persisted.InterfaceSwapHotkey is not null
                ? HotkeyBinding.Parse(persisted.InterfaceSwapHotkey, defaults.InterfaceSwapHotkey)
                : defaults.InterfaceSwapHotkey,
            HotkeyBinding.Parse(persisted.InterfaceWorkbenchHotkey, defaults.InterfaceWorkbenchHotkey),
            HotkeyBinding.Parse(persisted.InterfaceLibraryHotkey, defaults.InterfaceLibraryHotkey),
            HotkeyBinding.Parse(persisted.InterfaceSettingsHotkey, defaults.InterfaceSettingsHotkey),
            HotkeyBinding.Parse(persisted.InterfaceTranslateHotkey, defaults.InterfaceTranslateHotkey),
            HotkeyBinding.Parse(persisted.InterfaceSpeakHotkey, defaults.InterfaceSpeakHotkey),
            persisted.CheckUpdatesEnabled ?? true,
            persisted.LiveTranslateEnabled ?? defaults.LiveTranslateEnabled,
            ShellSettings.NormalizeLiveTranslateDelayMs(persisted.LiveTranslateDelayMs ?? defaults.LiveTranslateDelayMs),
            persisted.LiveTranslateScope is not null &&
            Enum.TryParse<LiveTranslateScope>(persisted.LiveTranslateScope, ignoreCase: true, out var liveScope)
                ? liveScope
                : defaults.LiveTranslateScope,
            persisted.QuickSearchWindowMode is not null &&
            Enum.TryParse<QuickSearchWindowMode>(persisted.QuickSearchWindowMode, ignoreCase: true, out var windowMode)
                ? windowMode
                : defaults.QuickSearchWindowMode,
            ShellSettings.NormalizeQuickSearchExpandedWidth(persisted.QuickSearchExpandedWidth ?? defaults.QuickSearchExpandedWidth),
            ShellSettings.NormalizeQuickSearchExpandedHeight(persisted.QuickSearchExpandedHeight ?? defaults.QuickSearchExpandedHeight),
            persisted.NetworkProxyMode is not null &&
            Enum.TryParse<NetworkProxyMode>(persisted.NetworkProxyMode, ignoreCase: true, out var proxyMode)
                ? proxyMode
                : defaults.NetworkProxyMode,
            ShellSettings.NormalizeCustomProxyUrl(
                ShellSettingsStore.RehydrateCustomProxyUrl(persisted.CustomProxyUrl)),
            persisted.ProxyBypassLocal ?? defaults.ProxyBypassLocal,
            persisted.ProxyBypassDomesticRoutes ?? defaults.ProxyBypassDomesticRoutes,
            persisted.FixedRegionHotkey is not null
                ? HotkeyBinding.Parse(persisted.FixedRegionHotkey, defaults.FixedRegionHotkey)
                : defaults.FixedRegionHotkey,
            normalizedFixedRegions,
            normalizedActiveFixedRegionId,
            persisted.DisabledFreeRoutes is { Count: > 0 } disabled ? disabled.ToArray() : null,
            string.IsNullOrWhiteSpace(persisted.ActiveCustomTranslationApiId) ? null : persisted.ActiveCustomTranslationApiId.Trim(),
            persistedComparison,
            persisted.FloatingTriggerEnabled ?? defaults.FloatingTriggerEnabled,
            persisted.DoubleCopyTranslateEnabled ?? defaults.DoubleCopyTranslateEnabled,
            HotkeyBinding.Parse(persisted.InterfaceCopyResultHotkey, defaults.InterfaceCopyResultHotkey),
            HotkeyBinding.Parse(persisted.InterfaceRetryHotkey, defaults.InterfaceRetryHotkey),
            HotkeyBinding.Parse(persisted.InterfaceStarHotkey, defaults.InterfaceStarHotkey),
            HotkeyBinding.Parse(persisted.InterfaceClearHotkey, defaults.InterfaceClearHotkey),
            HotkeyBinding.Parse(persisted.InterfaceEnginesHotkey, defaults.InterfaceEnginesHotkey),
            HotkeyBinding.Parse(persisted.InterfaceThemeHotkey, defaults.InterfaceThemeHotkey));

            lock (CacheLock)
            {
                _cachedSettings = result;
                _cachedSettingsPath = path;
                _cachedLastWriteUtc = lastWrite;
                _cachedLength = length;
                _cachedHash = hash;
            }
            return result;
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
            if (throwOnFailure)
            {
                throw;
            }
            // A transient failure (file locked, JSON mid-write, momentary
            // access denial) is a fallback, not a snapshot of the file.
            // Caching Default here used to make the failure sticky: the
            // poisoned entry evicted the last-known-good settings, later
            // Loads answered from it without re-reading, and a Save built on
            // those defaults overwrote the user's real settings. Return the
            // defaults but keep the previous cache entry untouched — the
            // timestamp guard makes every subsequent Load retry the file.
            // (Only the missing-file branch above may cache Default: there
            // the file provably does not exist yet.)
            return ShellSettings.Default;
        }
    }

    /// <summary>
    /// Maps the raw file bytes to the UTF-8 payload the JSON deserializer
    /// consumes. Supported: UTF-8 without BOM (what PopGlot writes), UTF-8
    /// BOM, UTF-16 LE (FF FE) and UTF-16 BE (FE FF) — the encodings the
    /// previous <c>File.ReadAllText</c> pipeline autodetected. The UTF-16
    /// forms are decoded and re-encoded as UTF-8 for the deserializer only;
    /// cache timestamp/length/SHA-256 always stay computed over the FULL
    /// original bytes by the caller.
    /// </summary>
    private static byte[] DecodeJsonPayloadForDeserialization(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            return bytes[3..]; // UTF-8 BOM: the payload itself is already UTF-8.
        }
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            return Encoding.UTF8.GetBytes(Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2));
        }
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            return Encoding.UTF8.GetBytes(Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2));
        }
        return bytes;
    }

    // Raised only after persistence, outside the store lock: UI callbacks may read settings.
    internal static event Action? Changed;

    public static void Save(ShellSettings settings, string? settingsPath = null)
    {
        lock (CacheLock)
        {
            _ = SaveUnlocked(settings, settingsPath);
        }
        Changed?.Invoke();
    }

    /// <summary>Merges a field edit into the latest disk snapshot under the
    /// same lock as Load/Save. An unreadable file is never replaced by defaults.</summary>
    public static ShellSettings Update(Func<ShellSettings, ShellSettings> update, string? settingsPath = null)
    {
        ArgumentNullException.ThrowIfNull(update);
        ShellSettings saved;
        lock (CacheLock)
        {
            var settings = update(LoadUnlocked(settingsPath, throwOnFailure: true));
            saved = SaveUnlocked(settings, settingsPath);
        }
        Changed?.Invoke();
        return saved;
    }

    private static ShellSettings SaveUnlocked(ShellSettings settings, string? settingsPath)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var validationError = settings.ValidateHotkeys();
        if (validationError is not null)
        {
            throw new InvalidOperationException(validationError);
        }

        var (normalizedFixedRegions, normalizedActiveFixedRegionId) =
            ShellSettings.NormalizeFixedRegions(settings.FixedCaptureRegions, settings.ActiveFixedRegionId);
        var storedComparison = ComparisonSettings.NormalizeForPersistence(settings.TranslationComparison);
        settings = settings with
        {
            LiveTranslateDelayMs = ShellSettings.NormalizeLiveTranslateDelayMs(settings.LiveTranslateDelayMs),
            QuickSearchExpandedWidth = ShellSettings.NormalizeQuickSearchExpandedWidth(settings.QuickSearchExpandedWidth),
            QuickSearchExpandedHeight = ShellSettings.NormalizeQuickSearchExpandedHeight(settings.QuickSearchExpandedHeight),
            CustomProxyUrl = ShellSettings.NormalizeCustomProxyUrl(settings.CustomProxyUrl),
            FixedCaptureRegions = normalizedFixedRegions,
            ActiveFixedRegionId = normalizedActiveFixedRegionId,
            TranslationComparison = storedComparison,
        };

        var path = settingsPath ?? DefaultSettingsPath;
        var directory = Path.GetDirectoryName(path)
            ?? throw new InvalidOperationException("Unable to resolve the PopGlot settings directory.");
        Directory.CreateDirectory(directory);
        // Arm the zero-IO watcher now that the directory exists, so the hot
        // path is clean straight after the very first save of the default
        // file (reentrant lock). Custom paths never feed `Current`.
        if (settingsPath is null)
        {
            EnsureWatcher(path);
        }

        var persisted = new PersistedShellSettings(
            ShellSettings.CurrentSchemaVersion,
            ShortcutId: null,
            SelectionShortcutId: null,
            ScreenshotShortcutId: null,
            CloseShortcutId: null,
            settings.SelectionHotkey.Serialize(),
            settings.ScreenshotHotkey.Serialize(),
            settings.CloseHotkey.Serialize(),
            settings.HistoryEnabled,
            settings.Theme,
            settings.ClosePanelOnFocusLoss,
            settings.CopyTranslationAutomatically,
            settings.StartWithWindows,
            settings.ShowWindowHotkey.Serialize(),
            settings.FreeEngineConsent.ToString(),
            settings.CloseHintShown,
            settings.CloudSpeechEnabled,
            settings.CloseMainWindowToTray,
            settings.HasCompletedOnboarding,
            settings.QuickSearchHotkey.Serialize(),
            settings.FreeEngineProvider.ToString(),
            settings.IssueUploadConsent,
            settings.InterfaceModelHotkey.Serialize(),
            settings.InterfaceStyleHotkey.Serialize(),
            settings.InterfaceSwapHotkey.Serialize(),
            settings.InterfaceWorkbenchHotkey.Serialize(),
            settings.InterfaceLibraryHotkey.Serialize(),
            settings.InterfaceSettingsHotkey.Serialize(),
            settings.InterfaceTranslateHotkey.Serialize(),
            settings.InterfaceSpeakHotkey.Serialize(),
            // 0.1.35：启动时的更新检查开关。默认开启（只读公开 Releases，
            // 不下载、不安装），旧配置文件缺失该字段时同样读作开启。
            settings.CheckUpdatesEnabled,
            settings.LiveTranslateEnabled,
            settings.LiveTranslateDelayMs,
            settings.LiveTranslateScope.ToString(),
            settings.QuickSearchWindowMode.ToString(),
            settings.QuickSearchExpandedWidth,
            settings.QuickSearchExpandedHeight,
            settings.NetworkProxyMode.ToString(),
            PersistProxyCredentialsAndStripUserInfo(settings.CustomProxyUrl),
            settings.ProxyBypassLocal,
            settings.ProxyBypassDomesticRoutes,
            settings.FixedRegionHotkey.Serialize(),
            normalizedFixedRegions.Count > 0 ? normalizedFixedRegions.ToList() : null,
            normalizedActiveFixedRegionId,
            settings.DisabledFreeRoutes is { Count: > 0 } ? settings.DisabledFreeRoutes.ToList() : null,
            string.IsNullOrWhiteSpace(settings.ActiveCustomTranslationApiId) ? null : settings.ActiveCustomTranslationApiId.Trim(),
            storedComparison,
            settings.FloatingTriggerEnabled,
            settings.DoubleCopyTranslateEnabled,
            settings.InterfaceCopyResultHotkey.Serialize(),
            settings.InterfaceRetryHotkey.Serialize(),
            settings.InterfaceStarHotkey.Serialize(),
            settings.InterfaceClearHotkey.Serialize(),
            settings.InterfaceEnginesHotkey.Serialize(),
            settings.InterfaceThemeHotkey.Serialize());

        // Write through a temporary file so a crash mid-write cannot leave the
        // user without settings on the next launch: exclusive-access write,
        // flush all the way to disk, then an atomic swap into place.
        var payload = Utf8NoBom.GetBytes(JsonSerializer.Serialize(persisted, JsonOptions));
        AtomicFileWriter.WriteBytes(path, payload);

        var lastWrite = File.GetLastWriteTimeUtc(path);
        var hash = SHA256.HashData(payload);
        lock (CacheLock)
        {
            _cachedSettings = settings;
            _cachedSettingsPath = path;
            _cachedLastWriteUtc = lastWrite;
            _cachedLength = payload.LongLength;
            _cachedHash = hash;
            // Our own write is the truth we just cached: keep the zero-IO hot
            // path clean. The watcher will still raise a Changed event for
            // this write asynchronously; its handler compares the file's
            // (LastWriteUtc, Length) against this entry and ignores the
            // notification when it is merely our own write echoing back.
            if (_watcher is not null &&
                string.Equals(_watcherPath, path, StringComparison.OrdinalIgnoreCase))
            {
                _hotPathDirty = false;
            }
        }
        return settings;
    }

    private const string ProxyCredentialTarget = "PopGlot/network/custom-proxy";

    private static string? PersistProxyCredentialsAndStripUserInfo(string? rawProxyUrl)
    {
        var normalized = ShellSettings.NormalizeCustomProxyUrl(rawProxyUrl);
        if (string.IsNullOrEmpty(normalized))
        {
            TryDeleteProxyCredential();
            return null;
        }

        if (!ProxyHttpClientFactory.TryParseProxyUri(normalized, out var uri) || uri is null)
        {
            TryDeleteProxyCredential();
            // Even when URL validation fails (e.g., extra path segments or missing port),
            // never persist embedded authority credentials into windows-shell.json.
            return System.Text.RegularExpressions.Regex.Replace(
                normalized,
                @"^([a-zA-Z][a-zA-Z0-9+.-]*://)[^/?#@\s]+@",
                "$1");
        }

        if (string.IsNullOrEmpty(uri.UserInfo))
        {
            TryDeleteProxyCredential();
            return normalized;
        }

        ProxyHttpClientFactory.RegisterUserInfoSecret(uri.UserInfo);
        var sanitized = ProxyHttpClientFactory.StripUserInfo(uri);
        try
        {
            CredentialStore.SaveApiKey($"{sanitized}\n{uri.UserInfo}", ProxyCredentialTarget);
        }
        catch (Exception)
        {
            // Do not fail settings save if vault is unavailable, but still avoid writing raw password if possible.
        }
        return sanitized;
    }

    private static string? RehydrateCustomProxyUrl(string? persistedProxyUrl)
    {
        var normalized = ShellSettings.NormalizeCustomProxyUrl(persistedProxyUrl);
        if (string.IsNullOrEmpty(normalized))
        {
            return null;
        }

        if (!ProxyHttpClientFactory.TryParseProxyUri(normalized, out var uri) || uri is null)
        {
            return normalized;
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            ProxyHttpClientFactory.RegisterUserInfoSecret(uri.UserInfo);
            return normalized;
        }

        try
        {
            var stored = CredentialStore.LoadApiKey(ProxyCredentialTarget);
            if (string.IsNullOrEmpty(stored))
            {
                return normalized;
            }
            var separator = stored.IndexOf('\n');
            if (separator <= 0 || separator + 1 >= stored.Length)
            {
                return normalized;
            }
            var storedAuthority = stored[..separator];
            var storedUserInfo = stored[(separator + 1)..];
            var sanitized = ProxyHttpClientFactory.StripUserInfo(uri);
            if (!string.Equals(storedAuthority, sanitized, StringComparison.OrdinalIgnoreCase))
            {
                return normalized;
            }
            ProxyHttpClientFactory.RegisterUserInfoSecret(storedUserInfo);
            var schemeSep = normalized.IndexOf("://", StringComparison.Ordinal);
            if (schemeSep <= 0)
            {
                return normalized;
            }
            var rebuilt = $"{normalized[..(schemeSep + 3)]}{storedUserInfo}@{normalized[(schemeSep + 3)..]}";
            return ProxyHttpClientFactory.TryParseProxyUri(rebuilt, out var parsed) && parsed is not null
                ? rebuilt.TrimEnd('/')
                : normalized;
        }
        catch (Exception)
        {
            return normalized;
        }
    }

    private static void TryDeleteProxyCredential()
    {
        try
        {
            CredentialStore.DeleteApiKey(ProxyCredentialTarget);
        }
        catch (Exception)
        {
        }
    }

    private sealed record PersistedShellSettings(
        int? SchemaVersion,
        string? ShortcutId,
        string? SelectionShortcutId,
        string? ScreenshotShortcutId,
        string? CloseShortcutId,
        string? SelectionHotkey,
        string? ScreenshotHotkey,
        string? CloseHotkey,
        bool? HistoryEnabled,
        ThemePreference? Theme,
        bool? ClosePanelOnFocusLoss,
        bool? CopyTranslationAutomatically,
        bool? StartWithWindows,
        string? ShowWindowHotkey = null,
        string? FreeEngineConsent = null,
        bool? CloseHintShown = null,
        bool? CloudSpeechEnabled = null,
        bool? CloseMainWindowToTray = null,
        bool? HasCompletedOnboarding = null,
        string? QuickSearchHotkey = null,
        string? FreeEngineProvider = null,
        bool? IssueUploadConsent = null,
        string? InterfaceModelHotkey = null,
        string? InterfaceStyleHotkey = null,
        string? InterfaceSwapHotkey = null,
        string? InterfaceWorkbenchHotkey = null,
        string? InterfaceLibraryHotkey = null,
        string? InterfaceSettingsHotkey = null,
        string? InterfaceTranslateHotkey = null,
        string? InterfaceSpeakHotkey = null,
        bool? CheckUpdatesEnabled = null,
        bool? LiveTranslateEnabled = null,
        int? LiveTranslateDelayMs = null,
        string? LiveTranslateScope = null,
        string? QuickSearchWindowMode = null,
        double? QuickSearchExpandedWidth = null,
        double? QuickSearchExpandedHeight = null,
        string? NetworkProxyMode = null,
        string? CustomProxyUrl = null,
        bool? ProxyBypassLocal = null,
        bool? ProxyBypassDomesticRoutes = null,
        string? FixedRegionHotkey = null,
        List<FixedCaptureRegion>? FixedCaptureRegions = null,
        string? ActiveFixedRegionId = null,
        List<string>? DisabledFreeRoutes = null,
        string? ActiveCustomTranslationApiId = null,
        ComparisonSettings? TranslationComparison = null,
        bool? FloatingTriggerEnabled = null,
        bool? DoubleCopyTranslateEnabled = null,
        string? InterfaceCopyResultHotkey = null,
        string? InterfaceRetryHotkey = null,
        string? InterfaceStarHotkey = null,
        string? InterfaceClearHotkey = null,
        string? InterfaceEnginesHotkey = null,
        string? InterfaceThemeHotkey = null);
}

internal readonly record struct ProxyConfig(
    NetworkProxyMode Mode,
    string? CustomProxyUrl,
    bool BypassLocal,
    bool BypassDomesticRoutes)
{
    public static ProxyConfig Default => new(
        NetworkProxyMode.System,
        CustomProxyUrl: null,
        BypassLocal: true,
        BypassDomesticRoutes: true);

    public static ProxyConfig FromShellSettings(ShellSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return new ProxyConfig(
            settings.NetworkProxyMode,
            ShellSettings.NormalizeCustomProxyUrl(settings.CustomProxyUrl),
            settings.ProxyBypassLocal,
            settings.ProxyBypassDomesticRoutes);
    }

    public static ProxyConfig FromCurrentSettings()
    {
        try
        {
            // Zero-IO hot path: every free-engine send, TTS WebSocket, update
            // check and model catalog fetch lands here; reading + hashing
            // windows-shell.json each time was pure overhead. `Current` serves
            // the watcher-backed in-memory snapshot and never touches disk
            // unless the file actually changed.
            return FromShellSettings(ShellSettingsStore.Current);
        }
        catch (Exception)
        {
            return Default;
        }
    }
}

internal static class ProxyHttpClientFactory
{
    private static readonly HashSet<string> DomesticHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "dict.youdao.com",
        "fanyi.youdao.com",
        "transmart.qq.com",
        "translate.volcengine.com",
        "open.bigmodel.cn",
        "api.deepseek.com",
        "api.siliconflow.cn",
        "dashscope.aliyuncs.com",
        "ark.cn-beijing.volces.com",
        "aip.baidubce.com",
        "qianfan.baidubce.com",
        "api.moonshot.cn",
        "api.minimax.chat",
        "api.minimaxi.com",
        "spark-api-open.xf-yun.com",
        "hunyuan.tencentcloudapi.com",
        "api.hunyuan.cloud.tencent.com",
        "api.baichuan-ai.com",
        "api.lingyiwanwu.com",
        "api.stepfun.com",
    };

    internal static string DomesticNoProxyList => string.Join(',', DomesticHosts);

    private static readonly object ClientCacheGate = new();
    private static readonly Dictionary<(ProxyConfig Config, TimeSpan ConnectTimeout, TimeSpan WholeTimeout), HttpClient> Clients = new();
    private const int MaxCachedClients = 32;

    public static HttpClient GetClient(ProxyConfig config, TimeSpan connectTimeout, TimeSpan wholeTimeout)
    {
        var key = (config, connectTimeout, wholeTimeout);
        lock (ClientCacheGate)
        {
            if (Clients.TryGetValue(key, out var existing))
            {
                return existing;
            }

            if (Clients.Count >= MaxCachedClients)
            {
                var evicted = Clients.Values.ToArray();
                Clients.Clear();
                // Delay disposal beyond maximum streaming lifetime (10 min Rust cap) so active streams finish cleanly.
                _ = Task.Delay(TimeSpan.FromMinutes(12)).ContinueWith(_ =>
                {
                    foreach (var oldClient in evicted)
                    {
                        try { oldClient.Dispose(); } catch (Exception) { }
                    }
                }, TaskScheduler.Default);
            }

            var created = new HttpClient(CreateHandler(config, connectTimeout))
            {
                Timeout = wholeTimeout,
            };
            Clients[key] = created;
            return created;
        }
    }

    internal static IWebProxy? CreateWebProxy(ProxyConfig config)
    {
        switch (config.Mode)
        {
            case NetworkProxyMode.Direct:
                return null;

            case NetworkProxyMode.Custom:
                if (TryParseProxyUri(config.CustomProxyUrl, out var proxyUri) && proxyUri is not null)
                {
                    var credentials = ParseProxyCredentials(proxyUri.UserInfo);
                    var cleanProxyUri = new UriBuilder(proxyUri)
                    {
                        UserName = string.Empty,
                        Password = string.Empty,
                    }.Uri;
                    var webProxy = new WebProxy(cleanProxyUri)
                    {
                        BypassProxyOnLocal = config.BypassLocal,
                        Credentials = credentials,
                    };
                    return new RoutingWebProxy(webProxy, config);
                }
                // Invalid custom URL falls back to System, matching Rust core.
                return new RoutingWebProxy(HttpClient.DefaultProxy, config);

            case NetworkProxyMode.System:
            default:
                return new RoutingWebProxy(HttpClient.DefaultProxy, config);
        }
    }

    internal static SocketsHttpHandler CreateHandler(ProxyConfig config, TimeSpan connectTimeout)
    {
        var handler = new SocketsHttpHandler
        {
            ConnectTimeout = connectTimeout,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            // Keep idle connections around long enough that the next hotkey
            // translation (typically seconds later) reuses the socket instead
            // of paying a fresh TCP+TLS handshake; the default (1 min) was
            // already fine, but pin it so a runtime default change cannot
            // silently regress first-byte latency.
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30),
            AutomaticDecompression = DecompressionMethods.All,
            // A redirect would re-send the URL query (which carries the source
            // text) to whichever host the 302 names. Not following redirects is
            // the honest boundary; a 3xx surfaces as an explicit failure.
            AllowAutoRedirect = false,
        };

        switch (config.Mode)
        {
            case NetworkProxyMode.Direct:
                handler.UseProxy = false;
                handler.Proxy = null;
                break;

            case NetworkProxyMode.Custom:
                handler.UseProxy = true;
                handler.Proxy = CreateWebProxy(config);
                break;

            case NetworkProxyMode.System:
            default:
                handler.UseProxy = true;
                handler.Proxy = CreateWebProxy(config);
                break;
        }

        return handler;
    }

    internal static string StripUserInfo(Uri uri)
    {
        var builder = new UriBuilder(uri)
        {
            UserName = string.Empty,
            Password = string.Empty,
        };
        return builder.Uri.GetLeftPart(UriPartial.Authority);
    }

    internal static void RegisterUserInfoSecret(string userInfo)
    {
        if (string.IsNullOrEmpty(userInfo))
        {
            return;
        }
        var colon = userInfo.IndexOf(':');
        if (colon >= 0 && colon + 1 < userInfo.Length)
        {
            SecretRedactor.Register(Uri.UnescapeDataString(userInfo[(colon + 1)..]));
        }
        SecretRedactor.Register(userInfo);
    }

    private static NetworkCredential? ParseProxyCredentials(string userInfo)
    {
        if (string.IsNullOrEmpty(userInfo))
        {
            return null;
        }
        RegisterUserInfoSecret(userInfo);
        var colon = userInfo.IndexOf(':');
        if (colon < 0)
        {
            return new NetworkCredential(Uri.UnescapeDataString(userInfo), string.Empty);
        }
        var user = Uri.UnescapeDataString(userInfo[..colon]);
        var pass = Uri.UnescapeDataString(userInfo[(colon + 1)..]);
        return new NetworkCredential(user, pass);
    }

    public static bool TryParseProxyUri(string? raw, out Uri? uri)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var trimmed = raw.Trim();
        if (trimmed.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)))
        {
            return false;
        }
        if (!trimmed.Contains("://", StringComparison.Ordinal))
        {
            return false;
        }
        if (trimmed.Contains('?') || trimmed.Contains('#'))
        {
            return false;
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var candidate))
        {
            return false;
        }

        var scheme = candidate.Scheme.ToLowerInvariant();
        if (scheme is not ("http" or "https" or "socks5" or "socks5h"))
        {
            return false;
        }

        if (candidate.AbsolutePath != "/")
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(candidate.Host) || candidate.Port <= 0)
        {
            return false;
        }

        uri = candidate;
        return true;
    }

    public static bool IsDomesticHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return false;
        }

        var normalized = host.Trim().Trim('.');
        return DomesticHosts.Contains(normalized);
    }

    public static bool IsLoopbackHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return false;
        }

        var normalized = host.Trim().Trim('[', ']');
        if (normalized.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            normalized.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!IPAddress.TryParse(normalized, out var ip))
        {
            return false;
        }

        if (IPAddress.IsLoopback(ip))
        {
            return true;
        }

        if (ip.IsIPv4MappedToIPv6)
        {
            var mapped = ip.MapToIPv4();
            return mapped.GetAddressBytes()[0] == 127;
        }

        return false;
    }

    public static bool IsLocalHost(string? host)
    {
        if (IsLoopbackHost(host))
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(host))
        {
            return false;
        }

        var normalized = host.Trim().Trim('[', ']');
        if (!IPAddress.TryParse(normalized, out var ip))
        {
            return false;
        }

        if (ip.IsIPv4MappedToIPv6)
        {
            ip = ip.MapToIPv4();
        }

        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var bytes = ip.GetAddressBytes();
            return bytes[0] == 127 ||
                   bytes[0] == 10 ||
                   (bytes[0] == 172 && bytes[1] is >= 16 and <= 31) ||
                   (bytes[0] == 192 && bytes[1] == 168) ||
                   (bytes[0] == 169 && bytes[1] == 254);
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return ip.IsIPv6LinkLocal || ip.IsIPv6UniqueLocal || ip.IsIPv6SiteLocal;
        }

        return false;
    }

    public static bool ShouldBypassProxy(Uri? destination, ProxyConfig config)
    {
        if (destination is null || config.Mode == NetworkProxyMode.Direct)
        {
            return true;
        }

        var host = destination.Host;
        // Loopback targets always bypass any configured proxy, matching Rust core.
        if (IsLoopbackHost(host))
        {
            return true;
        }

        if (config.BypassLocal && IsLocalHost(host))
        {
            return true;
        }

        if (config.BypassDomesticRoutes && IsDomesticHost(host))
        {
            return true;
        }

        return false;
    }

    private sealed class RoutingWebProxy(IWebProxy? inner, ProxyConfig config) : IWebProxy
    {
        public ICredentials? Credentials
        {
            get => inner?.Credentials;
            set
            {
                if (inner is not null)
                {
                    inner.Credentials = value;
                }
            }
        }

        public Uri? GetProxy(Uri destination)
        {
            if (ShouldBypassProxy(destination, config))
            {
                return destination;
            }
            // Null means DIRECT for modern system/PAC proxies. Substituting the
            // destination here turns the translation server into its own CONNECT proxy.
            return inner?.GetProxy(destination);
        }

        public bool IsBypassed(Uri host)
        {
            if (ShouldBypassProxy(host, config))
            {
                return true;
            }
            return inner?.IsBypassed(host) ?? true;
        }
    }
}
