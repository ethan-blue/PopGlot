using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using PopGlot.Windows.Services;
using PopGlot.Windows.Services.AiConnections;

namespace PopGlot.Windows.Sections;

public partial class TranslateSection
{
    private enum SingleRouteTargetKind
    {
        Profile,
        FreeProvider,
        CustomApi,
    }

    private sealed record SingleRouteEngineChoice(
        SingleRouteTargetKind Kind,
        string Id,
        string DisplayLabel,
        string BrandKey,
        FreeEngineProvider FreeProvider = FreeEngineProvider.Google)
    {
        public override string ToString() => DisplayLabel;
    }

    private int _selectedRouteCount = 1;
    private bool _syncingRouteButtons;
    private bool _suppressSingleRouteComboChange;
    private bool _isSwitchingSingleRouteEngine;

    internal int SelectedRouteCount => _selectedRouteCount;

    /// <summary>
    /// Updates the route count from Alt+1..4 shortcuts in MainWindow.
    /// </summary>
    internal void SetRouteCountFromShortcut(int count)
    {
        if (count is < 1 or > 4)
        {
            return;
        }
        _ = ApplySelectedRouteCountAsync(count);
    }

    private async void RouteSegment_Checked(object sender, RoutedEventArgs e)
    {
        if (_syncingRouteButtons || !IsLoaded || sender is not RadioButton { Tag: string tag } ||
            !int.TryParse(tag, out var count))
        {
            return;
        }
        await ApplySelectedRouteCountAsync(count);
    }

    private void SyncRouteSegmentButtons(int count)
    {
        if (Route1Btn is null || Route2Btn is null || Route3Btn is null || Route4Btn is null)
        {
            return;
        }
        _syncingRouteButtons = true;
        try
        {
            Route1Btn.IsChecked = count == 1;
            Route2Btn.IsChecked = count == 2;
            Route3Btn.IsChecked = count == 3;
            Route4Btn.IsChecked = count == 4;
        }
        finally
        {
            _syncingRouteButtons = false;
        }
    }

    private async Task ApplySelectedRouteCountAsync(int count)
    {
        count = Math.Clamp(count, 1, ComparisonSettings.MaxEngines);
        _selectedRouteCount = count;
        SyncRouteSegmentButtons(count);

        if (count == 1)
        {
            _workbenchComparisonOverride = false;
            ClearWorkbenchComparisonSlots();
            var epoch = Interlocked.Increment(ref _currentEpoch);
            ApplyState(TranslateUiState.Initial with { Epoch = epoch });
            UpdateComparisonToggleVisual();
            RefreshSingleRouteEngineList();
            if (!string.IsNullOrWhiteSpace(TranslateInput.Text))
            {
                await TranslateAsync();
            }
            return;
        }

        var routes = ResolveWorkbenchComparisonRoutes(count);
        if (routes.Count < ComparisonSettings.MinActiveEngines)
        {
            _selectedRouteCount = 1;
            _workbenchComparisonOverride = false;
            SyncRouteSegmentButtons(1);
            UpdateComparisonToggleVisual();
            TranslateStatus.Text = "可用引擎不足 2 个，请先在「引擎」配置或允许公共翻译";
            return;
        }

        _workbenchComparisonOverride = true;
        UpdateComparisonToggleVisual();

        var source = TranslateInput.Text.Trim();
        if (!string.IsNullOrWhiteSpace(source))
        {
            await TranslateComparisonWorkbenchAsync(source, routes);
        }
        else
        {
            ShowIdleComparisonMatrix(routes);
            if (routes.Count < count)
            {
                TranslateStatus.Text = $"当前仅有 {routes.Count} 路可用引擎";
            }
            else
            {
                TranslateStatus.Text = $"已切换至 {routes.Count} 路对比 · 输入原文后按 {InterfaceKeys.TranslateKeyName} 翻译";
            }
        }
    }

    private void ShowIdleComparisonMatrix(IReadOnlyList<ComparisonRouteSnapshot> routes)
    {
        CancelWorkbenchComparisonWork();
        _comparisonSource = string.Empty;
        _comparisonSourceDirty = false;
        _selectedComparisonIndex = 0;

        var attemptId = Interlocked.Increment(ref _comparisonAttemptCounter);
        _comparisonSlots.Clear();
        var cards = new List<Border>(routes.Count);
        foreach (var route in routes)
        {
            var initialStage = route.BlockError is not null
                ? ComparisonSlotStage.Blocked
                : (!route.Reference.AutoExpand ? ComparisonSlotStage.Standby : ComparisonSlotStage.Waiting);
            var visual = ResolveBrandVisualForRoute(route);
            var slot = CreateWorkbenchComparisonSlot(
                index: route.Index,
                attemptId: attemptId,
                reference: route.Reference,
                route: route,
                engineName: route.DisplayName,
                shortDetail: route.ShortDetail,
                visual: visual,
                initialStage: initialStage,
                errorMessage: route.BlockError?.Message);
            if (route.BlockError is null && route.Reference.AutoExpand)
            {
                slot.StatusDot.Visibility = Visibility.Collapsed;
                slot.StatusTextBlock.Text = "就绪";
                slot.StatusTextBlock.SetResourceReference(TextBlock.ForegroundProperty, "TextTertiaryBrush");
                slot.PlaceholderBlock.Text = "输入原文后按 Ctrl+↵ 开始对比翻译。";
                slot.PlaceholderBlock.Visibility = Visibility.Visible;
            }
            else
            {
                RenderWorkbenchComparisonSlot(slot);
            }
            _comparisonSlots.Add(slot);
            cards.Add(slot.RootCard);
        }

        ComparisonCardsControl.ItemsSource = cards;
        UpdateComparisonGridColumns();
        UpdateComparisonSurfaceVisibility();
        ApplyComparisonMatrixBorders();
    }

    /// <summary>
    /// Applies edge-to-edge 1px hairline matrix borders matching compact.html .wb-matrix.
    /// </summary>
    private void ApplyComparisonMatrixBorders()
    {
        var count = _comparisonSlots.Count;
        if (count == 0)
        {
            return;
        }
        var cols = Math.Max(1, ComparisonColumns);
        var rows = (int)Math.Ceiling(count / (double)cols);

        for (var i = 0; i < count; i++)
        {
            var slot = _comparisonSlots[i];
            var col = i % cols;
            var row = i / cols;
            var right = col < cols - 1 ? 1 : 0;
            var bottom = row < rows - 1 ? 1 : 0;
            slot.RootCard.BorderThickness = new Thickness(0, 0, right, bottom);
            slot.RootCard.CornerRadius = new CornerRadius(0);
            slot.RootCard.Margin = new Thickness(0);
        }
    }

    /// <summary>
    /// Populates the single-route inline engine dropdown with real configured profiles,
    /// custom APIs, and the built-in public route.
    /// </summary>
    internal void RefreshSingleRouteEngineList()
    {
        if (SingleRouteEngineCombo is null)
        {
            return;
        }

        _suppressSingleRouteComboChange = true;
        try
        {
            var choices = new List<SingleRouteEngineChoice>();
            var config = ProfileManager.Load();
            var shell = ShellSettingsStore.Load();
            var customApis = CustomTranslationApi.LoadAll();

            foreach (var profile in config.Profiles.Where(p => p.SupportsText && p.IsEnabled))
            {
                var model = string.IsNullOrWhiteSpace(profile.TextModel) ? "默认模型" : profile.TextModel.Trim();
                var label = $"{profile.Name} · {model}";
                var brand = ResolveBrandKeyForProfile(profile);
                choices.Add(new SingleRouteEngineChoice(SingleRouteTargetKind.Profile, profile.Id, label, brand));
            }

            foreach (var custom in customApis.Where(c => c.IsEnabled && !string.IsNullOrWhiteSpace(c.Endpoint)))
            {
                var label = string.IsNullOrWhiteSpace(custom.Name) ? "自定义 API" : $"{custom.Name} · 自定义 API";
                choices.Add(new SingleRouteEngineChoice(
                    SingleRouteTargetKind.CustomApi,
                    custom.Id,
                    label,
                    CustomBrandKey(custom.Name, custom.Endpoint)));
            }

            if (shell.FreeEngineConsent != FreeEngineConsent.Denied)
            {
                var freeProvider = shell.FreeEngineProvider == FreeEngineProvider.Custom
                    ? FreeEngineProvider.Google
                    : shell.FreeEngineProvider;
                var freeName = EngineWording.NameFor(freeProvider);
                choices.Add(new SingleRouteEngineChoice(
                    SingleRouteTargetKind.FreeProvider,
                    freeProvider.ToString(),
                    $"{freeName} · 公共翻译",
                    FreeBrandKey(freeProvider),
                    freeProvider));
            }

            if (choices.Count == 0)
            {
                choices.Add(new SingleRouteEngineChoice(
                    SingleRouteTargetKind.FreeProvider,
                    "unconfigured",
                    "未配置引擎",
                    "route:auto"));
            }

            SingleRouteEngineCombo.ItemsSource = choices;

            SingleRouteEngineChoice? selected = null;
            if (!config.PreferFreeEngine && config.TryGetActiveProfile() is { } active)
            {
                selected = choices.FirstOrDefault(c =>
                    c.Kind == SingleRouteTargetKind.Profile &&
                    string.Equals(c.Id, active.Id, StringComparison.Ordinal));
            }
            else if (shell.FreeEngineProvider == FreeEngineProvider.Custom)
            {
                selected = choices.FirstOrDefault(c =>
                    c.Kind == SingleRouteTargetKind.CustomApi &&
                    string.Equals(c.Id, shell.ActiveCustomTranslationApiId, StringComparison.Ordinal));
            }
            else
            {
                selected = choices.FirstOrDefault(c => c.Kind == SingleRouteTargetKind.FreeProvider);
            }

            selected ??= choices[0];
            SingleRouteEngineCombo.SelectedItem = selected;
            UpdateSingleRouteBrandVisual(selected.BrandKey);
        }
        catch
        {
            // Keep existing selector state if local stores are temporarily unreadable.
        }
        finally
        {
            _suppressSingleRouteComboChange = false;
        }
    }

    private void UpdateSingleRouteBrandVisual(string brandKey)
    {
        if (SingleRouteBrandBadge is null || SingleRouteBrandIcon is null)
        {
            return;
        }
        var visual = ServicesSection.ResolveBrandVisual(brandKey);
        SingleRouteBrandIcon.Data = visual.Icon;
        SingleRouteBrandIcon.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "TextSecondaryBrush");
        SingleRouteBrandBadge.SetResourceReference(Border.BackgroundProperty, "SurfaceMutedBrush");
    }

    private async void SingleRouteEngineCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSingleRouteComboChange || _isSwitchingSingleRouteEngine ||
            SingleRouteEngineCombo?.SelectedItem is not SingleRouteEngineChoice choice ||
            choice.Id == "unconfigured")
        {
            return;
        }

        _isSwitchingSingleRouteEngine = true;
        try
        {
            UpdateSingleRouteBrandVisual(choice.BrandKey);
            TranslateStatus.Text = "正在切换引擎…";

            var (ok, error) = await Task.Run(() => choice.Kind switch
            {
                SingleRouteTargetKind.Profile => ProfileManager.TrySwitchActiveProfile(choice.Id, out var msg)
                    ? (true, string.Empty)
                    : (false, msg),
                SingleRouteTargetKind.CustomApi => ProfileManager.TrySwitchToCustomTranslationApi(choice.Id, out var msg)
                    ? (true, string.Empty)
                    : (false, msg),
                _ => ProfileManager.TrySwitchToFreeEngine(choice.FreeProvider, out var msg)
                    ? (true, string.Empty)
                    : (false, msg),
            });

            if (!ok)
            {
                TranslateStatus.Text = string.IsNullOrWhiteSpace(error) ? "切换引擎失败" : error;
                RefreshSingleRouteEngineList();
                return;
            }

            TranslateStatus.Text = $"已切换至 {choice.DisplayLabel}";
            if (RefreshHostEngineStatus is { } refresh) refresh();
            else RefreshAfterSettingsChanged();

            if (IsVisible && !string.IsNullOrWhiteSpace(TranslateInput.Text))
            {
                await TranslateAsync();
            }
        }
        catch (Exception ex)
        {
            TranslateStatus.Text = $"切换引擎失败：{ex.Message}";
        }
        finally
        {
            _isSwitchingSingleRouteEngine = false;
        }
    }

    private void UpdateToolbarWrap()
    {
        if (WbToolbarLayoutGrid is null || ToolbarLeftGroup is null || ToolbarRightGroup is null)
        {
            return;
        }

        var wrapToTwoRows = ActualWidth > 0 && ActualWidth < 620;
        if (wrapToTwoRows)
        {
            Grid.SetRow(ToolbarRightGroup, 1);
            Grid.SetColumn(ToolbarRightGroup, 0);
            Grid.SetColumnSpan(ToolbarRightGroup, 2);
            ToolbarRightGroup.HorizontalAlignment = HorizontalAlignment.Left;
            ToolbarRightGroup.Margin = new Thickness(0, 4, 0, 0);
        }
        else
        {
            Grid.SetRow(ToolbarRightGroup, 0);
            Grid.SetColumn(ToolbarRightGroup, 1);
            Grid.SetColumnSpan(ToolbarRightGroup, 1);
            ToolbarRightGroup.HorizontalAlignment = HorizontalAlignment.Right;
            ToolbarRightGroup.Margin = new Thickness(0);
        }
    }

    private void RefreshTranslateButtonKeyHint()
    {
        if (TranslateBtnKeyHint is not null)
        {
            TranslateBtnKeyHint.Text = InterfaceKeys.TranslateKeyName.Replace("Enter", "↵", StringComparison.Ordinal);
        }
    }

    private static string ResolveBrandKeyForProfile(ProviderProfile profile)
    {
        switch (profile.ResolvedExecutionKind)
        {
            case EngineExecutionKind.ChatGptDirect:
                return "openai";
            case EngineExecutionKind.CodexAppServer:
                return "codex";
            case EngineExecutionKind.OmpRpc:
                var up = profile.CliConnection?.UpstreamProviderId ?? string.Empty;
                if (up.Contains("anthropic", StringComparison.OrdinalIgnoreCase) || up.Contains("claude", StringComparison.OrdinalIgnoreCase))
                    return "claude";
                if (up.Contains("gemini", StringComparison.OrdinalIgnoreCase) || up.Contains("google", StringComparison.OrdinalIgnoreCase))
                    return "gemini";
                if (up.Contains("openai", StringComparison.OrdinalIgnoreCase))
                    return "openai";
                return "omp";
        }

        var url = profile.ApiBaseUrl ?? string.Empty;
        if (url.Contains("deepseek", StringComparison.OrdinalIgnoreCase)) return "deepseek";
        if (url.Contains("openai.com", StringComparison.OrdinalIgnoreCase)) return "openai";
        if (url.Contains("anthropic.com", StringComparison.OrdinalIgnoreCase)) return "claude";
        if (url.Contains("generativelanguage.googleapis.com", StringComparison.OrdinalIgnoreCase)) return "gemini";
        if (url.Contains("bigmodel.cn", StringComparison.OrdinalIgnoreCase)) return "zhipu";
        if (url.Contains("siliconflow", StringComparison.OrdinalIgnoreCase)) return "siliconflow";
        if (url.Contains("api.groq.com", StringComparison.OrdinalIgnoreCase)) return "groq";
        if (url.Contains("openrouter.ai", StringComparison.OrdinalIgnoreCase)) return "openrouter";
        if (url.Contains(":11434", StringComparison.OrdinalIgnoreCase)) return "ollama";
        if (url.Contains(":1234", StringComparison.OrdinalIgnoreCase)) return "lm-studio";
        if (url.Contains(":4000", StringComparison.OrdinalIgnoreCase)) return "litellm";

        var text = $"{profile.Name} {profile.TextModel} {url}";
        if (text.Contains("deepseek", StringComparison.OrdinalIgnoreCase)) return "deepseek";
        if (text.Contains("claude", StringComparison.OrdinalIgnoreCase)) return "claude";
        if (text.Contains("gemini", StringComparison.OrdinalIgnoreCase)) return "gemini";
        if (text.Contains("ollama", StringComparison.OrdinalIgnoreCase)) return "ollama";
        if (text.Contains("openai", StringComparison.OrdinalIgnoreCase) || text.Contains("gpt-", StringComparison.OrdinalIgnoreCase))
            return "openai";

        return profile.ProviderType switch
        {
            ProviderType.AnthropicMessages => "claude",
            ProviderType.GeminiGenerateContent => "gemini",
            ProviderType.OpenAiResponses => "openai",
            _ => "custom",
        };
    }

    /// <summary>
    /// Highlights matched glossary target terms inside a rendered FlowDocument
    /// with compact.html's .term-hit visual treatment (soft accent fill + accent text + underline).
    /// </summary>
    private static void HighlightGlossaryTermsInFlowDocument(
        FlowDocument document,
        IReadOnlyList<GlossaryEntry> matchedEntries)
    {
        if (document is null || matchedEntries.Count == 0)
        {
            return;
        }

        var targets = matchedEntries
            .Select(e => e.TargetTerm?.Trim())
            .Where(t => !string.IsNullOrWhiteSpace(t) && t != "[保留原文]")
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(t => t!.Length)
            .Cast<string>()
            .ToArray();
        if (targets.Length == 0)
        {
            return;
        }

        var bgBrush = Application.Current?.TryFindResource("AccentSoftBrush") as Brush;
        var fgBrush = Application.Current?.TryFindResource("AccentBrush") as Brush;
        var pointer = document.ContentStart;
        while (pointer is not null && pointer.CompareTo(document.ContentEnd) < 0)
        {
            if (pointer.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.Text)
            {
                var runText = pointer.GetTextInRun(LogicalDirection.Forward);
                var hitIndex = -1;
                string? hitTerm = null;
                foreach (var term in targets)
                {
                    var idx = runText.IndexOf(term, StringComparison.OrdinalIgnoreCase);
                    if (idx >= 0 && (hitIndex < 0 || idx < hitIndex))
                    {
                        hitIndex = idx;
                        hitTerm = term;
                    }
                }
                if (hitIndex >= 0 && hitTerm is not null)
                {
                    var start = pointer.GetPositionAtOffset(hitIndex);
                    var end = start?.GetPositionAtOffset(hitTerm.Length);
                    if (start is not null && end is not null)
                    {
                        var range = new TextRange(start, end);
                        if (bgBrush is not null)
                        {
                            range.ApplyPropertyValue(TextElement.BackgroundProperty, bgBrush);
                        }
                        if (fgBrush is not null)
                        {
                            range.ApplyPropertyValue(TextElement.ForegroundProperty, fgBrush);
                        }
                        range.ApplyPropertyValue(Inline.TextDecorationsProperty, TextDecorations.Underline);
                        pointer = end;
                        continue;
                    }
                }
            }
            pointer = pointer.GetNextContextPosition(LogicalDirection.Forward);
        }
    }

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        if (_isUnloaded)
        {
            return;
        }
        _ = Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_isUnloaded)
            {
                return;
            }
            if (_comparisonSlots.Count > 0)
            {
                foreach (var slot in _comparisonSlots)
                {
                    if (!string.IsNullOrWhiteSpace(slot.DisplayText) &&
                        slot.Stage is ComparisonSlotStage.Completed or ComparisonSlotStage.Partial or ComparisonSlotStage.Cancelled)
                    {
                        var actionsEnabled = slot.Stage == ComparisonSlotStage.Completed;
                        RenderCardBodyText(slot, slot.DisplayText, actionsEnabled);
                    }
                    RenderWorkbenchComparisonSlot(slot);
                }
                ApplyComparisonMatrixBorders();
                return;
            }

            if (_selectedRouteCount == 1 && !string.IsNullOrWhiteSpace(_currentState.FinalText))
            {
                RenderSingleRouteFinalContent(_currentState.FinalText, _currentState.AreResultActionsEnabled);
            }
            RefreshSingleRouteEngineList();
            UpdateReadingToolbarControls(_currentState);
        }));
    }
}
