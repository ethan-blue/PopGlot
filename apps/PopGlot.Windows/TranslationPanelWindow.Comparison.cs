using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using PopGlot.Windows.Services;
using PopGlot.Windows.Services.AiConnections;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;
using Path = System.Windows.Shapes.Path;

namespace PopGlot.Windows;

public partial class TranslationPanelWindow
{
    private sealed class ComparisonTabState
    {
        public ComparisonTabState(
            int index,
            long attemptId,
            ComparisonRouteSnapshot route,
            bool canSummarize,
            TabItem tabItem,
            Border cardBorder,
            Border selectedAccentBar,
            Border headerBorder,
            Button headerToggleButton,
            Border brandBadge,
            Path brandIcon,
            TextBlock labelText,
            TextBlock modelTagText,
            Ellipse progressDot,
            TextBlock statusLabel,
            TextBlock copiedText,
            Button standbyTranslateButton,
            Button retrySlotButton,
            Button summaryCardButton,
            Button copyCardButton,
            Button speakCardButton,
            Button writeBackCardButton,
            Path chevronIcon,
            Button previewButton,
            TextBlock previewText,
            StackPanel bodyPanel,
            TextBlock waitingHintText,
            TextBox bodyStreamBox,
            RichTextBox bodyRichBox,
            MarkdownText bodyExplanation,
            ItemsControl bodyTermsList,
            Border bodySummaryPanel,
            TextBlock bodySummaryMetaText,
            Button bodySummarySpeakButton,
            Button bodySummaryCopyButton,
            Button bodySummaryCloseButton,
            TextBox bodySummaryStreamBox,
            RichTextBox bodySummaryRichBox,
            Grid bodyErrorRow,
            TextBlock bodyErrorHint,
            Button bodyOpenSettingsButton)
        {
            Index = index;
            ActiveAttemptId = attemptId;
            Route = route;
            CanSummarize = canSummarize;
            TabItem = tabItem;
            CardBorder = cardBorder;
            SelectedAccentBar = selectedAccentBar;
            HeaderBorder = headerBorder;
            HeaderToggleButton = headerToggleButton;
            BrandBadge = brandBadge;
            BrandIcon = brandIcon;
            LabelText = labelText;
            ModelTagText = modelTagText;
            ProgressDot = progressDot;
            StatusLabel = statusLabel;
            CopiedText = copiedText;
            StandbyTranslateButton = standbyTranslateButton;
            RetrySlotButton = retrySlotButton;
            SummaryCardButton = summaryCardButton;
            CopyCardButton = copyCardButton;
            SpeakCardButton = speakCardButton;
            WriteBackCardButton = writeBackCardButton;
            ChevronIcon = chevronIcon;
            PreviewButton = previewButton;
            PreviewText = previewText;
            BodyPanel = bodyPanel;
            WaitingHintText = waitingHintText;
            BodyStreamBox = bodyStreamBox;
            BodyRichBox = bodyRichBox;
            BodyExplanation = bodyExplanation;
            BodyTermsList = bodyTermsList;
            BodySummaryPanel = bodySummaryPanel;
            BodySummaryMetaText = bodySummaryMetaText;
            BodySummarySpeakButton = bodySummarySpeakButton;
            BodySummaryCopyButton = bodySummaryCopyButton;
            BodySummaryCloseButton = bodySummaryCloseButton;
            BodySummaryStreamBox = bodySummaryStreamBox;
            BodySummaryRichBox = bodySummaryRichBox;
            BodyErrorRow = bodyErrorRow;
            BodyErrorHint = bodyErrorHint;
            BodyOpenSettingsButton = bodyOpenSettingsButton;
        }

        public int Index { get; }
        public long ActiveAttemptId { get; set; }
        public ComparisonRouteSnapshot Route { get; set; }
        public bool CanSummarize { get; set; }
        public ComparisonSlotStage Stage { get; set; } = ComparisonSlotStage.Waiting;
        public string StreamedText { get; set; } = string.Empty;
        public long LastStreamRenderTicks { get; set; }
        public TranslationSession? Session { get; set; }
        public CancellationTokenSource? RetryCts { get; set; }
        public bool IsExpanded { get; set; } = true;
        public bool WasAutoCopied { get; set; }
        public bool FocusFollowPending { get; set; }
        public Storyboard? PulseStoryboard { get; set; }

        public SummaryLifecycleCoordinator SummaryCoordinator { get; } = new();
        public bool IsSummaryExpanded { get; set; }
        public long SummaryViewGeneration { get; set; }
        public string SummaryStreamText { get; set; } = string.Empty;
        public bool IsSummaryComplete { get; set; }

        public TabItem TabItem { get; }
        public Border CardBorder { get; }
        public Border SelectedAccentBar { get; }
        public Border HeaderBorder { get; }
        public Button HeaderToggleButton { get; }
        public Border BrandBadge { get; }
        public Path BrandIcon { get; }
        public TextBlock LabelText { get; }
        public TextBlock ModelTagText { get; }
        public Ellipse ProgressDot { get; }
        public TextBlock StatusLabel { get; }
        public TextBlock CopiedText { get; }
        public Button StandbyTranslateButton { get; }
        public Button RetrySlotButton { get; }
        public Button SummaryCardButton { get; }
        public Button CopyCardButton { get; }
        public Button SpeakCardButton { get; }
        public Button WriteBackCardButton { get; }
        public Path ChevronIcon { get; }
        public Button PreviewButton { get; }
        public TextBlock PreviewText { get; }
        public StackPanel BodyPanel { get; }
        public TextBlock WaitingHintText { get; }
        public TextBox BodyStreamBox { get; }
        public RichTextBox BodyRichBox { get; }
        public MarkdownText BodyExplanation { get; }
        public ItemsControl BodyTermsList { get; }
        public Border BodySummaryPanel { get; }
        public TextBlock BodySummaryMetaText { get; }
        public Button BodySummarySpeakButton { get; }
        public Button BodySummaryCopyButton { get; }
        public Button BodySummaryCloseButton { get; }
        public TextBox BodySummaryStreamBox { get; }
        public RichTextBox BodySummaryRichBox { get; }
        public Grid BodyErrorRow { get; }
        public TextBlock BodyErrorHint { get; }
        public Button BodyOpenSettingsButton { get; }
    }

    private bool _comparisonActive;
    private bool _comparisonAutoCopyDone;
    private bool _suppressTabSelectionChanged;
    private long _comparisonAttemptCounter;
    private string _comparisonSource = string.Empty;
    private string _comparisonSourceLang = LanguageCatalog.Auto;
    private string _comparisonTargetLang = "zh-CN";
    private TranslationInputSource _comparisonInputSource = TranslationInputSource.Manual;
    private string? _comparisonTranscription;
    private ulong _comparisonOcrElapsedMs;
    private bool _comparisonBatchHistoryCommitted;
    private ComparisonSettings? _adHocComparisonSettings;
    private CancellationTokenSource? _comparisonBatchCts;
    private readonly List<ComparisonTabState> _comparisonTabs = [];
    private int _selectedComparisonIndex;

    internal bool IsComparisonActive => _comparisonActive;
    internal int ComparisonTabCount => _comparisonTabs.Count;

    private ComparisonTabState? SelectedComparisonTab =>
        _comparisonActive && _selectedComparisonIndex >= 0 && _selectedComparisonIndex < _comparisonTabs.Count
            ? _comparisonTabs[_selectedComparisonIndex]
            : null;

    private ComparisonSettings? GetEffectiveComparisonSettings()
    {
        if (_adHocComparisonSettings is { IsComparisonActive: true })
        {
            return _adHocComparisonSettings;
        }
        try
        {
            var comparison = ComparisonSettings.NormalizeOrEmpty(_shellSettings().TranslationComparison);
            return comparison.IsComparisonActive ? comparison : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private bool ShouldUseComparisonMode() => GetEffectiveComparisonSettings() is not null;

    private bool CanPerformCurrentResultActions =>
        _comparisonActive
            ? SelectedComparisonTab is { Stage: ComparisonSlotStage.Completed, Session.IsCleanCompletion: true } tab &&
              !string.IsNullOrWhiteSpace(GetComparisonResultForAction(tab))
            : _gate.CanPerformResultActions && !string.IsNullOrWhiteSpace(_translation);

    private bool CanCopyCurrentResult =>
        _comparisonActive
            ? SelectedComparisonTab is { } tab && HasCopyableComparisonText(tab)
            : _gate.CanCopy && !string.IsNullOrWhiteSpace(_translation);

    private static bool HasBaseCopyableComparisonText(ComparisonTabState tab)
    {
        var text = GetComparisonTabText(tab);
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }
        return tab.Stage is ComparisonSlotStage.Completed
            or ComparisonSlotStage.Partial
            or ComparisonSlotStage.Cancelled;
    }

    private static bool IsCleanBaseComparisonDone(ComparisonTabState tab) =>
        tab.Stage == ComparisonSlotStage.Completed &&
        tab.Session is { IsCleanCompletion: true } &&
        !string.IsNullOrWhiteSpace(GetComparisonTabText(tab));

    private bool HasCopyableComparisonText(ComparisonTabState tab)
    {
        var text = GetComparisonResultForAction(tab);
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }
        return tab.Stage is ComparisonSlotStage.Completed
            or ComparisonSlotStage.Partial
            or ComparisonSlotStage.Cancelled;
    }

    private static string GetComparisonTabText(ComparisonTabState tab) =>
        tab.Session is { TranslatedText.Length: > 0 } session
            ? session.TranslatedText
            : tab.StreamedText;

    private string? SelectedComparisonSummaryProfileId()
    {
        if (!_comparisonActive)
        {
            return null;
        }
        static bool IsSummaryRouteAvailable(ComparisonTabState tab)
        {
            if (!tab.Route.SupportsSummary || tab.Route.Profile is not { } profile)
            {
                return false;
            }
            var capability = RouteCapabilityService.EvaluateByProfileId(profile.Id);
            return capability.State is RouteCapabilityState.Available or RouteCapabilityState.Unknown;
        }

        if (SelectedComparisonTab is { } selected && IsSummaryRouteAvailable(selected))
        {
            return selected.Route.Profile!.Id;
        }
        return _comparisonTabs.FirstOrDefault(IsSummaryRouteAvailable)?.Route.Profile?.Id
            ?? _comparisonTabs.FirstOrDefault(t => t.Route.SupportsSummary && t.Route.Profile is not null)?.Route.Profile?.Id;
    }

    private void CancelComparisonWork(bool collapseTabs = false)
    {
        var batchCts = _comparisonBatchCts;
        _comparisonBatchCts = null;
        if (batchCts is not null)
        {
            try { batchCts.Cancel(); }
            catch (ObjectDisposedException) { }
            batchCts.Dispose();
        }

        foreach (var tab in _comparisonTabs)
        {
            StopPulseAnimation(tab);
            tab.SummaryViewGeneration++;
            tab.SummaryCoordinator.Cancel();
            var retryCts = tab.RetryCts;
            tab.RetryCts = null;
            if (retryCts is not null)
            {
                try { retryCts.Cancel(); }
                catch (ObjectDisposedException) { }
                retryCts.Dispose();
            }
        }

        if (collapseTabs)
        {
            ClearComparisonState();
        }
    }

    internal bool CancelRunningComparisonSummaries()
    {
        if (!_comparisonActive)
        {
            return false;
        }
        var cancelledAny = false;
        foreach (var tab in _comparisonTabs)
        {
            if (tab.SummaryCoordinator.IsRunning)
            {
                cancelledAny = true;
                tab.SummaryViewGeneration++;
                tab.SummaryCoordinator.Cancel();
                tab.BodySummaryMetaText.Text = "要点已取消";
            }
        }
        return cancelledAny;
    }

    internal void CancelAllComparisonSummaries()
    {
        foreach (var tab in _comparisonTabs)
        {
            tab.SummaryViewGeneration++;
            tab.SummaryCoordinator.Cancel();
            tab.IsSummaryExpanded = false;
            tab.IsSummaryComplete = false;
            tab.SummaryStreamText = string.Empty;
            tab.BodySummaryPanel.Visibility = Visibility.Collapsed;
            tab.BodySummaryStreamBox.Text = string.Empty;
            tab.BodySummaryRichBox.Document.Blocks.Clear();
            UpdateCardSummaryButtonVisual(tab);
        }
    }

    private void ClearComparisonState(bool preserveAdHocOverride = false)
    {
        CancelComparisonWork(collapseTabs: false);
        _comparisonActive = false;
        _comparisonAutoCopyDone = false;
        _comparisonBatchHistoryCommitted = false;
        _comparisonTranscription = null;
        _comparisonOcrElapsedMs = 0;
        _copiedComparisonCardIndex = null;
        _webUiEditedTranslations.Clear();
        if (!preserveAdHocOverride)
        {
            _adHocComparisonSettings = null;
        }
        _comparisonTabs.Clear();
        _selectedComparisonIndex = 0;
        if (ComparisonEngineTabs is not null)
        {
            _suppressTabSelectionChanged = true;
            try
            {
                ComparisonEngineTabs.Items.Clear();
                ComparisonEngineTabs.Visibility = Visibility.Collapsed;
            }
            finally
            {
                _suppressTabSelectionChanged = false;
            }
        }
        if (ComparisonCardsPanel is not null)
        {
            ComparisonCardsPanel.Children.Clear();
        }
        if (ComparisonBatchBanner is not null)
        {
            ComparisonBatchBanner.Visibility = Visibility.Collapsed;
        }
        if (ComparisonCardsScrollViewer is not null)
        {
            ComparisonCardsScrollViewer.Visibility = Visibility.Collapsed;
        }
        SetSingleEngineResultChromeVisible(true);
        UpdateReadingBudget();
        PushWebUiSnapshot();
    }

    private void SetSingleEngineResultChromeVisible(bool visible)
    {
        var vis = visible ? Visibility.Visible : Visibility.Collapsed;
        if (SingleEngineHeader is not null) SingleEngineHeader.Visibility = vis;
        if (EngineBadge is not null) EngineBadge.Visibility = vis;
        if (ResultSpeakBtn is not null) ResultSpeakBtn.Visibility = vis;
        if (ResultCopyBtn is not null) ResultCopyBtn.Visibility = vis;
        if (ResultWriteBackBtn is not null) ResultWriteBackBtn.Visibility = vis;
        if (CompareQuickButton is not null) CompareQuickButton.Visibility = vis;
    }

    private static bool CanTabSummarize(ComparisonRouteSnapshot route)
    {
        if (!route.SupportsSummary || route.Profile is not { } profile)
        {
            return false;
        }
        var capability = RouteCapabilityService.EvaluateByProfileId(profile.Id);
        return capability.State is RouteCapabilityState.Available or RouteCapabilityState.Unknown;
    }

    private void SetupComparisonTabs(IReadOnlyList<ComparisonRouteSnapshot> routes, long initialAttemptId)
    {
        _comparisonTabs.Clear();
        _selectedComparisonIndex = 0;
        ComparisonCardsPanel.Children.Clear();
        ComparisonBatchBanner.Visibility = Visibility.Collapsed;

        _suppressTabSelectionChanged = true;
        try
        {
            ComparisonEngineTabs.Items.Clear();
            for (var i = 0; i < routes.Count; i++)
            {
                var route = routes[i];
                var tab = CreateComparisonCardState(route, initialAttemptId, isLast: i == routes.Count - 1);
                tab.Stage = route.BlockError is not null
                    ? ComparisonSlotStage.Blocked
                    : (!route.Reference.AutoExpand ? ComparisonSlotStage.Standby : ComparisonSlotStage.Waiting);
                tab.IsExpanded = route.BlockError is null && route.Reference.AutoExpand;
                _comparisonTabs.Add(tab);
                ComparisonEngineTabs.Items.Add(tab.TabItem);
                ComparisonCardsPanel.Children.Add(tab.CardBorder);
                UpdateCardVisuals(tab);
            }
            ComparisonEngineTabs.SelectedIndex = 0;
            // Keep legacy horizontal TabControl collapsed while keeping its Items populated for test compatibility.
            ComparisonEngineTabs.Visibility = Visibility.Collapsed;
        }
        finally
        {
            _suppressTabSelectionChanged = false;
        }

        SetSingleEngineResultChromeVisible(false);
        CollapseSummaryDrawer(cancelRunning: false, clearText: false);
        TranslationTextBox.Visibility = Visibility.Collapsed;
        TranslationRichBox.Visibility = Visibility.Collapsed;
        ResultSkeleton.Visibility = Visibility.Collapsed;
        StreamIndicator.Visibility = Visibility.Collapsed;
        ExplanationBox.Visibility = Visibility.Collapsed;
        WarningBox.Visibility = Visibility.Collapsed;
        TermsList.Visibility = Visibility.Collapsed;
        PhoneticText.Visibility = Visibility.Collapsed;
        ComparisonCardsScrollViewer.Visibility = Visibility.Visible;
        ComparisonCardsScrollViewer.ScrollToTop();
        UpdateReadingBudget();
        UpdateComparisonFooterStatus();
        SyncSelectedComparisonToolbarState();
    }

    private ComparisonTabState CreateComparisonCardState(ComparisonRouteSnapshot route, long initialAttemptId, bool isLast = false)
    {
        var brandKey = ResolveBrandKeyForComparisonRoute(route);
        var visual = BrandVisualCatalog.Resolve(brandKey);
        var canSummarize = CanTabSummarize(route);

        var cardBorder = new Border
        {
            CornerRadius = new CornerRadius(0),
            BorderThickness = new Thickness(0, 0, 0, isLast ? 0 : 1),
            Margin = new Thickness(0),
            Background = Brushes.Transparent,
            SnapsToDevicePixels = true,
        };
        cardBorder.SetResourceReference(Border.BorderBrushProperty, "CpBorderBrush");
        cardBorder.MouseEnter += (_, _) => cardBorder.SetResourceReference(Border.BackgroundProperty, "CpSubtleBrush");
        cardBorder.MouseLeave += (_, _) => cardBorder.Background = Brushes.Transparent;

        var cardRoot = new Grid();
        cardBorder.Child = cardRoot;

        var selectedAccentBar = new Border
        {
            Width = 2,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Stretch,
            Visibility = Visibility.Collapsed,
        };
        selectedAccentBar.SetResourceReference(Border.BackgroundProperty, "CpAccentBrush");
        cardRoot.Children.Add(selectedAccentBar);

        var cardStack = new StackPanel
        {
            Margin = new Thickness(11, 9, 11, 9),
        };
        cardRoot.Children.Add(cardStack);

        // ── Header ──
        var headerBorder = new Border
        {
            Padding = new Thickness(0),
            Background = Brushes.Transparent,
        };
        var headerGrid = new Grid();
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var leftHeader = new Grid { VerticalAlignment = VerticalAlignment.Center };
        leftHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        leftHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        leftHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        leftHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var brandBadge = new Border
        {
            Width = 20,
            Height = 20,
            CornerRadius = new CornerRadius(4),
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        brandBadge.SetResourceReference(Border.BackgroundProperty, "CpSubtleBrush");
        var brandIcon = new Path
        {
            Width = 12,
            Height = 12,
            Stretch = Stretch.Uniform,
            Data = ResolveCompactBrandGeometry(brandKey, visual.Icon),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        brandIcon.SetResourceReference(Shape.FillProperty, "CpFgMutedBrush");
        brandBadge.Child = brandIcon;
        Grid.SetColumn(brandBadge, 0);
        leftHeader.Children.Add(brandBadge);

        var labelText = new TextBlock
        {
            Text = route.DisplayName,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            MaxWidth = 138,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = route.FullName,
        };
        labelText.SetResourceReference(TextBlock.ForegroundProperty, "CpFgBrush");
        Grid.SetColumn(labelText, 1);
        leftHeader.Children.Add(labelText);

        var modelTag = TextRouteMenu.CompactModelName(route.ShortDetail);
        if (string.Equals(modelTag, route.DisplayName, StringComparison.OrdinalIgnoreCase))
        {
            modelTag = string.Empty;
        }
        var modelTagText = new TextBlock
        {
            Text = modelTag,
            FontSize = 11,
            Margin = new Thickness(6, 0, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = string.IsNullOrWhiteSpace(modelTag) ? Visibility.Collapsed : Visibility.Visible,
            ToolTip = string.IsNullOrWhiteSpace(modelTag) ? null : route.ShortDetail,
        };
        if (TryFindResource("MonoFontFamily") is FontFamily monoFont)
        {
            modelTagText.FontFamily = monoFont;
        }
        modelTagText.SetResourceReference(TextBlock.ForegroundProperty, "CpFgDimBrush");
        Grid.SetColumn(modelTagText, 2);
        leftHeader.Children.Add(modelTagText);

        var chevronIcon = new Path
        {
            Width = 7,
            Height = 4.5,
            Stretch = Stretch.Uniform,
            Data = (Geometry)FindResource("IconChevronDown"),
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new RotateTransform(0),
            Margin = new Thickness(6, 0, 2, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
        };
        chevronIcon.SetResourceReference(Shape.FillProperty, "CpFgDimBrush");
        Grid.SetColumn(chevronIcon, 3);
        leftHeader.Children.Add(chevronIcon);

        var headerToggleButton = new Button
        {
            Content = leftHeader,
            Cursor = Cursors.Hand,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
            Template = CreateTransparentFocusButtonTemplate(),
        };
        headerToggleButton.SetResourceReference(FrameworkElement.FocusVisualStyleProperty, "FocusRing");
        Grid.SetColumn(headerToggleButton, 0);
        headerGrid.Children.Add(headerToggleButton);

        // Right header: unboxed status + inline actions (.row gap 6px)
        var rightHeader = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
        };

        var progressDot = new Ellipse
        {
            Width = 6,
            Height = 6,
            Margin = new Thickness(0, 0, 5, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        progressDot.SetResourceReference(Shape.FillProperty, "CpAccentBrush");
        rightHeader.Children.Add(progressDot);

        var statusLabel = new TextBlock
        {
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 4, 0),
            MaxWidth = 116,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        if (TryFindResource("MonoFontFamily") is FontFamily statusMono)
        {
            statusLabel.FontFamily = statusMono;
        }
        statusLabel.SetResourceReference(TextBlock.ForegroundProperty, "CpFgDimBrush");
        rightHeader.Children.Add(statusLabel);

        var copiedText = new TextBlock
        {
            Text = "已复制",
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(2, 0, 4, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        copiedText.SetResourceReference(TextBlock.ForegroundProperty, "CpOkBrush");
        rightHeader.Children.Add(copiedText);

        var standbyBtn = new Button
        {
            Content = "点击翻译",
            Height = 22,
            Padding = new Thickness(8, 0, 8, 0),
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(2, 0, 0, 0),
            Visibility = Visibility.Collapsed,
        };
        standbyBtn.SetResourceReference(FrameworkElement.StyleProperty, "CpBtnXs");
        standbyBtn.SetResourceReference(Control.BackgroundProperty, "CpAccentSoftBrush");
        standbyBtn.SetResourceReference(Control.BorderBrushProperty, "CpAccentBorderBrush");
        standbyBtn.SetResourceReference(Control.ForegroundProperty, "CpAccentBrush");
        AutomationProperties.SetName(standbyBtn, $"使用 {route.DisplayName} 翻译");
        rightHeader.Children.Add(standbyBtn);

        var retrySlotBtn = new Button
        {
            Content = "↻ 重试",
            Margin = new Thickness(2, 0, 0, 0),
            Visibility = Visibility.Collapsed,
        };
        retrySlotBtn.SetResourceReference(FrameworkElement.StyleProperty, "CpBtnXs");
        AutomationProperties.SetName(retrySlotBtn, $"重试 {route.DisplayName}");
        rightHeader.Children.Add(retrySlotBtn);

        var summaryCardBtn = new Button
        {
            Content = "要点",
            Margin = new Thickness(2, 0, 2, 0),
            Visibility = Visibility.Collapsed,
            ToolTip = $"查看 {route.DisplayName} 译文要点",
        };
        summaryCardBtn.SetResourceReference(FrameworkElement.StyleProperty, "CpBtnXs");
        AutomationProperties.SetName(summaryCardBtn, $"查看 {route.DisplayName} 要点");
        rightHeader.Children.Add(summaryCardBtn);

        var writeBackCardBtn = CreateCardIconButton("IconWriteBack", $"将 {route.DisplayName} 译文写回原窗口", "写回原窗口");
        var speakCardBtn = CreateCardIconButton("IconSpeaker", $"朗读 {route.DisplayName} 译文", "朗读译文");
        var copyCardBtn = CreateCardIconButton("IconCopy", $"复制 {route.DisplayName} 译文", "复制译文");

        rightHeader.Children.Add(writeBackCardBtn);
        rightHeader.Children.Add(speakCardBtn);
        rightHeader.Children.Add(copyCardBtn);

        Grid.SetColumn(rightHeader, 1);
        headerGrid.Children.Add(rightHeader);
        headerBorder.Child = headerGrid;
        cardStack.Children.Add(headerBorder);

        // ── Collapsed 1-line preview (.fp-preview: margin-top 3px, padding-left 26px, 12px) ──
        var previewText = new TextBlock
        {
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        previewText.SetResourceReference(TextBlock.ForegroundProperty, "CpFgMutedBrush");

        var previewButton = new Button
        {
            Content = previewText,
            Cursor = Cursors.Hand,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(26, 3, 0, 0),
            Visibility = Visibility.Collapsed,
            Template = CreateTransparentFocusButtonTemplate(),
        };
        previewButton.SetResourceReference(FrameworkElement.FocusVisualStyleProperty, "FocusRing");
        AutomationProperties.SetName(previewButton, $"展开 {route.DisplayName} 译文");
        cardStack.Children.Add(previewButton);

        // ── Body (.fp-card-body: margin-top 6px, padding-left 26px) ──
        var bodyPanel = new StackPanel
        {
            Margin = new Thickness(26, 6, 0, 0),
        };

        var waitingHintText = new TextBlock
        {
            Text = "等待引擎响应…",
            FontSize = 12,
            Visibility = Visibility.Collapsed,
        };
        waitingHintText.SetResourceReference(TextBlock.ForegroundProperty, "CpFgDimBrush");
        bodyPanel.Children.Add(waitingHintText);

        var bodyStreamBox = new TextBox
        {
            FontSize = 13.5,
            TextWrapping = TextWrapping.Wrap,
            IsReadOnly = true,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Visibility = Visibility.Collapsed,
        };
        bodyStreamBox.SetResourceReference(FrameworkElement.StyleProperty, "ResultTextBox");
        bodyStreamBox.SetResourceReference(Control.ForegroundProperty, "CpFgBrush");
        AutomationProperties.SetLiveSetting(bodyStreamBox, AutomationLiveSetting.Off);
        bodyPanel.Children.Add(bodyStreamBox);

        var bodyRichBox = new RichTextBox
        {
            FontSize = 13.5,
            IsReadOnly = true,
            IsDocumentEnabled = true,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Visibility = Visibility.Collapsed,
        };
        bodyRichBox.SetResourceReference(FrameworkElement.StyleProperty, "FlatRichTextBox");
        AutomationProperties.SetLiveSetting(bodyRichBox, AutomationLiveSetting.Off);
        bodyPanel.Children.Add(bodyRichBox);

        var bodyExplanation = new MarkdownText
        {
            FontSize = 12,
            Margin = new Thickness(0, 6, 0, 0),
            Visibility = Visibility.Collapsed,
        };
        bodyExplanation.SetResourceReference(FrameworkElement.StyleProperty, "FlatRichTextBox");
        bodyExplanation.SetResourceReference(Control.ForegroundProperty, "CpFgMutedBrush");
        bodyPanel.Children.Add(bodyExplanation);

        var bodyTermsList = new ItemsControl
        {
            Margin = new Thickness(0, 4, 0, 0),
            Visibility = Visibility.Collapsed,
            ItemsPanel = CreateWrapItemsPanelTemplate(),
            ItemTemplate = CreateTermChipDataTemplate(),
        };
        bodyPanel.Children.Add(bodyTermsList);

        // ── Inline Per-Card Summary Panel (.inline-note: 7px 9px padding, 2px left accent, 2px radius) ──
        var bodySummaryPanel = new Border
        {
            Margin = new Thickness(0, 6, 0, 0),
            Padding = new Thickness(9, 7, 9, 7),
            CornerRadius = new CornerRadius(2),
            BorderThickness = new Thickness(2, 0, 0, 0),
            Visibility = Visibility.Collapsed,
        };
        bodySummaryPanel.SetResourceReference(Border.BackgroundProperty, "CpSubtleBrush");
        bodySummaryPanel.SetResourceReference(Border.BorderBrushProperty, "CpAccentBrush");

        var summaryStack = new StackPanel();
        var summaryHeaderGrid = new Grid();
        summaryHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        summaryHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        summaryHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var summaryTitleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var sparkleIcon = new Path
        {
            Width = 10,
            Height = 10,
            Stretch = Stretch.Uniform,
            Data = (Geometry)FindResource("IconSparkle"),
            Margin = new Thickness(0, 0, 5, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        sparkleIcon.SetResourceReference(Shape.FillProperty, "CpAccentBrush");
        summaryTitleRow.Children.Add(sparkleIcon);
        var summaryTitle = new TextBlock
        {
            Text = "要点",
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        summaryTitle.SetResourceReference(TextBlock.ForegroundProperty, "CpFgBrush");
        summaryTitleRow.Children.Add(summaryTitle);
        Grid.SetColumn(summaryTitleRow, 0);
        summaryHeaderGrid.Children.Add(summaryTitleRow);

        var bodySummaryMetaText = new TextBlock
        {
            FontSize = 11,
            Margin = new Thickness(6, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        bodySummaryMetaText.SetResourceReference(TextBlock.ForegroundProperty, "CpFgDimBrush");
        Grid.SetColumn(bodySummaryMetaText, 1);
        summaryHeaderGrid.Children.Add(bodySummaryMetaText);

        var summaryActionsRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var bodySummarySpeakBtn = CreateCardIconButton("IconSpeaker", $"朗读 {route.DisplayName} 要点", "朗读要点");
        bodySummarySpeakBtn.Width = 20;
        bodySummarySpeakBtn.Height = 20;
        var bodySummaryCopyBtn = CreateCardIconButton("IconCopy", $"复制 {route.DisplayName} 要点", "复制要点");
        bodySummaryCopyBtn.Width = 20;
        bodySummaryCopyBtn.Height = 20;
        var bodySummaryCloseBtn = CreateCardIconButton("IconClose", $"收起 {route.DisplayName} 要点", "收起要点");
        bodySummaryCloseBtn.Width = 20;
        bodySummaryCloseBtn.Height = 20;
        bodySummaryCloseBtn.IsEnabled = true;

        summaryActionsRow.Children.Add(bodySummarySpeakBtn);
        summaryActionsRow.Children.Add(bodySummaryCopyBtn);
        summaryActionsRow.Children.Add(bodySummaryCloseBtn);
        Grid.SetColumn(summaryActionsRow, 2);
        summaryHeaderGrid.Children.Add(summaryActionsRow);
        summaryStack.Children.Add(summaryHeaderGrid);

        var bodySummaryStreamBox = new TextBox
        {
            FontSize = 12,
            Margin = new Thickness(0, 4, 0, 0),
            TextWrapping = TextWrapping.Wrap,
            IsReadOnly = true,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Visibility = Visibility.Collapsed,
        };
        bodySummaryStreamBox.SetResourceReference(FrameworkElement.StyleProperty, "ResultTextBox");
        bodySummaryStreamBox.SetResourceReference(Control.ForegroundProperty, "CpFgMutedBrush");
        bodySummaryStreamBox.SetValue(Ui.PlaceholderProperty, "正在提炼核心要点…");
        AutomationProperties.SetLiveSetting(bodySummaryStreamBox, AutomationLiveSetting.Off);
        summaryStack.Children.Add(bodySummaryStreamBox);

        var bodySummaryRichBox = new RichTextBox
        {
            FontSize = 12,
            Margin = new Thickness(0, 4, 0, 0),
            IsReadOnly = true,
            IsDocumentEnabled = true,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Visibility = Visibility.Collapsed,
        };
        bodySummaryRichBox.SetResourceReference(FrameworkElement.StyleProperty, "FlatRichTextBox");
        AutomationProperties.SetLiveSetting(bodySummaryRichBox, AutomationLiveSetting.Off);
        summaryStack.Children.Add(bodySummaryRichBox);

        bodySummaryPanel.Child = summaryStack;
        bodyPanel.Children.Add(bodySummaryPanel);

        var bodyErrorRow = new Grid
        {
            Visibility = Visibility.Collapsed,
        };
        bodyErrorRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bodyErrorRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var bodyErrorHint = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            MaxHeight = 42,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        bodyErrorHint.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        Grid.SetColumn(bodyErrorHint, 0);
        bodyErrorRow.Children.Add(bodyErrorHint);

        var bodyOpenSettingsBtn = new Button
        {
            Content = "打开设置",
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        bodyOpenSettingsBtn.SetResourceReference(FrameworkElement.StyleProperty, "CompactPillButton");
        bodyOpenSettingsBtn.Click += OpenEngineSettings_Click;
        Grid.SetColumn(bodyOpenSettingsBtn, 1);
        bodyErrorRow.Children.Add(bodyOpenSettingsBtn);

        bodyPanel.Children.Add(bodyErrorRow);
        cardStack.Children.Add(bodyPanel);

        // Compatibility TabItem (stays collapsed inside ComparisonEngineTabs)
        var tabItem = new TabItem
        {
            Header = route.DisplayName,
            Tag = route.Index,
        };

        var state = new ComparisonTabState(
            route.Index,
            initialAttemptId,
            route,
            canSummarize,
            tabItem,
            cardBorder,
            selectedAccentBar,
            headerBorder,
            headerToggleButton,
            brandBadge,
            brandIcon,
            labelText,
            modelTagText,
            progressDot,
            statusLabel,
            copiedText,
            standbyBtn,
            retrySlotBtn,
            summaryCardBtn,
            copyCardBtn,
            speakCardBtn,
            writeBackCardBtn,
            chevronIcon,
            previewButton,
            previewText,
            bodyPanel,
            waitingHintText,
            bodyStreamBox,
            bodyRichBox,
            bodyExplanation,
            bodyTermsList,
            bodySummaryPanel,
            bodySummaryMetaText,
            bodySummarySpeakBtn,
            bodySummaryCopyBtn,
            bodySummaryCloseBtn,
            bodySummaryStreamBox,
            bodySummaryRichBox,
            bodyErrorRow,
            bodyErrorHint,
            bodyOpenSettingsButton: bodyOpenSettingsBtn);

        // Wire card interactions (switching/expanding/collapsing sends ZERO requests)
        headerToggleButton.Click += (_, args) =>
        {
            args.Handled = true;
            OnCardHeaderClicked(state.Index);
        };
        headerToggleButton.PreviewKeyDown += OnComparisonHeaderPreviewKeyDown;
        previewButton.Click += (_, args) =>
        {
            args.Handled = true;
            SelectComparisonCard(state.Index, syncTab: true);
            if (!state.IsExpanded && state.Stage != ComparisonSlotStage.Standby)
            {
                state.IsExpanded = true;
                UpdateCardVisuals(state);
            }
            state.HeaderToggleButton.Focus();
        };
        cardBorder.MouseDown += (_, _) => SelectComparisonCard(state.Index, syncTab: true);
        standbyBtn.Click += async (_, args) =>
        {
            args.Handled = true;
            var keepFocus = standbyBtn.IsKeyboardFocused || headerToggleButton.IsKeyboardFocused;
            await TriggerOrRetryComparisonSlotAsync(state.Index, keepFocusOnCard: keepFocus);
        };
        retrySlotBtn.Click += async (_, args) =>
        {
            args.Handled = true;
            var keepFocus = retrySlotBtn.IsKeyboardFocused || headerToggleButton.IsKeyboardFocused;
            await TriggerOrRetryComparisonSlotAsync(state.Index, keepFocusOnCard: keepFocus);
        };
        summaryCardBtn.Click += async (_, args) =>
        {
            args.Handled = true;
            await ToggleComparisonCardSummaryAsync(state);
        };
        copyCardBtn.Click += async (_, args) =>
        {
            args.Handled = true;
            await CopyComparisonCardAsync(state);
        };
        speakCardBtn.Click += (_, args) =>
        {
            args.Handled = true;
            SpeakComparisonCard(state);
        };
        writeBackCardBtn.Click += async (_, args) =>
        {
            args.Handled = true;
            await WriteBackComparisonCardAsync(state);
        };
        bodySummaryCopyBtn.Click += async (_, args) =>
        {
            args.Handled = true;
            await CopyComparisonCardSummaryAsync(state);
        };
        bodySummarySpeakBtn.Click += (_, args) =>
        {
            args.Handled = true;
            if (state.IsSummaryComplete && !string.IsNullOrWhiteSpace(state.SummaryStreamText))
            {
                SpeakOrStop(MarkdownPresenter.ToPlainText(state.SummaryStreamText), TargetLanguage);
            }
        };
        bodySummaryCloseBtn.Click += (_, args) =>
        {
            args.Handled = true;
            var hadFocus = bodySummaryCloseBtn.IsKeyboardFocused;
            CollapseComparisonCardSummary(state, cancelRunning: state.SummaryCoordinator.IsRunning);
            if (hadFocus && state.SummaryCardButton.Visibility == Visibility.Visible)
            {
                state.SummaryCardButton.Focus();
            }
        };

        return state;
    }

    private static ControlTemplate CreateTransparentFocusButtonTemplate()
    {
        var border = new FrameworkElementFactory(typeof(Border));
        border.Name = "Surface";
        border.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
        border.SetValue(Border.PaddingProperty, new Thickness(2, 2, 4, 2));
        border.SetValue(UIElement.SnapsToDevicePixelsProperty, true);

        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetBinding(ContentPresenter.HorizontalAlignmentProperty,
            new System.Windows.Data.Binding("HorizontalContentAlignment")
            {
                RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent),
            });
        presenter.SetBinding(ContentPresenter.VerticalAlignmentProperty,
            new System.Windows.Data.Binding("VerticalContentAlignment")
            {
                RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent),
            });
        border.AppendChild(presenter);

        var hoverTrigger = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hoverTrigger.Setters.Add(new Setter
        {
            TargetName = "Surface",
            Property = Border.BackgroundProperty,
            Value = new DynamicResourceExtension("SurfaceHoverBrush"),
        });

        var template = new ControlTemplate(typeof(Button)) { VisualTree = border };
        template.Triggers.Add(hoverTrigger);
        return template;
    }

    private void OnComparisonHeaderPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_comparisonActive || _comparisonTabs.Count <= 1 || sender is not Button current)
        {
            return;
        }
        var idx = _comparisonTabs.FindIndex(t => ReferenceEquals(t.HeaderToggleButton, current));
        if (idx < 0)
        {
            return;
        }
        if (e.Key == Key.Down)
        {
            e.Handled = true;
            var next = _comparisonTabs[(idx + 1) % _comparisonTabs.Count];
            SelectComparisonCard(next.Index, syncTab: true);
            next.HeaderToggleButton.Focus();
        }
        else if (e.Key == Key.Up)
        {
            e.Handled = true;
            var prev = _comparisonTabs[(idx - 1 + _comparisonTabs.Count) % _comparisonTabs.Count];
            SelectComparisonCard(prev.Index, syncTab: true);
            prev.HeaderToggleButton.Focus();
        }
    }

    private Button CreateCardIconButton(string iconResourceKey, string automationName, string toolTip)
    {
        var icon = new Path
        {
            Width = 11,
            Height = 11,
            Stretch = Stretch.Uniform,
            Data = (Geometry)FindResource(iconResourceKey),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var button = new Button
        {
            Content = icon,
            ToolTip = toolTip,
            Margin = new Thickness(0, 0, 1, 0),
            IsEnabled = false,
        };
        button.SetResourceReference(FrameworkElement.StyleProperty, "CpIconBtnSm");
        icon.SetBinding(Shape.FillProperty, new System.Windows.Data.Binding("Foreground")
        {
            RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Button), 1),
        });
        AutomationProperties.SetName(button, automationName);
        return button;
    }

    private static ItemsPanelTemplate CreateWrapItemsPanelTemplate()
    {
        var factory = new FrameworkElementFactory(typeof(WrapPanel));
        factory.SetValue(WrapPanel.OrientationProperty, Orientation.Horizontal);
        return new ItemsPanelTemplate(factory);
    }

    private DataTemplate CreateTermChipDataTemplate()
    {
        var factory = new FrameworkElementFactory(typeof(Button));
        factory.SetResourceReference(FrameworkElement.StyleProperty, "TokenChipButton");
        factory.SetBinding(ContentControl.ContentProperty, new System.Windows.Data.Binding());
        factory.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 2, 4, 2));
        factory.AddHandler(Button.ClickEvent, new RoutedEventHandler(TermChip_Click));
        return new DataTemplate { VisualTree = factory };
    }

    private static Button? FindAncestorButton(DependencyObject? source)
    {
        var current = source;
        while (current is not null)
        {
            if (current is Button button)
            {
                return button;
            }
            current = current is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }
        return null;
    }

    private void SelectComparisonCard(int index, bool syncTab)
    {
        if (!_comparisonActive || index < 0 || index >= _comparisonTabs.Count)
        {
            return;
        }
        _selectedComparisonIndex = index;
        if (syncTab && ComparisonEngineTabs is not null && ComparisonEngineTabs.SelectedIndex != index)
        {
            _suppressTabSelectionChanged = true;
            try { ComparisonEngineTabs.SelectedIndex = index; }
            finally { _suppressTabSelectionChanged = false; }
        }
        foreach (var tab in _comparisonTabs)
        {
            var isSelected = tab.Index == _selectedComparisonIndex;
            tab.SelectedAccentBar.Visibility = isSelected ? Visibility.Visible : Visibility.Collapsed;
        }
        SyncSelectedComparisonToolbarState();
        PushWebUiSnapshot();
    }

    private void OnCardHeaderClicked(int index)
    {
        if (!_comparisonActive || index < 0 || index >= _comparisonTabs.Count)
        {
            return;
        }
        var tab = _comparisonTabs[index];
        SelectComparisonCard(index, syncTab: true);
        if (tab.Stage == ComparisonSlotStage.Standby)
        {
            _ = TriggerOrRetryComparisonSlotAsync(index, keepFocusOnCard: tab.HeaderToggleButton.IsKeyboardFocused);
            return;
        }
        ToggleComparisonCardExpanded(tab);
    }

    private void ToggleComparisonCardExpanded(ComparisonTabState tab)
    {
        if (tab.Stage == ComparisonSlotStage.Standby)
        {
            _ = TriggerOrRetryComparisonSlotAsync(tab.Index, keepFocusOnCard: tab.HeaderToggleButton.IsKeyboardFocused);
            return;
        }
        tab.IsExpanded = !tab.IsExpanded;
        UpdateCardVisuals(tab);
        UpdateComparisonFooterStatus();
    }

    private static string BuildCollapsedPreviewText(ComparisonTabState tab)
    {
        if (tab.Stage == ComparisonSlotStage.Standby)
        {
            return string.Empty;
        }
        var text = GetComparisonTabText(tab);
        if (!string.IsNullOrWhiteSpace(text))
        {
            var plain = MarkdownPresenter.ToPlainText(text, preserveListStructure: false);
            return CollapsePreviewWhitespace(plain);
        }
        if (tab.Stage is ComparisonSlotStage.Failed or ComparisonSlotStage.Blocked or ComparisonSlotStage.Cancelled)
        {
            var err = GetComparisonCardErrorDetail(tab);
            return string.IsNullOrWhiteSpace(err) ? string.Empty : CollapsePreviewWhitespace(err);
        }
        return tab.Stage switch
        {
            ComparisonSlotStage.Waiting => "等待引擎响应…",
            ComparisonSlotStage.Streaming => "正在生成…",
            _ => string.Empty,
        };
    }

    private static void UpdateCardExpandCollapseVisual(ComparisonTabState tab)
    {
        var showBody = tab.IsExpanded && tab.Stage != ComparisonSlotStage.Standby;
        tab.BodyPanel.Visibility = showBody ? Visibility.Visible : Visibility.Collapsed;
        tab.ChevronIcon.Visibility = tab.Stage == ComparisonSlotStage.Standby ? Visibility.Collapsed : Visibility.Visible;
        if (tab.ChevronIcon.RenderTransform is RotateTransform rotate)
        {
            rotate.Angle = showBody ? 0 : -90;
        }
        var preview = showBody ? string.Empty : BuildCollapsedPreviewText(tab);
        if (!string.IsNullOrWhiteSpace(preview))
        {
            tab.PreviewText.Text = preview;
            tab.PreviewButton.Visibility = Visibility.Visible;
        }
        else
        {
            tab.PreviewText.Text = string.Empty;
            tab.PreviewButton.Visibility = Visibility.Collapsed;
        }
    }

    private static void UpdateCardSummaryButtonVisual(ComparisonTabState tab)
    {
        var isCleanDone = tab.Stage == ComparisonSlotStage.Completed &&
            tab.Session is { IsCleanCompletion: true } &&
            !string.IsNullOrWhiteSpace(GetComparisonTabText(tab));
        tab.SummaryCardButton.Visibility = tab.IsExpanded && tab.CanSummarize && isCleanDone
            ? Visibility.Visible
            : Visibility.Collapsed;

        if (tab.IsSummaryExpanded)
        {
            tab.SummaryCardButton.SetResourceReference(Control.BackgroundProperty, "CpAccentSoftBrush");
            tab.SummaryCardButton.SetResourceReference(Control.BorderBrushProperty, "CpAccentBorderBrush");
            tab.SummaryCardButton.SetResourceReference(Control.ForegroundProperty, "CpAccentBrush");
            tab.SummaryCardButton.FontWeight = FontWeights.SemiBold;
        }
        else
        {
            tab.SummaryCardButton.SetResourceReference(Control.BackgroundProperty, "CpSurfaceBrush");
            tab.SummaryCardButton.SetResourceReference(Control.BorderBrushProperty, "CpBorderBrush");
            tab.SummaryCardButton.SetResourceReference(Control.ForegroundProperty, "CpFgMutedBrush");
            tab.SummaryCardButton.FontWeight = FontWeights.Medium;
        }
    }

    private void UpdateCardVisuals(ComparisonTabState tab)
    {
        tab.LabelText.Text = tab.Route.DisplayName;
        var stageText = DescribeComparisonStage(tab.Stage);
        tab.TabItem.ToolTip = $"{tab.Route.FullName}\n状态：{stageText}";
        AutomationProperties.SetName(tab.TabItem, $"{tab.Route.DisplayName}（{stageText}）");
        AutomationProperties.SetHelpText(tab.TabItem, stageText);

        var expandStateText = tab.Stage == ComparisonSlotStage.Standby
            ? "点击或按回车翻译"
            : (tab.IsExpanded ? "已展开，按回车收起" : "已收起，按回车展开");
        AutomationProperties.SetName(tab.HeaderToggleButton, $"{tab.Route.DisplayName}，{stageText}，{expandStateText}");

        var isSelected = tab.Index == _selectedComparisonIndex;
        tab.SelectedAccentBar.Visibility = isSelected ? Visibility.Visible : Visibility.Collapsed;

        if (tab.Stage == ComparisonSlotStage.Standby)
        {
            tab.IsExpanded = false;
        }

        var canCopy = HasCopyableComparisonText(tab);
        var isCleanDone = tab.Stage == ComparisonSlotStage.Completed &&
            tab.Session is { IsCleanCompletion: true } &&
            !string.IsNullOrWhiteSpace(GetComparisonResultForAction(tab));

        tab.CopyCardButton.IsEnabled = canCopy;
        tab.SpeakCardButton.IsEnabled = isCleanDone;
        tab.WriteBackCardButton.IsEnabled = isCleanDone;

        // Only surface actions on expanded cards when applicable (Standby has zero dead grey icons)
        tab.CopyCardButton.Visibility = tab.IsExpanded && canCopy ? Visibility.Visible : Visibility.Collapsed;
        tab.SpeakCardButton.Visibility = tab.IsExpanded && isCleanDone ? Visibility.Visible : Visibility.Collapsed;
        tab.WriteBackCardButton.Visibility = tab.IsExpanded && isCleanDone ? Visibility.Visible : Visibility.Collapsed;

        tab.CopiedText.Visibility = tab.WasAutoCopied && tab.Stage == ComparisonSlotStage.Completed
            ? Visibility.Visible
            : Visibility.Collapsed;

        tab.StandbyTranslateButton.Visibility = tab.Stage == ComparisonSlotStage.Standby
            ? Visibility.Visible
            : Visibility.Collapsed;
        tab.RetrySlotButton.Visibility = tab.Stage is ComparisonSlotStage.Failed
            or ComparisonSlotStage.Blocked
            or ComparisonSlotStage.Partial
            or ComparisonSlotStage.Cancelled
            ? Visibility.Visible
            : Visibility.Collapsed;

        UpdateCardSummaryButtonVisual(tab);

        switch (tab.Stage)
        {
            case ComparisonSlotStage.Standby:
                StopPulseAnimation(tab);
                tab.ProgressDot.Visibility = Visibility.Visible;
                tab.ProgressDot.Opacity = 0.7;
                tab.ProgressDot.SetResourceReference(Shape.FillProperty, "CpFgDimBrush");
                tab.StatusLabel.Text = "手动";
                tab.StatusLabel.SetResourceReference(TextBlock.ForegroundProperty, "CpFgDimBrush");
                tab.WaitingHintText.Visibility = Visibility.Collapsed;
                tab.IsExpanded = false;
                break;

            case ComparisonSlotStage.Waiting:
                StopPulseAnimation(tab);
                tab.ProgressDot.Visibility = Visibility.Visible;
                tab.ProgressDot.Opacity = 0.8;
                tab.ProgressDot.SetResourceReference(Shape.FillProperty, "CpFgDimBrush");
                tab.StatusLabel.Text = "等待中";
                tab.StatusLabel.SetResourceReference(TextBlock.ForegroundProperty, "CpFgDimBrush");
                tab.WaitingHintText.Visibility = string.IsNullOrEmpty(tab.StreamedText) ? Visibility.Visible : Visibility.Collapsed;
                break;

            case ComparisonSlotStage.Streaming:
                tab.ProgressDot.Visibility = Visibility.Visible;
                tab.ProgressDot.SetResourceReference(Shape.FillProperty, "CpAccentBrush");
                StartPulseAnimation(tab);
                tab.StatusLabel.Text = "翻译中…";
                tab.StatusLabel.SetResourceReference(TextBlock.ForegroundProperty, "CpFgDimBrush");
                tab.WaitingHintText.Visibility = string.IsNullOrEmpty(tab.StreamedText) ? Visibility.Visible : Visibility.Collapsed;
                break;

            case ComparisonSlotStage.Completed:
                StopPulseAnimation(tab);
                tab.ProgressDot.Visibility = Visibility.Collapsed;
                tab.WaitingHintText.Visibility = Visibility.Collapsed;
                var elapsed = tab.Session is { Timing: { } timing }
                    ? TranslationElapsedText.ForTiming(timing)
                    : string.Empty;
                tab.StatusLabel.Text = string.IsNullOrWhiteSpace(elapsed) ? "完成" : elapsed;
                tab.StatusLabel.ToolTip = TranslationElapsedText.DescribeStagesTooltip(tab.Session?.Timing);
                tab.StatusLabel.SetResourceReference(TextBlock.ForegroundProperty, "CpFgDimBrush");
                break;

            case ComparisonSlotStage.Partial:
                StopPulseAnimation(tab);
                tab.ProgressDot.Visibility = Visibility.Collapsed;
                tab.WaitingHintText.Visibility = Visibility.Collapsed;
                tab.StatusLabel.Text = "⚠ 内容不完整";
                tab.StatusLabel.SetResourceReference(TextBlock.ForegroundProperty, "WarningBrush");
                break;

            case ComparisonSlotStage.Cancelled:
                StopPulseAnimation(tab);
                tab.ProgressDot.Visibility = Visibility.Collapsed;
                tab.WaitingHintText.Visibility = Visibility.Collapsed;
                tab.StatusLabel.Text = "⚠ 已取消";
                tab.StatusLabel.SetResourceReference(TextBlock.ForegroundProperty, "WarningBrush");
                break;

            case ComparisonSlotStage.Failed:
            case ComparisonSlotStage.Blocked:
                StopPulseAnimation(tab);
                tab.ProgressDot.Visibility = Visibility.Collapsed;
                tab.WaitingHintText.Visibility = Visibility.Collapsed;
                tab.StatusLabel.Text = $"✕ {GetConciseComparisonErrorPhrase(tab)}";
                tab.StatusLabel.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
                break;
        }

        UpdateCardExpandCollapseVisual(tab);
    }

    private static void StartPulseAnimation(ComparisonTabState tab)
    {
        if (tab.PulseStoryboard is not null)
        {
            return;
        }
        var anim = new DoubleAnimation(0.35, 1.0, TimeSpan.FromMilliseconds(650))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
        };
        var sb = new Storyboard();
        sb.Children.Add(anim);
        Storyboard.SetTarget(anim, tab.ProgressDot);
        Storyboard.SetTargetProperty(anim, new PropertyPath(UIElement.OpacityProperty));
        tab.PulseStoryboard = sb;
        sb.Begin();
    }

    private static void StopPulseAnimation(ComparisonTabState tab)
    {
        if (tab.PulseStoryboard is not null)
        {
            tab.PulseStoryboard.Stop();
            tab.PulseStoryboard = null;
        }
        tab.ProgressDot.Opacity = 1.0;
    }

    private static string DescribeComparisonStage(ComparisonSlotStage stage) => stage switch
    {
        ComparisonSlotStage.Waiting => "等待中",
        ComparisonSlotStage.Streaming => "生成中",
        ComparisonSlotStage.Completed => "完成",
        ComparisonSlotStage.Partial => "部分结果",
        ComparisonSlotStage.Failed => "失败",
        ComparisonSlotStage.Blocked => "不可用",
        ComparisonSlotStage.Cancelled => "已取消",
        ComparisonSlotStage.Standby => "点击翻译",
        _ => string.Empty,
    };

    private static string GetConciseComparisonErrorPhrase(ComparisonTabState tab)
    {
        if (tab.Route.IsMissing)
        {
            return "服务已移除";
        }
        var error = tab.Session?.Error ?? tab.Route.BlockError;
        if (error is null)
        {
            return tab.Stage == ComparisonSlotStage.Blocked ? "当前不可用" : "未完成";
        }
        return error.Kind switch
        {
            TranslationErrorKind.Timeout => "响应超时",
            TranslationErrorKind.RateLimited => "请求限流",
            TranslationErrorKind.Unauthorized => "密钥无效",
            TranslationErrorKind.Configuration => "需配置",
            TranslationErrorKind.OfflineOnly or TranslationErrorKind.NetworkDisabled => "未联网",
            TranslationErrorKind.ServerError => "服务异常",
            TranslationErrorKind.ParseError => "响应异常",
            TranslationErrorKind.OcrFailed => "识别未出文字",
            TranslationErrorKind.SameLanguagePair => "语言相同",
            TranslationErrorKind.InputTooLong => "内容超出线路限制",
            _ => tab.Stage == ComparisonSlotStage.Blocked ? "当前不可用" : "请求失败",
        };
    }

    private static string? GetComparisonCardErrorDetail(ComparisonTabState tab)
    {
        if (tab.Stage is not (ComparisonSlotStage.Failed or ComparisonSlotStage.Blocked or ComparisonSlotStage.Partial))
        {
            return null;
        }
        var error = tab.Session?.Error ?? tab.Route.BlockError;
        if (error is not null)
        {
            return string.IsNullOrWhiteSpace(error.ActionableSuggestion)
                ? error.Message
                : $"{error.Message} {error.ActionableSuggestion}".Trim();
        }
        return tab.Session?.Warnings.Count > 0 ? string.Join("\n", tab.Session.Warnings) : null;
    }

    private void RefreshComparisonCardThemes()
    {
        if (!_comparisonActive)
        {
            return;
        }
        foreach (var tab in _comparisonTabs)
        {
            var brandKey = ResolveBrandKeyForComparisonRoute(tab.Route);
            var visual = BrandVisualCatalog.Resolve(brandKey);
            tab.BrandBadge.SetResourceReference(Border.BackgroundProperty, "CpSubtleBrush");
            tab.BrandIcon.Data = ResolveCompactBrandGeometry(brandKey, visual.Icon);
            tab.BrandIcon.SetResourceReference(Shape.FillProperty, "CpFgMutedBrush");
            if (tab.Stage == ComparisonSlotStage.Completed && tab.Session is { IsCleanCompletion: true } session)
            {
                RenderCardMarkdownBody(tab, session.TranslatedText);
            }
            if (tab.IsSummaryExpanded && tab.IsSummaryComplete && !string.IsNullOrWhiteSpace(tab.SummaryStreamText))
            {
                RenderCardSummaryMarkdown(tab, tab.SummaryStreamText);
            }
        }
    }

    private static BrandVisual ResolveComparisonBrandVisual(ComparisonRouteSnapshot route)
    {
        var key = ResolveBrandKeyForComparisonRoute(route);
        return BrandVisualCatalog.Resolve(key);
    }

    internal static BrandVisual ResolveCurrentSingleBrandVisual()
    {
        try
        {
            var config = ProfileManager.Load();
            var shell = ShellSettingsStore.Load();
            if (!config.PreferFreeEngine && config.TryGetActiveProfile() is { } activeProfile)
            {
                return BrandVisualCatalog.Resolve(ResolveBrandKeyForProfile(activeProfile));
            }
            if (shell.FreeEngineProvider == FreeEngineProvider.Custom)
            {
                var custom = CustomTranslationApi.LoadActive(shell.ActiveCustomTranslationApiId);
                return BrandVisualCatalog.Resolve(ResolveBrandKeyForCustomApi(custom.Name, custom.Endpoint));
            }
            return BrandVisualCatalog.Resolve(ResolveBrandKeyForFreeProvider(shell.FreeEngineProvider));
        }
        catch
        {
            return BrandVisualCatalog.Resolve("custom");
        }
    }

    private static string ResolveBrandKeyForFreeProvider(FreeEngineProvider provider) => provider switch
    {
        FreeEngineProvider.Bing => "route:bing",
        FreeEngineProvider.Youdao => "route:youdao",
        FreeEngineProvider.MyMemory => "route:mymemory",
        FreeEngineProvider.Yandex => "route:yandex",
        FreeEngineProvider.Tencent => "route:tencent",
        FreeEngineProvider.Volcengine => "route:volcengine",
        FreeEngineProvider.Auto => "route:auto",
        _ => "route:google",
    };

    private static string ResolveBrandKeyForCustomApi(string? name, string? endpoint)
    {
        var combined = $"{name} {endpoint}";
        if (combined.Contains("deepl.com", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("deepl api", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("deeplx", StringComparison.OrdinalIgnoreCase))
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

    private static string ResolveBrandKeyForProfile(ProviderProfile profile, string? detail = null) =>
        CompactWebUiHost.ResolveBrandKeyForProfile(profile, detail);

    private static string ResolveBrandKeyForComparisonRoute(ComparisonRouteSnapshot route)
    {
        return route.Reference.Kind switch
        {
            ComparisonEngineKind.FreeProvider => ResolveBrandKeyForFreeProvider(route.FreeProvider ?? FreeEngineProvider.Google),
            ComparisonEngineKind.CustomApi => ResolveBrandKeyForCustomApi(route.CustomApi?.Name ?? route.DisplayName, route.CustomApi?.Endpoint ?? route.ShortDetail),
            ComparisonEngineKind.Profile when route.Profile is { } profile => ResolveBrandKeyForProfile(profile, route.ShortDetail),
            _ => "custom",
        };
    }

    private async Task StartComparisonTextAsync(
        string source,
        string sourceLang,
        string targetLang,
        CancellationToken cancellation,
        long epoch,
        Services.InteractionTrace? trace)
    {
        var comparison = GetEffectiveComparisonSettings();
        if (comparison is null)
        {
            ClearComparisonState();
            return;
        }
        var routes = _coordinator.ResolveComparisonRoutes(comparison);
        if (routes.Count < ComparisonSettings.MinActiveEngines)
        {
            ClearComparisonState();
            return;
        }

        var attemptId = Interlocked.Increment(ref _comparisonAttemptCounter);
        BeginComparisonBatch(
            routes,
            source,
            sourceLang,
            targetLang,
            _sourceKind == "划词" ? TranslationInputSource.Selection : TranslationInputSource.Manual,
            attemptId,
            cancellation);

        Progress.Visibility = Visibility.Visible;
        StatusDot.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
        RefreshSummaryCapability();
        RefreshRouteSelection();
        UpdateComparisonFooterStatus();

        var batchToken = _comparisonBatchCts?.Token ?? cancellation;
        var progress = new Progress<ComparisonSlotUpdate>(update => ApplyComparisonUpdate(update));
        var result = await _coordinator.TranslateComparisonTextAsync(
            source,
            sourceLang,
            targetLang,
            _comparisonInputSource,
            resolvedRoutes: routes,
            epoch: epoch,
            attemptId: attemptId,
            progress: progress,
            cancellationToken: batchToken,
            trace: trace);

        if (_closing || epoch != _gate.CurrentEpoch || !_comparisonActive)
        {
            return;
        }
        _comparisonBatchHistoryCommitted = result.HistoryCommitted;
        RefreshSummaryCapability();
        UpdateComparisonFooterStatus();
    }

    private async Task StartComparisonScreenshotAsync(
        byte[] image,
        CancellationToken cancellation,
        long epoch,
        Services.InteractionTrace? trace)
    {
        var comparison = GetEffectiveComparisonSettings();
        if (comparison is null)
        {
            ClearComparisonState();
            return;
        }
        var routes = _coordinator.ResolveComparisonRoutes(comparison);
        if (routes.Count < ComparisonSettings.MinActiveEngines)
        {
            ClearComparisonState();
            return;
        }

        var attemptId = Interlocked.Increment(ref _comparisonAttemptCounter);
        var sourceLang = SourceLanguage;
        var targetLang = TargetLanguage;
        BeginComparisonBatch(
            routes,
            string.Empty,
            sourceLang,
            targetLang,
            TranslationInputSource.Screenshot,
            attemptId,
            cancellation);

        _pendingStyleNotice = TranslationStyleMenu.PreTranslateNotice();
        Progress.Visibility = Visibility.Visible;
        StatusDot.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
        StatusText.Text = "正在识别画面文字";
        WriteSourceText(string.Empty);
        SourceInputBox.SetValue(Ui.PlaceholderProperty, $"正在识别截图画面…（{image.Length / 1024.0:0.#} KiB）");
        RefreshSummaryCapability();
        RefreshRouteSelection();

        var batchToken = _comparisonBatchCts?.Token ?? cancellation;
        var progress = new Progress<ComparisonSlotUpdate>(update => ApplyComparisonUpdate(update));
        var result = await _coordinator.TranslateComparisonScreenshotAsync(
            image,
            sourceLang,
            targetLang,
            resolvedRoutes: routes,
            onOcrRecognized: recognized =>
            {
                void ApplyOcr()
                {
                    if (_closing || epoch != _gate.CurrentEpoch || !_comparisonActive) return;
                    _comparisonSource = recognized;
                    _comparisonTranscription = recognized;
                    _translationSource = recognized;
                    _userEditedRecognizedSource = false;
                    SourceInputBox.SetValue(Ui.PlaceholderProperty, Services.InterfaceKeys.TranslateSourcePlaceholder);
                    WriteSourceText(recognized);
                    ActivateLocalOcrSourceUi(recognized);

                    if (LanguageCatalog.Normalize(sourceLang) == LanguageCatalog.Auto)
                    {
                        var autoTarget = LanguageCatalog.ResolveAutoTarget(recognized, targetLang);
                        if (autoTarget != targetLang)
                        {
                            _comparisonTargetLang = autoTarget;
                            _languageChangeSuspended = true;
                            try { TargetLangCombo.SelectedItem = LanguageCatalog.ResolveTarget(autoTarget); }
                            finally { _languageChangeSuspended = false; }
                            PersistLanguagePair();
                        }
                    }
                    UpdateComparisonFooterStatus();
                }

                if (Dispatcher.CheckAccess()) ApplyOcr();
                else _ = Dispatcher.BeginInvoke(ApplyOcr);
            },
            epoch: epoch,
            attemptId: attemptId,
            progress: progress,
            cancellationToken: batchToken,
            trace: trace);

        if (_closing || epoch != _gate.CurrentEpoch || !_comparisonActive)
        {
            return;
        }

        _comparisonOcrElapsedMs = result.OcrElapsedMs;
        _comparisonBatchHistoryCommitted = result.HistoryCommitted;
        SourceInputBox.SetValue(Ui.PlaceholderProperty, Services.InterfaceKeys.TranslateSourcePlaceholder);
        if (!string.IsNullOrWhiteSpace(result.SourceText) &&
            !string.Equals(SourceInputBox.Text.Trim(), result.SourceText, StringComparison.Ordinal))
        {
            _comparisonSource = result.SourceText;
            _comparisonTranscription = result.SourceText;
            _translationSource = result.SourceText;
            _userEditedRecognizedSource = false;
            WriteSourceText(result.SourceText);
            ActivateLocalOcrSourceUi(result.SourceText);
        }
        RefreshSummaryCapability();
        UpdateComparisonFooterStatus();
    }

    private void BeginComparisonBatch(
        IReadOnlyList<ComparisonRouteSnapshot> routes,
        string source,
        string sourceLang,
        string targetLang,
        TranslationInputSource inputSource,
        long attemptId,
        CancellationToken cancellation)
    {
        CancelComparisonWork(collapseTabs: false);
        _comparisonBatchCts = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        _comparisonActive = true;
        _comparisonAutoCopyDone = false;
        _comparisonBatchHistoryCommitted = false;
        _copiedComparisonCardIndex = null;
        _webUiEditedTranslations.Clear();
        _comparisonSource = source.Trim();
        _comparisonSourceLang = sourceLang;
        _comparisonTargetLang = targetLang;
        _comparisonInputSource = inputSource;
        _comparisonTranscription = null;
        _comparisonOcrElapsedMs = 0;
        SetupComparisonTabs(routes, attemptId);
    }

    private void ApplyComparisonUpdate(ComparisonSlotUpdate update)
    {
        if (_closing || !_comparisonActive || update.Epoch != _gate.CurrentEpoch)
        {
            return;
        }
        if (update.SlotIndex < 0 || update.SlotIndex >= _comparisonTabs.Count)
        {
            return;
        }
        var tab = _comparisonTabs[update.SlotIndex];
        if (tab.ActiveAttemptId != update.AttemptId)
        {
            return;
        }

        if (update.Stage == ComparisonSlotStage.Standby)
        {
            _webUiEditedTranslations.Remove(update.SlotIndex);
            tab.Stage = ComparisonSlotStage.Standby;
            tab.Session = update.TerminalSession;
            tab.IsExpanded = false;
            UpdateCardVisuals(tab);
            UpdateComparisonFooterStatus();
            PushWebUiSnapshot();
            return;
        }

        var isAlreadyTerminal = tab.Stage is ComparisonSlotStage.Completed
            or ComparisonSlotStage.Partial
            or ComparisonSlotStage.Failed
            or ComparisonSlotStage.Blocked
            or ComparisonSlotStage.Cancelled;

        if (update.Stage is ComparisonSlotStage.Waiting or ComparisonSlotStage.Streaming)
        {
            if (isAlreadyTerminal)
            {
                return;
            }
            var prevStage = tab.Stage;
            var prevRenderedText = tab.BodyStreamBox.Text;
            tab.Stage = update.Stage;
            if (update.StreamUpdate is { } stream)
            {
                if (stream.Kind == TranslationStreamUpdateKind.Reset)
                {
                    _webUiEditedTranslations.Remove(update.SlotIndex);
                    tab.StreamedText = string.Empty;
                    tab.LastStreamRenderTicks = 0;
                    tab.BodyStreamBox.Text = string.Empty;
                }
                else if (stream.Kind == TranslationStreamUpdateKind.Delta)
                {
                    tab.StreamedText = stream.AccumulatedText ?? string.Empty;
                }
            }
            RenderCardStreaming(tab);
            UpdateCardVisuals(tab);
            UpdateComparisonFooterStatus();
            RestoreCardFocusIfPending(tab);
            if (IsWebUiActive)
            {
                var hasRenderedNow = !string.IsNullOrEmpty(tab.BodyStreamBox.Text);
                var hadRenderedBefore = !string.IsNullOrEmpty(prevRenderedText);
                if (tab.Stage == ComparisonSlotStage.Streaming && prevStage == ComparisonSlotStage.Streaming && hadRenderedBefore && hasRenderedNow)
                {
                    if (!string.Equals(prevRenderedText, tab.BodyStreamBox.Text, StringComparison.Ordinal))
                    {
                        PushWebUiStreamDelta(tab.Index, tab.BodyStreamBox.Text, "翻译中…");
                    }
                }
                else if (prevStage != tab.Stage || hadRenderedBefore != hasRenderedNow)
                {
                    PushWebUiSnapshot();
                }
            }
            return;
        }

        // Terminal transition for this slot attempt
        tab.Stage = update.Stage;
        tab.Session = update.TerminalSession;
        if (update.TerminalSession is { } terminal && !string.IsNullOrEmpty(terminal.TranslatedText))
        {
            tab.StreamedText = terminal.TranslatedText;
        }
        RenderCardTerminal(tab);
        UpdateCardVisuals(tab);
        CheckUniformBatchErrorBanner();
        TryAutoCopyComparisonIfReady();
        UpdateComparisonFooterStatus();
        RestoreCardFocusIfPending(tab);

        if (tab.Index == _selectedComparisonIndex)
        {
            SyncSelectedComparisonToolbarState();
        }
        PushWebUiSnapshot();
    }

    private static void RestoreCardFocusIfPending(ComparisonTabState tab)
    {
        if (!tab.FocusFollowPending)
        {
            return;
        }
        var isTerminal = tab.Stage is ComparisonSlotStage.Completed
            or ComparisonSlotStage.Partial
            or ComparisonSlotStage.Failed
            or ComparisonSlotStage.Blocked
            or ComparisonSlotStage.Cancelled;
        if (tab.HeaderToggleButton.IsVisible)
        {
            tab.HeaderToggleButton.Focus();
        }
        if (isTerminal)
        {
            tab.FocusFollowPending = false;
        }
    }

    private void RenderCardStreaming(ComparisonTabState tab)
    {
        var text = tab.StreamedText ?? string.Empty;
        tab.BodyRichBox.Visibility = Visibility.Collapsed;
        tab.BodyExplanation.Visibility = Visibility.Collapsed;
        tab.BodyTermsList.Visibility = Visibility.Collapsed;
        tab.BodyErrorRow.Visibility = Visibility.Collapsed;

        if (string.IsNullOrEmpty(text))
        {
            tab.WaitingHintText.Text = tab.Stage == ComparisonSlotStage.Streaming ? "正在生成…" : "等待引擎响应…";
            tab.WaitingHintText.Visibility = Visibility.Visible;
            tab.BodyStreamBox.Visibility = Visibility.Collapsed;
            tab.BodyStreamBox.Text = string.Empty;
            return;
        }

        tab.WaitingHintText.Visibility = Visibility.Collapsed;
        tab.BodyStreamBox.Visibility = Visibility.Visible;
        tab.BodyStreamBox.SetValue(Ui.PlaceholderProperty, string.Empty);

        var now = Stopwatch.GetTimestamp();
        if (tab.LastStreamRenderTicks != 0 &&
            Stopwatch.GetElapsedTime(tab.LastStreamRenderTicks, now).TotalMilliseconds < 60)
        {
            return;
        }
        tab.LastStreamRenderTicks = now;

        if (text.StartsWith(tab.BodyStreamBox.Text, StringComparison.Ordinal))
        {
            tab.BodyStreamBox.AppendText(text[tab.BodyStreamBox.Text.Length..]);
        }
        else
        {
            tab.BodyStreamBox.Text = text;
        }
    }

    private void RenderCardTerminal(ComparisonTabState tab)
    {
        tab.WaitingHintText.Visibility = Visibility.Collapsed;
        tab.BodyErrorRow.Visibility = Visibility.Collapsed;
        tab.BodyOpenSettingsButton.Visibility = Visibility.Collapsed;
        tab.BodyExplanation.Visibility = Visibility.Collapsed;
        tab.BodyTermsList.Visibility = Visibility.Collapsed;

        if (tab.Stage == ComparisonSlotStage.Completed && tab.Session is { IsCleanCompletion: true } session)
        {
            tab.IsExpanded = true;
            RenderCardMarkdownBody(tab, session.TranslatedText);

            var notes = new[] { session.Explanation }.Concat(session.Warnings)
                .Where(n => !string.IsNullOrWhiteSpace(n));
            var noteText = string.Join("\n", notes);
            if (!string.IsNullOrWhiteSpace(noteText))
            {
                tab.BodyExplanation.Text = noteText;
                tab.BodyExplanation.Visibility = Visibility.Visible;
            }
            if (session.ProtectedTerms.Count > 0)
            {
                tab.BodyTermsList.ItemsSource = session.ProtectedTerms;
                tab.BodyTermsList.Visibility = Visibility.Visible;
            }
            return;
        }

        var partialText = GetComparisonTabText(tab);
        tab.BodyRichBox.Visibility = Visibility.Collapsed;
        if (!string.IsNullOrWhiteSpace(partialText))
        {
            tab.IsExpanded = true;
            tab.BodyStreamBox.Visibility = Visibility.Visible;
            tab.BodyStreamBox.SetValue(Ui.PlaceholderProperty, string.Empty);
            tab.BodyStreamBox.Text = partialText;
            var detail = GetComparisonCardErrorDetail(tab);
            if (!string.IsNullOrWhiteSpace(detail))
            {
                tab.BodyErrorHint.Text = detail;
                tab.BodyErrorHint.ToolTip = detail;
                tab.BodyErrorRow.Visibility = Visibility.Visible;
                tab.BodyErrorRow.Margin = new Thickness(0, 6, 0, 0);
            }
            return;
        }

        // Clean failure/blocked/cancelled without partial text: keep card compact/collapsed by default (with 1-line preview).
        tab.BodyStreamBox.Text = string.Empty;
        tab.BodyStreamBox.Visibility = Visibility.Collapsed;
        tab.IsExpanded = false;
        var errDetail = GetComparisonCardErrorDetail(tab) ?? (tab.Stage == ComparisonSlotStage.Cancelled ? "已取消，点击右侧重试" : "未能完成翻译");
        tab.BodyErrorHint.Text = errDetail;
        tab.BodyErrorHint.ToolTip = errDetail;
        tab.BodyErrorRow.Margin = new Thickness(0);
        tab.BodyErrorRow.Visibility = Visibility.Visible;

        var errKind = tab.Session?.Error?.Kind ?? tab.Route.BlockError?.Kind ?? TranslationErrorKind.Unknown;
        tab.BodyOpenSettingsButton.Visibility = errKind is TranslationErrorKind.Configuration
            or TranslationErrorKind.Unauthorized
            or TranslationErrorKind.OfflineOnly
            or TranslationErrorKind.NetworkDisabled
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void RenderCardMarkdownBody(ComparisonTabState tab, string markdown)
    {
        tab.BodyStreamBox.Text = markdown;
        if (IsWebUiActive)
        {
            tab.BodyRichBox.Document.Blocks.Clear();
            tab.BodyRichBox.Visibility = Visibility.Visible;
            tab.BodyStreamBox.Visibility = Visibility.Collapsed;
            return;
        }
        try
        {
            MarkdownPresenter.RenderToFlowDocument(
                tab.BodyRichBox.Document,
                markdown,
                Application.Current?.Resources ?? Resources,
                resultActionsEnabled: true);
            tab.BodyRichBox.Visibility = Visibility.Visible;
            tab.BodyStreamBox.Visibility = Visibility.Collapsed;
        }
        catch
        {
            tab.BodyRichBox.Visibility = Visibility.Collapsed;
            tab.BodyStreamBox.Visibility = Visibility.Visible;
        }
    }

    private void CheckUniformBatchErrorBanner()
    {
        var active = _comparisonTabs.Where(t => t.Stage != ComparisonSlotStage.Standby).ToList();
        if (active.Count < 2 || active.Any(t => t.Stage is not (ComparisonSlotStage.Failed or ComparisonSlotStage.Blocked)))
        {
            ComparisonBatchBanner.Visibility = Visibility.Collapsed;
            return;
        }

        var messages = active.Select(GetComparisonCardErrorDetail).Where(m => !string.IsNullOrWhiteSpace(m)).ToList();
        if (messages.Count == active.Count && messages.Distinct(StringComparer.Ordinal).Count() == 1)
        {
            var shared = messages[0]!;
            ComparisonBatchBannerText.Text = shared;
            var errKind = active[0].Session?.Error?.Kind ?? active[0].Route.BlockError?.Kind ?? TranslationErrorKind.Unknown;
            ComparisonBatchSettingsBtn.Visibility = errKind is TranslationErrorKind.Configuration
                or TranslationErrorKind.Unauthorized
                or TranslationErrorKind.OfflineOnly
                or TranslationErrorKind.NetworkDisabled
                ? Visibility.Visible
                : Visibility.Collapsed;
            ComparisonBatchBanner.Visibility = Visibility.Visible;
            foreach (var tab in active)
            {
                tab.IsExpanded = false;
                UpdateCardExpandCollapseVisual(tab);
            }
        }
        else
        {
            ComparisonBatchBanner.Visibility = Visibility.Collapsed;
        }
    }

    private async void TryAutoCopyComparisonIfReady()
    {
        if (_comparisonAutoCopyDone || !_comparisonActive)
        {
            return;
        }
        var settings = _shellSettings();
        if (!settings.CopyTranslationAutomatically || !_gate.WindowVisible)
        {
            return;
        }

        // First non-standby slot that hasn't failed/blocked/cancelled (slot #1 if active & healthy,
        // or the first succeeding enabled slot once earlier active slots fail/block/cancel).
        var primary = _comparisonTabs.FirstOrDefault(t =>
            t.Stage is ComparisonSlotStage.Waiting or ComparisonSlotStage.Streaming or ComparisonSlotStage.Completed);
        if (primary is null ||
            primary.Stage != ComparisonSlotStage.Completed ||
            primary.Session is not { IsCleanCompletion: true } cleanSession ||
            string.IsNullOrWhiteSpace(cleanSession.TranslatedText))
        {
            return;
        }

        _comparisonAutoCopyDone = true;
        var clean = MarkdownPresenter.ToPlainText(cleanSession.TranslatedText, preserveListStructure: true);
        if (await TrySetClipboardAsync(clean) && !_closing && _comparisonActive)
        {
            primary.WasAutoCopied = true;
            UpdateCardVisuals(primary);
            UpdateComparisonFooterStatus();
        }
    }

    private void UpdateComparisonFooterStatus()
    {
        if (!_comparisonActive)
        {
            return;
        }
        var activeSlots = _comparisonTabs.Where(t => t.Stage != ComparisonSlotStage.Standby).ToList();
        var standbyCount = _comparisonTabs.Count - activeSlots.Count;
        var collapsedCount = activeSlots.Count(t => !t.IsExpanded);
        var terminalCount = activeSlots.Count(t => t.Stage is ComparisonSlotStage.Completed
            or ComparisonSlotStage.Partial
            or ComparisonSlotStage.Failed
            or ComparisonSlotStage.Blocked
            or ComparisonSlotStage.Cancelled);
        var completedCount = activeSlots.Count(t => t.Stage == ComparisonSlotStage.Completed);
        var streaming = activeSlots.FirstOrDefault(t => t.Stage == ComparisonSlotStage.Streaming);
        var waiting = activeSlots.FirstOrDefault(t => t.Stage == ComparisonSlotStage.Waiting);

        if (streaming is not null || waiting is not null)
        {
            Progress.Visibility = Visibility.Visible;
            StatusDot.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
            var activeRoute = streaming ?? waiting!;
            var verb = streaming is not null ? "生成中" : "等待中";
            StatusText.Text = $"{terminalCount}/{activeSlots.Count} 完成 · {activeRoute.Route.DisplayName} {verb}";
            SetRouteText(standbyCount > 0 ? $"{standbyCount} 手动" : string.Empty);
            return;
        }

        Progress.Visibility = Visibility.Collapsed;
        var failedCount = activeSlots.Count - completedCount;
        if (activeSlots.Count == 0)
        {
            StatusDot.SetResourceReference(Border.BackgroundProperty, "TextTertiaryBrush");
            StatusText.Text = "点击「点击翻译」发起请求";
            SetRouteText($"{standbyCount} 手动");
            return;
        }

        if (failedCount == 0 && completedCount > 0)
        {
            StatusDot.SetResourceReference(Border.BackgroundProperty, "CpOkBrush");
            var statParts = new List<string>(3) { $"{completedCount} 已就绪" };
            if (standbyCount > 0) statParts.Add($"{standbyCount} 手动");
            if (collapsedCount > 0) statParts.Add($"{collapsedCount} 折叠");
            StatusText.Text = _comparisonAutoCopyDone
                ? $"{string.Join(" · ", statParts)} · 已自动复制"
                : string.Join(" · ", statParts);
        }
        else if (completedCount > 0)
        {
            StatusDot.SetResourceReference(Border.BackgroundProperty, "WarningBrush");
            StatusText.Text = $"{completedCount}/{activeSlots.Count} 完成 · {failedCount} 路未完成";
        }
        else
        {
            StatusDot.SetResourceReference(Border.BackgroundProperty, "DangerBrush");
            StatusText.Text = $"{activeSlots.Count} 路均未完成";
        }

        if (failedCount == 0 && completedCount > 0)
        {
            SetRouteText(string.Empty);
            PushWebUiSnapshot();
            return;
        }

        var rightParts = new List<string>(2);
        if (standbyCount > 0) rightParts.Add($"{standbyCount} 手动");
        if (collapsedCount > 0) rightParts.Add($"{collapsedCount} 折叠");
        SetRouteText(rightParts.Count > 0 ? string.Join(" · ", rightParts) : "Ctrl+R 重试");
        PushWebUiSnapshot();
    }

    private void SyncSelectedComparisonToolbarState()
    {
        if (!_comparisonActive)
        {
            return;
        }
        var tab = SelectedComparisonTab
            ?? _comparisonTabs.FirstOrDefault(t => t.Stage == ComparisonSlotStage.Completed)
            ?? _comparisonTabs.FirstOrDefault();
        if (tab is null)
        {
            SetResultActionsEnabled(false);
            return;
        }

        _translationSource = string.IsNullOrEmpty(_comparisonSource) ? SourceInputBox.Text.Trim() : _comparisonSource;
        _translationSession = tab.Session;
        _translation = GetComparisonResultForAction(tab);
        _translationNote = tab.Session?.Explanation ?? string.Empty;
        _reading.CaptureTranslation(_translation, _translationNote);

        var isClean = tab.Stage == ComparisonSlotStage.Completed &&
            tab.Session is { IsCleanCompletion: true } &&
            !string.IsNullOrWhiteSpace(_translation);
        SetResultActionsEnabled(isClean);
        ResultCopyBtn.IsEnabled = HasCopyableComparisonText(tab);

        var source = _translationSource ?? SourceInputBox.Text.Trim();
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (!_closing && _vocabulary is not null)
            {
                UpdateStarIcon(_vocabulary.IsStarred(source, SourceLanguage, TargetLanguage));
            }
        });
        RefreshSummaryCapability();
    }

    private string GetComparisonResultForAction(ComparisonTabState tab) =>
        _webUiEditedTranslations.TryGetValue(tab.Index, out var edited) ? edited : GetComparisonTabText(tab);

    private async Task CopyComparisonCardAsync(ComparisonTabState tab)
    {
        var text = GetComparisonResultForAction(tab);
        if (!HasCopyableComparisonText(tab) || string.IsNullOrWhiteSpace(text))
        {
            return;
        }
        var clean = MarkdownPresenter.ToPlainText(text, preserveListStructure: true);
        if (await TrySetClipboardAsync(clean))
        {
            StatusText.Text = $"已复制 {tab.Route.DisplayName} 译文";
            if (tab.CopyCardButton.Content is Path icon)
            {
                icon.Data = (Geometry)FindResource("IconCheck");
                icon.SetResourceReference(Shape.FillProperty, "AccentBrush");
                await Task.Delay(1400);
                if (!_closing)
                {
                    icon.Data = (Geometry)FindResource("IconCopy");
                    icon.SetBinding(Shape.FillProperty, new System.Windows.Data.Binding("Foreground")
                    {
                        RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Button), 1),
                    });
                }
            }
        }
        else
        {
            StatusText.Text = "复制失败，剪贴板被占用";
        }
    }

    private void SpeakComparisonCard(ComparisonTabState tab)
    {
        if (TtsService.IsSpeaking)
        {
            TtsService.Stop();
            return;
        }
        var text = GetComparisonResultForAction(tab);
        if (tab.Stage != ComparisonSlotStage.Completed)
        {
            return;
        }
        if (string.IsNullOrWhiteSpace(text))
        {
            if (IsCleanBaseComparisonDone(tab))
            {
                StatusText.Text = $"{tab.Route.DisplayName} 译文为空，无法朗读";
                PostWebUiToast("译文为空，无法朗读");
            }
            return;
        }
        SpeakOrStop(MarkdownPresenter.ToPlainText(text), TargetLanguage);
    }

    private async Task WriteBackComparisonCardAsync(ComparisonTabState tab)
    {
        var text = GetComparisonResultForAction(tab);
        if (tab.Stage != ComparisonSlotStage.Completed || string.IsNullOrWhiteSpace(text))
        {
            return;
        }
        await WriteBackTranslationAsync(text, tab.Route.DisplayName);
    }

    private IReadOnlyList<ComparisonSlotTransferItem> BuildComparisonTransferItems() =>
        _comparisonTabs.Select(tab => new ComparisonSlotTransferItem(
            Reference: tab.Route.Reference,
            EngineName: tab.Route.DisplayName,
            ShortDetail: string.IsNullOrWhiteSpace(tab.Route.ShortDetail) ? null : tab.Route.ShortDetail,
            Text: GetComparisonResultForAction(tab),
            Stage: tab.Stage,
            ElapsedMs: tab.Session?.Timing.TotalElapsedMs is > 0 ? tab.Session.Timing.TotalElapsedMs : null,
            Explanation: string.IsNullOrWhiteSpace(tab.Session?.Explanation) ? null : tab.Session.Explanation,
            ErrorMessage: GetComparisonCardErrorDetail(tab)))
        .ToList();

    private void ComparisonEngineTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressTabSelectionChanged || !_comparisonActive)
        {
            return;
        }
        var idx = ComparisonEngineTabs.SelectedIndex;
        if (idx < 0 || idx >= _comparisonTabs.Count || idx == _selectedComparisonIndex)
        {
            return;
        }

        // Note: switching selected comparison card does NOT collapse or cancel [要点] drawer!
        SelectComparisonCard(idx, syncTab: false);
    }

    private Task RetrySelectedComparisonTabAsync() =>
        TriggerOrRetryComparisonSlotAsync(_selectedComparisonIndex, keepFocusOnCard: false);

    private async Task TriggerOrRetryComparisonSlotAsync(int slotIndex, bool keepFocusOnCard = false)
    {
        if (!_comparisonActive || slotIndex < 0 || slotIndex >= _comparisonTabs.Count)
        {
            return;
        }
        var tab = _comparisonTabs[slotIndex];
        SelectComparisonCard(slotIndex, syncTab: true);

        var source = !string.IsNullOrWhiteSpace(_comparisonSource)
            ? _comparisonSource
            : SourceInputBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(source))
        {
            StatusText.Text = "请先输入要翻译的内容。";
            return;
        }

        var prevRetry = tab.RetryCts;
        tab.RetryCts = null;
        if (prevRetry is not null)
        {
            try { prevRetry.Cancel(); }
            catch (ObjectDisposedException) { }
            prevRetry.Dispose();
        }

        CollapseComparisonCardSummary(tab, cancelRunning: true);

        if (_comparisonBatchCts is null || _comparisonBatchCts.IsCancellationRequested)
        {
            _comparisonBatchCts?.Dispose();
            _comparisonBatchCts = new CancellationTokenSource();
        }

        var linked = CancellationTokenSource.CreateLinkedTokenSource(_comparisonBatchCts.Token);
        tab.RetryCts = linked;

        var attemptId = Interlocked.Increment(ref _comparisonAttemptCounter);
        _webUiEditedTranslations.Remove(slotIndex);
        if (_copiedComparisonCardIndex == slotIndex)
        {
            _copiedComparisonCardIndex = null;
        }
        tab.ActiveAttemptId = attemptId;
        tab.Session = null;
        tab.StreamedText = string.Empty;
        tab.LastStreamRenderTicks = 0;
        tab.WasAutoCopied = false;
        tab.FocusFollowPending = keepFocusOnCard;

        // Re-resolve this single member against current settings while keeping
        // its card slot, disambiguated label, and forcing AutoExpand=true for on-demand run.
        var singleRef = tab.Route.Reference with { AutoExpand = true };
        var fresh = _coordinator.ResolveComparisonRoutes(new ComparisonSettings(true, [singleRef]))
            .FirstOrDefault();
        if (fresh is not null)
        {
            tab.Route = fresh with
            {
                Index = tab.Index,
                DisplayName = tab.Route.DisplayName,
                Reference = tab.Route.Reference,
            };
        }
        tab.CanSummarize = CanTabSummarize(tab.Route);

        tab.Stage = tab.Route.BlockError is not null
            ? ComparisonSlotStage.Blocked
            : ComparisonSlotStage.Waiting;
        tab.IsExpanded = tab.Route.BlockError is null;
        RenderCardStreaming(tab);
        UpdateCardVisuals(tab);
        UpdateComparisonFooterStatus();
        SyncSelectedComparisonToolbarState();

        if (keepFocusOnCard && tab.HeaderToggleButton.IsVisible)
        {
            tab.HeaderToggleButton.Focus();
        }

        var epoch = _gate.CurrentEpoch;
        var progress = new Progress<ComparisonSlotUpdate>(update => ApplyComparisonUpdate(update));
        try
        {
            var session = await _coordinator.RetryComparisonRouteAsync(
                tab.Route,
                source,
                _comparisonSourceLang,
                _comparisonTargetLang,
                _comparisonInputSource,
                epoch: epoch,
                attemptId: attemptId,
                progress: progress,
                cancellationToken: linked.Token,
                transcription: _comparisonTranscription,
                ocrElapsedMs: _comparisonOcrElapsedMs,
                commitHistoryIfEligible: !_comparisonBatchHistoryCommitted);
            if (!_closing && !_comparisonBatchHistoryCommitted && session.HistoryCommitted)
            {
                _comparisonBatchHistoryCommitted = true;
            }
        }
        finally
        {
            if (ReferenceEquals(tab.RetryCts, linked))
            {
                tab.RetryCts = null;
            }
            linked.Dispose();
        }
    }

    private async Task ToggleSelectedComparisonSummaryAsync()
    {
        if (!_comparisonActive)
        {
            return;
        }
        var tab = SelectedComparisonTab is { CanSummarize: true, Stage: ComparisonSlotStage.Completed }
            ? SelectedComparisonTab
            : _comparisonTabs.FirstOrDefault(t => t.CanSummarize && t.Stage == ComparisonSlotStage.Completed)
                ?? SelectedComparisonTab
                ?? _comparisonTabs.FirstOrDefault(t => t.CanSummarize);
        if (tab is null)
        {
            StatusText.Text = "当前路线不支持整理要点";
            return;
        }
        await ToggleComparisonCardSummaryAsync(tab);
    }

    private async Task ToggleComparisonCardSummaryAsync(ComparisonTabState tab)
    {
        if (!_comparisonActive)
        {
            return;
        }
        SelectComparisonCard(tab.Index, syncTab: true);

        if (tab.IsSummaryExpanded)
        {
            CollapseComparisonCardSummary(tab, cancelRunning: tab.SummaryCoordinator.IsRunning);
            return;
        }

        if (!tab.CanSummarize || tab.Route.Profile is not { } profile)
        {
            StatusText.Text = "当前引擎不支持整理要点";
            return;
        }

        var source = !string.IsNullOrWhiteSpace(_comparisonSource)
            ? _comparisonSource
            : SourceInputBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(source))
        {
            StatusText.Text = ReadingRequestCopy.NeedSource;
            return;
        }

        var capability = RouteCapabilityService.EvaluateByProfileId(profile.Id);
        if (capability.State is RouteCapabilityState.Unsupported or RouteCapabilityState.NeedsConfiguration)
        {
            StatusText.Text = capability.Reason;
            return;
        }

        var attemptId = tab.ActiveAttemptId;
        var sourceLang = _comparisonSourceLang;
        var targetLang = _comparisonTargetLang;
        var profileId = profile.Id;

        tab.IsExpanded = true;
        tab.IsSummaryExpanded = true;
        tab.SummaryStreamText = string.Empty;
        tab.IsSummaryComplete = false;
        tab.BodySummaryStreamBox.Text = string.Empty;
        tab.BodySummaryRichBox.Document.Blocks.Clear();
        UpdateCardVisuals(tab);

        if (tab.SummaryCoordinator.TryGetRunningSummary(source, sourceLang, targetLang, out var runningText, profileId))
        {
            PaintComparisonCardSummaryStream(tab, runningText, running: true);
            return;
        }

        var gen = ++tab.SummaryViewGeneration;
        var started = false;
        PaintComparisonCardSummaryStream(tab, string.Empty, running: true);

        await tab.SummaryCoordinator.ExecuteSummaryAsync(
            _coordinator,
            _reading,
            source,
            sourceLang,
            targetLang,
            isHoldingSummary: () => !_closing && _comparisonActive && tab.ActiveAttemptId == attemptId && tab.SummaryViewGeneration == gen && tab.IsSummaryExpanded,
            getCurrentSource: () => !string.IsNullOrWhiteSpace(_comparisonSource) ? _comparisonSource : SourceInputBox.Text,
            getCurrentTargetLanguage: () => _comparisonTargetLang,
            onStarting: () => started = true,
            onSuccess: outcome =>
            {
                if (_closing || !_comparisonActive || tab.ActiveAttemptId != attemptId ||
                    tab.SummaryViewGeneration != gen ||
                    !IsComparisonSummaryIdentityCurrent(outcome.Identity, profileId))
                {
                    return;
                }
                tab.SummaryStreamText = outcome.SummaryText;
                tab.IsSummaryComplete = true;
                if (!tab.IsSummaryExpanded)
                {
                    return;
                }
                PaintComparisonCardSummary(tab, outcome.SummaryText);
                tab.BodySummaryMetaText.Text = started
                    ? ReadingRequestCopy.Finished(outcome.ElapsedMs)
                    : ReadingRequestCopy.Cached;
                tab.BodySummaryMetaText.ToolTip = $"引擎：{outcome.EngineLabel}\n模型：{outcome.Identity.ModelName}";
            },
            onError: error =>
            {
                if (_closing || !_comparisonActive || tab.ActiveAttemptId != attemptId || tab.SummaryViewGeneration != gen)
                {
                    return;
                }
                if (tab.SummaryCoordinator.TryGetRunningSummary(source, sourceLang, targetLang, out var partial, profileId))
                {
                    tab.SummaryStreamText = partial;
                }
                else if (!string.IsNullOrWhiteSpace(error.PartialText))
                {
                    tab.SummaryStreamText = error.PartialText;
                }
                tab.IsSummaryComplete = false;
                if (!tab.IsSummaryExpanded)
                {
                    return;
                }
                if (!string.IsNullOrWhiteSpace(tab.SummaryStreamText))
                {
                    PaintComparisonCardSummaryStream(tab, tab.SummaryStreamText, running: false);
                    tab.BodySummaryMetaText.Text = error.WasCancelled ? "要点已取消 · 内容不完整" : "要点未完整结束";
                    tab.BodySummaryMetaText.ToolTip = error.Message;
                }
                else
                {
                    CollapseComparisonCardSummary(tab, cancelRunning: false);
                    StatusText.Text = error.WasCancelled ? "要点已取消" : $"要点未完成：{error.Message}";
                }
            },
            onDelta: text =>
            {
                if (_closing || !_comparisonActive || tab.ActiveAttemptId != attemptId ||
                    tab.SummaryViewGeneration != gen || !tab.IsSummaryExpanded)
                {
                    return;
                }
                PaintComparisonCardSummaryStream(tab, text, running: true);
            },
            explicitProfileId: profileId);
    }

    private bool IsComparisonSummaryIdentityCurrent(SummaryRequestIdentity identity, string profileId)
    {
        var currentSource = !string.IsNullOrWhiteSpace(_comparisonSource)
            ? _comparisonSource
            : SourceInputBox.Text.Trim();
        return string.Equals(identity.Source, currentSource.Trim(), StringComparison.Ordinal) &&
               string.Equals(identity.SourceLanguage, _comparisonSourceLang, StringComparison.OrdinalIgnoreCase) &&
               string.Equals(identity.TargetLanguage, _comparisonTargetLang, StringComparison.OrdinalIgnoreCase) &&
               identity.ConfigVersion == ProfileManager.Revision &&
               string.Equals(identity.EngineProfileId, profileId, StringComparison.Ordinal);
    }

    private void CollapseComparisonCardSummary(ComparisonTabState tab, bool cancelRunning)
    {
        if (cancelRunning)
        {
            tab.SummaryViewGeneration++;
            tab.SummaryCoordinator.Cancel();
        }
        tab.IsSummaryExpanded = false;
        tab.BodySummaryPanel.Visibility = Visibility.Collapsed;
        UpdateCardSummaryButtonVisual(tab);
        PushWebUiSnapshot();
    }

    private void PaintComparisonCardSummaryStream(ComparisonTabState tab, string text, bool running)
    {
        tab.SummaryStreamText = text;
        tab.IsSummaryComplete = false;
        tab.IsSummaryExpanded = true;
        tab.BodySummaryPanel.Visibility = Visibility.Visible;
        tab.BodySummaryRichBox.Visibility = Visibility.Collapsed;
        tab.BodySummaryStreamBox.Visibility = Visibility.Visible;
        if (text.StartsWith(tab.BodySummaryStreamBox.Text, StringComparison.Ordinal))
        {
            tab.BodySummaryStreamBox.AppendText(text[tab.BodySummaryStreamBox.Text.Length..]);
        }
        else
        {
            tab.BodySummaryStreamBox.Text = text;
        }
        tab.BodySummaryMetaText.Text = running ? ReadingRequestCopy.Preparing : "内容不完整";
        tab.BodySummaryMetaText.ToolTip = null;
        tab.BodySummaryCopyButton.IsEnabled = !string.IsNullOrWhiteSpace(text);
        tab.BodySummarySpeakButton.IsEnabled = false;
        UpdateCardSummaryButtonVisual(tab);
        PushWebUiSnapshot();
    }

    private void PaintComparisonCardSummary(ComparisonTabState tab, string text)
    {
        tab.SummaryStreamText = text;
        tab.IsSummaryComplete = true;
        tab.IsSummaryExpanded = true;
        tab.BodySummaryPanel.Visibility = Visibility.Visible;
        tab.BodySummaryStreamBox.Text = text;
        RenderCardSummaryMarkdown(tab, text);
        tab.BodySummaryCopyButton.IsEnabled = !string.IsNullOrWhiteSpace(text);
        tab.BodySummarySpeakButton.IsEnabled = !string.IsNullOrWhiteSpace(text);
        UpdateCardSummaryButtonVisual(tab);
        PushWebUiSnapshot();
    }

    private void RenderCardSummaryMarkdown(ComparisonTabState tab, string markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            tab.BodySummaryRichBox.Visibility = Visibility.Collapsed;
            tab.BodySummaryStreamBox.Visibility = Visibility.Visible;
            return;
        }
        try
        {
            MarkdownPresenter.RenderToFlowDocument(
                tab.BodySummaryRichBox.Document,
                markdown,
                Application.Current?.Resources ?? Resources);
            tab.BodySummaryRichBox.Visibility = Visibility.Visible;
            tab.BodySummaryStreamBox.Visibility = Visibility.Collapsed;
        }
        catch
        {
            tab.BodySummaryRichBox.Visibility = Visibility.Collapsed;
            tab.BodySummaryStreamBox.Visibility = Visibility.Visible;
        }
    }

    private async Task CopyComparisonCardSummaryAsync(ComparisonTabState tab)
    {
        if (string.IsNullOrWhiteSpace(tab.SummaryStreamText))
        {
            return;
        }
        var clean = MarkdownPresenter.ToPlainText(tab.SummaryStreamText, preserveListStructure: true);
        if (await TrySetClipboardAsync(clean))
        {
            StatusText.Text = !tab.IsSummaryComplete && !tab.SummaryCoordinator.IsRunning
                ? "内容不完整 · 已复制要点"
                : $"已复制 {tab.Route.DisplayName} 要点";
            if (tab.BodySummaryCopyButton.Content is Path icon)
            {
                icon.Data = (Geometry)FindResource("IconCheck");
                icon.SetResourceReference(Shape.FillProperty, "AccentBrush");
                await Task.Delay(1400);
                if (!_closing)
                {
                    icon.Data = (Geometry)FindResource("IconCopy");
                    icon.SetBinding(Shape.FillProperty, new System.Windows.Data.Binding("Foreground")
                    {
                        RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Button), 1),
                    });
                }
            }
        }
        else
        {
            StatusText.Text = "复制失败，剪贴板被占用";
        }
    }

    private async void CompareQuickButton_Click(object sender, RoutedEventArgs e)
    {
        var adHoc = BuildAdHocComparisonSettings();
        if (adHoc is null)
        {
            StatusText.Text = "当前仅有一个可用引擎，请在「设置 → 引擎」启用或添加更多引擎";
            return;
        }

        _adHocComparisonSettings = adHoc;
        if (_screenshot is { Length: > 0 } screenshot && !_userEditedRecognizedSource)
        {
            _retry = (token, ep) => StartComparisonScreenshotAsync(screenshot, token, ep, null);
            await RunOperationAsync((token, ep) => StartComparisonScreenshotAsync(screenshot, token, ep, null));
            return;
        }

        var text = SourceInputBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(text))
        {
            StatusText.Text = "请先输入或划词选择要对比的内容";
            _adHocComparisonSettings = null;
            return;
        }

        _retry = (token, ep) => TranslateTextAsync(text, token, ep, forceRefresh: true);
        await RunOperationAsync((token, ep) => TranslateTextAsync(text, token, ep, forceRefresh: true));
    }

    private ComparisonSettings? BuildAdHocComparisonSettings()
    {
        var shell = _shellSettings();
        var configured = ComparisonSettings.NormalizeOrEmpty(shell.TranslationComparison);
        if ((configured.Engines?.Count ?? 0) >= ComparisonSettings.MinActiveEngines)
        {
            return (configured with { Enabled = true }).Normalize();
        }

        var config = ProfileManager.Load();
        var customApis = CustomTranslationApi.LoadAll();
        var list = new List<ComparisonEngineRef>(2);

        void TryAdd(ComparisonEngineRef candidate)
        {
            if (list.Count >= 2) return;
            if (list.Any(x => x.CanonicalKey == candidate.CanonicalKey)) return;
            if (!ProfileManager.IsComparisonRefAvailable(candidate, config, shell)) return;
            list.Add(candidate);
        }

        // 1. Current active engine first
        if (!config.PreferFreeEngine &&
            config.TryGetActiveProfile() is { } activeProfile &&
            activeProfile.SupportsText &&
            activeProfile.IsEnabled)
        {
            TryAdd(ComparisonEngineRef.ForProfile(activeProfile.Id));
        }
        else if (shell.FreeEngineProvider == FreeEngineProvider.Custom)
        {
            var activeCustom = CustomTranslationApi.LoadActive(shell.ActiveCustomTranslationApiId);
            if (activeCustom.IsEnabled && !string.IsNullOrWhiteSpace(activeCustom.Endpoint))
            {
                TryAdd(ComparisonEngineRef.ForCustomApi(activeCustom.Id));
            }
        }
        else if (ComparisonEngineRef.IsSupportedFreeProvider(shell.FreeEngineProvider))
        {
            TryAdd(ComparisonEngineRef.ForFreeProvider(shell.FreeEngineProvider));
        }
        else if (shell.FreeEngineProvider == FreeEngineProvider.Auto)
        {
            TryAdd(ComparisonEngineRef.ForFreeProvider(FreeEngineProvider.Bing));
        }

        // 2. First available backup route
        foreach (var profile in config.Profiles.Where(p => p.SupportsText && p.IsEnabled && ProfileManager.IsTextEngineExecutable(p)))
        {
            TryAdd(ComparisonEngineRef.ForProfile(profile.Id));
        }
        foreach (var custom in customApis.Where(c => c.IsEnabled && !string.IsNullOrWhiteSpace(c.Endpoint)))
        {
            TryAdd(ComparisonEngineRef.ForCustomApi(custom.Id));
        }
        FreeEngineProvider[] fallbackOrder =
        [
            FreeEngineProvider.Bing,

            FreeEngineProvider.Google,
            FreeEngineProvider.MyMemory,
            FreeEngineProvider.Yandex,
            FreeEngineProvider.Tencent,
            FreeEngineProvider.Volcengine,
        ];
        foreach (var provider in fallbackOrder)
        {
            TryAdd(ComparisonEngineRef.ForFreeProvider(provider));
        }

        return list.Count >= ComparisonSettings.MinActiveEngines
            ? new ComparisonSettings(true, list).Normalize()
            : null;
    }

    private void AppendComparisonMenuItems(ContextMenu menu)
    {
        var comparison = ComparisonSettings.NormalizeOrEmpty(_shellSettings().TranslationComparison);
        var count = comparison.Engines?.Count ?? 0;
        var canEnable = count >= ComparisonSettings.MinActiveEngines;

        menu.Items.Add(new Separator());

        var toggleHeader = new Grid();
        toggleHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toggleHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        toggleHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var check = new Path
        {
            Width = 10,
            Height = 10,
            Stretch = Stretch.Uniform,
            Data = (Geometry)FindResource("IconCheck"),
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = comparison.IsComparisonActive ? Visibility.Visible : Visibility.Hidden,
        };
        check.SetResourceReference(Shape.FillProperty, "AccentBrush");
        toggleHeader.Children.Add(check);

        var title = new TextBlock
        {
            Text = "多引擎对比",
            VerticalAlignment = VerticalAlignment.Center,
            FontWeight = comparison.IsComparisonActive ? FontWeights.SemiBold : FontWeights.Normal,
        };
        Grid.SetColumn(title, 1);
        toggleHeader.Children.Add(title);

        var hint = new TextBlock
        {
            Text = canEnable ? $"{count} 个引擎" : $"需 {ComparisonSettings.MinActiveEngines}–{ComparisonSettings.MaxEngines} 个引擎",
            FontSize = 11,
            Margin = new Thickness(12, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "TextTertiaryBrush");
        Grid.SetColumn(hint, 2);
        toggleHeader.Children.Add(hint);

        var toggleItem = new MenuItem
        {
            Header = toggleHeader,
            ToolTip = canEnable
                ? "开启/关闭多引擎同时翻译与纵向卡片对比（下次划词、截图或翻译生效）"
                : $"需在「设置 → 服务 → 多引擎对比」选择 {ComparisonSettings.MinActiveEngines}–{ComparisonSettings.MaxEngines} 个引擎后开启",
        };
        AutomationProperties.SetName(toggleItem, "多引擎对比开关");
        toggleItem.Click += (_, _) => ToggleComparisonModeFromMenu();
        menu.Items.Add(toggleItem);

        var manageItem = new MenuItem
        {
            Header = BuildComparisonManageHeader(),
        };
        AutomationProperties.SetName(manageItem, "管理对比引擎");
        manageItem.Click += (_, _) => _openSettings?.Invoke("Comparison");
        menu.Items.Add(manageItem);
    }

    private UIElement BuildComparisonManageHeader()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var icon = new Path
        {
            Width = 12,
            Height = 12,
            Stretch = Stretch.Uniform,
            Data = (Geometry)FindResource("IconLayout"),
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        icon.SetResourceReference(Shape.FillProperty, "TextSecondaryBrush");
        row.Children.Add(icon);
        row.Children.Add(new TextBlock { Text = "管理对比引擎", VerticalAlignment = VerticalAlignment.Center });
        return row;
    }

    private void ToggleComparisonModeFromMenu()
    {
        var current = ComparisonSettings.NormalizeOrEmpty(_shellSettings().TranslationComparison);
        if (current.IsComparisonActive)
        {
            _adHocComparisonSettings = null;
            ShellSettingsStore.Update(s => s with
            {
                TranslationComparison = current with { Enabled = false },
            });
            CancelOperation();
            CancelComparisonWork(collapseTabs: true);
            RefreshStyleSelector();
            RefreshSummaryCapability();
            StatusText.Text = "已关闭多引擎对比";
            PostWebUiToast(StatusText.Text);
            PushWebUiSnapshot();
            return;
        }

        var count = current.Engines?.Count ?? 0;
        if (count < ComparisonSettings.MinActiveEngines)
        {
            StatusText.Text = $"请先在设置中选择 {ComparisonSettings.MinActiveEngines}–{ComparisonSettings.MaxEngines} 个对比引擎";
            PostWebUiToast(StatusText.Text);
            _openSettings?.Invoke("Comparison");
            return;
        }

        _adHocComparisonSettings = null;
        ShellSettingsStore.Update(s => s with
        {
            TranslationComparison = (current with { Enabled = true }).Normalize(),
        });
        RefreshStyleSelector();
        RefreshSummaryCapability();
        StatusText.Text = $"已开启多引擎对比（{count} 个引擎，下次翻译生效）";
        PostWebUiToast(StatusText.Text);
        PushWebUiSnapshot();
    }
}
