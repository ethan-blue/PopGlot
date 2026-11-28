using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using PopGlot.Windows.Services;

namespace PopGlot.Windows.Sections;

public partial class ServicesSection
{
    private enum InspectorKind
    {
        None,
        FreeRoute,
        CustomApi,
        ProfileOrDraft,
        Comparison,
    }

    private InspectorKind _activeInspector = InspectorKind.None;
    private FreeEngineProvider? _selectedFreeRoute;
    private string? _selectedCustomApiId;
    private bool _syncingSplitUi;

    private static string RouteHostForDisplay(FreeEngineProvider provider) => provider switch
    {
        FreeEngineProvider.Auto => "auto (按文本与健康度智能择一路由)",
        FreeEngineProvider.Bing => "edge.microsoft.com · 匿名实验接口（建议先测速）",
        FreeEngineProvider.Youdao => "dict.youdao.com · 单词与短语释义",
        FreeEngineProvider.MyMemory => "api.mymemory.translated.net · ≤ 500 字节",
        FreeEngineProvider.Yandex => "translate.yandex.net · 手动句子翻译",
        FreeEngineProvider.Google => "translate.google.com · 需代理，支持长文",
        _ => string.Empty,
    };

    internal void SyncInitialInspectorSelection()
    {
        var config = ProfileManager.Load();
        var shell = LoadShellSettingsSafe();

        if (ComparisonSettings.NormalizeOrEmpty(shell.TranslationComparison).IsComparisonActive)
        {
            ShowComparisonInspector();
        }
        else if (!config.PreferFreeEngine && config.TryGetActiveProfile() is { } activeProfile)
        {
            SelectProfileInList(activeProfile.Id);
            OpenProfileInEditor(activeProfile.Id);
        }
        else if (shell.FreeEngineProvider == FreeEngineProvider.Custom)
        {
            _selectedCustomApiId = shell.ActiveCustomTranslationApiId;
            ShowCustomApiInspector();
        }
        else
        {
            var route = FreeRoutesList.ItemsSource is IEnumerable<FreeRouteRow> rows
                ? rows.FirstOrDefault(r => r.Provider == shell.FreeEngineProvider) ?? rows.FirstOrDefault()
                : null;
            if (route is not null)
            {
                _suppressListEvents = true;
                try { FreeRoutesList.SelectedItem = route; }
                finally { _suppressListEvents = false; }
                ShowRouteInspector(route);
            }
            else
            {
                ShowEditorEmptyFallback();
            }
        }
        RefreshActiveSummaryPill();
    }

    private static ProviderSettings? TryGetCoreSettingsSafe()
    {
        try { return CoreBridge.GetSettings(); }
        catch { return null; }
    }

    internal void RefreshActiveSummaryPill()
    {
        if (ActiveSummaryLabel is null || ActiveSummaryDot is null)
        {
            return;
        }
        var shell = LoadShellSettingsSafe();
        var comparison = ComparisonSettings.NormalizeOrEmpty(shell.TranslationComparison);
        if (comparison.IsComparisonActive)
        {
            var count = comparison.Engines?.Count ?? 0;
            var core = TryGetCoreSettingsSafe();
            var offlineBlocked = core is not null && (core.SafeDevMode || !core.NetworkEnabled);
            var tone = offlineBlocked ? StatusTone.Warning : StatusTone.Success;
            ActiveSummaryLabel.Text = $"对比 · {count} 路";
            ActiveSummaryDot.Fill = ToneBrush(tone);
            if (ActiveEngineButton is not null)
            {
                ActiveEngineButton.ToolTip = offlineBlocked
                    ? $"对比 · {count} 路（当前处于离线/断网模式）\n点击跳转到多引擎对比配置"
                    : $"对比 · {count} 路（多引擎对比已开启）\n点击跳转到多引擎对比配置";
            }
            return;
        }
        var current = TextRouteMenu.ReadCurrent();
        ActiveSummaryLabel.Text = current.Label;
        ActiveSummaryDot.Fill = ToneBrush(current.Tone);
        if (ActiveEngineButton is not null)
        {
            ActiveEngineButton.ToolTip = string.IsNullOrWhiteSpace(current.Detail)
                ? current.Label
                : $"{current.Label} · {current.Detail}\n点击跳转到当前正在使用的引擎";
        }
    }

    private void UpdateSplitInspectorHeaders(CoreProductConfig? config = null)
    {
        config ??= ProfileManager.Load();
        var isEditingSaved = _editingProfileId is not null && !_isAdding;
        var profile = isEditingSaved ? config.Profiles.FirstOrDefault(p => p.Id == _editingProfileId) : null;
        var isCurrentActive = profile is not null && !config.PreferFreeEngine && config.ActiveProfileId == profile.Id;

        if (ProfileActiveBadge is not null)
            ProfileActiveBadge.Visibility = isCurrentActive ? Visibility.Visible : Visibility.Collapsed;
        if (SetActiveProfileButton is not null)
            SetActiveProfileButton.Visibility = profile is not null && !isCurrentActive ? Visibility.Visible : Visibility.Collapsed;
        if (ProfileEnableSwitch is not null)
        {
            ProfileEnableSwitch.Visibility = Visibility.Collapsed;
            if (profile is not null) ProfileEnableSwitch.IsChecked = profile.IsEnabled;
        }

        if (CliActiveBadge is not null)
            CliActiveBadge.Visibility = isCurrentActive ? Visibility.Visible : Visibility.Collapsed;
        if (SetActiveCliButton is not null)
            SetActiveCliButton.Visibility = profile is not null && !isCurrentActive ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ClearSidebarSelectionsExcept(InspectorKind keep)
    {
        _suppressListEvents = true;
        try
        {
            if (keep != InspectorKind.FreeRoute && FreeRoutesList is not null)
            {
                FreeRoutesList.SelectedIndex = -1;
            }
            if (keep != InspectorKind.ProfileOrDraft && ProfilesListBox is not null)
            {
                ProfilesListBox.SelectedIndex = -1;
            }
            if (keep != InspectorKind.CustomApi && CustomApisListBox is not null)
            {
                CustomApisListBox.SelectedIndex = -1;
            }
        }
        finally
        {
            _suppressListEvents = false;
        }
    }

    private void ShowEditorEmptyFallback()
    {
        _activeInspector = InspectorKind.None;
        _selectedFreeRoute = null;
        RouteInspectorPanel.Visibility = Visibility.Collapsed;
        CustomApiInspectorPanel.Visibility = Visibility.Collapsed;
        if (ComparisonInspectorPanel is not null) ComparisonInspectorPanel.Visibility = Visibility.Collapsed;
        if (ProviderGalleryPanel is not null) ProviderGalleryPanel.Visibility = Visibility.Collapsed;
        EditorForm.Visibility = Visibility.Collapsed;
        EditorEmpty.Visibility = Visibility.Visible;
        if (CliConnectionsPanel is not null)
        {
            CancelCliOperation();
            CliConnectionsPanel.Visibility = Visibility.Collapsed;
        }
    }

    private void OpenProviderGallery_Click(object sender, RoutedEventArgs e)
    {
        if (HasBlockingDraft)
        {
            BeginDraftGuard("打开引擎画廊前请先处理当前草稿。", ShowProviderGallery);
            return;
        }
        ShowProviderGallery();
    }

    internal void ShowProviderGallery()
    {
        DisarmAllConfirms();
        _catalogOperation?.Cancel();
        CancelCliOperation();
        _activeInspector = InspectorKind.None;
        _selectedFreeRoute = null;
        _editingProfileId = null;
        _isAdding = false;
        ClearSidebarSelectionsExcept(InspectorKind.None);

        EditorEmpty.Visibility = Visibility.Collapsed;
        EditorForm.Visibility = Visibility.Collapsed;
        RouteInspectorPanel.Visibility = Visibility.Collapsed;
        CustomApiInspectorPanel.Visibility = Visibility.Collapsed;
        if (ComparisonInspectorPanel is not null) ComparisonInspectorPanel.Visibility = Visibility.Collapsed;
        if (CliConnectionsPanel is not null) CliConnectionsPanel.Visibility = Visibility.Collapsed;
        if (ProviderGalleryPanel is not null) ProviderGalleryPanel.Visibility = Visibility.Visible;
        UpdateSidebarActionHighlights(galleryActive: true, comparisonActive: false);
    }

    internal void UpdateSidebarActionHighlights(bool galleryActive, bool comparisonActive)
    {
        if (OpenProviderGalleryButton is not null)
        {
            OpenProviderGalleryButton.SetResourceReference(
                Control.BackgroundProperty,
                galleryActive ? "AccentSoftBrush" : "SurfaceBrush");
            if (!galleryActive)
            {
                OpenProviderGalleryButton.Background = Brushes.Transparent;
            }
        }
        if (ComparisonConfigNavButton is not null)
        {
            if (comparisonActive)
            {
                ComparisonConfigNavButton.SetResourceReference(Control.BackgroundProperty, "AccentSoftBrush");
            }
            else
            {
                ComparisonConfigNavButton.Background = Brushes.Transparent;
            }
        }
    }

    private void ShowRouteInspector(FreeRouteRow row)
    {
        _activeInspector = InspectorKind.FreeRoute;
        _selectedFreeRoute = row.Provider;
        _editingProfileId = null;
        _isAdding = false;
        ClearSidebarSelectionsExcept(InspectorKind.FreeRoute);

        EditorEmpty.Visibility = Visibility.Collapsed;
        EditorForm.Visibility = Visibility.Collapsed;
        CustomApiInspectorPanel.Visibility = Visibility.Collapsed;
        if (ComparisonInspectorPanel is not null) ComparisonInspectorPanel.Visibility = Visibility.Collapsed;
        if (ProviderGalleryPanel is not null) ProviderGalleryPanel.Visibility = Visibility.Collapsed;
        if (CliConnectionsPanel is not null)
        {
            CancelCliOperation();
            CliConnectionsPanel.Visibility = Visibility.Collapsed;
        }
        RouteInspectorPanel.Visibility = Visibility.Visible;
        UpdateSidebarActionHighlights(galleryActive: false, comparisonActive: false);

        SyncRouteInspectorContent(row);
    }

    private void SyncRouteInspectorContent(FreeRouteRow row)
    {
        if (RouteInspectorTitle is null) return;
        ApplyBadgeVisual(RouteHeaderBadge, RouteHeaderIcon, new BrandVisual(
            row.Icon ?? Geometry.Empty,
            row.IconForeground ?? ToneTextBrush(StatusTone.Info),
            row.IconBackground ?? (Brush)FindResource("AccentSoftBrush")));
        RouteInspectorTitle.Text = row.Name;
        RouteInspectorTag.Text = row.PrimaryTag;
        RouteInspectorHostText.Text = RouteHostForDisplay(row.Provider);
        RouteInspectorStatusDot.Fill = row.StateBrush;
        RouteInspectorLatencyText.Text = row.LatencyText;
        RouteInspectorLatencyText.Foreground = row.LatencyBrush;

        ProbeSelectedRouteButton.Tag = row.Provider;
        AutomationProperties.SetName(ProbeSelectedRouteButton, row.ProbeButtonName);
        SelectSelectedRouteButton.Tag = row.Provider;
        AutomationProperties.SetName(SelectSelectedRouteButton, row.SelectButtonName);
        SelectedRouteActiveBadge.Visibility = row.ActiveBadgeVisibility;
        SelectSelectedRouteButton.Visibility = row.SelectVisibility;

        RouteEnableSwitch.Tag = row.Provider;
        RouteEnableSwitch.Visibility = Visibility.Collapsed;
        _syncingSplitUi = true;
        try { RouteEnableSwitch.IsChecked = row.IsEnabled; }
        finally { _syncingSplitUi = false; }
    }

    private static string ResolveCustomApiBrandKey(string? name, string? endpoint)
    {
        var combined = $"{name} {endpoint}";
        if (combined.Contains("deepl.com", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("deepl api", StringComparison.OrdinalIgnoreCase))
        {
            return "route:deepl";
        }
        if (combined.Contains("caiyun", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("彩云", StringComparison.Ordinal))
        {
            return "route:caiyun";
        }
        if (combined.Contains("libre", StringComparison.OrdinalIgnoreCase))
        {
            return "route:libre";
        }
        return "custom";
    }

    private void RefreshCustomApisList(ShellSettings shell, bool hasActiveUserEngine)
    {
        if (CustomApisListBox is null) return;
        var store = CustomTranslationApi.LoadStore();
        var activeId = !hasActiveUserEngine && shell.FreeEngineProvider == FreeEngineProvider.Custom
            ? CustomTranslationApi.LoadActive(shell.ActiveCustomTranslationApiId).Id
            : null;

        var rows = new List<CustomApiRow>(store.Items.Count);
        foreach (var entry in store.Items)
        {
            var isActive = activeId is not null && string.Equals(entry.Id, activeId, StringComparison.Ordinal);
            var visual = ResolveBrandVisual(ResolveCustomApiBrandKey(entry.Name, entry.Endpoint), highlight: isActive);
            var host = Uri.TryCreate(entry.Endpoint, UriKind.Absolute, out var uri) ? uri.Host : entry.Endpoint;
            rows.Add(new CustomApiRow(
                Id: entry.Id,
                Name: entry.Name,
                Endpoint: entry.Endpoint,
                Icon: visual.Icon,
                IconForeground: visual.IconForeground,
                IconBackground: visual.IconBackground,
                IsActive: isActive,
                ActiveBadgeVisibility: isActive ? Visibility.Visible : Visibility.Collapsed,
                IsEnabled: entry.IsEnabled,
                RowOpacity: entry.IsEnabled ? 1.0 : 0.55,
                TooltipDetail: $"{entry.Name}\n{entry.Endpoint}",
                ToggleAutomationName: $"启用 {entry.Name}"));
        }

        _suppressListEvents = true;
        try
        {
            CustomApisListBox.ItemsSource = rows;
            if (CustomApisEmptyHint is not null)
            {
                CustomApisEmptyHint.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            if (_activeInspector == InspectorKind.CustomApi && _selectedCustomApiId is not null)
            {
                CustomApisListBox.SelectedItem = rows.FirstOrDefault(r => string.Equals(r.Id, _selectedCustomApiId, StringComparison.Ordinal));
            }
        }
        finally
        {
            _suppressListEvents = false;
        }
    }

    private void ShowCustomApiInspector()
    {
        var shell = ShellSettings.Default;
        try { shell = ShellSettingsStore.Load(); } catch { }
        var items = CustomTranslationApi.LoadAll();
        if (items.Count > 0)
        {
            var target = !string.IsNullOrWhiteSpace(_selectedCustomApiId)
                ? items.FirstOrDefault(x => string.Equals(x.Id, _selectedCustomApiId, StringComparison.Ordinal))
                : null;
            target ??= CustomTranslationApi.LoadActive(shell.ActiveCustomTranslationApiId);
            ShowCustomApiEntry(target, isNew: false);
            return;
        }
        ShowCustomApiEntry(new CustomTranslationApiOptions(), isNew: true);
    }

    private void ShowCustomApiEntry(CustomTranslationApiOptions entry, bool isNew)
    {
        DisarmAllConfirms();
        _activeInspector = InspectorKind.CustomApi;
        _selectedFreeRoute = null;
        _editingProfileId = null;
        _isAdding = false;
        _selectedCustomApiId = isNew ? null : entry.Id;
        ClearSidebarSelectionsExcept(InspectorKind.CustomApi);

        if (!isNew && CustomApisListBox?.ItemsSource is IEnumerable<CustomApiRow> rows)
        {
            _suppressListEvents = true;
            try
            {
                CustomApisListBox.SelectedItem = rows.FirstOrDefault(r => string.Equals(r.Id, entry.Id, StringComparison.Ordinal));
            }
            finally { _suppressListEvents = false; }
        }

        EditorEmpty.Visibility = Visibility.Collapsed;
        EditorForm.Visibility = Visibility.Collapsed;
        RouteInspectorPanel.Visibility = Visibility.Collapsed;
        if (ComparisonInspectorPanel is not null) ComparisonInspectorPanel.Visibility = Visibility.Collapsed;
        if (ProviderGalleryPanel is not null) ProviderGalleryPanel.Visibility = Visibility.Collapsed;
        if (CliConnectionsPanel is not null)
        {
            CancelCliOperation();
            CliConnectionsPanel.Visibility = Visibility.Collapsed;
        }
        CustomApiInspectorPanel.Visibility = Visibility.Visible;
        UpdateSidebarActionHighlights(galleryActive: false, comparisonActive: false);
        CustomApiEditor.LoadEntry(entry, isNew);
        UpdateCustomApiInspectorHeader(CustomApiEditor.CurrentDraftSnapshot);
        SyncCustomApiInspectorState();
    }

    private void UpdateCustomApiInspectorHeader(CustomTranslationApiOptions draft)
    {
        if (CustomApiInspectorTitle is null) return;
        var isNew = CustomApiEditor?.IsNewDraft ?? _selectedCustomApiId is null;
        var displayName = string.IsNullOrWhiteSpace(draft.Name)
            ? (isNew ? "新建自定义翻译 API" : "自定义翻译 API")
            : draft.Name.Trim();
        CustomApiInspectorTitle.Text = isNew && string.Equals(displayName, "自定义翻译 API", StringComparison.Ordinal)
            ? "新建自定义翻译 API"
            : displayName;
        if (CustomApiInspectorHostText is not null)
        {
            CustomApiInspectorHostText.Text = string.IsNullOrWhiteSpace(draft.Endpoint)
                ? "配置自定义 JSON POST 翻译接口"
                : draft.Endpoint.Trim();
        }
        if (CustomApiHeaderBadge is not null && CustomApiHeaderIcon is not null)
        {
            ApplyBadgeVisual(CustomApiHeaderBadge, CustomApiHeaderIcon,
                ResolveBrandVisual(ResolveCustomApiBrandKey(draft.Name, draft.Endpoint)));
        }
    }

    private void SyncCustomApiInspectorState()
    {
        var config = ProfileManager.Load();
        var shell = ShellSettings.Default;
        try { shell = ShellSettingsStore.Load(); } catch { }

        var isSavedEntry = !string.IsNullOrWhiteSpace(_selectedCustomApiId) && !(CustomApiEditor?.IsNewDraft ?? false);
        var entry = isSavedEntry
            ? CustomTranslationApi.LoadAll().FirstOrDefault(x => string.Equals(x.Id, _selectedCustomApiId, StringComparison.Ordinal))
            : null;
        var hasActiveUserEngine = !config.PreferFreeEngine && config.TryGetActiveProfile() is not null;
        var activeId = CustomTranslationApi.LoadActive(shell.ActiveCustomTranslationApiId).Id;
        var isCustomActive = entry is not null && !hasActiveUserEngine &&
            shell.FreeEngineProvider == FreeEngineProvider.Custom &&
            string.Equals(entry.Id, activeId, StringComparison.Ordinal);

        if (CustomApiActiveBadge is not null)
            CustomApiActiveBadge.Visibility = isCustomActive ? Visibility.Visible : Visibility.Collapsed;
        if (SelectCustomApiButton is not null)
            SelectCustomApiButton.Visibility = entry is not null && !isCustomActive ? Visibility.Visible : Visibility.Collapsed;
        if (DeleteCustomApiButton is not null)
            DeleteCustomApiButton.Visibility = entry is not null ? Visibility.Visible : Visibility.Collapsed;

        _syncingSplitUi = true;
        try
        {
            if (CustomApiInspectorEnableSwitch is not null)
            {
                CustomApiInspectorEnableSwitch.Visibility = Visibility.Collapsed;
                CustomApiInspectorEnableSwitch.IsChecked = entry?.IsEnabled ?? true;
            }
        }
        finally
        {
            _syncingSplitUi = false;
        }
    }

    private void OnCustomApiEntrySaved(CustomTranslationApiOptions saved, bool used)
    {
        _selectedCustomApiId = saved.Id;
        if (used)
        {
            ShellSettingsStore.Update(s => s with
            {
                FreeEngineProvider = FreeEngineProvider.Custom,
                ActiveCustomTranslationApiId = saved.Id,
            });
        }
        UpdateCustomApiInspectorHeader(saved);
    }

    internal void BeginAddCustomApi(CustomTranslationApiOptions entry)
    {
        if (HasBlockingDraft)
        {
            BeginDraftGuard("添加自定义 API 前请先处理当前草稿。", () => ShowCustomApiEntry(entry, isNew: true));
            return;
        }
        ShowCustomApiEntry(entry, isNew: true);
    }

    private void AddCustomApi_Click(object sender, RoutedEventArgs e) =>
        BeginAddCustomApi(new CustomTranslationApiOptions());

    private void CustomApisListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressListEvents || CustomApisListBox?.SelectedItem is not CustomApiRow row)
        {
            return;
        }
        var target = CustomTranslationApi.LoadAll().FirstOrDefault(x => string.Equals(x.Id, row.Id, StringComparison.Ordinal));
        if (target is null) return;
        if (HasBlockingDraft)
        {
            // Snap the list back to the entry still being edited so "cancel"
            // on the guard leaves the selection where the draft is.
            _suppressListEvents = true;
            try
            {
                CustomApisListBox.SelectedItem = string.IsNullOrWhiteSpace(_selectedCustomApiId)
                    ? null
                    : (CustomApisListBox.ItemsSource as IEnumerable<CustomApiRow>)?.FirstOrDefault(r => string.Equals(r.Id, _selectedCustomApiId, StringComparison.Ordinal));
            }
            finally { _suppressListEvents = false; }
            BeginDraftGuard("切换自定义 API 前请先处理当前草稿。", () => ShowCustomApiEntry(target, isNew: false));
            return;
        }
        ShowCustomApiEntry(target, isNew: false);
    }

    private void DeleteSelectedCustomApi()
    {
        if (string.IsNullOrWhiteSpace(_selectedCustomApiId)) return;
        var deletedId = _selectedCustomApiId;
        var updatedStore = CustomTranslationApi.DeleteEntry(deletedId);
        var shell = ShellSettings.Default;
        try { shell = ShellSettingsStore.Load(); } catch { }
        if (string.Equals(shell.ActiveCustomTranslationApiId, deletedId, StringComparison.Ordinal))
        {
            var nextActiveId = updatedStore.ActiveId;
            if (updatedStore.Items.Count == 0 && shell.FreeEngineProvider == FreeEngineProvider.Custom)
            {
                ShellSettingsStore.Update(s => s with
                {
                    FreeEngineProvider = FreeEngineProvider.Auto,
                    ActiveCustomTranslationApiId = null,
                });
            }
            else
            {
                ShellSettingsStore.Update(s => s with { ActiveCustomTranslationApiId = nextActiveId });
            }
        }
        _selectedCustomApiId = updatedStore.Items.FirstOrDefault()?.Id;
        try { ProfileManager.PruneComparisonSettingsInStore(); } catch { }
        RefreshFreeRoutesPanel();
        RefreshActiveSummaryPill();
        RefreshComparisonEngineList();
        ProfileChanged?.Invoke();
        if (updatedStore.Items.FirstOrDefault() is { } first)
        {
            ShowCustomApiEntry(first, isNew: false);
        }
        else
        {
            ShowCustomApiEntry(new CustomTranslationApiOptions(), isNew: true);
        }
        StatusChanged?.Invoke("已删除该自定义翻译 API。", StatusTone.Info);
    }

    private void ActiveEngineButton_Click(object sender, RoutedEventArgs e)
    {
        BeginDraftGuard("切换视图前请先处理当前未保存草稿。", () =>
        {
            var shell = LoadShellSettingsSafe();
            if (ComparisonSettings.NormalizeOrEmpty(shell.TranslationComparison).IsComparisonActive)
            {
                ShowComparisonInspector();
                return;
            }
            SyncInitialInspectorSelection();
        });
    }

    private void SidebarFilter_Changed(object sender, RoutedEventArgs e)
    {
        if (SidebarTranslationGroup is null || SidebarAiGroup is null || PresetsPanel is null)
        {
            return;
        }
        var showTranslate = FilterAllRadio.IsChecked == true || FilterTranslateRadio.IsChecked == true;
        var showAi = FilterAllRadio.IsChecked == true || FilterAiRadio.IsChecked == true;
        SidebarTranslationGroup.Visibility = showTranslate ? Visibility.Visible : Visibility.Collapsed;
        SidebarAiGroup.Visibility = showAi ? Visibility.Visible : Visibility.Collapsed;
        if (PresetsHeaderRow is not null) PresetsHeaderRow.Visibility = showAi ? Visibility.Visible : Visibility.Collapsed;
        PresetsPanel.Visibility = showAi ? Visibility.Visible : Visibility.Collapsed;
    }

    private void FreeRoutesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressListEvents || FreeRoutesList.SelectedItem is not FreeRouteRow row)
        {
            return;
        }
        if (HasBlockingDraft)
        {
            var prevProvider = _selectedFreeRoute;
            _suppressListEvents = true;
            try
            {
                FreeRoutesList.SelectedItem = prevProvider is { } prev
                    ? (FreeRoutesList.ItemsSource as IEnumerable<FreeRouteRow>)?.FirstOrDefault(r => r.Provider == prev)
                    : null;
            }
            finally { _suppressListEvents = false; }

            BeginDraftGuard("切换引擎前请先处理当前草稿。", () =>
            {
                var target = (FreeRoutesList.ItemsSource as IEnumerable<FreeRouteRow>)?.FirstOrDefault(r => r.Provider == row.Provider) ?? row;
                ShowRouteInspector(target);
            });
            return;
        }
        ShowRouteInspector(row);
    }

    private void CustomApiSidebar_Click(object sender, MouseButtonEventArgs e)
    {
        if (HasBlockingDraft)
        {
            BeginDraftGuard("切换前请先处理当前草稿。", ShowCustomApiInspector);
            return;
        }
        ShowCustomApiInspector();
    }

    private void SelectCustomApiRoute_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_selectedCustomApiId))
        {
            StatusChanged?.Invoke("请先填写并保存此自定义翻译 API。", StatusTone.Warning);
            return;
        }
        if (!ProfileManager.TrySwitchToCustomTranslationApi(_selectedCustomApiId, out var error))
        {
            StatusChanged?.Invoke(error, StatusTone.Warning);
            return;
        }
        RefreshFreeRoutesPanel();
        SyncCustomApiInspectorState();
        RefreshActiveSummaryPill();
        ProfileChanged?.Invoke();
        StatusChanged?.Invoke("已切换到选中的自定义翻译 API。", StatusTone.Success);
    }

    private void ToggleCustomApiItemEnabled_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (_syncingSplitUi || sender is not ToggleButton { Tag: string customApiId } toggle) return;
        ApplyCustomApiEnabledState(customApiId, toggle.IsChecked == true);
    }

    private void ToggleCustomApiEnabled_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (_syncingSplitUi || string.IsNullOrWhiteSpace(_selectedCustomApiId) || sender is not ToggleButton toggle) return;
        ApplyCustomApiEnabledState(_selectedCustomApiId, toggle.IsChecked == true);
    }

    private void ApplyCustomApiEnabledState(string customApiId, bool enable)
    {
        var updatedStore = CustomTranslationApi.SetEnabled(customApiId, enable);
        var shell = ShellSettingsStore.Load();
        if (!enable && shell.FreeEngineProvider == FreeEngineProvider.Custom &&
            string.Equals(shell.ActiveCustomTranslationApiId ?? CustomTranslationApi.LoadActive().Id, customApiId, StringComparison.Ordinal))
        {
            var nextEnabled = updatedStore.Items.FirstOrDefault(x => x.IsEnabled);
            if (nextEnabled is not null)
            {
                ShellSettingsStore.Update(s => s with { ActiveCustomTranslationApiId = nextEnabled.Id });
            }
            else
            {
                ShellSettingsStore.Update(s => s with { FreeEngineProvider = FreeEngineProvider.Auto });
            }
        }
        try { ProfileManager.PruneComparisonSettingsInStore(); } catch { }
        RefreshFreeRoutesPanel();
        SyncCustomApiInspectorState();
        RefreshActiveSummaryPill();
        RefreshComparisonEngineList();
        ProfileChanged?.Invoke();
        var item = updatedStore.Items.FirstOrDefault(x => string.Equals(x.Id, customApiId, StringComparison.Ordinal));
        StatusChanged?.Invoke($"{item?.Name ?? "自定义翻译 API"} {(enable ? "已启用" : "已停用")}。", StatusTone.Info);
    }

    private void ToggleFreeRouteEnabled_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (_syncingSplitUi || sender is not ToggleButton { Tag: FreeEngineProvider provider } toggle) return;
        SetFreeRouteEnabledState(provider, toggle.IsChecked == true);
    }

    private void RouteInspectorEnableSwitch_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingSplitUi || sender is not ToggleButton { Tag: FreeEngineProvider provider } toggle) return;
        SetFreeRouteEnabledState(provider, toggle.IsChecked == true);
    }

    private void SetFreeRouteEnabledState(FreeEngineProvider provider, bool enable)
    {
        var shell = ShellSettingsStore.Update(s => s.WithFreeRouteEnabled(provider, enable));
        if (!enable && shell.FreeEngineProvider == provider)
        {
            // Fall back to Auto if user disables whichever route was currently active.
            ShellSettingsStore.Update(s => s with { FreeEngineProvider = FreeEngineProvider.Auto });
        }
        try { ProfileManager.PruneComparisonSettingsInStore(); } catch { }
        RefreshFreeRoutesPanel();
        RefreshActiveSummaryPill();
        RefreshComparisonEngineList();
        ProfileChanged?.Invoke();
        StatusChanged?.Invoke(
            $"{EngineWording.DisplayNameFor(provider)} {(enable ? "已启用" : "已停用")}。",
            StatusTone.Info);
    }

    private void ToggleProfileEnabled_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (_syncingSplitUi || sender is not ToggleButton { Tag: string profileId } toggle) return;
        ApplyProfileEnabledChange(profileId, toggle.IsChecked == true);
    }

    private void InspectorProfileEnableSwitch_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingSplitUi || _editingProfileId is null || sender is not ToggleButton toggle) return;
        ApplyProfileEnabledChange(_editingProfileId, toggle.IsChecked == true);
    }

    private void ApplyProfileEnabledChange(string profileId, bool enable)
    {
        try
        {
            var config = ProfileManager.SetProfileEnabled(profileId, enable);
            var target = config.Profiles.FirstOrDefault(p => p.Id == profileId);
            RefreshProfilesList();
            UpdateSplitInspectorHeaders(config);
            RefreshActiveSummaryPill();
            ProfileChanged?.Invoke();
            if (target is not null)
            {
                StatusChanged?.Invoke($"{target.Name} {(enable ? "已启用" : "已停用")}。", StatusTone.Info);
            }
        }
        catch (Exception ex)
        {
            StatusChanged?.Invoke($"切换状态失败：{ex.Message}", StatusTone.Error);
            RefreshProfilesList();
        }
    }

    private void SetActiveCurrentProfile_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_editingProfileId)) return;
        try
        {
            var config = ProfileManager.Load();
            var profile = config.Profiles.FirstOrDefault(p => p.Id == _editingProfileId);
            if (profile is null) return;
            if (!profile.IsEnabled)
            {
                ProfileManager.SetProfileEnabled(profile.Id, true);
            }
            if (!ProfileManager.TrySwitchActiveProfile(profile.Id, out var error))
            {
                StatusChanged?.Invoke(error, StatusTone.Warning);
                return;
            }
            RefreshProfilesList();
            UpdateSplitInspectorHeaders();
            RefreshActiveSummaryPill();
            ProfileChanged?.Invoke();
            StatusChanged?.Invoke($"已切换到「{profile.Name}」。", StatusTone.Success);
        }
        catch (Exception ex)
        {
            StatusChanged?.Invoke($"切换失败：{ex.Message}", StatusTone.Error);
        }
    }

    private void DismissDiscovery_Click(object sender, RoutedEventArgs e)
    {
        if (DiscoveryPanel is not null) DiscoveryPanel.Visibility = Visibility.Collapsed;
    }

    private void ForwardSidebarWheel(object sender, MouseWheelEventArgs e)
    {
        if (SidebarScroll is null) return;
        e.Handled = true;
        SidebarScroll.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
        {
            RoutedEvent = Mouse.MouseWheelEvent,
            Source = SidebarScroll,
        });
    }
}
