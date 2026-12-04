using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PopGlot.Windows.Services.AiConnections;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;

namespace PopGlot.Windows.Services;

internal static class TextRouteMenu
{
    // Presence-only sentinel: ResolveTextRouteCapability null-checks this
    // value, so a non-null marker proves a key exists without materializing
    // the secret on UI-thread repaint paths.
    internal const string KeyPresent = "present";

    private static readonly object CacheGate = new();
    private static int _cacheRevision = -1;
    private static int _cacheCustomRevision = -1;
    private static ShellSettings? _cacheShell;
    private static (string Label, string Detail, ProviderProfile? Profile, bool IsFree, StatusTone Tone) _cache;

    internal static (string Label, string Detail, bool IsComparison, int ComparisonCount, StatusTone Tone) ReadGlobalSummary()
    {
        var shell = ShellSettingsStore.Load();
        var comparison = ComparisonSettings.NormalizeOrEmpty(shell.TranslationComparison);
        if (comparison.IsComparisonActive)
        {
            var engines = comparison.Engines ?? [];
            var count = engines.Count;
            var config = ProfileManager.Load();
            var customApis = CustomTranslationApi.LoadAll();
            var names = new List<string>(count);
            var anyUnavailable = false;
            foreach (var entry in engines)
            {
                switch (entry.Kind)
                {
                    case ComparisonEngineKind.Profile:
                        var profile = config.Profiles.FirstOrDefault(p =>
                            string.Equals(p.Id, entry.Id, StringComparison.Ordinal));
                        if (profile is null || !profile.IsEnabled || !profile.SupportsText)
                        {
                            anyUnavailable = true;
                        }
                        names.Add(profile is not null ? ShortName(profile) : entry.Id);
                        break;

                    case ComparisonEngineKind.FreeProvider:
                        if (Enum.TryParse<FreeEngineProvider>(entry.Id, true, out var fp) &&
                            ComparisonEngineRef.IsSupportedFreeProvider(fp))
                        {
                            if (shell.IsFreeRouteDisabled(fp))
                            {
                                anyUnavailable = true;
                            }
                            names.Add(EngineWording.NameFor(fp));
                        }
                        else
                        {
                            anyUnavailable = true;
                            names.Add(entry.Id);
                        }
                        break;

                    case ComparisonEngineKind.CustomApi:
                        var custom = customApis.FirstOrDefault(c =>
                            string.Equals(c.Id, entry.Id, StringComparison.Ordinal));
                        if (custom is null || !custom.IsEnabled)
                        {
                            anyUnavailable = true;
                        }
                        names.Add(custom is { Name.Length: > 0 } ? custom.Name : entry.Id);
                        break;
                }
            }
            var detail = names.Count > 0
                ? $"多引擎对比：{string.Join(" · ", names)}"
                : $"多引擎对比（{count} 路）";
            return ($"对比 · {count} 路", detail, true, count, anyUnavailable ? StatusTone.Warning : StatusTone.Info);
        }

        var current = ReadCurrent();
        return (current.Label, current.Detail, false, 0, current.Tone);
    }

    internal static (string Label, string Detail, bool IsComparison, int ComparisonCount, StatusTone Tone) ReadActiveRouteDisplay() =>
        ReadGlobalSummary();

    /// <summary>
    /// Repaint-hot route snapshot. Keyed on the monotonic profile revision
    /// plus the cached shell-settings instance (its identity only changes
    /// when the file content changes), so alt-tab popups and menu builds do
    /// zero CredReads and zero extra disk reads in the steady state.
    /// </summary>
    internal static (string Label, string Detail, ProviderProfile? Profile, bool IsFree, StatusTone Tone) ReadCurrent()
    {
        var shell = ShellSettingsStore.Load();
        lock (CacheGate)
        {
            if (_cacheRevision == ProfileManager.Revision &&
                _cacheCustomRevision == CustomTranslationApi.Revision &&
                ReferenceEquals(shell, _cacheShell))
            {
                return _cache;
            }
        }
        var snapshot = ReadCurrentUncached(shell);
        lock (CacheGate)
        {
            _cacheRevision = ProfileManager.Revision;
            _cacheCustomRevision = CustomTranslationApi.Revision;
            _cacheShell = shell;
            _cache = snapshot;
        }
        return snapshot;
    }

    private static (string Label, string Detail, ProviderProfile? Profile, bool IsFree, StatusTone Tone) ReadCurrentUncached(ShellSettings shell)
    {
        var config = ProfileManager.Load();
        var settings = CoreBridge.GetSettings();
        var profile = config.TryGetActiveProfile();
        if (profile is not null)
        {
            var keyPresent = profile.ExecutionFacts.IsManagedExecution || CredentialStore.HasApiKey(ProfileManager.ResolveCredentialTargetFor(profile));
            var key = profile.ExecutionFacts.IsManagedExecution ? null : (keyPresent ? KeyPresent : null);
            var capability = TranslationCoordinator.ResolveTextRouteCapability(
                profile.ToProviderSettings(settings), key, settings, profile);
            if (capability.HasConfiguredProvider)
            {
                var permitted = capability.IsLocal || settings.NetworkEnabled && !settings.SafeDevMode;
                var ready = permitted && ProfileManager.IsTextEngineExecutable(profile);
                if (!ready)
                {
                    return (ShortName(profile), Detail(profile, ModelName(profile)), profile, false, StatusTone.Warning);
                }

                // Health/evidence honesty: only a matching test outcome produces green (Success)
                // or red (Error). Untested or configuration-changed endpoints stay neutral (Info).
                var currentFingerprint = ProfileVerification.EvidenceFingerprint(
                    profile, ProfileVerification.CredentialAvailable(profile));
                var validEvidence = !string.IsNullOrWhiteSpace(profile.LastTestFingerprint) &&
                    string.Equals(profile.LastTestFingerprint, currentFingerprint, StringComparison.Ordinal);

                StatusTone tone;
                if (validEvidence && profile.LastTestOutcome == "ok")
                {
                    tone = StatusTone.Success;
                }
                else if (validEvidence && !string.IsNullOrWhiteSpace(profile.LastTestOutcome))
                {
                    tone = StatusTone.Error;
                }
                else
                {
                    tone = StatusTone.Info;
                }

                return (ShortName(profile), Detail(profile, ModelName(profile)), profile, false, tone);
            }
        }
        else if (!config.PreferFreeEngine && settings.TargetsLocalRuntime)
            return ("本机模型", settings.TextModel, null, false,
                settings.TextIsConfigured ? StatusTone.Info : StatusTone.Warning);
        var allowed = shell.FreeEngineConsent != FreeEngineConsent.Denied && settings.NetworkEnabled && !settings.SafeDevMode;
        var selected = config.PreferFreeEngine || allowed;
        if (!selected || !allowed)
        {
            return ("选择模型", "未启用内置引擎；点击选择或配置模型", null, false, StatusTone.Warning);
        }

        // For free engine, tone reflects probed reachability evidence.
        if (shell.FreeEngineProvider == FreeEngineProvider.Custom)
        {
            var custom = CustomTranslationApi.LoadActive(shell.ActiveCustomTranslationApiId);
            var label = string.IsNullOrWhiteSpace(custom.Name) ? FreeName(FreeEngineProvider.Custom) : custom.Name;
            var host = Uri.TryCreate(custom.Endpoint, UriKind.Absolute, out var uri) ? uri.Host : FreeDetail(FreeEngineProvider.Custom);
            var detail = $"自定义翻译 API · {host}";
            return (label, detail, null, true, StatusTone.Info);
        }

        var freeTone = StatusTone.Info;
        if (FreeTranslateService.HasHealthResultFor(shell.FreeEngineProvider))
        {
            var health = FreeTranslateService.LastHealthFor(shell.FreeEngineProvider);
            freeTone = health.Ok ? StatusTone.Success : StatusTone.Warning;
        }

        return (FreeName(shell.FreeEngineProvider), FreeDetail(shell.FreeEngineProvider), null, true, freeTone);
    }
    internal static string ShortName(ProviderProfile profile) => profile.ResolvedExecutionKind switch
    {
        EngineExecutionKind.CodexAppServer => "Codex",
        EngineExecutionKind.ChatGptDirect => "ChatGPT",
        EngineExecutionKind.OmpRpc => OmpProviderShortName(profile.CliConnection?.UpstreamProviderId),
        _ => CompactProviderName(profile.Name),
    };

    internal static string CompactProviderName(string? name) => (name ?? string.Empty).Trim() switch
    {
        "" => "模型",
        "OpenAI (官方)" => "OpenAI",
        "DeepSeek (官方)" => "DeepSeek",
        "Google Gemini" => "Gemini",
        "Anthropic Claude" => "Claude",
        "Ollama（本地）" or "Ollama (本地)" => "Ollama",
        "LiteLLM Proxy" => "LiteLLM",
        var custom => custom,
    };

    internal static string CompactModelName(string? model)
    {
        var trimmed = (model ?? string.Empty).Trim();
        if (trimmed.StartsWith("models/", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed["models/".Length..];
        }
        var slash = trimmed.LastIndexOf('/');
        if (slash >= 0 && slash + 1 < trimmed.Length)
        {
            trimmed = trimmed[(slash + 1)..];
        }
        return trimmed;
    }

    /// <summary>
    /// OMP 连接的统一命名：以「提供方」为显示主体（配置维度是 提供方+模型，
    /// 一个档案即一个提供方下的一个模型），不再把所有提供方笼统显示为 OMP。
    /// 已知 id 给出稳定短名；未知 id 原样显示（仍可区分是哪个提供方）；
    /// 缺失时才回退到 OMP。
    /// </summary>
    internal static string OmpProviderShortName(string? providerId) => providerId switch
    {
        null or "" => "OMP",
        "google-antigravity" => "Antigravity",
        "openai-codex" => "Codex",
        "github-copilot" => "Copilot",
        "anthropic" or "claude-code" => "Claude",
        "openai" => "OpenAI",
        "google" or "google-gemini-cli" => "Gemini",
        _ => providerId,
    };

    internal static string FreeName(FreeEngineProvider provider) => EngineWording.NameFor(provider);

    internal static string ModelName(ProviderProfile profile) => profile.ResolvedExecutionKind switch
    {
        EngineExecutionKind.CodexAppServer or EngineExecutionKind.OmpRpc => profile.CliConnection?.ModelId ?? string.Empty,
        EngineExecutionKind.ChatGptDirect => profile.DirectConnection?.ModelId ?? string.Empty,
        _ => profile.TextModel,
    };


    internal static ContextMenu Create(
        Action<string> selectProfile,
        Func<FreeEngineProvider, Task> selectFree,
        Action manage,
        Func<string, Task>? selectCustomApi = null)
    {
        var menu = new ContextMenu { MinWidth = 172, MaxWidth = 300, MaxHeight = 420 };
        AddTextChoices(menu, selectProfile, selectFree, selectCustomApi);
        menu.Items.Add(new Separator());
        var settings = new MenuItem { Header = ActionRow("IconSettings", "管理引擎") };
        System.Windows.Automation.AutomationProperties.SetName(settings, "管理引擎");
        settings.Click += (_, _) => manage();
        menu.Items.Add(settings);
        return menu;
    }

    internal static void AddTextChoices(
        ContextMenu menu,
        Action<string> selectProfile,
        Func<FreeEngineProvider, Task> selectFree,
        Func<string, Task>? selectCustomApi = null)
    {
        var config = ProfileManager.Load();
        var current = ReadCurrent();
        var activeId = current.Profile?.Id;
        var shell = ShellSettingsStore.Load();
        menu.Items.Add(Header("模型"));
        foreach (var profile in config.Profiles.Where(profile => profile.SupportsText && profile.IsEnabled))
        {
            var id = profile.Id;
            var item = ProfileItem(profile, ModelName(profile), id == activeId);
            item.Tag = id;
            item.Click += (_, _) =>
            {
                if (!IsCurrentChoice(id)) selectProfile(id);
            };
            menu.Items.Add(item);
        }
        menu.Items.Add(Header("公共"));
        var freeSelected = current.IsFree;
        var providers = new[]
        {
            FreeEngineProvider.Auto,
            FreeEngineProvider.Google,
            FreeEngineProvider.Bing,

            FreeEngineProvider.MyMemory,
            FreeEngineProvider.Yandex,
            FreeEngineProvider.Tencent,
            FreeEngineProvider.Volcengine,
        };
        foreach (var provider in providers)
        {
            if (shell.IsFreeRouteDisabled(provider) && !(freeSelected && shell.FreeEngineProvider == provider))
            {
                continue;
            }
            var selected = provider;
            var active = freeSelected && shell.FreeEngineProvider == provider;
            var item = new MenuItem
            {
                Header = CheckRow(FreeName(provider), FreeMenuHint(provider), active),
                ToolTip = FreeDetail(provider),
                FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal,
                Tag = provider,
            };
            System.Windows.Automation.AutomationProperties.SetName(item, EngineWording.DisplayNameFor(provider));
            item.Click += async (_, _) =>
            {
                if (!IsCurrentChoice(null, selected))
                    await selectFree(selected);
            };
            menu.Items.Add(item);
        }

        var isComparisonActive = shell.TranslationComparison?.IsComparisonActive == true;
        var customEntries = CustomTranslationApi.LoadAll();
        if (customEntries.Count > 0)
        {
            var activeCustomId = CustomTranslationApi.LoadActive(shell.ActiveCustomTranslationApiId).Id;
            foreach (var entry in customEntries.Where(x => x.IsEnabled || (freeSelected && shell.FreeEngineProvider == FreeEngineProvider.Custom && x.Id == activeCustomId)))
            {
                var entryId = entry.Id;
                var active = freeSelected && shell.FreeEngineProvider == FreeEngineProvider.Custom && string.Equals(entryId, activeCustomId, StringComparison.Ordinal);
                var host = Uri.TryCreate(entry.Endpoint, UriKind.Absolute, out var uri) ? uri.Host : "JSON POST";
                var item = new MenuItem
                {
                    Header = CheckRow(entry.Name, host, active),
                    ToolTip = $"{entry.Name}\n{entry.Endpoint}",
                    FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal,
                    Tag = entryId,
                };
                System.Windows.Automation.AutomationProperties.SetName(item, entry.Name);
                item.Click += async (_, _) =>
                {
                    if (active && !isComparisonActive) return;
                    if (selectCustomApi is not null)
                    {
                        await selectCustomApi(entryId);
                    }
                    else
                    {
                        ShellSettingsStore.Update(s => s with { ActiveCustomTranslationApiId = entryId });
                        await selectFree(FreeEngineProvider.Custom);
                    }
                };
                menu.Items.Add(item);
            }
        }
        else if (!shell.IsFreeRouteDisabled(FreeEngineProvider.Custom) || (freeSelected && shell.FreeEngineProvider == FreeEngineProvider.Custom))
        {
            var active = freeSelected && shell.FreeEngineProvider == FreeEngineProvider.Custom;
            var fallbackItem = new MenuItem
            {
                Header = CheckRow(FreeName(FreeEngineProvider.Custom), FreeMenuHint(FreeEngineProvider.Custom), active),
                ToolTip = FreeDetail(FreeEngineProvider.Custom),
                FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal,
                Tag = FreeEngineProvider.Custom,
            };
            System.Windows.Automation.AutomationProperties.SetName(fallbackItem, EngineWording.DisplayNameFor(FreeEngineProvider.Custom));
            fallbackItem.Click += async (_, _) =>
            {
                if (!IsCurrentChoice(null, FreeEngineProvider.Custom))
                    await selectFree(FreeEngineProvider.Custom);
            };
            menu.Items.Add(fallbackItem);
        }
    }

    private static bool IsCurrentChoice(string? profileId, FreeEngineProvider? provider = null)
    {
        try
        {
            var shell = ShellSettingsStore.Load();
            if (shell.TranslationComparison?.IsComparisonActive == true)
            {
                return false;
            }
            var current = ReadCurrent();
            return provider is { } free
                ? current.IsFree && shell.FreeEngineProvider == free
                : current.Profile?.Id == profileId;
        }
        catch (Exception)
        {
            // A config read failure belongs to the surface's guarded switch
            // operation, not an unhandled exception in the menu click.
            return false;
        }
    }

    internal static MenuItem ProfileItem(ProviderProfile profile, string model, bool active)
    {
        // Primary shows the concise engine name (matching the route button after selection);
        // secondary shows the compact model identifier so both engine and model are clear.
        var primary = ShortName(profile);
        var compactModel = CompactModelName(model);
        var secondary = !string.IsNullOrWhiteSpace(compactModel) &&
            !string.Equals(compactModel, primary, StringComparison.OrdinalIgnoreCase)
            ? compactModel
            : null;
        var item = new MenuItem
        {
            Header = CheckRow(primary, secondary, active),
            ToolTip = Detail(profile, model),
            FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal,
        };
        System.Windows.Automation.AutomationProperties.SetName(item, Detail(profile, model));
        return item;
    }

    /// <summary>
    /// Shared single-line menu row: fixed 16px leading check slot (no wide
    /// MenuItem icon column), primary label, optional inline secondary label.
    /// </summary>
    internal static StackPanel CheckRow(string primary, string? secondary, bool active)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 1, 0, 1) };
        var slot = new Border { Width = 16, VerticalAlignment = VerticalAlignment.Center };
        if (active)
        {
            slot.Child = ActiveCheck();
        }
        row.Children.Add(slot);
        var name = Label(primary);
        name.VerticalAlignment = VerticalAlignment.Center;
        name.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        row.Children.Add(name);
        if (!string.IsNullOrWhiteSpace(secondary))
        {
            var detail = Label(secondary);
            detail.FontSize = 11;
            detail.Margin = new Thickness(8, 0, 0, 0);
            detail.MaxWidth = 160;
            detail.VerticalAlignment = VerticalAlignment.Center;
            detail.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            row.Children.Add(detail);
        }
        return row;
    }

    internal static StackPanel ActionRow(string iconResourceKey, string text)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 1, 0, 1) };
        var slot = new Border { Width = 16, VerticalAlignment = VerticalAlignment.Center };
        if (Application.Current?.TryFindResource(iconResourceKey) is Geometry geometry)
        {
            var icon = new System.Windows.Shapes.Path
            {
                Data = geometry,
                Width = 11,
                Height = 11,
                Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            icon.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "TextSecondaryBrush");
            slot.Child = icon;
        }
        row.Children.Add(slot);
        row.Children.Add(Label(text));
        return row;
    }


    internal static MenuItem Header(string text)
    {
        var item = new MenuItem { Header = text, Focusable = false, IsHitTestVisible = false, FontSize = 11 };
        item.SetResourceReference(Control.ForegroundProperty, "TextTertiaryBrush");
        return item;
    }

    internal static FrameworkElement? ActiveCheck()
    {
        if (Application.Current?.TryFindResource("IconCheck") is not Geometry geometry) return null;
        var check = new System.Windows.Shapes.Path
        {
            Data = geometry, Width = 12, Height = 12, Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
        };
        check.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "AccentBrush");
        return check;
    }

    private static TextBlock Label(string text) => new()
    {
        Text = text, MaxWidth = 180, TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center,
    };

    private static string Detail(ProviderProfile profile, string model)
    {
        var source = profile.ResolvedExecutionKind switch
        {
            EngineExecutionKind.CodexAppServer => "Codex 登录",
            EngineExecutionKind.OmpRpc => $"OMP · {OmpProviderShortName(profile.CliConnection?.UpstreamProviderId)}",
            EngineExecutionKind.ChatGptDirect => "ChatGPT 账号直连",
            EngineExecutionKind.Unknown => "不支持的连接类型",
            _ => ProviderSettings.ClassifyEndpoint(profile.ApiBaseUrl) == EndpointClass.Loopback ? "本机服务" : "API 服务",
        };
        var title = ShortName(profile);
        return string.IsNullOrWhiteSpace(model)
            ? $"{title}\n{source}"
            : $"{title} · {CompactModelName(model)}\n{source}";
    }

    internal static string? MenuHintFor(FreeEngineProvider provider) => FreeMenuHint(provider);

    internal static string DetailFor(FreeEngineProvider provider) => FreeDetail(provider);

    private static string? FreeMenuHint(FreeEngineProvider provider) => provider switch
    {
        FreeEngineProvider.Bing => "实验性 · 先测速",
        FreeEngineProvider.Auto => "单次择一",
        FreeEngineProvider.MyMemory => "≤500字节",
        FreeEngineProvider.Yandex => "免 Key · 手动选用",
        FreeEngineProvider.Tencent => "实验性 · 手动选用",
        FreeEngineProvider.Volcengine => "实验性 · 手动选用",
        FreeEngineProvider.Custom => "JSON POST",
        _ => null,
    };

    private static string FreeDetail(FreeEngineProvider provider) => provider switch
    {
        FreeEngineProvider.Yandex => "免配置 · 仅文字；发送至 translate.yandex.net；需手动选择，不参与自动优选；不区分中文简繁，繁体目标不可用。",
        FreeEngineProvider.Tencent => "实验性免费网页接口（非腾讯云官方 API / 混元模型）· 仅文字；发送至 transmart.qq.com；仅支持中/英/日/韩/俄，手动选用，不参与自动优选。",
        FreeEngineProvider.Volcengine => "实验性免费网页接口（非火山方舟 / 豆包大模型）· 仅文字；发送至 translate.volcengine.com；需手动选择，不参与自动优选。",
        FreeEngineProvider.Custom => "自定义 JSON 翻译接口 · 仅文字\n仅发给你配置的地址，不参与自动优选。可在设置中修改请求模板与译文字段。",
        FreeEngineProvider.Auto => "免配置 · 仅文字\n按健康度与输入形态择一路由（Google / Bing / MyMemory）；每次只发给一条。",
        FreeEngineProvider.Bing => "免配置 · 仅文字\n发送至 edge.microsoft.com；匿名接口可能拒绝访问，仅测速成功后参与自动优选。",
        FreeEngineProvider.MyMemory => "免配置 · 仅文字\n发送至 api.mymemory.translated.net（单次 ≤500 字节）；需先授权。",
        _ => "免配置 · 仅文字\n发送至 translate.google.com / translate.googleapis.com / clients5.google.com；需先授权。",
    };
}
