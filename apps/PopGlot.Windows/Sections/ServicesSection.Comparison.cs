using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using PopGlot.Windows.Services;
using PopGlot.Windows.Services.AiConnections;

namespace PopGlot.Windows.Sections;

internal sealed record ComparisonSelectedRow(
    ComparisonEngineRef Reference,
    string DisplayName,
    string DetailLine,
    string TooltipDetail,
    Geometry Icon,
    Brush IconForeground,
    Brush IconBackground,
    bool AutoExpand,
    int OrderIndex,
    bool CanMoveUp,
    bool CanMoveDown,
    Visibility WarningBadgeVisibility,
    string WarningText,
    StatusTone WarningTone,
    Brush WarningForeground,
    Brush WarningBackground,
    string AutoExpandAutomationName,
    string MoveUpAutomationName,
    string MoveDownAutomationName,
    string RemoveAutomationName);

internal sealed record ComparisonCandidateRow(
    ComparisonEngineRef Reference,
    string DisplayName,
    string DetailLine,
    string TooltipDetail,
    Geometry Icon,
    Brush IconForeground,
    Brush IconBackground,
    bool CanAdd,
    double RowOpacity,
    Visibility WarningBadgeVisibility,
    string WarningText,
    Brush WarningForeground,
    Brush WarningBackground,
    string AddAutomationName);

public partial class ServicesSection
{
    internal void ShowComparisonInspector()
    {
        DisarmAllConfirms();
        _catalogOperation?.Cancel();
        CancelCliOperation();
        _activeInspector = InspectorKind.Comparison;
        _selectedFreeRoute = null;
        _editingProfileId = null;
        _isAdding = false;
        ClearSidebarSelectionsExcept(InspectorKind.Comparison);

        if (EditorEmpty is not null) EditorEmpty.Visibility = Visibility.Collapsed;
        if (EditorForm is not null) EditorForm.Visibility = Visibility.Collapsed;
        if (RouteInspectorPanel is not null) RouteInspectorPanel.Visibility = Visibility.Collapsed;
        if (CustomApiInspectorPanel is not null) CustomApiInspectorPanel.Visibility = Visibility.Collapsed;
        if (ProviderGalleryPanel is not null) ProviderGalleryPanel.Visibility = Visibility.Collapsed;
        if (CliConnectionsPanel is not null) CliConnectionsPanel.Visibility = Visibility.Collapsed;
        if (ComparisonInspectorPanel is not null) ComparisonInspectorPanel.Visibility = Visibility.Visible;
        UpdateSidebarActionHighlights(galleryActive: false, comparisonActive: true);

        RefreshComparisonEngineList();
    }

    private void ComparisonConfigNav_Click(object sender, RoutedEventArgs e)
    {
        if (IsEditorDirty)
        {
            BeginDraftGuard("当前修改尚未保存", () =>
            {
                ClearEditorDirty();
                ShowComparisonInspector();
            });
            return;
        }
        ShowComparisonInspector();
    }

    internal void RefreshComparisonEngineList()
    {
        try { ProfileManager.PruneComparisonSettingsInStore(); } catch { }

        var shell = LoadShellSettingsSafe();
        var config = ProfileManager.Load();
        var customApis = CustomTranslationApi.LoadAll();
        var credPassCache = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        var comparison = ComparisonSettings.NormalizeOrEmpty(shell.TranslationComparison);
        var selectedList = (comparison.Engines ?? [])
            .Where(item => ProfileManager.IsComparisonRefAvailable(item, config, shell))
            .ToList();
        var selectedCount = selectedList.Count;
        var toggleOn = comparison.Enabled && selectedCount >= ComparisonSettings.MinActiveEngines;

        if (ComparisonNavStatusText is not null)
        {
            ComparisonNavStatusText.Text = toggleOn ? $"{selectedCount} 路" : "关";
        }
        if (ComparisonCountBadgeText is not null)
        {
            ComparisonCountBadgeText.Text = $"已选 {selectedCount}/{ComparisonSettings.MaxEngines}";
        }
        if (ComparisonEnabledToggle is not null)
        {
            _syncingSplitUi = true;
            try { ComparisonEnabledToggle.IsChecked = toggleOn; }
            finally { _syncingSplitUi = false; }
        }
        if (ComparisonValidationHint is not null)
        {
            ComparisonValidationHint.Visibility = Visibility.Collapsed;
        }
        if (ComparisonSelectedEmptyText is not null)
        {
            ComparisonSelectedEmptyText.Visibility = selectedCount == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        if (ComparisonEngineList is null && ComparisonSelectedList is null)
        {
            return;
        }

        var selectedKeys = new HashSet<string>(selectedList.Select(x => x.CanonicalKey), StringComparer.Ordinal);
        var selectedRows = new List<ComparisonSelectedRow>(selectedList.Count);
        var candidateRows = new List<ComparisonCandidateRow>();
        var isFull = selectedCount >= ComparisonSettings.MaxEngines;

        var profileById = config.Profiles.ToDictionary(p => p.Id, StringComparer.Ordinal);
        var customById = customApis.ToDictionary(c => c.Id, StringComparer.Ordinal);

        (string DisplayName, string DetailLine, string TooltipDetail, BrandVisual Visual, bool Executable, string WarningText, StatusTone WarningTone)
            DescribeProfile(ProviderProfile profile)
        {
            var hasKey = HasProfileStoredKeyCached(profile, config.ActiveProfileId, credPassCache);
            var (stateText, stateTone) = DescribeProfileState(profile, hasKey,
                _testOutcomes.TryGetValue(profile.Id, out var outcome) ? outcome : null);
            var executable = profile.IsEnabled && ProfileManager.IsTextEngineExecutable(profile);
            var model = profile.ResolvedExecutionKind switch
            {
                EngineExecutionKind.CodexAppServer or EngineExecutionKind.OmpRpc =>
                    profile.CliConnection?.ModelId ?? string.Empty,
                EngineExecutionKind.ChatGptDirect =>
                    profile.DirectConnection?.ModelId ?? string.Empty,
                _ => profile.TextModel,
            };
            var brandKey = ResolveBrandKey(
                profile.Name, profile.ApiBaseUrl, profile.ProviderType,
                profile.ResolvedExecutionKind, profile.CliConnection?.UpstreamProviderId, model);
            var visual = ResolveBrandVisual(brandKey);
            var detail = string.IsNullOrWhiteSpace(model)
                ? ProfileRowSummary(profile)
                : $"{model} · {(executable ? "AI 引擎" : stateText)}";
            return (profile.Name, detail, $"{profile.Name}\n{detail}", visual, executable, stateText, executable ? stateTone : StatusTone.Warning);
        }

        (string DisplayName, string DetailLine, string TooltipDetail, BrandVisual Visual)
            DescribeFree(FreeEngineProvider provider)
        {
            var name = EngineWording.DisplayNameFor(provider);
            var hint = provider switch
            {
                FreeEngineProvider.Bing => "edge.microsoft.com · 免 Key",
                FreeEngineProvider.Youdao => "dict.youdao.com · 词典释义",
                FreeEngineProvider.MyMemory => "api.mymemory.translated.net · ≤500B",
                FreeEngineProvider.Yandex => "translate.yandex.net · 句子翻译",
                _ => "translate.google.com · 公共引擎",
            };
            var brandKey = provider switch
            {
                FreeEngineProvider.Bing => "route:bing",
                FreeEngineProvider.Youdao => "route:youdao",
                FreeEngineProvider.MyMemory => "route:mymemory",
                FreeEngineProvider.Yandex => "route:yandex",
                _ => "route:google",
            };
            return (name, hint, name, ResolveBrandVisual(brandKey));
        }

        (string DisplayName, string DetailLine, string TooltipDetail, BrandVisual Visual)
            DescribeCustom(CustomTranslationApiOptions custom)
        {
            var host = Uri.TryCreate(custom.Endpoint, UriKind.Absolute, out var uri) ? uri.Host : "JSON POST";
            var visual = ResolveBrandVisual(ResolveCustomApiBrandKey(custom.Name, custom.Endpoint));
            return (custom.Name, $"自定义 API · {host}", $"{custom.Name}\n{custom.Endpoint}", visual);
        }

        for (var i = 0; i < selectedList.Count; i++)
        {
            var item = selectedList[i];
            switch (item.Kind)
            {
                case ComparisonEngineKind.Profile when profileById.TryGetValue(item.Id, out var p) && p.SupportsText && p.IsEnabled:
                    {
                        var info = DescribeProfile(p);
                        selectedRows.Add(CreateSelectedRow(
                            item,
                            info.DisplayName,
                            info.DetailLine,
                            info.TooltipDetail,
                            info.Visual,
                            i,
                            selectedCount,
                            showWarning: !info.Executable,
                            warningText: info.WarningText,
                            warningTone: info.WarningTone));
                        break;
                    }
                case ComparisonEngineKind.FreeProvider when Enum.TryParse<FreeEngineProvider>(item.Id, true, out var fp) &&
                                                            ComparisonEngineRef.IsSupportedFreeProvider(fp) &&
                                                            !shell.IsFreeRouteDisabled(fp):
                    {
                        var info = DescribeFree(fp);
                        selectedRows.Add(CreateSelectedRow(
                            item,
                            info.DisplayName,
                            info.DetailLine,
                            info.TooltipDetail,
                            info.Visual,
                            i,
                            selectedCount,
                            showWarning: false,
                            warningText: string.Empty,
                            warningTone: StatusTone.Info));
                        break;
                    }
                case ComparisonEngineKind.CustomApi when customById.TryGetValue(item.Id, out var ca) && ca.IsEnabled:
                    {
                        var info = DescribeCustom(ca);
                        selectedRows.Add(CreateSelectedRow(
                            item,
                            info.DisplayName,
                            info.DetailLine,
                            info.TooltipDetail,
                            info.Visual,
                            i,
                            selectedCount,
                            showWarning: false,
                            warningText: string.Empty,
                            warningTone: StatusTone.Info));
                        break;
                    }
            }
        }

        foreach (var profile in config.Profiles.Where(p => p.SupportsText && p.IsEnabled))
        {
            var reference = ComparisonEngineRef.ForProfile(profile.Id);
            if (selectedKeys.Contains(reference.CanonicalKey)) continue;
            var info = DescribeProfile(profile);
            candidateRows.Add(CreateCandidateRow(
                reference,
                info.DisplayName,
                info.DetailLine,
                isFull ? $"已满 {ComparisonSettings.MaxEngines} 个引擎，先从上方移除一项即可添加" : info.TooltipDetail,
                info.Visual,
                canAdd: !isFull,
                showWarning: !info.Executable,
                warningText: info.WarningText,
                warningTone: info.WarningTone));
        }

        FreeEngineProvider[] publicOrder =
        [
            FreeEngineProvider.Auto,
            FreeEngineProvider.Google,
            FreeEngineProvider.Bing,
            FreeEngineProvider.Youdao,
            FreeEngineProvider.MyMemory,
            FreeEngineProvider.Yandex,
        ];
        foreach (var provider in publicOrder)
        {
            if (shell.IsFreeRouteDisabled(provider)) continue;
            var reference = ComparisonEngineRef.ForFreeProvider(provider);
            if (selectedKeys.Contains(reference.CanonicalKey)) continue;
            var info = DescribeFree(provider);
            candidateRows.Add(CreateCandidateRow(
                reference,
                info.DisplayName,
                info.DetailLine,
                isFull ? $"已满 {ComparisonSettings.MaxEngines} 个引擎，先从上方移除一项即可添加" : info.TooltipDetail,
                info.Visual,
                canAdd: !isFull,
                showWarning: false,
                warningText: string.Empty,
                warningTone: StatusTone.Info));
        }

        foreach (var custom in customApis.Where(c => c.IsEnabled))
        {
            var reference = ComparisonEngineRef.ForCustomApi(custom.Id);
            if (selectedKeys.Contains(reference.CanonicalKey)) continue;
            var info = DescribeCustom(custom);
            candidateRows.Add(CreateCandidateRow(
                reference,
                info.DisplayName,
                info.DetailLine,
                isFull ? $"已满 {ComparisonSettings.MaxEngines} 个引擎，先从上方移除一项即可添加" : info.TooltipDetail,
                info.Visual,
                canAdd: !isFull,
                showWarning: false,
                warningText: string.Empty,
                warningTone: StatusTone.Info));
        }

        if (ComparisonSelectedList is not null)
        {
            ComparisonSelectedList.ItemsSource = selectedRows;
        }
        if (ComparisonEngineList is not null)
        {
            ComparisonEngineList.ItemsSource = candidateRows;
        }
    }

    private ComparisonSelectedRow CreateSelectedRow(
        ComparisonEngineRef reference,
        string displayName,
        string detailLine,
        string tooltipDetail,
        BrandVisual visual,
        int orderIndex,
        int selectedCount,
        bool showWarning,
        string warningText,
        StatusTone warningTone)
    {
        var (fgKey, bgKey) = warningTone switch
        {
            StatusTone.Error => ("DangerBrush", "DangerSoftBrush"),
            _ => ("WarningBrush", "WarningSoftBrush"),
        };

        return new ComparisonSelectedRow(
            Reference: reference,
            DisplayName: displayName,
            DetailLine: detailLine,
            TooltipDetail: tooltipDetail,
            Icon: visual.Icon,
            IconForeground: visual.IconForeground,
            IconBackground: visual.IconBackground,
            AutoExpand: reference.AutoExpand,
            OrderIndex: orderIndex,
            CanMoveUp: orderIndex > 0,
            CanMoveDown: orderIndex >= 0 && orderIndex < selectedCount - 1,
            WarningBadgeVisibility: showWarning && !string.IsNullOrWhiteSpace(warningText) ? Visibility.Visible : Visibility.Collapsed,
            WarningText: warningText,
            WarningTone: warningTone,
            WarningForeground: (Brush)FindResource(fgKey),
            WarningBackground: (Brush)FindResource(bgKey),
            AutoExpandAutomationName: $"切换展开模式 {displayName}",
            MoveUpAutomationName: $"上移 {displayName}",
            MoveDownAutomationName: $"下移 {displayName}",
            RemoveAutomationName: $"从对比移除 {displayName}");
    }

    private ComparisonCandidateRow CreateCandidateRow(
        ComparisonEngineRef reference,
        string displayName,
        string detailLine,
        string tooltipDetail,
        BrandVisual visual,
        bool canAdd,
        bool showWarning,
        string warningText,
        StatusTone warningTone)
    {
        var (fgKey, bgKey) = warningTone switch
        {
            StatusTone.Error => ("DangerBrush", "DangerSoftBrush"),
            _ => ("WarningBrush", "WarningSoftBrush"),
        };

        return new ComparisonCandidateRow(
            Reference: reference,
            DisplayName: displayName,
            DetailLine: detailLine,
            TooltipDetail: tooltipDetail,
            Icon: visual.Icon,
            IconForeground: visual.IconForeground,
            IconBackground: visual.IconBackground,
            CanAdd: canAdd,
            RowOpacity: canAdd ? 1.0 : 0.5,
            WarningBadgeVisibility: showWarning && !string.IsNullOrWhiteSpace(warningText) ? Visibility.Visible : Visibility.Collapsed,
            WarningText: warningText,
            WarningForeground: (Brush)FindResource(fgKey),
            WarningBackground: (Brush)FindResource(bgKey),
            AddAutomationName: $"添加 {displayName} 到对比");
    }

    private void ComparisonEnabledToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingSplitUi || sender is not ToggleButton toggle)
        {
            return;
        }
        var wantEnable = toggle.IsChecked == true;
        try { ProfileManager.PruneComparisonSettingsInStore(); } catch { }
        var shell = LoadShellSettingsSafe();
        var current = ComparisonSettings.NormalizeOrEmpty(shell.TranslationComparison);
        var list = (current.Engines ?? []).ToList();

        if (!wantEnable)
        {
            SaveComparisonSettings(new ComparisonSettings(false, list));
            StatusChanged?.Invoke("已关闭多引擎对比。", StatusTone.Info);
            return;
        }

        if (list.Count < ComparisonSettings.MinActiveEngines)
        {
            AutoFillComparisonEngines(list, shell);
        }

        if (list.Count < ComparisonSettings.MinActiveEngines)
        {
            SaveComparisonSettings(new ComparisonSettings(false, list));
            StatusChanged?.Invoke("可用引擎不足 2 个，请先启用或配置至少 2 个翻译引擎。", StatusTone.Warning);
            return;
        }

        SaveComparisonSettings(new ComparisonSettings(true, list));
        StatusChanged?.Invoke($"已开启多引擎对比（{list.Count} 个引擎）。", StatusTone.Success);
    }

    private static void AutoFillComparisonEngines(List<ComparisonEngineRef> list, ShellSettings shell)
    {
        var config = ProfileManager.Load();
        var customApis = CustomTranslationApi.LoadAll();

        void TryAppend(ComparisonEngineRef candidate)
        {
            if (list.Count >= ComparisonSettings.MinActiveEngines) return;
            if (list.Any(x => x.CanonicalKey == candidate.CanonicalKey)) return;
            if (!ProfileManager.IsComparisonRefAvailable(candidate, config, shell)) return;
            list.Add(candidate);
        }

        // 1. Current active main engine first
        if (!config.PreferFreeEngine && config.TryGetActiveProfile() is { } activeProfile && activeProfile.SupportsText && activeProfile.IsEnabled)
        {
            TryAppend(ComparisonEngineRef.ForProfile(activeProfile.Id));
        }
        else if (shell.FreeEngineProvider == FreeEngineProvider.Custom)
        {
            var activeCustom = CustomTranslationApi.LoadActive(shell.ActiveCustomTranslationApiId);
            if (activeCustom.IsEnabled && !string.IsNullOrWhiteSpace(activeCustom.Endpoint))
            {
                TryAppend(ComparisonEngineRef.ForCustomApi(activeCustom.Id));
            }
        }
        else if (ComparisonEngineRef.IsSupportedFreeProvider(shell.FreeEngineProvider))
        {
            TryAppend(ComparisonEngineRef.ForFreeProvider(shell.FreeEngineProvider));
        }

        // 2. Backup candidates: configured executable AI profiles -> domestic-friendly free routes -> custom APIs -> remaining AI profiles
        foreach (var profile in config.Profiles.Where(p => p.SupportsText && p.IsEnabled && ProfileManager.IsTextEngineExecutable(p)))
        {
            TryAppend(ComparisonEngineRef.ForProfile(profile.Id));
        }
        foreach (var custom in customApis.Where(c => c.IsEnabled && !string.IsNullOrWhiteSpace(c.Endpoint)))
        {
            TryAppend(ComparisonEngineRef.ForCustomApi(custom.Id));
        }
        FreeEngineProvider[] fallbackOrder =
        [
            FreeEngineProvider.Bing,
            FreeEngineProvider.Youdao,
            FreeEngineProvider.Auto,
            FreeEngineProvider.Google,
            FreeEngineProvider.MyMemory,
            FreeEngineProvider.Yandex,
        ];
        foreach (var provider in fallbackOrder)
        {
            TryAppend(ComparisonEngineRef.ForFreeProvider(provider));
        }
        foreach (var profile in config.Profiles.Where(p => p.SupportsText && p.IsEnabled))
        {
            TryAppend(ComparisonEngineRef.ForProfile(profile.Id));
        }
    }

    private void ComparisonAddEngine_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: ComparisonEngineRef reference })
        {
            return;
        }
        var current = ComparisonSettings.NormalizeOrEmpty(LoadShellSettingsSafe().TranslationComparison);
        var list = (current.Engines ?? []).ToList();
        if (list.Count >= ComparisonSettings.MaxEngines)
        {
            StatusChanged?.Invoke($"已满 {ComparisonSettings.MaxEngines} 个引擎，先从上方移除一项即可添加。", StatusTone.Info);
            return;
        }
        if (list.All(x => x.CanonicalKey != reference.CanonicalKey))
        {
            list.Add(reference with { AutoExpand = true });
        }
        var keepEnabled = current.Enabled && list.Count >= ComparisonSettings.MinActiveEngines;
        SaveComparisonSettings(new ComparisonSettings(keepEnabled, list));
        if (list.Count >= ComparisonSettings.MaxEngines)
        {
            StatusChanged?.Invoke($"对比组已满（最多 {ComparisonSettings.MaxEngines} 个引擎）。", StatusTone.Info);
        }
    }

    private void ComparisonRemoveEngine_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: ComparisonEngineRef reference })
        {
            return;
        }
        var current = ComparisonSettings.NormalizeOrEmpty(LoadShellSettingsSafe().TranslationComparison);
        var list = (current.Engines ?? []).Where(x => x.CanonicalKey != reference.CanonicalKey).ToList();
        var enabled = current.Enabled && list.Count >= ComparisonSettings.MinActiveEngines;
        SaveComparisonSettings(new ComparisonSettings(enabled, list));
        if (current.Enabled && !enabled)
        {
            StatusChanged?.Invoke("对比引擎少于 2 个，已自动暂停多引擎对比。", StatusTone.Info);
        }
    }

    private void ComparisonAutoExpandToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingSplitUi || sender is not ToggleButton { Tag: ComparisonEngineRef reference } toggle)
        {
            return;
        }
        var current = ComparisonSettings.NormalizeOrEmpty(LoadShellSettingsSafe().TranslationComparison);
        var list = (current.Engines ?? []).ToList();
        var index = list.FindIndex(x => x.CanonicalKey == reference.CanonicalKey);
        if (index < 0)
        {
            return;
        }
        var autoExpand = toggle.IsChecked == true;
        list[index] = list[index] with { AutoExpand = autoExpand };
        SaveComparisonSettings(current with { Engines = list });
        StatusChanged?.Invoke(
            autoExpand ? "已设为「自动展开」（每次对比自动请求）。" : "已设为「折叠按需」（点击时再发起请求，节省额度）。",
            StatusTone.Info);
    }

    private void ComparisonMoveUp_Click(object sender, RoutedEventArgs e) =>
        MoveComparisonEngine(sender, delta: -1);

    private void ComparisonMoveDown_Click(object sender, RoutedEventArgs e) =>
        MoveComparisonEngine(sender, delta: 1);

    private void MoveComparisonEngine(object sender, int delta)
    {
        if (sender is not Button { Tag: ComparisonEngineRef reference })
        {
            return;
        }
        var current = ComparisonSettings.NormalizeOrEmpty(LoadShellSettingsSafe().TranslationComparison);
        var list = (current.Engines ?? []).ToList();
        var index = list.FindIndex(x => x.CanonicalKey == reference.CanonicalKey);
        var next = index + delta;
        if (index < 0 || next < 0 || next >= list.Count)
        {
            return;
        }
        (list[index], list[next]) = (list[next], list[index]);
        SaveComparisonSettings(current with { Engines = list });
    }

    internal void SaveComparisonSettings(ComparisonSettings settings)
    {
        var normalized = settings.Normalize();
        ShellSettingsStore.Update(current => current with
        {
            TranslationComparison = normalized,
        });
        RefreshComparisonEngineList();
        RefreshActiveSummaryPill();
        ProfileChanged?.Invoke();
    }

    private static ShellSettings LoadShellSettingsSafe()
    {
        try { return ShellSettingsStore.Load(); }
        catch { return ShellSettings.Default; }
    }
}
