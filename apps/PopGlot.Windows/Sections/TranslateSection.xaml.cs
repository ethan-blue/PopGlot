using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using PopGlot.Windows.Services;
using PopGlot.Windows.Services.AiConnections;
using Path = System.Windows.Shapes.Path;

namespace PopGlot.Windows.Sections;

internal enum TranslateUiPhase
{
    Idle,
    Preparing,
    Streaming,
    Finalizing,
    Completed,
    Partial,
    Failed,
    Cancelled,
}

internal sealed record TranslateUiState(
    long Epoch = 0,
    TranslateUiPhase Phase = TranslateUiPhase.Idle,
    string StreamText = "",
    string FinalText = "",
    string StatusText = "",
    string BadgeText = "",
    string ExplanationText = "",
    IReadOnlyList<string>? ProtectedTerms = null,
    bool IsStreamLayerVisible = false,
    bool IsFinalLayerVisible = true,
    bool IsStreamIndicatorVisible = false,
    bool IsProgressVisible = false,
    bool AreResultActionsEnabled = false,
    bool IsTranslateButtonEnabled = true,
    bool IsExplanationVisible = false,
    bool IsPartialIncomplete = false,
    bool IsWarningTone = false)
{
    public static TranslateUiState Initial => new(
        Epoch: 0,
        Phase: TranslateUiPhase.Idle,
        StreamText: string.Empty,
        FinalText: string.Empty,
        StatusText: string.Empty,
        BadgeText: "",
        ExplanationText: string.Empty,
        ProtectedTerms: [],
        IsStreamLayerVisible: false,
        IsFinalLayerVisible: true,
        IsStreamIndicatorVisible: false,
        IsProgressVisible: false,
        AreResultActionsEnabled: false,
        IsTranslateButtonEnabled: true,
        IsExplanationVisible: false,
        IsPartialIncomplete: false,
        IsWarningTone: false);
}

internal static class TranslateSectionReducer
{
    public static TranslateUiState StartTranslation(TranslateUiState current, long epoch)
    {
        return current with
        {
            Epoch = epoch,
            Phase = TranslateUiPhase.Preparing,
            StreamText = string.Empty,
            FinalText = string.Empty,
            StatusText = "连接中",
            BadgeText = "",
            ExplanationText = string.Empty,
            ProtectedTerms = [],
            IsStreamLayerVisible = false,
            IsFinalLayerVisible = true,
            IsStreamIndicatorVisible = false,
            IsProgressVisible = true,
            AreResultActionsEnabled = false,
            IsTranslateButtonEnabled = false,
            IsExplanationVisible = false,
            IsPartialIncomplete = false,
            IsWarningTone = false,
        };
    }

    public static TranslateUiState ApplyStage(TranslateUiState current, TranslationSessionStage stage, long epoch)
    {
        if (current.Epoch != epoch) return current;

        return stage switch
        {
            TranslationSessionStage.Routing or TranslationSessionStage.Translating =>
                current.Phase == TranslateUiPhase.Preparing
                    ? current with { StatusText = "连接中", BadgeText = "" }
                    : current,
            TranslationSessionStage.Streaming =>
                current with
                {
                    Phase = TranslateUiPhase.Streaming,
                    StatusText = "正在生成…",
                    BadgeText = "",
                    IsStreamIndicatorVisible = true,
                    AreResultActionsEnabled = false,
                },
            TranslationSessionStage.Finalizing =>
                current with
                {
                    Phase = TranslateUiPhase.Finalizing,
                    StatusText = "正在整理",
                    BadgeText = "",
                    IsStreamIndicatorVisible = true,
                    AreResultActionsEnabled = false,
                },
            _ => current,
        };
    }

    public static TranslateUiState ApplyStreamUpdate(TranslateUiState current, TranslationStreamUpdate update, long epoch)
    {
        if (current.Epoch != epoch || update.Epoch != epoch) return current;

        if (update.Kind == TranslationStreamUpdateKind.Reset)
        {
            return current with
            {
                StreamText = string.Empty,
                Phase = TranslateUiPhase.Preparing,
                IsStreamLayerVisible = false,
                IsStreamIndicatorVisible = false,
                StatusText = "连接中",
                BadgeText = "",
                AreResultActionsEnabled = false,
            };
        }

        if (update.Kind == TranslationStreamUpdateKind.Delta)
        {
            return current with
            {
                Phase = TranslateUiPhase.Streaming,
                StreamText = update.AccumulatedText,
                IsStreamLayerVisible = true,
                IsFinalLayerVisible = false,
                IsStreamIndicatorVisible = true,
                StatusText = "正在生成…",
                BadgeText = "",
                AreResultActionsEnabled = false,
            };
        }

        return current;
    }

    public static TranslateUiState ApplyCompletion(TranslateUiState current, TranslationSession session, long epoch)
    {
        if (current.Epoch != epoch) return current;

        var notes = new List<string>();
        if (!string.IsNullOrWhiteSpace(session.Explanation))
        {
            notes.Add(session.Explanation.Trim());
        }
        notes.AddRange(session.Warnings);
        var explanation = string.Join("\n", notes);

        if (session.Stage == TranslationSessionStage.Completed)
        {
            return current with
            {
                Phase = TranslateUiPhase.Completed,
                FinalText = session.TranslatedText,
                IsStreamLayerVisible = false,
                IsFinalLayerVisible = true,
                IsStreamIndicatorVisible = false,
                IsProgressVisible = false,
                IsTranslateButtonEnabled = true,
                AreResultActionsEnabled = true,
                BadgeText = session.PipelineLabel ?? "完成",
                StatusText = TranslationElapsedText.ForTiming(session.Timing),
                ExplanationText = explanation,
                ProtectedTerms = session.ProtectedTerms,
                IsExplanationVisible = notes.Count > 0,
                IsPartialIncomplete = false,
                IsWarningTone = false,
            };
        }

        if (session.Stage == TranslationSessionStage.Partial)
        {
            var text = !string.IsNullOrEmpty(session.TranslatedText) ? session.TranslatedText : current.StreamText;
            var partialPresentation = TranslationStatusText.Resolve(
                session.Stage, !string.IsNullOrWhiteSpace(text), session.Error?.Message, session.Warnings);
            var partialExplanation = AppendGuidance(explanation, partialPresentation.RetryGuidance);
            return current with
            {
                Phase = TranslateUiPhase.Partial,
                FinalText = text,
                IsStreamLayerVisible = false,
                IsFinalLayerVisible = true,
                IsStreamIndicatorVisible = false,
                IsProgressVisible = false,
                IsTranslateButtonEnabled = true,
                AreResultActionsEnabled = false,
                BadgeText = partialPresentation.BadgeText,
                StatusText = partialPresentation.StatusText,
                ExplanationText = partialExplanation,
                ProtectedTerms = session.ProtectedTerms,
                IsExplanationVisible = !string.IsNullOrWhiteSpace(partialExplanation),
                IsPartialIncomplete = true,
                IsWarningTone = partialPresentation.IsWarningTone,
            };
        }

        if (session.Stage == TranslationSessionStage.Cancelled)
        {
            var hasPartial = !string.IsNullOrWhiteSpace(current.StreamText);
            return current with
            {
                Phase = hasPartial ? TranslateUiPhase.Partial : TranslateUiPhase.Cancelled,
                FinalText = hasPartial ? current.StreamText : string.Empty,
                IsStreamLayerVisible = false,
                IsFinalLayerVisible = true,
                IsStreamIndicatorVisible = false,
                IsProgressVisible = false,
                IsTranslateButtonEnabled = true,
                AreResultActionsEnabled = false,
                BadgeText = hasPartial ? TranslationStatusText.Resolve(
                    session.Stage, hasPartial, session.Error?.Message, session.Warnings).BadgeText : "已取消",
                StatusText = hasPartial ? "内容不完整 · 已取消" : "已取消。",
                ExplanationText = string.Empty,
                IsExplanationVisible = false,
                IsPartialIncomplete = hasPartial,
                IsWarningTone = hasPartial,
            };
        }

        // Failed / Error
        var message = session.Error?.Message ?? "翻译未完成";
        var suggestion = session.Error?.ActionableSuggestion;
        var failExplanation = string.IsNullOrWhiteSpace(suggestion) ? message : $"{message}\n{suggestion}";
        var hasPartialFail = !string.IsNullOrWhiteSpace(current.StreamText);

        var presentation = TranslationStatusText.Resolve(
            session.Stage, hasPartialFail, message, session.Warnings);
        failExplanation = AppendGuidance(failExplanation, presentation.RetryGuidance);
        return current with
        {
            Phase = hasPartialFail ? TranslateUiPhase.Partial : TranslateUiPhase.Failed,
            FinalText = hasPartialFail ? current.StreamText : TranslationPanelWindow.FriendlyError(
                message, session.Error?.Kind ?? TranslationErrorKind.Unknown),
            IsStreamLayerVisible = false,
            IsFinalLayerVisible = true,
            IsStreamIndicatorVisible = false,
            IsProgressVisible = false,
            IsTranslateButtonEnabled = true,
            AreResultActionsEnabled = false,
            BadgeText = hasPartialFail ? presentation.BadgeText : "未完成",
            StatusText = session.Error?.Kind == TranslationErrorKind.SameLanguagePair
                ? message : hasPartialFail ? presentation.StatusText : "翻译失败",
            ExplanationText = failExplanation,
            IsExplanationVisible = true,
            IsPartialIncomplete = hasPartialFail,
            IsWarningTone = hasPartialFail && presentation.IsWarningTone,
        };
    }

    public static TranslateUiState ApplyError(TranslateUiState current, Exception exception, long epoch)
    {
        if (current.Epoch != epoch) return current;

        if (exception is OperationCanceledException)
        {
            var hasPartial = !string.IsNullOrWhiteSpace(current.StreamText);
            return current with
            {
                Phase = hasPartial ? TranslateUiPhase.Partial : TranslateUiPhase.Cancelled,
                FinalText = hasPartial ? current.StreamText : string.Empty,
                IsStreamLayerVisible = false,
                IsFinalLayerVisible = true,
                IsStreamIndicatorVisible = false,
                IsProgressVisible = false,
                IsTranslateButtonEnabled = true,
                AreResultActionsEnabled = false,
                BadgeText = hasPartial ? TranslationStatusText.Resolve(
                    TranslationSessionStage.Cancelled, hasPartial, null, warnings: null).BadgeText : "已取消",
                StatusText = hasPartial ? "内容不完整 · 已取消" : "已取消。",
                ExplanationText = string.Empty,
                IsExplanationVisible = false,
                IsPartialIncomplete = hasPartial,
                IsWarningTone = hasPartial,
            };
        }

        var hasPartialErr = !string.IsNullOrWhiteSpace(current.StreamText);
        var presentation = TranslationStatusText.Resolve(
            TranslationSessionStage.Failed, hasPartialErr, exception.Message, warnings: null);
        var errorExplanation = AppendGuidance(exception.Message, presentation.RetryGuidance);
        return current with
        {
            Phase = hasPartialErr ? TranslateUiPhase.Partial : TranslateUiPhase.Failed,
            FinalText = hasPartialErr ? current.StreamText : TranslationPanelWindow.FriendlyError(exception.Message),
            IsStreamLayerVisible = false,
            IsFinalLayerVisible = true,
            IsStreamIndicatorVisible = false,
            IsProgressVisible = false,
            IsTranslateButtonEnabled = true,
            AreResultActionsEnabled = false,
            BadgeText = hasPartialErr ? presentation.BadgeText : "未完成",
            StatusText = hasPartialErr ? presentation.StatusText : "翻译失败",
            ExplanationText = errorExplanation,
            IsExplanationVisible = true,
            IsPartialIncomplete = hasPartialErr,
            IsWarningTone = hasPartialErr && presentation.IsWarningTone,
        };
    }
    private static string AppendGuidance(string text, string? guidance)
    {
        if (string.IsNullOrWhiteSpace(guidance) || text.Contains(guidance, StringComparison.Ordinal)) return text;
        return string.IsNullOrWhiteSpace(text) ? guidance : $"{text}\n{guidance}";
    }

}

public partial class TranslateSection : System.Windows.Controls.UserControl
{
    private TranslationCoordinator? _coordinator;
    private VocabularyStore? _vocabulary;
    private CancellationTokenSource? _translateOperation;
    private readonly SummaryLifecycleCoordinator _summaryLifecycle = new();
    private long _currentEpoch;
    private TranslateUiState _currentState = TranslateUiState.Initial;
    private readonly ReadingModeState _reading = new();
    private readonly TranslationRoundTripCache _roundTripCache = new();
    private bool _holdingSummary;
    private long _summaryViewGeneration;
    private string _summaryStreamText = string.Empty;
    private bool _summaryComplete;
    // 免费引擎预提示：待决期间压过「连接中」等准备态，真实进展出现即让位。
    private string? _pendingStyleNotice;
    private bool _languageChangeSuspended = true;
    private bool _isUnloaded;
    private int _languageSavesPending;
    private bool _suppressSourceChange;
    private bool _readingComfortable;
    private bool _sentenceAlignActive;
    private bool _comparisonSourceExpanded;
    private bool _comparisonSourceDirty;
    // 恢复暂存按钮的启用态跟随内存会话仓：仓的变化也可能来自浮窗/托盘，
    // 轻量轮询（纯内存计数）保证按钮状态在变化后最迟 2 秒内跟上。
    private readonly System.Windows.Threading.DispatcherTimer _sessionStorePollTimer;

    public static readonly DependencyProperty ComparisonColumnsProperty =
        DependencyProperty.Register(
            nameof(ComparisonColumns),
            typeof(int),
            typeof(TranslateSection),
            new PropertyMetadata(2));

    public int ComparisonColumns
    {
        get => (int)GetValue(ComparisonColumnsProperty);
        set => SetValue(ComparisonColumnsProperty, value);
    }

    public TranslateSection()
    {
        InitializeComponent();
        InterfaceKeys.RefreshHints(this);
        // T9.26：详情块默认绑定引擎徽标 ToolTip（引擎/风格），错误时再覆盖。
        SetSummaryStatusDetail(null);
        Ui.AttachCompositionTracker(TranslateInput);
        TranslateSourceLang.ItemsSource = LanguageCatalog.Sources;
        TranslateTargetLang.ItemsSource = LanguageCatalog.Targets;
        _sessionStorePollTimer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(2),
        };
        _sessionStorePollTimer.Tick += (_, _) => RefreshRestoreSessionAffordance();

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        // 主窗口关闭到托盘走的是 Hide()（MainWindow.OnClosing 里
        // e.Cancel = true），WPF 不会为它触发 Unloaded，所以只靠
        // Loaded/Unloaded 启停会让这个 2 秒表在托盘态一直空转。可见性
        // 是唯一的可靠开关：隐藏即停，重新显示再由这里启动。
        IsVisibleChanged += (_, _) => SyncSessionStorePollTimer();
        // 顶部工具栏的快捷键提示与左侧标题、右侧按钮组共享一行：窄态下
        // 三者拥挤，提示会被压成极小的低对比碎片。这里按工作台实际宽度
        // 自行收起提示；按键说明始终保留在输入框的 HelpText 上，读屏与
        // 悬停路径不受可见性影响。
        SizeChanged += (_, _) => UpdateShortcutHintVisibility();

        // Start from the persisted language pair; both this workbench and the
        // floating panel keep the pair in sync through core settings.
        try
        {
            var stored = CoreBridge.GetSettings();
            TranslateSourceLang.SelectedItem = LanguageCatalog.ResolveSource(stored.SourceLanguage);
            TranslateTargetLang.SelectedItem = LanguageCatalog.ResolveTarget(stored.TargetLanguage);
        }
        catch (Exception)
        {
            // Headless/offline contexts still get usable defaults.
            TranslateSourceLang.SelectedIndex = 0;
            TranslateTargetLang.SelectedItem = LanguageCatalog.ResolveTarget("zh-CN");
        }
        _languageChangeSuspended = false;
        _lastKnownGlobalComparisonActive = ReadGlobalComparisonActive();
        _selectedRouteCount = _lastKnownGlobalComparisonActive
            ? Math.Clamp(ResolveWorkbenchComparisonRoutes().Count, ComparisonSettings.MinActiveEngines, ComparisonSettings.MaxEngines)
            : 1;
        SyncRouteSegmentButtons(_selectedRouteCount);
        ApplyState(_currentState);
        RefreshStyleSelector();
        RefreshSingleRouteEngineList();
        RefreshTranslateButtonKeyHint();
        UpdateSummaryCapabilityVisuals();
        UpdateComparisonToggleVisual();
        UpdateComparisonGridColumns();
        UpdateToolbarWrap();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _isUnloaded = false;
        TtsService.SpeakingStateChanged += OnTtsSpeakingStateChanged;
        CoreBridge.LanguagePairChanged += OnLanguagePairChanged;
        ThemeService.ThemeChanged -= OnThemeChanged;
        ThemeService.ThemeChanged += OnThemeChanged;
        if (_currentState.Phase is not (TranslateUiPhase.Completed or TranslateUiPhase.Partial))
            SyncLanguagePair();
        UpdateServiceAvailability();
        RefreshStarState();
        RefreshStyleSelector();
        RefreshSingleRouteEngineList();
        RefreshTranslateButtonKeyHint();
        UpdateSummaryCapabilityVisuals();
        RefreshRestoreSessionAffordance();
        SyncSessionStorePollTimer();
    }

    /// <summary>
    /// 轮询计时器只在工作台真正可见时运行。隐藏到托盘、窗口最小化或控件
    /// 被移出可视树时都应当停表——托盘态下没有任何 UI 需要它刷新。
    /// 启停是幂等的，Tick 订阅只在构造函数里挂一次，不会重复。
    /// </summary>
    private void SyncSessionStorePollTimer()
    {
        if (IsVisible)
        {
            _sessionStorePollTimer.Start();
        }
        else
        {
            _sessionStorePollTimer.Stop();
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _isUnloaded = true;
        TtsService.SpeakingStateChanged -= OnTtsSpeakingStateChanged;
        CoreBridge.LanguagePairChanged -= OnLanguagePairChanged;
        ThemeService.ThemeChanged -= OnThemeChanged;
        _sessionStorePollTimer.Stop();
        _translateOperation?.Cancel();
        _translateOperation?.Dispose();
        _translateOperation = null;
        CancelWorkbenchComparisonWork();
        _summaryLifecycle.Cancel();
    }

    internal void Initialize(TranslationCoordinator coordinator, VocabularyStore? vocabulary)
    {
        _coordinator = coordinator;
        _vocabulary = vocabulary;
        RefreshFreeEngineEntryVisibility();
        RefreshStyleSelector();
        UpdateSummaryCapabilityVisuals();
    }

    // ================= Public accessors for MainWindow =================

    internal ComboBox SourceLangCombo => TranslateSourceLang;
    internal ComboBox TargetLangCombo => TranslateTargetLang;
    internal TextBox InputBox => TranslateInput;
    internal TextBlock ShortcutHint => TranslateShortcutHint;
    internal TextBox ResultBox => TranslateResult;
    internal TextBox StreamResultBox => TranslateStreamResult;
    internal StackPanel EmptyStateGuide => TranslateEmptyState;
    internal Button StarButton => TranslateStarButton;
    internal Button FreeEngineEntryButton => EnableFreeEngineButton;
    internal Button OfflineUsageEntryButton => ViewOfflineUsageButton;
    internal Action<string?>? OpenSettings { get; set; }
    internal Action? OpenEngineSwitcher { get; set; }
    internal Action? RefreshHostEngineStatus { get; set; }


    /// <summary>
    /// Direct route for the 添加翻译引擎 call to action: opens settings,
    /// selects the engine page and enters the add-engine flow. Set by the
    /// shell (App); when unset the plain OpenSettings fallback applies.
    /// </summary>
    internal Action? OpenAddEngineFlow { get; set; }

    /// <summary>
    /// Direct route for the 查看离线用法 call to action: opens offline HelpWindow.
    /// </summary>
    internal Action? OpenOfflineUsageFlow { get; set; }
    internal System.Windows.Controls.Grid PaneGrid => TranslatePaneGrid;
    internal Border StreamIndicator => TranslateStreamIndicator;
    internal MarkdownText ExplanationText => TranslateExplanation;
    internal StackPanel ExplanationBox => TranslateExplanationBox;
    internal ScrollViewer ResultScroll => TranslateResultScroll;
    internal TranslateUiState CurrentState => _currentState;
    internal long CurrentEpoch => _currentEpoch;

    /// <summary>
    /// Compact mode adjusts secondary text and responsive constraints so
    /// hints remain readable in tight viewports instead of abruptly vanishing.
    /// Panes stay side by side in true desktop workstation fashion.
    /// </summary>
    internal void SetCompact(bool compact)
    {
        if (compact)
        {
            TranslateShortcutHint.Text = Services.InterfaceKeys.TranslateHintCompactText;
            TranslateShortcutHint.ToolTip = Services.InterfaceKeys.TranslateHintText;
            TranslateStatus.MaxWidth = 160;
            if (CompareToggleButton is not null) CompareToggleButton.Content = "对比";
        }
        else
        {
            TranslateShortcutHint.Text = Services.InterfaceKeys.TranslateHintText;
            TranslateShortcutHint.ToolTip = null;
            TranslateStatus.MaxWidth = 260;
            if (CompareToggleButton is not null) CompareToggleButton.Content = "多引擎对比";
        }
        UpdateShortcutHintVisibility();
        UpdateToolbarWrap();
        UpdateComparisonToggleVisual();
    }

    /// <summary>
    /// 工具栏单行能舒适容纳「标题 + 快捷键提示 + 三个按钮」的最小宽度：
    /// 低于该阈值时标题与按钮组挤占提示文字，收起提示（快捷键说明仍在
    /// 输入框 HelpText 与 SetCompact 设置的 ToolTip 里）。宽度的零值表示
    /// 尚未参与布局，保持可见默认，避免构造期误隐藏。
    /// </summary>
    internal const double ShortcutHintHideWidth = 620;

    private void UpdateShortcutHintVisibility()
    {
        UpdateToolbarWrap();
        if (ActualWidth <= 0)
        {
            return;
        }
        TranslateShortcutHint.Visibility = ActualWidth < ShortcutHintHideWidth
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private bool _stacked;
    private bool _wide;

    /// <summary>
    /// V2 §10: >= 960 DIP wide desktop mode.
    /// </summary>
    internal void SetWide(bool wide)
    {
        if (_wide == wide)
        {
            return;
        }
        _wide = wide;
        if (!_stacked)
        {
            ApplyColumnWidths();
        }
    }

    private void ApplyColumnWidths()
    {
        if (_stacked || TranslatePaneGrid.ColumnDefinitions.Count < 3)
        {
            return;
        }
        TranslatePaneGrid.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
        TranslatePaneGrid.ColumnDefinitions[1].Width = new GridLength(1);
        TranslatePaneGrid.ColumnDefinitions[2].Width = new GridLength(1, GridUnitType.Star);
    }

    /// <summary>
    /// Below 720 DIP of content width the panes stack vertically. Both editors
    /// share the available height and scroll internally; long input must never
    /// push the result and its actions outside the work surface.
    /// </summary>
    internal void SetStacked(bool stacked)
    {
        if (_stacked == stacked)
        {
            return;
        }
        _stacked = stacked;
        RebuildPaneGridLayout();
    }

    private void RebuildPaneGridLayout()
    {
        if (TranslatePaneGrid is null)
        {
            return;
        }

        var stacked = _stacked;
        var comparisonActive = _comparisonSlots.Count > 0;
        TranslatePaneGrid.RowDefinitions.Clear();
        TranslatePaneGrid.ColumnDefinitions.Clear();

        if (comparisonActive)
        {
            if (stacked)
            {
                TranslatePaneGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // SourceLangBar (collapsed)
                TranslatePaneGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // TargetLangBar (collapsed)
                TranslatePaneGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // ComparisonSourceBanner
                TranslatePaneGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // SourceEditorCell (collapsible)
                TranslatePaneGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // SourceFooterCell (collapsible)
                TranslatePaneGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // TargetEditorCell
                TranslatePaneGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // TargetFooterCell
                TranslatePaneGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                PlaceCell(SourceLangBarCell, 0, 0, 1);
                PlaceCell(TargetLangBarCell, 1, 0, 1);
                PlaceCell(ComparisonSourceBanner, 2, 0, 1);
                PlaceCell(SourceEditorCell, 3, 0, 1);
                PlaceCell(SourceFooterCell, 4, 0, 1);
                PlaceCell(TargetEditorCell, 5, 0, 1);
                PlaceCell(TargetFooterCell, 6, 0, 1);

                TranslateSwapButton.Visibility = Visibility.Collapsed;
                StackedSwapButton.Visibility = Visibility.Visible;
                StackedSwapButton.ToolTip = TranslateSwapButton.ToolTip;
            }
            else
            {
                TranslatePaneGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Lang bars (collapsed)
                TranslatePaneGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // ComparisonSourceBanner
                TranslatePaneGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // SourceEditorCell (collapsible)
                TranslatePaneGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // SourceFooterCell (collapsible)
                TranslatePaneGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // TargetEditorCell full width
                TranslatePaneGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // TargetFooterCell full width

                TranslatePaneGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                TranslatePaneGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1) });
                TranslatePaneGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                PlaceCell(SourceLangBarCell, 0, 0, 1);
                PlaceCell(AxisTopCell, 0, 1, 1);
                PlaceCell(TargetLangBarCell, 0, 2, 1);

                PlaceCell(ComparisonSourceBanner, 1, 0, 3);
                PlaceCell(SourceEditorCell, 2, 0, 3);
                PlaceCell(SourceFooterCell, 3, 0, 3);
                PlaceCell(TargetEditorCell, 4, 0, 3);
                PlaceCell(TargetFooterCell, 5, 0, 3);

                TranslateSwapButton.Visibility = Visibility.Visible;
                StackedSwapButton.Visibility = Visibility.Collapsed;
            }

            SourcePaneSurface.Visibility = Visibility.Collapsed;
            TargetPaneSurface.Visibility = Visibility.Collapsed;
            SourceLangBarCell.Visibility = Visibility.Collapsed;
            TargetLangBarCell.Visibility = Visibility.Collapsed;
            AxisTopCell.Visibility = Visibility.Collapsed;
            AxisFooterCell.Visibility = Visibility.Collapsed;
            AxisDividerLine.Visibility = Visibility.Collapsed;

            ComparisonSourceBanner.Visibility = Visibility.Visible;
            var sourceVis = _comparisonSourceExpanded ? Visibility.Visible : Visibility.Collapsed;
            SourceEditorCell.Visibility = sourceVis;
            SourceFooterCell.Visibility = sourceVis;
            SourceEditorCell.SetResourceReference(Border.BackgroundProperty, "SurfaceMutedBrush");
            SourceFooterCell.SetResourceReference(Border.BackgroundProperty, "SurfaceMutedBrush");
            SourceEditorCell.Padding = new Thickness(12, 0, 12, 4);
            SourceFooterCell.Padding = new Thickness(12, 0, 12, 6);
            SourceFooterCell.BorderThickness = new Thickness(0, 0, 0, 1);
            ComparisonInputFrame.SetResourceReference(Border.BackgroundProperty, "CanvasBrush");
            ComparisonInputFrame.SetResourceReference(Border.BorderBrushProperty, "BorderSubtleBrush");
            ComparisonInputFrame.BorderThickness = new Thickness(1);
            ComparisonInputFrame.CornerRadius = new CornerRadius(4);
            ComparisonInputFrame.Padding = new Thickness(5, 3, 5, 3);
            TargetEditorCell.Padding = new Thickness(0);
            TargetFooterCell.BorderThickness = new Thickness(0, 1, 0, 0);

            if (_comparisonSourceExpanded)
            {
                SourceEditorCell.MinHeight = 76;
                SourceEditorCell.MaxHeight = 180;
            }
            else
            {
                SourceEditorCell.ClearValue(FrameworkElement.MinHeightProperty);
                SourceEditorCell.ClearValue(FrameworkElement.MaxHeightProperty);
            }
            ApplyPaneCornerRadii(stacked);
            UpdateComparisonGridColumns();
            ApplyComparisonMatrixBorders();
            return;
        }

        SourcePaneSurface.Visibility = Visibility.Visible;
        TargetPaneSurface.Visibility = Visibility.Visible;
        SourceLangBarCell.Visibility = Visibility.Visible;
        TargetLangBarCell.Visibility = Visibility.Visible;
        ComparisonSourceBanner.Visibility = Visibility.Collapsed;
        SourceEditorCell.Visibility = Visibility.Visible;
        SourceFooterCell.Visibility = Visibility.Visible;
        SourceEditorCell.Background = Brushes.Transparent;
        SourceFooterCell.Background = Brushes.Transparent;
        SourceEditorCell.Padding = new Thickness(12, 4, 12, 6);
        SourceFooterCell.Padding = new Thickness(12, 2, 12, 8);
        SourceFooterCell.BorderThickness = new Thickness(0);
        ComparisonInputFrame.Background = Brushes.Transparent;
        ComparisonInputFrame.BorderThickness = new Thickness(0);
        ComparisonInputFrame.Padding = new Thickness(0);
        TargetEditorCell.Padding = new Thickness(12, 6, 12, 8);
        TargetFooterCell.BorderThickness = new Thickness(0);
        SourceEditorCell.ClearValue(FrameworkElement.MinHeightProperty);
        SourceEditorCell.ClearValue(FrameworkElement.MaxHeightProperty);

        if (stacked)
        {
            for (var row = 0; row < 6; row++)
            {
                var editorRow = row is 1 or 4;
                TranslatePaneGrid.RowDefinitions.Add(new RowDefinition
                {
                    Height = editorRow ? new GridLength(1, GridUnitType.Star) : GridLength.Auto,
                });
            }
            TranslatePaneGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            PlaceCell(SourcePaneSurface, 0, 0, 1);
            Grid.SetRowSpan(SourcePaneSurface, 3);
            PlaceCell(TargetPaneSurface, 3, 0, 1);
            Grid.SetRowSpan(TargetPaneSurface, 3);

            PlaceCell(SourceLangBarCell, 0, 0, 1);
            PlaceCell(SourceEditorCell, 1, 0, 1);
            PlaceCell(SourceFooterCell, 2, 0, 1);
            PlaceCell(TargetLangBarCell, 3, 0, 1);
            PlaceCell(TargetEditorCell, 4, 0, 1);
            PlaceCell(TargetFooterCell, 5, 0, 1);
            TargetLangBarCell.BorderThickness = new Thickness(0, 1, 0, 0);
            ApplyPaneCornerRadii(stacked: true);

            TranslateSwapButton.Visibility = Visibility.Collapsed;
            StackedSwapButton.Visibility = Visibility.Visible;
            StackedSwapButton.ToolTip = TranslateSwapButton.ToolTip;
            AxisTopCell.Visibility = Visibility.Collapsed;
            AxisFooterCell.Visibility = Visibility.Collapsed;
            AxisDividerLine.Visibility = Visibility.Collapsed;
            UpdateComparisonGridColumns();
            return;
        }

        TranslatePaneGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        TranslatePaneGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        TranslatePaneGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        TranslatePaneGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        TranslatePaneGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1) });
        TranslatePaneGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        PlaceCell(SourcePaneSurface, 0, 0, 1);
        Grid.SetRowSpan(SourcePaneSurface, 3);
        PlaceCell(TargetPaneSurface, 0, 2, 1);
        Grid.SetRowSpan(TargetPaneSurface, 3);

        PlaceCell(SourceLangBarCell, 0, 0, 1);
        PlaceCell(SourceEditorCell, 1, 0, 1);
        PlaceCell(SourceFooterCell, 2, 0, 1);
        PlaceCell(AxisTopCell, 0, 1, 1);
        // 竖线走正文区与页脚区，将左右两栏彻底分隔开。
        System.Windows.Controls.Grid.SetRowSpan(AxisDividerLine, 2);
        PlaceCell(AxisDividerLine, 1, 1, 1);
        PlaceCell(AxisFooterCell, 2, 1, 1);
        PlaceCell(TargetLangBarCell, 0, 2, 1);
        PlaceCell(TargetEditorCell, 1, 2, 1);
        PlaceCell(TargetFooterCell, 2, 2, 1);
        TargetLangBarCell.BorderThickness = new Thickness(0);
        ApplyPaneCornerRadii(stacked: false);

        TranslateSwapButton.Visibility = Visibility.Visible;
        StackedSwapButton.Visibility = Visibility.Collapsed;
        AxisTopCell.Visibility = Visibility.Visible;
        AxisFooterCell.Visibility = Visibility.Visible;
        AxisDividerLine.Visibility = Visibility.Visible;
        UpdateComparisonGridColumns();

        static void PlaceCell(System.Windows.UIElement element, int row, int column, int columnSpan)
        {
            System.Windows.Controls.Grid.SetRow(element, row);
            System.Windows.Controls.Grid.SetColumn(element, column);
            System.Windows.Controls.Grid.SetColumnSpan(element, columnSpan);
        }
    }

    /// <summary>
    /// 卡片外框是 1 DIP 描边 + CardRadius 的圆角，但 Border 不会裁切子层：
    /// 语言栏/页脚单元格自绘的方形背景会盖过外框圆弧。这里按当前布局把
    /// 实际落在卡片四角的单元格拉出对应的内层圆角（卡片半径 − 1 DIP 描边）。
    /// 横排只有最外侧角圆角，接缝保持直角；竖排只圆整组顶部/底部。
    /// </summary>
    private void ApplyPaneCornerRadii(bool stacked)
    {
        const double r = 5; // A prototype: 6 DIP frame radius minus its 1 DIP border.
        if (_comparisonSlots.Count > 0)
        {
            if (stacked)
            {
                SourceLangBarCell.CornerRadius = new CornerRadius(r, r, 0, 0);
                TargetLangBarCell.CornerRadius = new CornerRadius();
                SourceFooterCell.CornerRadius = new CornerRadius();
                TargetFooterCell.CornerRadius = new CornerRadius(0, 0, r, r);
            }
            else
            {
                SourceLangBarCell.CornerRadius = new CornerRadius(r, 0, 0, 0);
                TargetLangBarCell.CornerRadius = new CornerRadius(0, r, 0, 0);
                SourceFooterCell.CornerRadius = new CornerRadius();
                TargetFooterCell.CornerRadius = new CornerRadius(0, 0, r, r);
            }
            return;
        }
        if (stacked)
        {
            SourceLangBarCell.CornerRadius = new CornerRadius(r, r, 0, 0);
            SourceFooterCell.CornerRadius = new CornerRadius();
            TargetLangBarCell.CornerRadius = new CornerRadius();
            TargetFooterCell.CornerRadius = new CornerRadius(0, 0, r, r);
            return;
        }
        SourceLangBarCell.CornerRadius = new CornerRadius(r, 0, 0, 0);
        TargetLangBarCell.CornerRadius = new CornerRadius(0, r, 0, 0);
        SourceFooterCell.CornerRadius = new CornerRadius(0, 0, 0, r);
        TargetFooterCell.CornerRadius = new CornerRadius(0, 0, r, 0);
    }

    internal bool IsStacked => _stacked;

    internal TextBlock EngineBadge => TranslateEngineBadge;
    internal TextBlock StatusBlock => TranslateStatus;

    // ================= Event handlers =================

    private void ShowTranslation_Click(object sender, RoutedEventArgs e) => ShowTranslationReading();

    internal void ShowTranslationReading()
    {
        SetSummaryStatusDetail(null);
        _holdingSummary = false;
        _reading.ShowTranslation();
        ShowTranslationChoice.IsChecked = true;
        ApplyState(_currentState);
    }

    internal void CancelSummary()
    {
        var wasRunning = _summaryLifecycle.IsRunning;
        if (wasRunning && _summaryLifecycle.TryGetRunningSummary(
            TranslateInput.Text, Helpers.SelectedLanguage(TranslateSourceLang, LanguageCatalog.Auto),
            Helpers.SelectedLanguage(TranslateTargetLang, "zh-CN"), out var text))
        {
            _summaryStreamText = text;
        }
        ++_summaryViewGeneration;
        _summaryLifecycle.Cancel();
        if (wasRunning && _holdingSummary)
        {
            FinishSummaryError(ReadingRequestCopy.SummaryCancelled, wasCancelled: true);
        }
    }

    private async void ShowSummary_Click(object sender, RoutedEventArgs e) =>
        await TriggerSummaryAsync();

    internal async Task TriggerSummaryAsync()
    {
        if (_coordinator is null)
        {
            return;
        }

        var source = TranslateInput.Text.Trim();
        if (source.Length == 0)
        {
            TranslateStatus.Text = ReadingRequestCopy.NeedSource;
            ShowTranslationChoice.IsChecked = true;
            return;
        }

        // R03: Probe capability before issuing request or throwing exceptions
        var capability = _coordinator.EvaluateSummaryCapability();
        if (capability.State is RouteCapabilityState.Unsupported or RouteCapabilityState.NeedsConfiguration)
        {
            TranslateStatus.Text = capability.Reason;
            ShowTranslationChoice.IsChecked = true;
            return;
        }

        var sourceLang = Helpers.SelectedLanguage(TranslateSourceLang, LanguageCatalog.Auto);
        var targetLang = Helpers.SelectedLanguage(TranslateTargetLang, "zh-CN");
        if (_summaryLifecycle.TryGetRunningSummary(source, sourceLang, targetLang, out var runningText))
        {
            BeginSummaryReading(source);
            PaintSummaryStream(runningText, running: true);
            return;
        }

        var generation = ++_summaryViewGeneration;
        var started = false;
        BeginSummaryReading(source);
        await _summaryLifecycle.ExecuteSummaryAsync(
            _coordinator,
            _reading,
            source,
            sourceLang,
            targetLang,
            isHoldingSummary: () => _holdingSummary && generation == _summaryViewGeneration,
            getCurrentSource: () => TranslateInput.Text,
            getCurrentTargetLanguage: () => Helpers.SelectedLanguage(TranslateTargetLang, "zh-CN"),
            onStarting: () => started = true,
            onSuccess: outcome =>
            {
                if (_isUnloaded || generation != _summaryViewGeneration ||
                    !IsSummaryIdentityCurrent(outcome.Identity)) return;
                _summaryStreamText = outcome.SummaryText;
                _summaryComplete = true;
                if (!_holdingSummary) return;
                PaintSummary(outcome.SummaryText, outcome.Notes);
                TranslateStatus.Text = started
                    ? ReadingRequestCopy.Finished(outcome.ElapsedMs)
                    : ReadingRequestCopy.Cached;
                TranslateEngineBadge.ToolTip = $"引擎：{outcome.EngineLabel}\n模型：{outcome.Identity.ModelName}";
            },
            onError: error =>
            {
                // This generation still owns the busy view even when a route
                // switch invalidated its request identity. Retire it without
                // accepting text from the superseded route.
                if (_isUnloaded || generation != _summaryViewGeneration) return;
                if (_summaryLifecycle.TryGetRunningSummary(source, sourceLang, targetLang, out var partial))
                {
                    _summaryStreamText = partial;
                }
                _summaryComplete = false;
                if (_holdingSummary) FinishSummaryError(error.Message, error.WasCancelled);
            },
            onDelta: text =>
            {
                if (_isUnloaded || generation != _summaryViewGeneration || !_holdingSummary) return;
                PaintSummaryStream(text, running: true);
            });
    }

    private bool IsSummaryIdentityCurrent(SummaryRequestIdentity identity) =>
        identity.Source == TranslateInput.Text.Trim() &&
        identity.SourceLanguage == Helpers.SelectedLanguage(TranslateSourceLang, LanguageCatalog.Auto) &&
        identity.TargetLanguage == Helpers.SelectedLanguage(TranslateTargetLang, "zh-CN") &&
        identity.ConfigVersion == ProfileManager.Revision;

    internal void FinishSummaryError(string message, bool wasCancelled = false)
    {
        _summaryComplete = false;
        var hasPartial = !string.IsNullOrWhiteSpace(_summaryStreamText);
        if (hasPartial)
            PaintSummaryStream(_summaryStreamText, running: false);
        else
            ShowTranslationReading();
        TranslateStatus.Text = wasCancelled ? "要点已取消" : hasPartial ? "内容不完整" : "要点未完成";
        SetSummaryStatusDetail(wasCancelled
            ? message
            : $"{message}\n请检查连接或设置后重试。");
    }

    private void SetSummaryStatusDetail(string? detail)
    {
        // T9.26：只写结构化 ToolTip 内的详情文本块，绝不替换 ToolTip 对象——
        // 替换会让内嵌的 TranslateEngineBadge 脱离视觉树，引擎/风格信息永不可达。
        // 详情非空时覆盖引擎绑定显示错误原因；清空时恢复绑定让引擎/风格重新可达。
        if (detail is null)
        {
            // ToolTip 弹出层有独立 namescope，ElementName 解析不到徽标；
            // 直接从 ToolTip 内容树取徽标作绑定源（构造期即可达），
            // 保证引擎/风格始终可达。
            var badge = TranslateStatus.ToolTip is System.Windows.Controls.ToolTip tip && tip.Content is DependencyObject content
                ? FindLogicalDescendant<TextBlock>(content, "TranslateEngineBadge")
                : null;
            if (badge is not null)
            {
                var binding = new System.Windows.Data.Binding("ToolTip") { Source = badge };
                TranslateStatusDetail.SetBinding(TextBlock.TextProperty, binding);
            }
        }
        else
        {
            System.Windows.Data.BindingOperations.ClearBinding(TranslateStatusDetail, TextBlock.TextProperty);
            TranslateStatusDetail.Text = detail;
        }
        System.Windows.Automation.AutomationProperties.SetHelpText(TranslateStatus, detail ?? string.Empty);
    }

    private static T? FindLogicalDescendant<T>(DependencyObject root, string name) where T : FrameworkElement
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is T match && match.Name == name) return match;
            if (child is DependencyObject nested && FindLogicalDescendant<T>(nested, name) is { } found)
                return found;
        }
        return null;
    }

    internal void PaintSummaryStream(string text, bool running)
    {
        SetSummaryStatusDetail(null);
        _summaryStreamText = text;
        _summaryComplete = false;
        TranslateEmptyState.Visibility = Visibility.Collapsed;
        TranslateResult.Visibility = Visibility.Collapsed;
        TranslateRichResult.Visibility = Visibility.Collapsed;
        TranslateExplanationBox.Visibility = Visibility.Collapsed;
        TranslateTermsList.Visibility = Visibility.Collapsed;
        TranslateStreamResult.Visibility = Visibility.Visible;
        var follow = Ui.IsScrolledToBottom(Ui.FindScrollViewer(TranslateStreamResult));
        if (text.StartsWith(TranslateStreamResult.Text, StringComparison.Ordinal))
            TranslateStreamResult.AppendText(text[TranslateStreamResult.Text.Length..]);
        else
            TranslateStreamResult.Text = text;
        if (follow) TranslateStreamResult.ScrollToEnd();
        TranslateProgress.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        TranslateStreamIndicator.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        TranslateStatus.Text = running ? ReadingRequestCopy.Preparing : "内容不完整";
        TranslateEngineBadge.Text = "要点";
        TranslateEngineBadge.ToolTip = null;
        TranslateResultCopyButton.IsEnabled = !string.IsNullOrWhiteSpace(text);
        TranslateResultSpeakButton.IsEnabled = false;
        TranslateStarButton.IsEnabled = false;
    }

    /// <summary>
    /// Puts the summary reading on screen. The translation operation is left
    /// running; its later updates stay in <see cref="_currentState"/>.
    /// </summary>
    internal string BeginSummaryReading(string source)
    {
        if (string.IsNullOrEmpty(source))
        {
            return ReadingRequestCopy.NeedSource;
        }

        var translationText = _currentState.Phase is TranslateUiPhase.Streaming
            ? _currentState.StreamText
            : _currentState.FinalText;
        _reading.CaptureTranslation(translationText, _currentState.ExplanationText);
        _holdingSummary = true;
        ShowSummaryChoice.IsChecked = true;
        _summaryStreamText = string.Empty;
        _summaryComplete = false;
        PaintSummaryStream(string.Empty, running: true);
        var status = ReadingRequestCopy.Preparing;
        return status;
    }

    internal bool IsHoldingSummary => _holdingSummary;
    internal string SummaryStreamText => _summaryStreamText;
    internal bool IsSummaryComplete => _summaryComplete;

    internal void AdoptTranslationOperation(CancellationTokenSource operation, TranslateUiState state)
    {
        _translateOperation = operation;
        _currentState = state;
    }

    private void PaintSummary(string text, string note)
    {
        SetSummaryStatusDetail(null);
        _summaryStreamText = text;
        _summaryComplete = true;
        _holdingSummary = true;
        ShowSummaryChoice.IsChecked = true;
        TranslateEmptyState.Visibility = Visibility.Collapsed;
        TranslateProgress.Visibility = Visibility.Collapsed;
        TranslateStreamResult.Visibility = Visibility.Collapsed;
        TranslateStreamIndicator.Visibility = Visibility.Collapsed;
        TranslateResult.Text = text;
        if (string.IsNullOrWhiteSpace(text))
        {
            TranslateRichResult.Visibility = Visibility.Collapsed;
            TranslateResult.Visibility = Visibility.Visible;
        }
        else
        {
            try
            {
                MarkdownPresenter.RenderToFlowDocument(
                    TranslateRichResult.Document,
                    text,
                    Application.Current?.Resources ?? Resources,
                    resultActionsEnabled: true);
                TranslateRichResult.Visibility = Visibility.Visible;
                TranslateResult.Visibility = Visibility.Collapsed;
            }
            catch
            {
                TranslateRichResult.Visibility = Visibility.Collapsed;
                TranslateResult.Visibility = Visibility.Visible;
            }
        }
        TranslateExplanation.Text = note;
        TranslateExplanationBox.Visibility = string.IsNullOrWhiteSpace(note)
            ? Visibility.Collapsed
            : Visibility.Visible;
        TranslateTermsList.Visibility = Visibility.Collapsed;
        TranslateEngineBadge.Text = "要点";
        TranslateStatus.Text = ReadingRequestCopy.SummaryReadyHint;
        TranslateResultCopyButton.IsEnabled = !string.IsNullOrWhiteSpace(text);
        TranslateResultSpeakButton.IsEnabled = !string.IsNullOrWhiteSpace(text);
        TranslateStarButton.IsEnabled = false;
    }

    private async void Translate_Click(object sender, RoutedEventArgs e) => await TranslateAsync();

    private async void TranslateInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.Control)
        {
            return;
        }
        // An IME (Chinese pinyin etc.) consumes Enter to confirm the current
        // composition — that Enter must never submit a translation.
        if (Ui.IsImeComposing(TranslateInput, e))
        {
            return;
        }
        e.Handled = true;
        await TranslateAsync();
    }

    private long _lastStreamRenderTicks;

    private async void TranslateSection_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _restoreMenu is { IsOpen: true })
        {
            e.Handled = true;
            _restoreMenu.IsOpen = false;
            return;
        }
        if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.C)
        {
            if (TranslateResultCopyButton?.IsEnabled == true)
            {
                e.Handled = true;
                await CopyResultToClipboardAsync();
            }
            return;
        }
        var key = InterfaceKeys.Normalize(e);
        var action = InterfaceKeys.Resolve(key, Keyboard.Modifiers);
        switch (action)
        {
            case InterfaceAction.Model:
                e.Handled = true;
                OpenEngineSwitcher?.Invoke();
                return;
            case InterfaceAction.Style when StyleSelectorButton?.IsEnabled == true:
                e.Handled = true;
                StyleSelector_Click(StyleSelectorButton, new RoutedEventArgs());
                return;
            case InterfaceAction.Swap when TranslateSwapButton?.IsEnabled == true:
                e.Handled = true;
                TranslateSwap_Click(TranslateSwapButton, new RoutedEventArgs());
                return;
            case InterfaceAction.Translate when TranslateButton?.IsEnabled == true:
                if (Ui.IsImeComposing(TranslateInput, e)) return;
                e.Handled = true;
                await TranslateAsync();
                return;
            case InterfaceAction.Speak when TranslateResultSpeakButton?.IsEnabled == true:
                e.Handled = true;
                TranslateResultSpeak_Click(this, new RoutedEventArgs());
                return;
        }

        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            switch (e.Key)
            {
                case Key.S when TranslateStarButton?.IsEnabled == true:
                    e.Handled = true;
                    TranslateStar_Click(this, new RoutedEventArgs());
                    return;
                case Key.R when TranslateButton?.IsEnabled == true:
                    e.Handled = true;
                    await TranslateAsync();
                    return;
            }
        }

        if (e.Key != Key.Escape && e.ImeProcessedKey != Key.Escape)
        {
            return;
        }
        var target = (e.OriginalSource as DependencyObject) ?? (e.Source as DependencyObject) ?? (Keyboard.FocusedElement as DependencyObject) ?? TranslateInput;
        if (target is not null && (Ui.GetIsComposing(target) || Ui.GetEscapeCancelledComposition(target)))
        {
            Ui.SetIsComposing(target, false);
            Ui.SetEscapeCancelledComposition(target, false);
            return;
        }
        if (_holdingSummary)
        {
            if (_summaryLifecycle.IsRunning)
            {
                e.Handled = true;
                CancelSummary();
                return;
            }
            if (_translateOperation is { IsCancellationRequested: false })
            {
                e.Handled = true;
                _translateOperation.Cancel();
                return;
            }
        }
        else
        {
            if (_comparisonBatchCts is { IsCancellationRequested: false })
            {
                e.Handled = true;
                _comparisonBatchCts.Cancel();
                return;
            }
            if (_translateOperation is { IsCancellationRequested: false })
            {
                e.Handled = true;
                _translateOperation.Cancel();
                return;
            }
            if (_summaryLifecycle.IsRunning)
            {
                e.Handled = true;
                CancelSummary();
                return;
            }
        }
    }

    internal async Task TranslateAsync()
    {
        if (_coordinator is null) return;
        SyncLanguagePair();
        var source = TranslateInput.Text.Trim();
        if (string.IsNullOrEmpty(source))
        {
            TranslateStatus.Text = "请先输入要翻译的内容。";
            return;
        }

        // R02: 未配置引擎且未允许公共翻译时，在原位置给出三个出口，不产生弹窗，不外发网络请求。
        if (!HasConfiguredUserEngine() && !HasFallbackRoute())
        {
            UpdateServiceAvailability();
            if (TranslateEmptyState is not null)
            {
                TranslateEmptyState.Visibility = Visibility.Visible;
            }
            if (UnconfiguredGuidePanel is not null)
            {
                UnconfiguredGuidePanel.Visibility = Visibility.Visible;
            }
            TranslateStatus.Text = "请先添加引擎或允许公共翻译";
            return;
        }

        if (IsWorkbenchComparisonActive() || _selectedRouteCount >= ComparisonSettings.MinActiveEngines)
        {
            var requestedRoutes = _selectedRouteCount >= ComparisonSettings.MinActiveEngines
                ? _selectedRouteCount
                : (int?)null;
            var comparisonRoutes = ResolveWorkbenchComparisonRoutes(requestedRoutes);
            if (comparisonRoutes.Count >= ComparisonSettings.MinActiveEngines)
            {
                await TranslateComparisonWorkbenchAsync(source, comparisonRoutes);
                return;
            }
        }

        ClearWorkbenchComparisonSlots();

        var sourceLang = Helpers.SelectedLanguage(TranslateSourceLang, LanguageCatalog.Auto);
        var targetLang = Helpers.SelectedLanguage(TranslateTargetLang, "zh-CN");
        if (LanguageCatalog.Normalize(sourceLang) == LanguageCatalog.Auto)
        {
            var autoTarget = LanguageCatalog.ResolveAutoTarget(source, targetLang);
            if (autoTarget != targetLang)
            {
                targetLang = autoTarget;
                _languageChangeSuspended = true;
                try { TranslateTargetLang.SelectedItem = LanguageCatalog.ResolveTarget(targetLang); }
                finally { _languageChangeSuspended = false; }
                PersistLanguagePair();
            }
        }

        var configVersion = ProfileManager.Revision;
        var styleIdentity = TranslationStyleMenu.ActiveIdentity();
        if (styleIdentity is not null && _roundTripCache.TryGet(
                source, sourceLang, targetLang, configVersion, styleIdentity, out var cached))
        {
            var cacheEpoch = Interlocked.Increment(ref _currentEpoch);
            _translateOperation?.Cancel();
            _translateOperation?.Dispose();
            _translateOperation = null;
            _holdingSummary = false;
            _pendingStyleNotice = null;
            _reading.ShowTranslation();
            ShowTranslationChoice.IsChecked = true;
            var cachedSession = cached.CreateSession(
                source, sourceLang, targetLang, TranslationInputSource.Manual);
            var cachedState = TranslateSectionReducer.ApplyCompletion(
                TranslateUiState.Initial with { Epoch = cacheEpoch }, cachedSession, cacheEpoch)
                with { StatusText = TranslationRoundTripCache.ReusedStatus };
            ApplyState(cachedState);
            TranslateEngineBadge.ToolTip = string.IsNullOrWhiteSpace(cachedSession.PromptTemplateName)
                ? $"引擎：{cachedSession.PipelineLabel}"
                : $"引擎：{cachedSession.PipelineLabel}\n风格：{cachedSession.PromptTemplateName}";
            return;
        }

        var epoch = Interlocked.Increment(ref _currentEpoch);
        _translateOperation?.Cancel();
        _translateOperation?.Dispose();
        var operation = new CancellationTokenSource();
        _translateOperation = operation;

        // P02: one trace per workbench translation. The origin is the
        // dispatcher entry that begins the request (Enter / button / rerun);
        // the session's terminal close publishes the full timeline.
        var trace = new Services.InteractionTrace("workbench-text");
        trace.Mark(Services.TracePoint.DispatcherEntered);

        // Honest pre-flight notice when the route cannot be proven to honour
        // the active style (the free engine never personalizes): state it
        // BEFORE the request goes out. The request itself is never blocked,
        // nothing in flight is cancelled and nothing is re-translated.
        // ApplyState keeps the notice above the preparing statuses until real
        // progress lands, instead of letting it vanish instantly.
        string? styleNotice = TranslationStyleMenu.PreTranslateNotice();
        _pendingStyleNotice = styleNotice;
        if (styleNotice is not null)
        {
            TranslateStatus.Text = styleNotice;
            RefreshStyleSelector();
        }

        _holdingSummary = false;
        _reading.ShowTranslation();
        ShowTranslationChoice.IsChecked = true;
        _lastStreamRenderTicks = 0;
        ApplyState(TranslateSectionReducer.StartTranslation(_currentState, epoch));

        var progress = new Progress<TranslationStreamUpdate>(update =>
        {
            if (_isUnloaded) return;
            if (epoch != _currentEpoch || _translateOperation != operation || operation.IsCancellationRequested)
            {
                return;
            }
            var wasEmpty = string.IsNullOrEmpty(_currentState.StreamText);
            if (update.Kind == TranslationStreamUpdateKind.Delta && !string.IsNullOrEmpty(update.Delta))
            {
                trace.Mark(Services.TracePoint.FirstVisibleDeltaApplied);
                Services.InteractionTraceWindow.MarkAtNextRenderCallback(
                    trace, Services.TracePoint.FirstDeltaRenderCallback);
            }
            var nextState = TranslateSectionReducer.ApplyStreamUpdate(_currentState, update, epoch);
            var nowTicks = Environment.TickCount64;
            if (wasEmpty || update.Kind != TranslationStreamUpdateKind.Delta || nowTicks - _lastStreamRenderTicks >= 60)
            {
                _lastStreamRenderTicks = nowTicks;
                ApplyState(nextState);
            }
            else
            {
                _currentState = nextState;
            }
        });

        try
        {
            var session = await _coordinator.TranslateTextAsync(
                source,
                sourceLang,
                targetLang,
                TranslationInputSource.Manual,
                operation.Token,
                onStageChanged: stage =>
                {
                    if (_isUnloaded) return;
                    _ = Dispatcher.InvokeAsync(() =>
                    {
                        if (_isUnloaded || epoch != _currentEpoch || _translateOperation != operation || operation.IsCancellationRequested)
                        {
                            return;
                        }
                        ApplyState(TranslateSectionReducer.ApplyStage(_currentState, stage, epoch));
                    });
                },
                progress: progress,
                epoch: epoch,
                trace: trace);

            if (_isUnloaded || epoch != _currentEpoch || _translateOperation != operation)
            {
                return;
            }

            ApplyState(TranslateSectionReducer.ApplyCompletion(_currentState, session, epoch));
            if (session.IsCleanCompletion && styleIdentity is not null &&
                configVersion == ProfileManager.Revision &&
                string.Equals(styleIdentity, TranslationStyleMenu.ActiveIdentity(), StringComparison.Ordinal))
            {
                _roundTripCache.Set(
                    source, sourceLang, targetLang, session.TranslatedText,
                    TranslationRoundTripCache.ExplanationFor(session), configVersion, styleIdentity,
                    session.PipelineLabel, session.PromptTemplateName);
            }
            if (!_holdingSummary)
            {
                TranslateEngineBadge.ToolTip = string.IsNullOrWhiteSpace(session.PromptTemplateName)
                    ? $"引擎：{session.PipelineLabel}"
                    : $"引擎：{session.PipelineLabel}\n风格：{session.PromptTemplateName}";
            }

            // request, the selected style did not apply — keep saying so
            // instead of leaving only the transient pre-flight notice.
            // Decided by the TYPED prompt-support fact, rendered through the
            // shared short status; never by matching PipelineLabel.
            if (!_holdingSummary && styleNotice is not null &&
                session.PromptSupport == TranslationPromptSupport.NotSupported)
            {
                TranslateStatus.Text = TranslationStyleMenu.StyleStatusFor(
                    TranslationPromptSupport.NotSupported);
            }
        }
        catch (OperationCanceledException ex)
        {
            if (_isUnloaded || epoch != _currentEpoch) return;
            ApplyState(TranslateSectionReducer.ApplyError(_currentState, ex, epoch));
        }
        catch (Exception ex)
        {
            if (_isUnloaded || epoch != _currentEpoch) return;
            ApplyState(TranslateSectionReducer.ApplyError(_currentState, ex, epoch));
        }
        finally
        {
            if (ReferenceEquals(_translateOperation, operation))
            {
                _translateOperation = null;
            }
            operation.Dispose();
        }
    }

    internal void ApplyState(TranslateUiState state)
    {
        _currentState = state;
        if (_isUnloaded) return;
        if (state.Phase is TranslateUiPhase.Completed or TranslateUiPhase.Partial)
        {
            _reading.CaptureTranslation(state.FinalText, state.ExplanationText);
        }
        else if (state.Phase is TranslateUiPhase.Streaming && state.StreamText.Length > 0)
        {
            _reading.CaptureTranslation(state.StreamText, state.ExplanationText);
        }
        TranslateButton.IsEnabled = state.IsTranslateButtonEnabled;
        // Keep the selectors fixed to the active request snapshot. Swap is the
        // exception: it starts a new epoch and cancels/fences the old request.
        TranslateSourceLang.IsEnabled = state.IsTranslateButtonEnabled;
        TranslateTargetLang.IsEnabled = state.IsTranslateButtonEnabled;
        if (SingleRouteEngineCombo is not null)
        {
            SingleRouteEngineCombo.IsEnabled = state.IsTranslateButtonEnabled;
        }
        TranslateSwapButton.IsEnabled = true;
        StackedSwapButton.IsEnabled = true;

        // A translation that is still arriving must not take the result
        // surface back from the summary. A new translation clears the flag
        // itself before it calls ApplyState.
        if (_holdingSummary)
        {
            return;
        }

        // T9.28：新翻译发起时复位结果滚动，长译文滚到底后再译短文也能看到开头。
        if (state.Phase == TranslateUiPhase.Preparing)
        {
            TranslateResultScroll.ScrollToTop();
        }

        TranslateProgress.Visibility = state.IsProgressVisible ? Visibility.Visible : Visibility.Collapsed;
        TranslateStreamIndicator.Visibility = state.IsStreamIndicatorVisible ? Visibility.Visible : Visibility.Collapsed;
        if (SingleRouteLatencyText is not null)
        {
            var showLatency = state.Phase == TranslateUiPhase.Completed &&
                              !state.IsStreamIndicatorVisible &&
                              !string.IsNullOrWhiteSpace(state.StatusText);
            SingleRouteLatencyText.Text = showLatency ? state.StatusText : string.Empty;
            SingleRouteLatencyText.Visibility = showLatency ? Visibility.Visible : Visibility.Collapsed;
        }

        TranslateStreamResult.Visibility = state.IsStreamLayerVisible ? Visibility.Visible : Visibility.Collapsed;
        if (!state.IsFinalLayerVisible)
        {
            TranslateResult.Visibility = Visibility.Collapsed;
            TranslateRichResult.Visibility = Visibility.Collapsed;
            TranslateRichResult.Document.Blocks.Clear();
            TranslateSentenceLedger.Visibility = Visibility.Collapsed;
            TranslateSentenceLedger.Children.Clear();
        }

        if (state.IsStreamLayerVisible)
        {
            // Stick-to-bottom: follow the stream only while the reader sits at
            // the bottom, so scrolling up to re-read is never overridden.
            var stickToBottom = Ui.IsScrolledToBottom(Ui.FindScrollViewer(TranslateStreamResult));
            var accumulated = state.StreamText ?? string.Empty;
            if (accumulated.StartsWith(TranslateStreamResult.Text, StringComparison.Ordinal))
            {
                TranslateStreamResult.AppendText(accumulated[TranslateStreamResult.Text.Length..]);
            }
            else
            {
                TranslateStreamResult.Text = accumulated;
            }
            if (stickToBottom)
            {
                TranslateStreamResult.ScrollToEnd();
            }
        }

        if (state.IsFinalLayerVisible)
        {
            TranslateResult.Text = state.FinalText;
            if (string.IsNullOrWhiteSpace(state.FinalText))
            {
                TranslateRichResult.Visibility = Visibility.Collapsed;
                TranslateSentenceLedger.Visibility = Visibility.Collapsed;
                TranslateResult.Visibility = Visibility.Visible;
            }
            else
            {
                RenderSingleRouteFinalContent(state.FinalText, state.AreResultActionsEnabled);
            }
        }
        UpdateReadingToolbarControls(state);

        TranslateEngineBadge.Text = state.BadgeText;
        TranslateEngineBadge.ToolTip = null;
        TranslateStatus.Text = state.StatusText;
        var statusTone = state.IsPartialIncomplete
            ? state.IsWarningTone ? "WarningBrush" : "DangerBrush"
            : state.Phase == TranslateUiPhase.Cancelled ? "WarningBrush"
            : state.Phase == TranslateUiPhase.Failed ? "DangerBrush" : "TextSecondaryBrush";
        var badgeTone = state.IsPartialIncomplete
            ? state.IsWarningTone ? "WarningBrush" : "DangerBrush"
            : state.Phase == TranslateUiPhase.Cancelled ? "WarningBrush"
            : state.Phase == TranslateUiPhase.Failed ? "DangerBrush" : "TextTertiaryBrush";
        TranslateEngineBadge.SetResourceReference(TextBlock.ForegroundProperty, badgeTone);
        TranslateStatus.SetResourceReference(TextBlock.ForegroundProperty, statusTone);
        if (!HasConfiguredUserEngine() && state.Phase == TranslateUiPhase.Idle && string.IsNullOrWhiteSpace(state.FinalText))
        {
            TranslateEngineBadge.Text = string.Empty;
            TranslateStatus.Text = HasFallbackRoute() ? string.Empty : "等待配置";
        }

        // 免费引擎预提示不得被「连接中/正在生成…」这类准备态瞬间覆盖：在
        // Preparing 阶段保持可见，流式文本、完成或失败一旦落地即让位。
        if (_pendingStyleNotice is not null)
        {
            if (state.Phase == TranslateUiPhase.Preparing)
            {
                TranslateStatus.Text = _pendingStyleNotice;
            }
            else
            {
                _pendingStyleNotice = null;
            }
        }

        TranslateResultSpeakButton.IsEnabled = state.AreResultActionsEnabled;
        TranslateResultCopyButton.IsEnabled = state.AreResultActionsEnabled ||
            (state.Phase == TranslateUiPhase.Partial && !string.IsNullOrWhiteSpace(state.FinalText));
        TranslateStarButton.IsEnabled = state.AreResultActionsEnabled;

        TranslateExplanation.Text = state.ExplanationText;
        TranslateExplanationBox.Visibility = state.IsExplanationVisible ? Visibility.Visible : Visibility.Collapsed;
        var protectedTerms = state.ProtectedTerms ?? [];
        TranslateTermsList.ItemsSource = protectedTerms.Distinct().ToArray();
        TranslateTermsList.Visibility = protectedTerms.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        // First-use guidance lives only on the empty, idle result plane.
        var showEmptyState = !state.IsProgressVisible &&
            !state.IsStreamLayerVisible &&
            string.IsNullOrWhiteSpace(state.FinalText);
        TranslateEmptyState.Visibility = showEmptyState ? Visibility.Visible : Visibility.Collapsed;
        if (showEmptyState)
        {
            UpdateServiceAvailability();
        }

        if (state.Phase == TranslateUiPhase.Completed || state.Phase == TranslateUiPhase.Idle)
        {
            RefreshStarState();
        }
        else if (!state.AreResultActionsEnabled)
        {
            UpdateStarVisualState(false);
        }
    }

    private void OnTtsSpeakingStateChanged(object? sender, bool isSpeaking)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (isSpeaking)
            {
                // Dynamic references (mirrors QuickSearch/Panel): a static
                // FindResource brush keeps the accent of whatever theme was
                // active when speech started.
                TranslateSourceSpeakIcon?.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "AccentBrush");
                TranslateResultSpeakIcon?.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "AccentBrush");
            }
            else
            {
                // ClearValue would ERASE the XAML's dynamic reference for good
                // (the expression itself is the local value), leaving the idle
                // icon with no fill. Re-establish the idle TextSecondaryBrush
                // dynamic reference — the exact semantics the XAML declares —
                // so idle stays dynamic and theme-following too.
                TranslateSourceSpeakIcon?.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "TextSecondaryBrush");
                TranslateResultSpeakIcon?.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "TextSecondaryBrush");
            }
            if (TranslateSourceSpeakButton is not null)
            {
                TranslateSourceSpeakButton.ToolTip = isSpeaking ? "停止朗读" : "朗读原文";
                // The accessibility name follows the ToolTip so screen readers
                // announce the action the click will actually perform now.
                System.Windows.Automation.AutomationProperties.SetName(TranslateSourceSpeakButton, (string)TranslateSourceSpeakButton.ToolTip);
            }
            if (TranslateResultSpeakButton is not null)
            {
                var speakLabel = isSpeaking ? "停止朗读" : "朗读译文";
                TranslateResultSpeakButton.ToolTip = InterfaceKeys.SpeakHotkey.IsValid
                    ? $"{speakLabel} ({InterfaceKeys.SpeakHotkey.DisplayName})"
                    : speakLabel;
                System.Windows.Automation.AutomationProperties.SetName(TranslateResultSpeakButton, speakLabel);
            }
        });
    }

    private void UpdateStarVisualState(bool isStarred)
    {
        if (TranslateStarIcon is null || TranslateStarButton is null) return;
        if (isStarred)
        {
            TranslateStarIcon.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "AccentBrush");
            TranslateStarButton.ToolTip = "从生词本移除 (Ctrl+S)";
        }
        else
        {
            TranslateStarIcon.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "TextSecondaryBrush");
            TranslateStarButton.ToolTip = "收藏到生词本 (Ctrl+S)";
        }
        // The accessibility name must follow the dynamic state so screen
        // readers announce the action the click will actually perform.
        System.Windows.Automation.AutomationProperties.SetName(TranslateStarButton, (string)TranslateStarButton.ToolTip);
    }

    private void RefreshStarState()
    {
        if (_vocabulary is null)
        {
            UpdateStarVisualState(false);
            return;
        }
        var source = TranslateInput?.Text?.Trim();
        if (string.IsNullOrWhiteSpace(source))
        {
            UpdateStarVisualState(false);
            return;
        }
        var sourceLang = Helpers.SelectedLanguage(TranslateSourceLang, LanguageCatalog.Auto);
        var targetLang = Helpers.SelectedLanguage(TranslateTargetLang, "zh-CN");
        var starred = _vocabulary.IsStarred(source, sourceLang, targetLang);
        UpdateStarVisualState(starred);
    }

    private void OpenSettings_Click(object sender, RoutedEventArgs e) => OpenSettingsPage("Provider");

    private void OpenSettingsPage(string page)
    {
        OpenSettings?.Invoke(page);
    }

    /// <summary>
    /// The 添加翻译引擎 call to action: navigates only. It must not probe
    /// the network, mutate consent or open any dialog — the settings window
    /// lands directly in the add-engine flow.
    /// </summary>
    private void OpenAddEngine_Click(object sender, RoutedEventArgs e)
    {
        if (OpenAddEngineFlow is not null)
        {
            OpenAddEngineFlow.Invoke();
            return;
        }
        OpenSettings_Click(sender, e);
    }

    /// <summary>
    /// Two independent concepts, never one boolean:
    /// <see cref="ProfileManager.HasConfiguredUserEngine"/> — a complete,
    /// executable user engine exists; <paramref name="hasFallbackRoute"/> —
    /// the built-in public translation is allowed. The CTA hides only when
    /// the first is true; the fallback never hides it.
    /// </summary>
    private static bool HasConfiguredUserEngine() => ProfileManager.HasConfiguredUserEngine();

    private static bool HasFallbackRoute()
    {
        try
        {
            return ShellSettingsStore.Load().FreeEngineConsent != FreeEngineConsent.Denied;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Settings save/delete/re-activation lands here: the empty state must
    /// repaint immediately, without a restart, a page switch or a translate.
    /// </summary>
    internal void RefreshAfterSettingsChanged()
    {
        var globalComparisonActive = ReadGlobalComparisonActive();
        if (globalComparisonActive != _lastKnownGlobalComparisonActive)
        {
            _lastKnownGlobalComparisonActive = globalComparisonActive;
            _workbenchComparisonOverride = null;
        }
        if (_currentState.Phase is not (TranslateUiPhase.Completed or TranslateUiPhase.Partial) &&
            _comparisonSlots.Count == 0)
        {
            SyncLanguagePair();
        }
        RefreshStyleSelector();
        RefreshSingleRouteEngineList();
        RefreshTranslateButtonKeyHint();
        UpdateServiceAvailability();
        UpdateSummaryCapabilityVisuals();
        UpdateComparisonToggleVisual();
    }

    private void UpdateSummaryCapabilityVisuals()
    {
        if (ShowSummaryChoice is null) return;
        if (_comparisonSlots.Count > 0)
        {
            ShowSummaryChoice.Visibility = Visibility.Collapsed;
            return;
        }
        var capability = _coordinator?.EvaluateSummaryCapability() ?? RouteCapabilityService.EvaluateCurrent();
        var isPublicRoute = capability.RouteKind == RouteKind.FreeEngine;
        var canSummarize = capability.State is RouteCapabilityState.Available or RouteCapabilityState.Unknown;
        var shouldShow = !isPublicRoute && (canSummarize || _holdingSummary);
        ShowSummaryChoice.IsEnabled = canSummarize || _holdingSummary;
        if (!canSummarize && _summaryLifecycle.IsRunning)
        {
            CancelSummary();
        }
        if (isPublicRoute && _holdingSummary) ShowTranslationReading();
        ShowSummaryChoice.Visibility = shouldShow ? Visibility.Visible : Visibility.Collapsed;
        ShowSummaryChoice.ToolTip = capability.State switch
        {
            RouteCapabilityState.Unsupported => capability.Reason,
            RouteCapabilityState.NeedsConfiguration => capability.Reason,
            RouteCapabilityState.Unknown => "提炼原文核心要点与摘要",
            _ => "提炼原文核心要点与摘要",
        };
    }

    private void UpdateServiceAvailability()
    {
        var hasUserEngine = HasConfiguredUserEngine();
        var hasFallbackRoute = false;
        var activeFreeProvider = FreeEngineProvider.Google;
        try
        {
            var settings = ShellSettingsStore.Load();
            hasFallbackRoute = settings.FreeEngineConsent != FreeEngineConsent.Denied;
            activeFreeProvider = settings.FreeEngineProvider;
            if (ShortcutEntriesHint is not null)
            {
                var sel = settings.SelectionHotkey?.DisplayName ?? "Ctrl+Alt+W";
                var cap = settings.ScreenshotHotkey?.DisplayName ?? "Ctrl+Alt+Space";
                ShortcutEntriesHint.Text = $"划词 {sel} · 截图 {cap}";
            }
        }
        catch
        {
        }

        if (UnconfiguredGuidePanel is not null)
        {
            UnconfiguredGuidePanel.Visibility = hasUserEngine ? Visibility.Collapsed : Visibility.Visible;
        }
        if (NormalGuidePanel is not null)
        {
            NormalGuidePanel.Visibility = hasUserEngine ? Visibility.Visible : Visibility.Collapsed;
        }
        if (!hasUserEngine)
        {
            // Two distinct empty states: fallback allowed vs no route at all.
            if (GuideTitle is not null)
            {
                if (activeFreeProvider == FreeEngineProvider.Custom)
                {
                    var customName = ResolveActiveCustomApiName();
                    GuideTitle.Text = hasFallbackRoute
                        ? $"当前使用自定义翻译 API（{customName}）"
                        : "尚未配置翻译引擎";
                }
                else
                {
                    var activeFreeName = EngineWording.NameFor(activeFreeProvider);
                    GuideTitle.Text = hasFallbackRoute
                        ? $"当前使用{EngineWording.FreePublicTranslationName}（{activeFreeName}）"
                        : "尚未配置翻译引擎";
                }
            }
            if (GuideDescription is not null)
            {
                GuideDescription.Text = hasFallbackRoute
                    ? "整理要点与自定义风格需要模型服务。"
                    : "无需配置即可使用公共直译；仅发送待翻译文本，不发送截图或本地数据。";
            }
        }
        if (EnableFreeEngineButton is not null)
        {
            EnableFreeEngineButton.Visibility = hasFallbackRoute
                ? Visibility.Collapsed
                : Visibility.Visible;
        }
        UpdateSummaryCapabilityVisuals();

        if (!_holdingSummary && _comparisonSlots.Count == 0 && _currentState.Phase == TranslateUiPhase.Idle &&
            string.IsNullOrWhiteSpace(_currentState.FinalText) &&
            !_currentState.IsProgressVisible && !_currentState.IsStreamLayerVisible)
        {
            if (!hasUserEngine)
            {
                if (_currentState.Phase == TranslateUiPhase.Idle && string.IsNullOrWhiteSpace(_currentState.FinalText))
                {
                    TranslateEngineBadge.Text = string.Empty;
                    TranslateStatus.Text = hasFallbackRoute ? string.Empty : "等待配置";
                }
            }
            else
            {
                // Settings changed the engine: the badge must name the engine
                // that will actually run next, never a stale one.
                try
                {
                    var config = ProfileManager.Load();
                    var active = config.TryGetActiveProfile();
                    TranslateEngineBadge.Text = active?.Name ?? (config.PreferFreeEngine
                        ? (activeFreeProvider == FreeEngineProvider.Custom
                            ? ResolveActiveCustomApiName()
                            : EngineWording.FreePublicTranslationName)
                        : "未配置");
                }
                catch
                {
                    TranslateEngineBadge.Text = "未配置";
                }
                if (_currentState.Phase == TranslateUiPhase.Idle && string.IsNullOrWhiteSpace(_currentState.FinalText))
                {
                    TranslateStatus.Text = string.Empty;
                }
            }
        }
    }

    private static string ResolveActiveCustomApiName()
    {
        try
        {
            var shell = ShellSettingsStore.Load();
            var custom = CustomTranslationApi.LoadActive(shell.ActiveCustomTranslationApiId);
            return string.IsNullOrWhiteSpace(custom.Name)
                ? EngineWording.NameFor(FreeEngineProvider.Custom)
                : custom.Name.Trim();
        }
        catch
        {
            return EngineWording.NameFor(FreeEngineProvider.Custom);
        }
    }

    /// <summary>
    /// Fills the agreed demo error — text only, no request. The user's next
    /// action (Enter or the button) decides whether anything goes online.
    /// The entry point is explicitly labelled 演示 · 未联网 in the empty state.
    /// </summary>
    private void FillExample_Click(object sender, RoutedEventArgs e)
    {
        TranslateInput.Text = "FileNotFoundError: config.json not found";
        TranslateInput.CaretIndex = TranslateInput.Text.Length;
        TranslateInput.Focus();
        TranslateStatus.Text = $"已填入演示（未联网），按 {InterfaceKeys.TranslateKeyName} 翻译";
    }

    /// <summary>
    /// Inline first-use consent for the built-in public engine, with the
    /// destinations named. Saving here is the same action the privacy page
    /// performs; nothing is sent until the user actually translates.
    /// </summary>
    internal static string FormatFreeEngineEnabledStatus(FreeEngineProvider provider)
    {
        var host = EngineWording.HostFor(provider);
        return provider == FreeEngineProvider.Custom
            ? $"已允许自定义翻译 API（{host}）。"
            : $"已允许{EngineWording.FreePublicTranslationName}；当前是{EngineWording.NameFor(provider)}（{host}）。";
    }

    private async void EnableFreeEngine_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var updated = ShellSettingsStore.Update(current => current with { FreeEngineConsent = FreeEngineConsent.Allowed });
            UpdateServiceAvailability();
            TranslateStatus.Text = FormatFreeEngineEnabledStatus(updated.FreeEngineProvider);

            // R02: 授权成功后可继续用户刚才发起的同一请求；取消或保存失败时保留原文。
            var pending = TranslateInput.Text.Trim();
            if (!string.IsNullOrEmpty(pending) && _currentState.Phase == TranslateUiPhase.Idle)
            {
                await TranslateAsync();
            }
        }
        catch (Exception exception)
        {
            TranslateStatus.Text = $"保存授权失败：{exception.Message}";
        }
    }

    private void OpenExternalDocLink_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string url } ||
            !Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps)
        {
            return;
        }
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = uri.AbsoluteUri,
                UseShellExecute = true,
            });
        }
        catch (Exception)
        {
            // Ignore browser launch failures cleanly.
        }
    }

    /// <summary>
    /// 查看离线用法出口：直接打开随包自带的离线文档。
    /// </summary>
    private void ViewOfflineUsage_Click(object sender, RoutedEventArgs e)
    {
        if (OpenOfflineUsageFlow is not null)
        {
            OpenOfflineUsageFlow.Invoke();
            return;
        }
        try
        {
            var help = new HelpWindow("provider-setup/index.md") { Owner = Window.GetWindow(this) };
            WindowPositioner.ConvergeFirstShow(help);
            help.Show();
        }
        catch
        {
            try
            {
                var fallback = new HelpWindow("provider-setup/index.md");
                WindowPositioner.ConvergeFirstShow(fallback);
                fallback.Show();
            }
            catch { }
        }
    }

    private void RefreshFreeEngineEntryVisibility() => UpdateServiceAvailability();

    // ================= Global translation-style selector =================

    /// <summary>
    /// Repaints the shared style selector from local state: the capability
    /// probe decides enablement and tooltip, and the authoritative active
    /// template provides the label. Safe to call any time; degrades quietly
    /// when local state is unreadable.
    /// </summary>
    internal void RefreshStyleSelector()
    {
        try
        {
            TranslationStyleMenu.ApplyTo(StyleSelectorButton);
            StyleSelectorLabel.Text = TranslationStyleMenu.ActiveLabel();
        }
        catch (Exception)
        {
            // The selector is additive UI; never break the workbench over it.
        }
    }


    private void StyleSelector_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button) return;
        RefreshStyleSelector();
        var menu = TranslationStyleMenu.Build(
            styleChosen: template => _ = ChooseStyleAsync(template),
            reportStatus: message => TranslateStatus.Text = message,
            managePrompts: () => OpenSettingsPage("Prompt"));
        if (menu is null) return;
        TranslationStyleMenu.Show(button, menu);
    }


    private async Task ChooseStyleAsync(PromptTemplateDto template)
    {
        var applied = await TranslationStyleMenu.ChooseStyleAsync(
            template,
            StyleSelectorLabel,
            message => TranslateStatus.Text = message,
            () => TranslateInput.Text?.Trim(),
            TranslateAsync);
        if (!applied)
        {
            RefreshStyleSelector();
        }
    }

    /// <summary>
    /// 计数器警告阈值：默认（自动）会话预算的 9/10。缓存一次，避免每次按键
    /// 都过 FFI；引擎配置了更小上下文时，真正的保护是提交前的显式预算拒绝，
    /// 而非这个提示色。测试与界面共用这一个事实源。
    /// </summary>
    internal static long SessionWarnThreshold()
    {
        if (_sessionWarnThreshold is { } cached)
        {
            return cached;
        }
        var budget = CoreBridge.PlanSessionBudget();
        _sessionWarnThreshold = budget.MaxSegmentChars * (long)budget.MaxSegments * 9 / 10;
        return _sessionWarnThreshold.Value;
    }

    private static long? _sessionWarnThreshold;

    private void TranslateInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        var length = TranslateInput.Text.Length;
        TranslateCounter.Text = $"{length} 字符";
        TranslateCounter.Visibility = Visibility.Visible;
        // 接近单次会话输入预算时计数变警告色，提前提示用户缩短或分批，
        // 而不是提交后才失败。整篇优先：默认预算下绝大多数长文仍是一次请求。
        TranslateCounter.SetResourceReference(TextBlock.ForegroundProperty,
            length >= SessionWarnThreshold()
                ? "WarningBrush" : "TextTertiaryBrush");
        CancelSummary();
        _summaryStreamText = string.Empty;
        _summaryComplete = false;
        _reading.ClearSummaryDisplay();
        if (_holdingSummary) ShowTranslationReading();
        if (_suppressSourceChange)
        {
            return;
        }
        if (_comparisonSlots.Count > 0)
        {
            if (length == 0)
            {
                if (_selectedRouteCount >= ComparisonSettings.MinActiveEngines)
                {
                    var routes = ResolveWorkbenchComparisonRoutes(_selectedRouteCount);
                    if (routes.Count >= ComparisonSettings.MinActiveEngines)
                    {
                        ShowIdleComparisonMatrix(routes);
                    }
                    else
                    {
                        ClearWorkbenchComparisonSlots();
                    }
                }
                else
                {
                    ClearWorkbenchComparisonSlots();
                }
            }
            else if (!string.Equals(TranslateInput.Text.Trim(), _comparisonSource, StringComparison.Ordinal))
            {
                _comparisonSourceDirty = true;
                UpdateComparisonSourceBanner();
                TranslateStatus.Text = "原文已修改，点击「重新对比」发起新请求";
            }
            else
            {
                _comparisonSourceDirty = false;
                UpdateComparisonSourceBanner();
                UpdateComparisonBatchStatus();
            }
            return;
        }
        if (_currentState.Phase != TranslateUiPhase.Idle)
        {
            // A changed source no longer describes the displayed result.
            // Fence queued callbacks and close result actions before they can
            // copy, speak or star the old translation against the new text.
            _translateOperation?.Cancel();
            var epoch = Interlocked.Increment(ref _currentEpoch);
            ApplyState(TranslateUiState.Initial with { Epoch = epoch });
        }
    }

    // ================= Language pair =================

    private void SourceLang_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_languageChangeSuspended) return;
        CancelSummary();
        if (_holdingSummary)
        {
            ShowTranslationReading();
        }
        PersistLanguagePair();
        ClearResultForLanguageChange();
        if (_translateOperation is null && _comparisonBatchCts is null && !string.IsNullOrWhiteSpace(TranslateInput.Text))
            _ = TranslateAsync();
    }

    private void TargetLang_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_languageChangeSuspended) return;
        CancelSummary();
        if (_holdingSummary)
        {
            ShowTranslationReading();
        }
        PersistLanguagePair();
        ClearResultForLanguageChange();
        if (_translateOperation is null && _comparisonBatchCts is null && !string.IsNullOrWhiteSpace(TranslateInput.Text))
            _ = TranslateAsync();
    }

    private void ClearResultForLanguageChange()
    {
        _summaryStreamText = string.Empty;
        _summaryComplete = false;
        _reading.ClearSummaryDisplay();
        _reading.CaptureTranslation(string.Empty, string.Empty);
        _holdingSummary = false;
        ShowTranslationChoice.IsChecked = true;
        if (_comparisonSlots.Count > 0)
        {
            ClearWorkbenchComparisonSlots();
            var cmpEpoch = Interlocked.Increment(ref _currentEpoch);
            ApplyState(TranslateUiState.Initial with { Epoch = cmpEpoch, StatusText = "语言已更新，点击翻译后生效" });
            return;
        }
        if (_currentState.Phase == TranslateUiPhase.Idle &&
            string.IsNullOrWhiteSpace(_currentState.FinalText) &&
            string.IsNullOrWhiteSpace(_currentState.StreamText))
        {
            return;
        }
        var epoch = Interlocked.Increment(ref _currentEpoch);
        ApplyState(TranslateUiState.Initial with { Epoch = epoch, StatusText = "语言已更新，点击翻译后生效" });
    }

    private void OnLanguagePairChanged(object? sender, EventArgs e)
    {
        if (!Dispatcher.HasShutdownStarted)
            _ = Dispatcher.BeginInvoke(new Action(() => { if (!_isUnloaded) SyncLanguagePair(); }));
    }

    private void SyncLanguagePair()
    {
        // Never relabel an in-flight result. The next request/activation will
        // adopt the global pair; own queued saves must not undo newer edits.
        if (_languageChangeSuspended || _languageSavesPending > 0 ||
            _translateOperation is not null || _summaryLifecycle.IsRunning) return;
        var settings = CoreBridge.GetSettings();
        var source = LanguageCatalog.ResolveSource(settings.SourceLanguage);
        var target = LanguageCatalog.ResolveTarget(settings.TargetLanguage);
        if (Equals(TranslateSourceLang.SelectedItem, source) && Equals(TranslateTargetLang.SelectedItem, target)) return;
        _languageChangeSuspended = true;
        try
        {
            TranslateSourceLang.SelectedItem = source;
            TranslateTargetLang.SelectedItem = target;
        }
        finally { _languageChangeSuspended = false; }
        CancelSummary();
        if (_holdingSummary) ShowTranslationReading();
        ClearResultForLanguageChange();
    }

    /// <summary>Persist only the pair, preserving concurrent privacy/engine updates.</summary>
    private async void PersistLanguagePair()
    {
        if (_languageChangeSuspended) return;
        var source = Helpers.SelectedLanguage(TranslateSourceLang, LanguageCatalog.Auto);
        var target = Helpers.SelectedLanguage(TranslateTargetLang, "zh-CN");
        _languageSavesPending++;
        var saved = false;
        try
        {
            await CoreBridge.UpdateSettingsAsync(settings => settings with
            {
                SourceLanguage = source,
                TargetLanguage = target,
            });
            saved = true;
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            if (!_isUnloaded) TranslateStatus.Text = "语言未能保存，请重试；当前窗口仍使用所选语言。";
        }
        finally
        {
            _languageSavesPending--;
            if (saved && !_isUnloaded) SyncLanguagePair();
        }
    }

    private void TranslateSwap_Click(object sender, RoutedEventArgs e)
    {
        CancelSummary();
        if (_holdingSummary)
        {
            ShowTranslationReading();
        }

        var (source, target) = LanguageCatalog.Swap(
            Helpers.SelectedLanguage(TranslateSourceLang, LanguageCatalog.Auto),
            Helpers.SelectedLanguage(TranslateTargetLang, "zh-CN"));

        _languageChangeSuspended = true;
        try
        {
            TranslateSourceLang.SelectedItem = LanguageCatalog.ResolveSource(source);
            TranslateTargetLang.SelectedItem = LanguageCatalog.ResolveTarget(target);
        }
        finally
        {
            _languageChangeSuspended = false;
        }
        PersistLanguagePair();

        var displayedTranslation = _comparisonSlots.Count > 0
            ? (PrimaryComparisonSlot()?.DisplayText ?? string.Empty)
            : (_currentState.Phase is TranslateUiPhase.Streaming or TranslateUiPhase.Finalizing
                ? _currentState.StreamText
                : TranslateResult.Text);
        var plain = MarkdownPresenter.ToPlainText(
            displayedTranslation,
            preserveListStructure: true);
        if (!string.IsNullOrWhiteSpace(plain))
        {
            TranslateInput.Text = plain;
            ClearWorkbenchComparisonSlots();
            var epoch = Interlocked.Increment(ref _currentEpoch);
            ApplyState(TranslateUiState.Initial with { Epoch = epoch });
        }

        if (!string.IsNullOrWhiteSpace(TranslateInput.Text))
            _ = TranslateAsync();
    }

    // ================= Result actions =================

    private void TranslateSourceSpeak_Click(object sender, RoutedEventArgs e) =>
        SpeakOrStop(TranslateInput.Text, Helpers.SelectedLanguage(TranslateSourceLang, LanguageCatalog.Auto));

    private void TranslateResultSpeak_Click(object sender, RoutedEventArgs e)
    {
        if (_comparisonSlots.Count > 0)
        {
            if (PrimaryComparisonSlot() is { } slot && !string.IsNullOrWhiteSpace(slot.DisplayText))
            {
                SpeakOrStop(
                    MarkdownPresenter.ToPlainText(slot.DisplayText),
                    Helpers.SelectedLanguage(TranslateTargetLang, "zh-CN"));
            }
            return;
        }
        if (_holdingSummary ? !_summaryComplete : !_currentState.AreResultActionsEnabled) return;
        SpeakOrStop(MarkdownPresenter.ToPlainText(
            _holdingSummary ? _summaryStreamText : TranslateResult.Text),
            Helpers.SelectedLanguage(TranslateTargetLang, "zh-CN"));
    }

    private void SpeakOrStop(string text, string languageTag)
    {
        if (TtsService.IsSpeaking)
        {
            TtsService.Stop();
            return;
        }
        TtsService.Speak(text, languageTag);
    }

    private void TranslateSourceCopy_Click(object sender, RoutedEventArgs e) => _ = CopySourceToClipboardAsync();

    private void TranslateResultCopy_Click(object sender, RoutedEventArgs e) => _ = CopyResultToClipboardAsync();

    private async void TranslateStar_Click(object sender, RoutedEventArgs e)
    {
        if (_comparisonSlots.Count > 0)
        {
            if (_vocabulary is null)
            {
                TranslateStatus.Text = "生词本不可用。";
                return;
            }
            var cmpSlot = PrimaryComparisonSlot();
            var cmpSource = TranslateInput.Text.Trim();
            var cmpTranslation = cmpSlot?.DisplayText.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(cmpSource) || string.IsNullOrWhiteSpace(cmpTranslation) ||
                cmpSlot?.Stage is not (ComparisonSlotStage.Completed or ComparisonSlotStage.Partial))
            {
                TranslateStatus.Text = "先翻译一段内容再收藏。";
                return;
            }
            var cmpSourceLang = Helpers.SelectedLanguage(TranslateSourceLang, LanguageCatalog.Auto);
            var cmpTargetLang = Helpers.SelectedLanguage(TranslateTargetLang, "zh-CN");
            var cmpResult = await _vocabulary.ToggleStarAsync(
                cmpSource, cmpTranslation, string.Empty, string.Empty, cmpSourceLang, cmpTargetLang);
            if (cmpResult.Persisted)
            {
                UpdateStarVisualState(cmpResult.Starred);
            }
            TranslateStatus.Text = cmpResult.Persisted
                ? (cmpResult.Starred ? "已加入生词本" : "已从生词本移除")
                : cmpResult.DescribeFailureZh();
            return;
        }
        if (_holdingSummary || !_currentState.AreResultActionsEnabled) return;
        if (_vocabulary is null)
        {
            TranslateStatus.Text = "生词本不可用。";
            return;
        }
        var source = TranslateInput.Text.Trim();
        var translation = TranslateResult.Text.Trim();
        if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(translation))
        {
            TranslateStatus.Text = "先翻译一段内容再收藏。";
            return;
        }
        var sourceLang = Helpers.SelectedLanguage(TranslateSourceLang, LanguageCatalog.Auto);
        var targetLang = Helpers.SelectedLanguage(TranslateTargetLang, "zh-CN");
        var result = await _vocabulary.ToggleStarAsync(source, translation, string.Empty, string.Empty, sourceLang, targetLang);
        if (result.Persisted)
        {
            UpdateStarVisualState(result.Starred);
        }
        TranslateStatus.Text = result.Persisted
            ? (result.Starred ? "已加入生词本" : "已从生词本移除")
            : result.DescribeFailureZh();
    }

    private void TranslateMergeLines_Click(object sender, RoutedEventArgs e)
    {
        var text = TranslateInput.Text;
        if (string.IsNullOrWhiteSpace(text)) return;
        var merged = TranslationPanelWindow.MergeHardLineBreaks(text);
        if (merged == text)
        {
            return;
        }
        TranslateInput.Text = merged;
        TranslateStatus.Text = "已合并断行。";
    }

    private async Task CopySourceToClipboardAsync()
    {
        if (await Helpers.CopyToClipboardAsync(TranslateInput.Text))
        {
            TranslateStatus.Text = "已复制原文。";
            _ = FlashCopyCheckAsync(TranslateSourceCopyIcon);
        }
        else
        {
            TranslateStatus.Text = "复制失败，剪贴板被占用";
        }
    }

    private async Task CopyResultToClipboardAsync()
    {
        if (TranslateResultCopyButton.IsEnabled != true) return;
        if (_comparisonSlots.Count > 0)
        {
            if (PrimaryComparisonSlot() is { } slot && !string.IsNullOrWhiteSpace(slot.DisplayText))
            {
                var cmpPlain = MarkdownPresenter.ToPlainText(slot.DisplayText, preserveListStructure: true);
                if (await Helpers.CopyToClipboardAsync(cmpPlain))
                {
                    TranslateStatus.Text = $"已复制 {slot.EngineName} 译文。";
                    _ = FlashCopyCheckAsync(TranslateResultCopyIcon);
                }
                else
                {
                    TranslateStatus.Text = "复制失败，剪贴板被占用";
                }
            }
            return;
        }
        var summaryView = _holdingSummary;
        var generation = _summaryViewGeneration;
        var epoch = _currentEpoch;
        // Same formatter as the floating panel and quick search so every
        // entry point copies the identical agreed plain text.
        var clean = MarkdownPresenter.ToPlainText(
            _holdingSummary ? _summaryStreamText : TranslateResult.Text, preserveListStructure: true);
        var copied = await Helpers.CopyToClipboardAsync(clean);
        if (_isUnloaded || summaryView != _holdingSummary ||
            generation != _summaryViewGeneration || epoch != _currentEpoch) return;
        if (copied)
        {
            TranslateStatus.Text = summaryView
                ? (!_summaryComplete && !_summaryLifecycle.IsRunning ? "内容不完整 · 已复制要点。" : "已复制要点。")
                : "已复制译文。";
            _ = FlashCopyCheckAsync(TranslateResultCopyIcon);
        }
        else
        {
            TranslateStatus.Text = "复制失败，剪贴板被占用";
        }
    }

    private async Task FlashCopyCheckAsync(System.Windows.Shapes.Path? icon)
    {
        if (icon is null) return;
        var isMainCopy = ReferenceEquals(icon, TranslateResultCopyIcon);
        try
        {
            if (TryFindResource("IconCheck") is System.Windows.Media.Geometry checkGeometry)
            {
                icon.Data = checkGeometry;
            }
            icon.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "SuccessBrush");
            if (isMainCopy && TranslateResultCopyLabel is not null)
            {
                TranslateResultCopyLabel.Text = "已复制";
            }
            await Task.Delay(1400);
            if (_isUnloaded) return;
            if (TryFindResource("IconCopy") is System.Windows.Media.Geometry copyGeometry)
            {
                icon.Data = copyGeometry;
            }
            icon.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "TextSecondaryBrush");
            if (isMainCopy && TranslateResultCopyLabel is not null)
            {
                TranslateResultCopyLabel.Text = "复制";
            }
        }
        catch
        {
        }
    }

    // 术语芯片与浮窗（TermChip_Click）行为一致：点击复制，成功/失败都落在
    // 状态栏，不给系统弹窗。
    private async void TranslateTermChip_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as System.Windows.Controls.Button)?.Content is not string term ||
            string.IsNullOrWhiteSpace(term))
        {
            return;
        }
        TranslateStatus.Text = await Helpers.CopyToClipboardAsync(term)
            ? $"已复制术语：{term}"
            : "复制失败，剪贴板被占用";
    }

    private void TranslateClear_Click(object sender, RoutedEventArgs e)
    {
        _translateOperation?.Cancel();
        _translateOperation?.Dispose();
        _translateOperation = null;
        ClearWorkbenchComparisonSlots();
        CancelSummary();
        _holdingSummary = false;
        _reading.ClearSummaryDisplay();
        _summaryStreamText = string.Empty;
        _summaryComplete = false;
        var epoch = Interlocked.Increment(ref _currentEpoch);
        ApplyState(TranslateUiState.Initial with { Epoch = epoch });
        UpdateStarVisualState(false);
        TranslateInput.Clear();
        TranslateInput.Focus();
    }

    private void RestoreSession_Click(object sender, RoutedEventArgs e)
    {
        var sessions = App.SharedSessionStore.GetAll();
        RefreshRestoreSessionAffordance();
        if (sessions.Count == 0)
        {
            TranslateStatus.Text = "暂无暂存的会话。";
            return;
        }

        var menu = new System.Windows.Controls.ContextMenu();
        foreach (var s in sessions)
        {
            var item = new System.Windows.Controls.MenuItem { Header = s.Summary() };
            item.Click += (_, _) =>
            {
                FocusTranslate(
                    s.SourceText, s.TargetLanguage, s.SourceLanguage,
                    s.ResultText, s.State, s.ExplanationText);
                TranslateStatus.Text = "已恢复暂存会话（未重发）";
            };
            menu.Items.Add(item);
        }
        menu.Items.Add(new System.Windows.Controls.Separator());
        var clearItem = new System.Windows.Controls.MenuItem { Header = "清空所有暂存会话" };
        clearItem.Click += (_, _) =>
        {
            App.SharedSessionStore.Clear();
            RefreshRestoreSessionAffordance();
            TranslateStatus.Text = "已清空暂存的翻译。";
        };
        menu.Items.Add(clearItem);

        menu.PlacementTarget = RestoreSessionButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.HorizontalOffset = -10;
        menu.VerticalOffset = -2;
        _restoreMenu = menu;
        menu.Closed += (_, _) => { if (ReferenceEquals(_restoreMenu, menu)) _restoreMenu = null; };
        menu.IsOpen = true;
    }

    private System.Windows.Controls.ContextMenu? _restoreMenu;

    /// <summary>
    /// 恢复暂存按钮按会话仓的真实库存决定显示状态：有暂存可恢复时可用，
    /// 空仓时禁用并说明原因（按钮保持可见，避免工具栏布局跳动）。
    /// </summary>
    private void RefreshRestoreSessionAffordance()
    {
        if (RestoreSessionButton is null)
        {
            return;
        }
        var hasSessions = App.SharedSessionStore.GetAll().Count > 0;
        RestoreSessionButton.IsEnabled = hasSessions;
        RestoreSessionButton.ToolTip = hasSessions
            ? "从暂存的翻译恢复最近未完成或刚关闭的会话（最多5条）"
            : "暂存为空；翻译结束或载入内容后自动暂存";
    }

    /// <summary>
    /// N01 honesty for the preserved workbench draft: an untranslated draft
    /// must never be recorded as a Completed session. The session model has
    /// no Draft state, so the most honest compatible representation wins —
    /// Cancelled with no result text (a Draft state would take precedence if
    /// the model ever grows one). Partial or failed text is kept, but the
    /// state says so and <c>IsPartial</c> flags it, so restoring can never
    /// open the full result actions for content that was never finished.
    /// </summary>
    internal static (TranslationSessionState State, string? ResultText, string? ExplanationText, bool IsPartial) DraftSnapshotFor(TranslateUiState current)
    {
        var result = current.FinalText;
        var hasResult = !string.IsNullOrWhiteSpace(result);
        var explanation = !string.IsNullOrWhiteSpace(current.ExplanationText) ? current.ExplanationText : null;

        if (current.Phase == TranslateUiPhase.Completed && hasResult)
        {
            return (TranslationSessionState.Completed, result, explanation, IsPartial: false);
        }
        if (current.Phase == TranslateUiPhase.Failed)
        {
            return (TranslationSessionState.Failed, hasResult ? result : null, hasResult ? explanation : null, IsPartial: hasResult);
        }
        // Pure drafts, cancellations and partials: Cancelled — never Completed.
        return (TranslationSessionState.Cancelled, hasResult ? result : null, hasResult ? explanation : null, IsPartial: hasResult);
    }

    /// <summary>Pre-fills the translate page; also receives an expanded panel session.</summary>
    /// <param name="storedState">
    /// State of the stored session the translation comes from, when known.
    /// Only a genuinely Completed session opens the full result actions on
    /// restore; partial/cancelled/failed snapshots restore their text and allow
    /// manual copy only. Speech and starring require a completed translation.
    /// </param>
    /// <param name="explanation">Explanation/notes carried with the loaded entry, if any.</param>
    /// <param name="badge">Optional badge text for the loaded entry (e.g. 历史记录/生词本).</param>
    internal void FocusTranslate(
        string? initialText = null,
        string? targetLang = null,
        string? sourceLang = null,
        string? existingTranslation = null,
        TranslationSessionState? storedState = null,
        string? explanation = null,
        string? badge = null)
    {
        if (!string.IsNullOrWhiteSpace(initialText))
        {
            if (!string.IsNullOrWhiteSpace(TranslateInput.Text) && TranslateInput.Text != initialText)
            {
                // N01: Preserve the workbench draft in the session store before
                // overwriting — with the honest state, never a fake Completed
                // for an untranslated draft. A rejected stash BLOCKS the
                // overwrite: silently losing the user's draft is worse than
                // keeping it, so the reason is shown instead.
                var draft = DraftSnapshotFor(_currentState);
                var draftSession = StoredSession.Create(
                    sessionId: null,
                    origin: SessionOrigin.Workbench,
                    sourceText: TranslateInput.Text,
                    sourceLang: Helpers.SelectedLanguage(TranslateSourceLang, "auto"),
                    targetLang: Helpers.SelectedLanguage(TranslateTargetLang, "zh-CN"),
                    engineProfileId: null,
                    engineName: null,
                    state: draft.State,
                    resultText: draft.ResultText,
                    explanationText: draft.ExplanationText,
                    isPartial: draft.IsPartial
                );
                if (!App.SharedSessionStore.TryStore(draftSession, out var draftRejection))
                {
                    TranslateStatus.Text =
                        $"未能暂存当前草稿，已保留工作台内容：{draftRejection ?? "暂存的翻译暂不可用"}。";
                    TranslateInput.Focus();
                    return;
                }
            }
        }
        if (!string.IsNullOrWhiteSpace(initialText) || existingTranslation is not null || storedState is not null)
        {
            _translateOperation?.Cancel();
            _translateOperation?.Dispose();
            _translateOperation = null;
            _selectedRouteCount = 1;
            _workbenchComparisonOverride = false;
            SyncRouteSegmentButtons(1);
            ClearWorkbenchComparisonSlots();
            CancelSummary();
            _holdingSummary = false;
            _reading.ClearSummaryDisplay();
            _summaryStreamText = string.Empty;
            _summaryComplete = false;
            _reading.CaptureTranslation(string.Empty, string.Empty);
            ShowTranslationChoice.IsChecked = true;
            var epoch = Interlocked.Increment(ref _currentEpoch);
            ApplyState(TranslateUiState.Initial with { Epoch = epoch });
            if (!string.IsNullOrWhiteSpace(initialText)) TranslateInput.Text = initialText;
        }
        _languageChangeSuspended = true;
        try
        {
            // Loading an entry only borrows the dropdowns: suspension keeps
            // the pair from being persisted as the global default.
            if (!string.IsNullOrWhiteSpace(sourceLang))
            {
                TranslateSourceLang.SelectedItem = LanguageCatalog.ResolveSource(sourceLang);
            }
            if (!string.IsNullOrWhiteSpace(targetLang))
            {
                TranslateTargetLang.SelectedItem = LanguageCatalog.ResolveTarget(targetLang);
            }
        }
        finally
        {
            _languageChangeSuspended = false;
        }
        if (existingTranslation is not null || storedState is not null)
        {
            // A restored text is only a finished result when the stored
            // session says so (callers that predate the state parameter
            // count as finished); unfinished text allows manual copy only.
            var isFinishedResult = storedState is null || storedState == TranslationSessionState.Completed;
            var restoredText = existingTranslation ?? string.Empty;
            var epoch = Interlocked.Increment(ref _currentEpoch);
            ApplyState(TranslateUiState.Initial with
            {
                Epoch = epoch,
                Phase = isFinishedResult ? TranslateUiPhase.Completed
                    : string.IsNullOrWhiteSpace(restoredText) ? TranslateUiPhase.Cancelled : TranslateUiPhase.Partial,
                FinalText = restoredText,
                BadgeText = badge ?? (isFinishedResult
                    ? "已展开的译文"
                    : storedState == TranslationSessionState.Failed ? "未完成" : "内容不完整"),
                StatusText = isFinishedResult
                    ? (badge is null ? "已载入，未重译" : "已载入记录。")
                    : "已恢复暂存会话（未重发）",
                AreResultActionsEnabled = isFinishedResult && !string.IsNullOrWhiteSpace(restoredText),
                IsPartialIncomplete = !isFinishedResult,
                ExplanationText = explanation ?? string.Empty,
                IsExplanationVisible = !string.IsNullOrWhiteSpace(explanation),
            });
        }
        TranslateInput.Focus();
        TranslateInput.CaretIndex = TranslateInput.Text.Length;
        RefreshStarState();
        RefreshRestoreSessionAffordance();
    }

    // ================= First-run onboarding (non-blocking, in-workbench) =================
    //
    // 最小闭环：工作台内联的三步引导条（非模态、可跳过）。第一步复用空态
    // 卡的「添加翻译引擎」路径；完成或跳过由 shell 持久化
    // HasCompletedOnboarding（MainWindow.CompleteOnboarding），设置 → 通用
    // 提供「重新显示引导」入口。绝不弹窗、绝不打断翻译。

    private int _onboardingStep;

    /// <summary>Persisted by the shell (MainWindow) when the guide is completed or skipped.</summary>
    internal Action? CompleteOnboarding { get; set; }

    internal bool IsOnboardingActive => OnboardingBanner is { Visibility: Visibility.Visible };

    internal void BeginOnboarding()
    {
        _onboardingStep = 1;
        ShowOnboardingStep();
    }

    internal void EndOnboarding()
    {
        if (OnboardingBanner is not null)
        {
            OnboardingBanner.Visibility = Visibility.Collapsed;
        }
    }

    private void ShowOnboardingStep()
    {
        var hotkeys = ReadHotkeySummary();
        (string label, string title, string description, string primary) = _onboardingStep switch
        {
            1 => ("引导 1 / 3",
                  "选择翻译引擎",
                  "添加自己的服务，或允许公共翻译。",
                  "添加引擎"),
            2 => ("引导 2 / 3",
                  "记住两个快捷键",
                  $"划词 {hotkeys.selection} · 截图 {hotkeys.screenshot}",
                  "下一步"),
            _ => ("引导 3 / 3",
                  "开始第一次翻译",
                  $"输入文本，按 {InterfaceKeys.TranslateKeyName} 翻译。",
                  "完成引导"),
        };
        OnboardingStepLabel.Text = label;
        OnboardingTitle.Text = title;
        OnboardingDescription.Text = description;
        OnboardingPrimaryButton.Content = primary;
        // FirstRunWindow owns first-run onboarding; keep the duplicate banner collapsed.
        OnboardingBanner.Visibility = Visibility.Collapsed;
    }

    private static (string selection, string screenshot) ReadHotkeySummary()
    {
        try
        {
            var settings = ShellSettingsStore.Load();
            return (settings.SelectionHotkey?.DisplayName ?? "Ctrl+Alt+W",
                    settings.ScreenshotHotkey?.DisplayName ?? "Ctrl+Alt+Space");
        }
        catch
        {
            return ("Ctrl+Alt+W", "Ctrl+Alt+Space");
        }
    }

    private void OnboardingPrimary_Click(object sender, RoutedEventArgs e)
    {
        switch (_onboardingStep)
        {
            case 1:
                // 复用空态卡完全相同的导航路径：只导航，不探测网络、不改授权。
                OpenAddEngine_Click(sender, e);
                AdvanceOnboarding();
                break;
            case 2:
                AdvanceOnboarding();
                break;
            default:
                CompleteOnboardingRun();
                break;
        }
    }

    private void OnboardingSkip_Click(object sender, RoutedEventArgs e) => CompleteOnboardingRun();

    private void AdvanceOnboarding()
    {
        if (_onboardingStep >= 3)
        {
            CompleteOnboardingRun();
            return;
        }
        _onboardingStep++;
        ShowOnboardingStep();
    }

    private void CompleteOnboardingRun()
    {
        EndOnboarding();
        CompleteOnboarding?.Invoke();
    }

    // ================= Side-by-side multi-engine comparison workbench =================

    private sealed class WorkbenchComparisonSlot
    {
        public required int Index { get; init; }
        public required long ActiveAttemptId { get; set; }
        public required ComparisonEngineRef Reference { get; init; }
        public ComparisonRouteSnapshot? Route { get; set; }
        public required string EngineName { get; set; }
        public string? ShortDetail { get; set; }
        public ComparisonSlotStage Stage { get; set; } = ComparisonSlotStage.Waiting;
        public string StreamedText { get; set; } = string.Empty;
        public string FinalText { get; set; } = string.Empty;
        public string? Explanation { get; set; }
        public string? ErrorMessage { get; set; }
        public ulong? ElapsedMs { get; set; }
        public long LastStreamRenderTicks { get; set; }
        public TranslationSession? Session { get; set; }
        public CancellationTokenSource? RetryCts { get; set; }

        public required Border RootCard { get; init; }
        public required Border BrandBadge { get; init; }
        public required Path BrandIcon { get; init; }
        public required TextBlock EngineNameBlock { get; init; }
        public required TextBlock DetailBlock { get; init; }
        public required Ellipse StatusDot { get; init; }
        public required TextBlock StatusTextBlock { get; init; }
        public required Button ActionButton { get; init; }
        public required Button SpeakButton { get; init; }
        public required Path SpeakIcon { get; init; }
        public required Button CopyButton { get; init; }
        public required Path CopyIcon { get; init; }
        public required TextBlock PlaceholderBlock { get; init; }
        public required TextBox BodyTextBox { get; init; }
        public required RichTextBox BodyRichBox { get; init; }
        public required Border ErrorBanner { get; init; }
        public required TextBlock ErrorTextBlock { get; init; }
        public required StackPanel ExplanationPanel { get; init; }
        public required TextBlock ExplanationBlock { get; init; }
        public required Button AdoptButton { get; init; }
        public required Button SummaryButton { get; init; }
        public required Border SummaryPanel { get; init; }
        public required TextBlock SummaryTextBlock { get; init; }
        public required StackPanel GlossaryPanel { get; init; }
        public string? SummaryText { get; set; }
        public bool IsSummaryExpanded { get; set; }
        public bool IsSummaryLoading { get; set; }
        public string? SummaryError { get; set; }
        public CancellationTokenSource? SummaryCts { get; set; }

        public string DisplayText => !string.IsNullOrEmpty(FinalText) ? FinalText : StreamedText;
    }

    private bool? _workbenchComparisonOverride;
    private bool _lastKnownGlobalComparisonActive;
    private CancellationTokenSource? _comparisonBatchCts;
    private long _comparisonAttemptCounter;
    private readonly List<WorkbenchComparisonSlot> _comparisonSlots = [];
    private int _selectedComparisonIndex;
    private string _comparisonSource = string.Empty;
    private string _comparisonSourceLang = LanguageCatalog.Auto;
    private string _comparisonTargetLang = "zh-CN";

    private static bool ReadGlobalComparisonActive()
    {
        try
        {
            return ComparisonSettings.NormalizeOrEmpty(ShellSettingsStore.Load().TranslationComparison).IsComparisonActive;
        }
        catch
        {
            return false;
        }
    }

    private bool IsWorkbenchComparisonActive() =>
        _workbenchComparisonOverride ?? ReadGlobalComparisonActive();

    private void TargetEditorCell_SizeChanged(object sender, SizeChangedEventArgs e) =>
        UpdateComparisonGridColumns();

    private void UpdateComparisonGridColumns()
    {
        if (TargetEditorCell is null)
        {
            return;
        }
        var width = TargetEditorCell.ActualWidth;
        var count = _comparisonSlots.Count;
        int next;
        if (_stacked || (width > 0 && width < 560) || (count >= 3 && width > 0 && width < 780))
        {
            next = 1;
        }
        else if (count == 3)
        {
            next = 3;
        }
        else
        {
            next = 2;
        }
        if (ComparisonColumns != next)
        {
            ComparisonColumns = next;
        }
        ApplyComparisonMatrixBorders();
    }

    private void UpdateComparisonToggleVisual()
    {
        if (CompareToggleButton is not null)
        {
            var active = IsWorkbenchComparisonActive();
            if (active)
            {
                CompareToggleButton.SetResourceReference(Button.BackgroundProperty, "AccentSoftBrush");
                CompareToggleButton.SetResourceReference(Button.BorderBrushProperty, "AccentBorderBrush");
                CompareToggleButton.SetResourceReference(Button.ForegroundProperty, "AccentBrush");
            }
            else
            {
                CompareToggleButton.ClearValue(Button.BackgroundProperty);
                CompareToggleButton.ClearValue(Button.BorderBrushProperty);
                CompareToggleButton.ClearValue(Button.ForegroundProperty);
            }
            CompareToggleButton.ToolTip = active
                ? "当前为多引擎并排对比模式（点击切回单引擎视图）"
                : "开启工作台多引擎并排对比";
        }

        if (ComparisonRoutePill is not null)
        {
            ComparisonRoutePill.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateComparisonSurfaceVisibility()
    {
        var showCards = _comparisonSlots.Count > 0;
        if (!showCards)
        {
            _comparisonSourceExpanded = false;
            _comparisonSourceDirty = false;
        }
        if (ComparisonResultScroll is not null)
        {
            ComparisonResultScroll.Visibility = showCards ? Visibility.Visible : Visibility.Collapsed;
        }
        if (TranslateResultScroll is not null)
        {
            TranslateResultScroll.Visibility = showCards ? Visibility.Collapsed : Visibility.Visible;
        }
        UpdateComparisonSourceBanner();
        RebuildPaneGridLayout();
        UpdateSummaryCapabilityVisuals();
        UpdateComparisonToggleVisual();
        UpdateComparisonFooterActions();
        UpdateReadingToolbarControls(_currentState);
    }

    private void UpdateComparisonSourceBanner()
    {
        if (ComparisonSourceBanner is null)
        {
            return;
        }
        if (_comparisonSlots.Count == 0)
        {
            ComparisonSourceBanner.Visibility = Visibility.Collapsed;
            return;
        }
        var raw = !string.IsNullOrEmpty(TranslateInput.Text) ? TranslateInput.Text : _comparisonSource;
        var singleLine = raw.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ').Trim();
        ComparisonSourcePreview.Text = singleLine;
        var matchedGlossary = FindMatchedGlossaryEntries(raw);
        ComparisonSourceMeta.Text = matchedGlossary.Count > 0
            ? $"{raw.Length} 字符 · 命中术语 {matchedGlossary.Count} 条"
            : $"{raw.Length} 字符";
        ComparisonRetranslateButton.Visibility = _comparisonSourceDirty
            ? Visibility.Visible
            : Visibility.Collapsed;
        ComparisonSourceToggleLabel.Text = _comparisonSourceExpanded ? "收起原文" : "展开编辑";
        AutomationProperties.SetName(ComparisonSourceToggleButton, _comparisonSourceExpanded ? "收起原文" : "展开编辑原文");
        if (TryFindResource(_comparisonSourceExpanded ? "IconCollapse" : "IconChevronDown") is Geometry toggleGeo)
        {
            ComparisonSourceToggleIcon.Data = toggleGeo;
        }
    }

    private void ComparisonSourceToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_comparisonSlots.Count == 0)
        {
            return;
        }
        _comparisonSourceExpanded = !_comparisonSourceExpanded;
        UpdateComparisonSourceBanner();
        RebuildPaneGridLayout();
        if (_comparisonSourceExpanded)
        {
            TranslateInput.Focus();
            TranslateInput.CaretIndex = TranslateInput.Text.Length;
        }
    }

    private async void ComparisonRetranslate_Click(object sender, RoutedEventArgs e)
    {
        _comparisonSourceDirty = false;
        _comparisonSourceExpanded = false;
        await TranslateAsync();
    }

    private async void CompareToggle_Click(object sender, RoutedEventArgs e)
    {
        var nextActive = !IsWorkbenchComparisonActive();
        if (!nextActive)
        {
            _workbenchComparisonOverride = false;
            ClearWorkbenchComparisonSlots();
            var epoch = Interlocked.Increment(ref _currentEpoch);
            ApplyState(TranslateUiState.Initial with { Epoch = epoch });
            UpdateComparisonToggleVisual();
            return;
        }

        var routes = ResolveWorkbenchComparisonRoutes();
        if (routes.Count < ComparisonSettings.MinActiveEngines)
        {
            _workbenchComparisonOverride = false;
            UpdateComparisonToggleVisual();
            TranslateStatus.Text = "可用引擎不足 2 个，请先在「设置 → 引擎」配置或允许公共翻译";
            return;
        }

        _workbenchComparisonOverride = true;
        UpdateComparisonToggleVisual();
        if (!string.IsNullOrWhiteSpace(TranslateInput.Text))
        {
            await TranslateAsync();
        }
        else
        {
            TranslateStatus.Text = $"已开启多引擎并排对比（{routes.Count} 路）";
        }
    }

    private IReadOnlyList<ComparisonRouteSnapshot> ResolveWorkbenchComparisonRoutes(int? maxRoutes = null)
    {
        if (_coordinator is null)
        {
            return [];
        }
        var targetCount = maxRoutes is { } requested
            ? Math.Clamp(requested, ComparisonSettings.MinActiveEngines, ComparisonSettings.MaxEngines)
            : ComparisonSettings.MaxEngines;
        try
        {
            var shell = ShellSettingsStore.Load();
            var configured = ComparisonSettings.NormalizeOrEmpty(shell.TranslationComparison);
            var candidates = new List<ComparisonEngineRef>(targetCount);
            var config = ProfileManager.Load();
            var customApis = CustomTranslationApi.LoadAll();

            void TryAdd(ComparisonEngineRef item, bool bypassAvailabilityCheck = false)
            {
                if (candidates.Count >= targetCount) return;
                if (candidates.Any(x => x.CanonicalKey == item.CanonicalKey)) return;
                if (!bypassAvailabilityCheck && !ProfileManager.IsComparisonRefAvailable(item, config, shell)) return;
                candidates.Add(item);
            }

            if ((configured.Engines?.Count ?? 0) >= ComparisonSettings.MinActiveEngines)
            {
                foreach (var engine in configured.Engines!)
                {
                    TryAdd(engine, bypassAvailabilityCheck: true);
                }
                if (maxRoutes is null || candidates.Count >= targetCount)
                {
                    return _coordinator.ResolveComparisonRoutes(new ComparisonSettings(true, candidates));
                }
            }

            if (!config.PreferFreeEngine && config.TryGetActiveProfile() is { } active &&
                active.SupportsText && active.IsEnabled)
            {
                TryAdd(ComparisonEngineRef.ForProfile(active.Id));
            }
            else if (shell.FreeEngineProvider == FreeEngineProvider.Custom)
            {
                var custom = CustomTranslationApi.LoadActive(shell.ActiveCustomTranslationApiId);
                if (custom.IsEnabled && !string.IsNullOrWhiteSpace(custom.Endpoint))
                {
                    TryAdd(ComparisonEngineRef.ForCustomApi(custom.Id));
                }
            }
            else if (ComparisonEngineRef.IsSupportedFreeProvider(shell.FreeEngineProvider))
            {
                TryAdd(ComparisonEngineRef.ForFreeProvider(shell.FreeEngineProvider));
            }

            foreach (var p in config.Profiles.Where(p => p.SupportsText && p.IsEnabled && ProfileManager.IsTextEngineExecutable(p)))
            {
                TryAdd(ComparisonEngineRef.ForProfile(p.Id));
            }
            foreach (var c in customApis.Where(c => c.IsEnabled && !string.IsNullOrWhiteSpace(c.Endpoint)))
            {
                TryAdd(ComparisonEngineRef.ForCustomApi(c.Id));
            }
            foreach (var fp in new[]
                     {
                         FreeEngineProvider.Bing,
                         FreeEngineProvider.Youdao,
                         FreeEngineProvider.Google,
                         FreeEngineProvider.MyMemory,
                     })
            {
                TryAdd(ComparisonEngineRef.ForFreeProvider(fp));
            }

            if (candidates.Count < ComparisonSettings.MinActiveEngines)
            {
                return [];
            }
            return _coordinator.ResolveComparisonRoutes(new ComparisonSettings(true, candidates));
        }
        catch
        {
            return [];
        }
    }

    private void CancelWorkbenchComparisonWork()
    {
        var batch = _comparisonBatchCts;
        _comparisonBatchCts = null;
        if (batch is not null)
        {
            try { batch.Cancel(); }
            catch (ObjectDisposedException) { }
            batch.Dispose();
        }
        foreach (var slot in _comparisonSlots)
        {
            var retry = slot.RetryCts;
            slot.RetryCts = null;
            if (retry is not null)
            {
                try { retry.Cancel(); }
                catch (ObjectDisposedException) { }
                retry.Dispose();
            }
            var summaryCts = slot.SummaryCts;
            slot.SummaryCts = null;
            if (summaryCts is not null)
            {
                try { summaryCts.Cancel(); }
                catch (ObjectDisposedException) { }
                summaryCts.Dispose();
            }
        }
    }

    private void ClearWorkbenchComparisonSlots()
    {
        CancelWorkbenchComparisonWork();
        _comparisonSlots.Clear();
        _selectedComparisonIndex = 0;
        if (ComparisonCardsControl is not null)
        {
            ComparisonCardsControl.ItemsSource = null;
        }
        UpdateComparisonSurfaceVisibility();
    }

    private async Task TranslateComparisonWorkbenchAsync(
        string source,
        IReadOnlyList<ComparisonRouteSnapshot> routes)
    {
        if (_coordinator is null)
        {
            return;
        }

        var sourceLang = Helpers.SelectedLanguage(TranslateSourceLang, LanguageCatalog.Auto);
        var targetLang = Helpers.SelectedLanguage(TranslateTargetLang, "zh-CN");
        if (LanguageCatalog.Normalize(sourceLang) == LanguageCatalog.Auto)
        {
            var autoTarget = LanguageCatalog.ResolveAutoTarget(source, targetLang);
            if (autoTarget != targetLang)
            {
                targetLang = autoTarget;
                _languageChangeSuspended = true;
                try { TranslateTargetLang.SelectedItem = LanguageCatalog.ResolveTarget(targetLang); }
                finally { _languageChangeSuspended = false; }
                PersistLanguagePair();
            }
        }

        var epoch = Interlocked.Increment(ref _currentEpoch);
        _translateOperation?.Cancel();
        _translateOperation?.Dispose();
        _translateOperation = null;
        CancelSummary();
        _holdingSummary = false;
        _reading.ClearSummaryDisplay();
        CancelWorkbenchComparisonWork();

        var batchCts = new CancellationTokenSource();
        _comparisonBatchCts = batchCts;
        var attemptId = Interlocked.Increment(ref _comparisonAttemptCounter);

        _comparisonSource = source;
        _comparisonSourceLang = sourceLang;
        _comparisonTargetLang = targetLang;
        _selectedComparisonIndex = 0;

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
            RenderWorkbenchComparisonSlot(slot);
            _comparisonSlots.Add(slot);
            cards.Add(slot.RootCard);
        }

        ComparisonCardsControl.ItemsSource = cards;
        UpdateComparisonGridColumns();
        UpdateComparisonSurfaceVisibility();
        ApplyComparisonMatrixBorders();
        ComparisonResultScroll.ScrollToTop();

        TranslateProgress.Visibility = Visibility.Visible;
        TranslateStreamIndicator.Visibility = Visibility.Visible;
        TranslateButton.IsEnabled = false;
        TranslateSourceLang.IsEnabled = false;
        TranslateTargetLang.IsEnabled = false;
        UpdateComparisonBatchStatus();

        var trace = new InteractionTrace("workbench-comparison");
        trace.Mark(TracePoint.DispatcherEntered);
        var progress = new Progress<ComparisonSlotUpdate>(ApplyWorkbenchComparisonUpdate);

        try
        {
            await _coordinator.TranslateComparisonTextAsync(
                source,
                sourceLang,
                targetLang,
                TranslationInputSource.Manual,
                resolvedRoutes: routes,
                epoch: epoch,
                attemptId: attemptId,
                progress: progress,
                cancellationToken: batchCts.Token,
                trace: trace);
        }
        catch (OperationCanceledException)
        {
            if (!_isUnloaded && epoch == _currentEpoch)
            {
                foreach (var slot in _comparisonSlots)
                {
                    if (slot.Stage is ComparisonSlotStage.Waiting or ComparisonSlotStage.Streaming)
                    {
                        slot.Stage = ComparisonSlotStage.Cancelled;
                        RenderWorkbenchComparisonSlot(slot);
                    }
                }
            }
        }
        finally
        {
            if (ReferenceEquals(_comparisonBatchCts, batchCts))
            {
                _comparisonBatchCts = null;
            }
            batchCts.Dispose();

            if (!_isUnloaded && epoch == _currentEpoch)
            {
                TranslateProgress.Visibility = Visibility.Collapsed;
                TranslateStreamIndicator.Visibility = Visibility.Collapsed;
                TranslateButton.IsEnabled = true;
                TranslateSourceLang.IsEnabled = true;
                TranslateTargetLang.IsEnabled = true;
                UpdateComparisonBatchStatus();
                UpdateComparisonFooterActions();
                RefreshStarState();
            }
        }
    }

    internal void LoadComparisonResults(
        string source,
        string? targetLang,
        string? sourceLang,
        IReadOnlyList<ComparisonSlotTransferItem> items)
    {
        if (items is null || items.Count == 0)
        {
            FocusTranslate(source, targetLang, sourceLang);
            return;
        }

        if (!string.IsNullOrWhiteSpace(source) &&
            !string.IsNullOrWhiteSpace(TranslateInput.Text) &&
            TranslateInput.Text != source &&
            _comparisonSlots.Count == 0)
        {
            var draft = DraftSnapshotFor(_currentState);
            var draftSession = StoredSession.Create(
                sessionId: null,
                origin: SessionOrigin.Workbench,
                sourceText: TranslateInput.Text,
                sourceLang: Helpers.SelectedLanguage(TranslateSourceLang, "auto"),
                targetLang: Helpers.SelectedLanguage(TranslateTargetLang, "zh-CN"),
                engineProfileId: null,
                engineName: null,
                state: draft.State,
                resultText: draft.ResultText,
                explanationText: draft.ExplanationText,
                isPartial: draft.IsPartial);
            if (!App.SharedSessionStore.TryStore(draftSession, out var draftRejection))
            {
                TranslateStatus.Text =
                    $"未能暂存当前草稿，已保留工作台内容：{draftRejection ?? "暂存的翻译暂不可用"}。";
                TranslateInput.Focus();
                return;
            }
        }

        _translateOperation?.Cancel();
        _translateOperation?.Dispose();
        _translateOperation = null;
        CancelSummary();
        _holdingSummary = false;
        _reading.ClearSummaryDisplay();
        _summaryStreamText = string.Empty;
        _summaryComplete = false;
        _reading.CaptureTranslation(string.Empty, string.Empty);
        ShowTranslationChoice.IsChecked = true;
        CancelWorkbenchComparisonWork();

        var epoch = Interlocked.Increment(ref _currentEpoch);
        _currentState = TranslateUiState.Initial with { Epoch = epoch };

        _suppressSourceChange = true;
        try
        {
            TranslateInput.Text = source;
        }
        finally
        {
            _suppressSourceChange = false;
        }

        _languageChangeSuspended = true;
        try
        {
            if (!string.IsNullOrWhiteSpace(sourceLang))
            {
                TranslateSourceLang.SelectedItem = LanguageCatalog.ResolveSource(sourceLang);
            }
            if (!string.IsNullOrWhiteSpace(targetLang))
            {
                TranslateTargetLang.SelectedItem = LanguageCatalog.ResolveTarget(targetLang);
            }
        }
        finally
        {
            _languageChangeSuspended = false;
        }

        _comparisonSource = source.Trim();
        _comparisonSourceLang = Helpers.SelectedLanguage(TranslateSourceLang, LanguageCatalog.Auto);
        _comparisonTargetLang = Helpers.SelectedLanguage(TranslateTargetLang, "zh-CN");
        _workbenchComparisonOverride = true;
        _selectedRouteCount = Math.Clamp(items.Count, ComparisonSettings.MinActiveEngines, ComparisonSettings.MaxEngines);
        SyncRouteSegmentButtons(_selectedRouteCount);
        _selectedComparisonIndex = 0;

        IReadOnlyList<ComparisonRouteSnapshot> resolvedRoutes = [];
        try
        {
            if (_coordinator is not null)
            {
                var refs = items.Select(i => i.Reference).ToList();
                resolvedRoutes = _coordinator.ResolveComparisonRoutes(new ComparisonSettings(true, refs));
            }
        }
        catch
        {
            resolvedRoutes = [];
        }

        var attemptId = Interlocked.Increment(ref _comparisonAttemptCounter);
        _comparisonSlots.Clear();
        var cards = new List<Border>(items.Count);
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var matchedRoute = i < resolvedRoutes.Count ? resolvedRoutes[i] : null;
            var visual = matchedRoute is not null
                ? ResolveBrandVisualForRoute(matchedRoute)
                : ResolveBrandVisualForRef(item.Reference);
            var slot = CreateWorkbenchComparisonSlot(
                index: i,
                attemptId: attemptId,
                reference: item.Reference,
                route: matchedRoute,
                engineName: item.EngineName,
                shortDetail: item.ShortDetail ?? matchedRoute?.ShortDetail,
                visual: visual,
                initialStage: item.Stage,
                errorMessage: item.ErrorMessage);
            slot.FinalText = item.Text ?? string.Empty;
            slot.StreamedText = item.Text ?? string.Empty;
            slot.ElapsedMs = item.ElapsedMs;
            slot.Explanation = item.Explanation;
            RenderWorkbenchComparisonSlot(slot);
            _comparisonSlots.Add(slot);
            cards.Add(slot.RootCard);
        }

        ComparisonCardsControl.ItemsSource = cards;
        UpdateComparisonGridColumns();
        UpdateComparisonSurfaceVisibility();
        ApplyComparisonMatrixBorders();
        ComparisonResultScroll.ScrollToTop();

        TranslateProgress.Visibility = Visibility.Collapsed;
        TranslateStreamIndicator.Visibility = Visibility.Collapsed;
        TranslateButton.IsEnabled = true;
        TranslateSourceLang.IsEnabled = true;
        TranslateTargetLang.IsEnabled = true;

        var completedCount = _comparisonSlots.Count(s => s.Stage == ComparisonSlotStage.Completed);
        TranslateStatus.Text = $"已从浮窗展开 · {completedCount}/{_comparisonSlots.Count} 完成";

        TranslateInput.Focus();
        TranslateInput.CaretIndex = TranslateInput.Text.Length;
        RefreshStarState();
        RefreshRestoreSessionAffordance();
    }

    private void ApplyWorkbenchComparisonUpdate(ComparisonSlotUpdate update)
    {
        if (_isUnloaded || update.Epoch != _currentEpoch)
        {
            return;
        }
        if (update.SlotIndex < 0 || update.SlotIndex >= _comparisonSlots.Count)
        {
            return;
        }
        var slot = _comparisonSlots[update.SlotIndex];
        if (slot.ActiveAttemptId != update.AttemptId)
        {
            return;
        }

        var isTerminal = slot.Stage is ComparisonSlotStage.Completed
            or ComparisonSlotStage.Partial
            or ComparisonSlotStage.Failed
            or ComparisonSlotStage.Blocked
            or ComparisonSlotStage.Cancelled;

        if (update.Stage is ComparisonSlotStage.Waiting or ComparisonSlotStage.Streaming)
        {
            if (isTerminal)
            {
                return;
            }
            slot.Stage = update.Stage;
            if (update.StreamUpdate is { } stream)
            {
                if (stream.Kind == TranslationStreamUpdateKind.Reset)
                {
                    slot.StreamedText = string.Empty;
                    slot.LastStreamRenderTicks = 0;
                }
                else if (stream.Kind == TranslationStreamUpdateKind.Delta)
                {
                    slot.StreamedText = stream.AccumulatedText ?? string.Empty;
                }
            }
            var now = Stopwatch.GetTimestamp();
            if (slot.LastStreamRenderTicks == 0 ||
                Stopwatch.GetElapsedTime(slot.LastStreamRenderTicks, now).TotalMilliseconds >= 60)
            {
                slot.LastStreamRenderTicks = now;
                RenderWorkbenchComparisonSlot(slot);
            }
            UpdateComparisonBatchStatus();
            return;
        }

        slot.Stage = update.Stage;
        slot.Session = update.TerminalSession;
        if (update.TerminalSession is { } terminal)
        {
            if (!string.IsNullOrEmpty(terminal.TranslatedText))
            {
                slot.FinalText = terminal.TranslatedText;
                slot.StreamedText = terminal.TranslatedText;
            }
            slot.ElapsedMs = terminal.Timing.TotalElapsedMs > 0
                ? terminal.Timing.TotalElapsedMs
                : null;
            var notes = new List<string>();
            if (!string.IsNullOrWhiteSpace(terminal.Explanation))
            {
                notes.Add(terminal.Explanation.Trim());
            }
            if (terminal.Warnings.Count > 0)
            {
                notes.AddRange(terminal.Warnings);
            }
            slot.Explanation = notes.Count > 0 ? string.Join("\n", notes) : null;
            slot.ErrorMessage = terminal.Error?.Message;
        }

        RenderWorkbenchComparisonSlot(slot);
        UpdateComparisonBatchStatus();
        UpdateComparisonFooterActions();
        RefreshStarState();
    }

    private async Task RetryWorkbenchComparisonSlotAsync(WorkbenchComparisonSlot slot)
    {
        if (_coordinator is null)
        {
            return;
        }
        var source = !string.IsNullOrWhiteSpace(_comparisonSource)
            ? _comparisonSource
            : TranslateInput.Text.Trim();
        if (string.IsNullOrWhiteSpace(source))
        {
            TranslateStatus.Text = "请先输入要翻译的内容。";
            return;
        }

        var prevRetry = slot.RetryCts;
        slot.RetryCts = null;
        if (prevRetry is not null)
        {
            try { prevRetry.Cancel(); }
            catch (ObjectDisposedException) { }
            prevRetry.Dispose();
        }

        if (_comparisonBatchCts is null || _comparisonBatchCts.IsCancellationRequested)
        {
            _comparisonBatchCts?.Dispose();
            _comparisonBatchCts = new CancellationTokenSource();
        }

        var linked = CancellationTokenSource.CreateLinkedTokenSource(_comparisonBatchCts.Token);
        slot.RetryCts = linked;

        var attemptId = Interlocked.Increment(ref _comparisonAttemptCounter);
        slot.ActiveAttemptId = attemptId;
        slot.Session = null;
        slot.FinalText = string.Empty;
        slot.StreamedText = string.Empty;
        slot.Explanation = null;
        slot.ErrorMessage = null;
        slot.ElapsedMs = null;
        slot.LastStreamRenderTicks = 0;
        slot.SummaryText = null;
        slot.SummaryError = null;
        slot.IsSummaryExpanded = false;
        slot.IsSummaryLoading = false;
        var prevSummaryCts = slot.SummaryCts;
        slot.SummaryCts = null;
        if (prevSummaryCts is not null)
        {
            try { prevSummaryCts.Cancel(); }
            catch (ObjectDisposedException) { }
            prevSummaryCts.Dispose();
        }

        var fresh = _coordinator.ResolveComparisonRoutes(new ComparisonSettings(true, [slot.Reference]))
            .FirstOrDefault();
        if (fresh is not null)
        {
            slot.Route = fresh with
            {
                Index = slot.Index,
                DisplayName = slot.EngineName,
            };
        }

        if (slot.Route is null)
        {
            slot.Stage = ComparisonSlotStage.Blocked;
            slot.ErrorMessage = "无法解析该引擎线路，请在「设置 → 引擎」检查配置。";
            RenderWorkbenchComparisonSlot(slot);
            return;
        }

        slot.Stage = slot.Route.BlockError is not null
            ? ComparisonSlotStage.Blocked
            : ComparisonSlotStage.Waiting;
        slot.ErrorMessage = slot.Route.BlockError?.Message;
        RenderWorkbenchComparisonSlot(slot);
        UpdateComparisonBatchStatus();

        var epoch = _currentEpoch;
        var progress = new Progress<ComparisonSlotUpdate>(ApplyWorkbenchComparisonUpdate);
        try
        {
            await _coordinator.RetryComparisonRouteAsync(
                slot.Route,
                source,
                _comparisonSourceLang,
                _comparisonTargetLang,
                TranslationInputSource.Manual,
                epoch: epoch,
                attemptId: attemptId,
                progress: progress,
                cancellationToken: linked.Token,
                commitHistoryIfEligible: true);
        }
        finally
        {
            if (ReferenceEquals(slot.RetryCts, linked))
            {
                slot.RetryCts = null;
            }
            linked.Dispose();
            if (!_isUnloaded && epoch == _currentEpoch)
            {
                UpdateComparisonBatchStatus();
                UpdateComparisonFooterActions();
            }
        }
    }

    private WorkbenchComparisonSlot CreateWorkbenchComparisonSlot(
        int index,
        long attemptId,
        ComparisonEngineRef reference,
        ComparisonRouteSnapshot? route,
        string engineName,
        string? shortDetail,
        BrandVisual visual,
        ComparisonSlotStage initialStage,
        string? errorMessage)
    {
        var card = new Border
        {
            Margin = new Thickness(0),
            Padding = new Thickness(12, 10, 12, 10),
            CornerRadius = new CornerRadius(0),
            BorderThickness = new Thickness(0, 0, 1, 1),
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        card.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "BorderSubtleBrush");

        var rootStack = new Grid();
        rootStack.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rootStack.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        rootStack.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        card.Child = rootStack;

        var header = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetRow(header, 0);
        rootStack.Children.Add(header);

        var badge = new Border
        {
            Width = 20,
            Height = 20,
            CornerRadius = new CornerRadius(4),
            Background = visual.IconBackground,
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        badge.SetResourceReference(Border.BackgroundProperty, "SurfaceMutedBrush");
        var brandIcon = new Path
        {
            Width = 12,
            Height = 12,
            Stretch = Stretch.Uniform,
            Data = visual.Icon,
            Fill = visual.IconForeground,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        brandIcon.SetResourceReference(Shape.FillProperty, "TextSecondaryBrush");
        badge.Child = brandIcon;
        Grid.SetColumn(badge, 0);
        header.Children.Add(badge);

        var titleStack = new Grid
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
        };
        titleStack.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        titleStack.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var nameBlock = new TextBlock
        {
            Text = engineName,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        nameBlock.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        Grid.SetColumn(nameBlock, 0);
        titleStack.Children.Add(nameBlock);

        var detailBlock = new TextBlock
        {
            Text = shortDetail ?? string.Empty,
            FontSize = 11,
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Visibility = string.IsNullOrWhiteSpace(shortDetail) ? Visibility.Collapsed : Visibility.Visible,
        };
        if (TryFindResource("MonoFontFamily") is FontFamily monoFamily)
        {
            detailBlock.FontFamily = monoFamily;
        }
        detailBlock.SetResourceReference(TextBlock.ForegroundProperty, "TextTertiaryBrush");
        Grid.SetColumn(detailBlock, 1);
        titleStack.Children.Add(detailBlock);
        Grid.SetColumn(titleStack, 1);
        header.Children.Add(titleStack);

        var rightBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(rightBar, 2);
        header.Children.Add(rightBar);

        var statusDot = new Ellipse
        {
            Width = 6,
            Height = 6,
            Margin = new Thickness(0, 0, 5, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        statusDot.SetResourceReference(Shape.FillProperty, "AccentBrush");
        rightBar.Children.Add(statusDot);

        var statusTextBlock = new TextBlock
        {
            FontSize = 11,
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (TryFindResource("MonoFontFamily") is FontFamily statusMono)
        {
            statusTextBlock.FontFamily = statusMono;
        }
        statusTextBlock.SetResourceReference(TextBlock.ForegroundProperty, "TextTertiaryBrush");
        rightBar.Children.Add(statusTextBlock);

        var summaryButton = new Button
        {
            Height = 22,
            MinHeight = 22,
            Padding = new Thickness(7, 0, 7, 0),
            Margin = new Thickness(0, 0, 4, 0),
            FontSize = 11,
            Content = "要点",
            ToolTip = "查看译文要点",
            Visibility = Visibility.Collapsed,
        };
        if (TryFindResource("CompactXsButton") is Style pillStyle)
        {
            summaryButton.Style = pillStyle;
        }
        AutomationProperties.SetName(summaryButton, $"查看 {engineName} 要点");
        rightBar.Children.Add(summaryButton);

        var adoptButton = new Button
        {
            Height = 22,
            MinHeight = 22,
            Padding = new Thickness(7, 0, 7, 0),
            Margin = new Thickness(0, 0, 4, 0),
            FontSize = 11,
            Content = "采纳",
            ToolTip = "采纳此条作为主操作目标（朗读 / 复制 / 收藏）",
            Visibility = Visibility.Collapsed,
        };
        if (TryFindResource("CompactXsButton") is Style adoptPillStyle)
        {
            adoptButton.Style = adoptPillStyle;
        }
        AutomationProperties.SetName(adoptButton, $"采纳 {engineName} 译文");
        rightBar.Children.Add(adoptButton);

        var actionButton = new Button
        {
            Height = 22,
            MinHeight = 22,
            Padding = new Thickness(7, 0, 7, 0),
            Margin = new Thickness(0, 0, 4, 0),
            FontSize = 11,
            Visibility = Visibility.Collapsed,
        };
        if (TryFindResource("CompactXsButton") is Style ghostStyle)
        {
            actionButton.Style = ghostStyle;
        }
        rightBar.Children.Add(actionButton);

        var speakIcon = new Path
        {
            Width = 11,
            Height = 11,
            Stretch = Stretch.Uniform,
            Data = TryFindResource("IconSpeaker") as Geometry ?? Geometry.Empty,
        };
        speakIcon.SetResourceReference(Shape.FillProperty, "TextSecondaryBrush");
        var speakButton = new Button
        {
            Width = 22,
            Height = 22,
            Margin = new Thickness(2, 0, 0, 0),
            ToolTip = $"朗读 {engineName} 译文",
            Content = speakIcon,
            IsEnabled = false,
        };
        if (TryFindResource("CompactIconBtn22") is Style iconBtnStyle)
        {
            speakButton.Style = iconBtnStyle;
        }
        AutomationProperties.SetName(speakButton, $"朗读 {engineName} 译文");
        rightBar.Children.Add(speakButton);

        var copyIcon = new Path
        {
            Width = 11,
            Height = 11,
            Stretch = Stretch.Uniform,
            Data = TryFindResource("IconCopy") as Geometry ?? Geometry.Empty,
        };
        copyIcon.SetResourceReference(Shape.FillProperty, "TextSecondaryBrush");
        var copyButton = new Button
        {
            Width = 22,
            Height = 22,
            Margin = new Thickness(2, 0, 0, 0),
            ToolTip = $"复制 {engineName} 译文",
            Content = copyIcon,
            IsEnabled = false,
        };
        if (TryFindResource("CompactIconBtn22") is Style iconBtnStyle2)
        {
            copyButton.Style = iconBtnStyle2;
        }
        AutomationProperties.SetName(copyButton, $"复制 {engineName} 译文");
        rightBar.Children.Add(copyButton);

        // Card body
        var bodyHost = new Grid { MinHeight = 76 };
        Grid.SetRow(bodyHost, 1);
        rootStack.Children.Add(bodyHost);

        var placeholderBlock = new TextBlock
        {
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 2, 0, 0),
            Visibility = Visibility.Collapsed,
        };
        placeholderBlock.SetResourceReference(TextBlock.ForegroundProperty, "TextTertiaryBrush");
        bodyHost.Children.Add(placeholderBlock);

        var bodyTextBox = new TextBox
        {
            AcceptsReturn = true,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            FontSize = 13.5,
            Visibility = Visibility.Collapsed,
        };
        if (TryFindResource("ResultTextBox") is Style resultTextStyle)
        {
            bodyTextBox.Style = resultTextStyle;
        }
        bodyTextBox.SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");
        bodyHost.Children.Add(bodyTextBox);

        var bodyRichBox = new RichTextBox
        {
            FontSize = 13.5,
            Background = Brushes.Transparent,
            IsReadOnly = true,
            IsDocumentEnabled = true,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Visibility = Visibility.Collapsed,
        };
        if (TryFindResource("FlatRichTextBox") is Style flatRichStyle)
        {
            bodyRichBox.Style = flatRichStyle;
        }
        bodyHost.Children.Add(bodyRichBox);

        // Footer notes / error banner
        var footerStack = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        Grid.SetRow(footerStack, 2);
        rootStack.Children.Add(footerStack);

        var errorBanner = new Border
        {
            CornerRadius = new CornerRadius(2),
            Padding = new Thickness(9, 7, 9, 7),
            BorderThickness = new Thickness(2, 0, 0, 0),
            Visibility = Visibility.Collapsed,
        };
        var errorTextBlock = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
        };
        errorBanner.Child = errorTextBlock;
        footerStack.Children.Add(errorBanner);

        var explanationPanel = new StackPanel
        {
            Margin = new Thickness(0, 6, 0, 0),
            Visibility = Visibility.Collapsed,
        };
        var explanationCard = new Border
        {
            Padding = new Thickness(9, 7, 9, 7),
            CornerRadius = new CornerRadius(2),
            BorderThickness = new Thickness(2, 0, 0, 0),
        };
        explanationCard.SetResourceReference(Border.BackgroundProperty, "SurfaceMutedBrush");
        explanationCard.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
        var explanationBlock = new TextBlock
        {
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 17,
        };
        explanationBlock.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        explanationCard.Child = explanationBlock;
        explanationPanel.Children.Add(explanationCard);
        footerStack.Children.Add(explanationPanel);

        var summaryPanel = new Border
        {
            Margin = new Thickness(0, 6, 0, 0),
            Padding = new Thickness(9, 7, 9, 7),
            CornerRadius = new CornerRadius(2),
            BorderThickness = new Thickness(2, 0, 0, 0),
            Visibility = Visibility.Collapsed,
        };
        summaryPanel.SetResourceReference(Border.BackgroundProperty, "SurfaceMutedBrush");
        summaryPanel.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
        var summaryTextBlock = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 18,
        };
        summaryTextBlock.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        summaryPanel.Child = summaryTextBlock;
        footerStack.Children.Add(summaryPanel);

        var glossaryPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 6, 0, 0),
            Visibility = Visibility.Collapsed,
        };
        footerStack.Children.Add(glossaryPanel);

        var slot = new WorkbenchComparisonSlot
        {
            Index = index,
            ActiveAttemptId = attemptId,
            Reference = reference,
            Route = route,
            EngineName = engineName,
            ShortDetail = shortDetail,
            Stage = initialStage,
            ErrorMessage = errorMessage,
            RootCard = card,
            BrandBadge = badge,
            BrandIcon = brandIcon,
            EngineNameBlock = nameBlock,
            DetailBlock = detailBlock,
            StatusDot = statusDot,
            StatusTextBlock = statusTextBlock,
            AdoptButton = adoptButton,
            SummaryButton = summaryButton,
            ActionButton = actionButton,
            SpeakButton = speakButton,
            SpeakIcon = speakIcon,
            CopyButton = copyButton,
            CopyIcon = copyIcon,
            PlaceholderBlock = placeholderBlock,
            BodyTextBox = bodyTextBox,
            BodyRichBox = bodyRichBox,
            ErrorBanner = errorBanner,
            ErrorTextBlock = errorTextBlock,
            ExplanationPanel = explanationPanel,
            ExplanationBlock = explanationBlock,
            SummaryPanel = summaryPanel,
            SummaryTextBlock = summaryTextBlock,
            GlossaryPanel = glossaryPanel,
        };

        card.MouseLeftButtonDown += (_, _) => SelectComparisonSlot(slot.Index);
        adoptButton.Click += (_, e) =>
        {
            e.Handled = true;
            SelectComparisonSlot(slot.Index);
        };
        summaryButton.Click += async (_, e) =>
        {
            e.Handled = true;
            SelectComparisonSlot(slot.Index);
            await ToggleComparisonSlotSummaryAsync(slot);
        };
        actionButton.Click += async (_, e) =>
        {
            e.Handled = true;
            SelectComparisonSlot(slot.Index);
            await RetryWorkbenchComparisonSlotAsync(slot);
        };
        copyButton.Click += async (_, _) =>
        {
            SelectComparisonSlot(slot.Index);
            var text = slot.DisplayText;
            if (string.IsNullOrWhiteSpace(text)) return;
            var plain = MarkdownPresenter.ToPlainText(text, preserveListStructure: true);
            if (await Helpers.CopyToClipboardAsync(plain))
            {
                TranslateStatus.Text = $"已复制 {slot.EngineName} 译文。";
                _ = FlashCopyCheckAsync(slot.CopyIcon);
            }
            else
            {
                TranslateStatus.Text = "复制失败，剪贴板被占用";
            }
        };
        speakButton.Click += (_, _) =>
        {
            SelectComparisonSlot(slot.Index);
            var text = slot.DisplayText;
            if (string.IsNullOrWhiteSpace(text)) return;
            SpeakOrStop(
                MarkdownPresenter.ToPlainText(text),
                Helpers.SelectedLanguage(TranslateTargetLang, "zh-CN"));
        };

        return slot;
    }

    private void SelectComparisonSlot(int index)
    {
        if (index < 0 || index >= _comparisonSlots.Count)
        {
            return;
        }
        _selectedComparisonIndex = index;
        UpdateComparisonSelectionVisuals();
        UpdateComparisonFooterActions();
        RefreshStarState();
    }

    private void UpdateComparisonSelectionVisuals()
    {
        ApplyComparisonMatrixBorders();
        foreach (var slot in _comparisonSlots)
        {
            var isAdopted = slot.Index == _selectedComparisonIndex &&
                            slot.Stage == ComparisonSlotStage.Completed &&
                            !string.IsNullOrWhiteSpace(slot.DisplayText);
            slot.BrandBadge.SetResourceReference(
                Border.BackgroundProperty,
                isAdopted ? "AccentSoftBrush" : "SurfaceMutedBrush");
            slot.BrandIcon.SetResourceReference(
                Shape.FillProperty,
                isAdopted ? "AccentBrush" : "TextSecondaryBrush");

            slot.AdoptButton.Content = isAdopted ? "已采纳" : "采纳";
            if (isAdopted)
            {
                slot.AdoptButton.SetResourceReference(Control.BackgroundProperty, "AccentSoftBrush");
                slot.AdoptButton.SetResourceReference(Control.BorderBrushProperty, "AccentBorderBrush");
                slot.AdoptButton.SetResourceReference(Control.ForegroundProperty, "AccentBrush");
            }
            else
            {
                slot.AdoptButton.ClearValue(Control.BackgroundProperty);
                slot.AdoptButton.ClearValue(Control.BorderBrushProperty);
                slot.AdoptButton.ClearValue(Control.ForegroundProperty);
            }
        }
    }

    private async Task ToggleComparisonSlotSummaryAsync(WorkbenchComparisonSlot slot)
    {
        if (slot.Route?.SupportsSummary != true)
        {
            return;
        }
        if (slot.IsSummaryExpanded)
        {
            slot.IsSummaryExpanded = false;
            RenderWorkbenchComparisonSlot(slot);
            return;
        }
        if (!string.IsNullOrWhiteSpace(slot.SummaryText))
        {
            slot.IsSummaryExpanded = true;
            RenderWorkbenchComparisonSlot(slot);
            return;
        }
        if (_coordinator is null || slot.IsSummaryLoading)
        {
            return;
        }

        var attemptId = slot.ActiveAttemptId;
        var summaryCts = new CancellationTokenSource();
        var previous = slot.SummaryCts;
        slot.SummaryCts = summaryCts;
        if (previous is not null)
        {
            try { previous.Cancel(); }
            catch (ObjectDisposedException) { }
            previous.Dispose();
        }

        slot.IsSummaryExpanded = true;
        slot.IsSummaryLoading = true;
        slot.SummaryError = null;
        RenderWorkbenchComparisonSlot(slot);

        var explicitProfileId = slot.Route.Profile?.Id;
        var summarySource = !string.IsNullOrWhiteSpace(_comparisonSource)
            ? _comparisonSource
            : TranslateInput.Text.Trim();
        try
        {
            var snapshot = _coordinator.CreateSummarySnapshot(
                summarySource,
                _comparisonSourceLang,
                _comparisonTargetLang,
                TextTaskKind.Summarize,
                attemptId,
                explicitProfileId);
            var response = await _coordinator.RunSummaryTaskAsync(
                snapshot,
                summaryCts.Token,
                onDelta: accumulated => Dispatcher.BeginInvoke(() =>
                {
                    if (_isUnloaded ||
                        slot.ActiveAttemptId != attemptId ||
                        !ReferenceEquals(slot.SummaryCts, summaryCts) ||
                        !_comparisonSlots.Contains(slot))
                    {
                        return;
                    }
                    slot.SummaryText = accumulated;
                    if (slot.IsSummaryExpanded)
                    {
                        RenderWorkbenchComparisonSlot(slot);
                    }
                }),
                explicitProfileId: explicitProfileId);

            if (_isUnloaded ||
                slot.ActiveAttemptId != attemptId ||
                !ReferenceEquals(slot.SummaryCts, summaryCts) ||
                !_comparisonSlots.Contains(slot))
            {
                return;
            }
            if (response.Result.IsPartial || string.IsNullOrWhiteSpace(response.Result.TranslatedText))
            {
                slot.SummaryError = "要点未完整生成，请稍后重试。";
            }
            else
            {
                slot.SummaryText = response.Result.TranslatedText.Trim();
                slot.SummaryError = null;
            }
        }
        catch (OperationCanceledException)
        {
            if (!_isUnloaded && slot.ActiveAttemptId == attemptId && _comparisonSlots.Contains(slot))
            {
                slot.IsSummaryExpanded = false;
            }
        }
        catch (Exception ex)
        {
            if (!_isUnloaded && slot.ActiveAttemptId == attemptId && _comparisonSlots.Contains(slot))
            {
                slot.SummaryError = TranslationPanelWindow.FriendlyError(ex.Message);
            }
        }
        finally
        {
            if (ReferenceEquals(slot.SummaryCts, summaryCts))
            {
                slot.SummaryCts = null;
            }
            summaryCts.Dispose();
            slot.IsSummaryLoading = false;
            if (!_isUnloaded && slot.ActiveAttemptId == attemptId && _comparisonSlots.Contains(slot))
            {
                RenderWorkbenchComparisonSlot(slot);
            }
        }
    }

    private void RenderWorkbenchComparisonSlot(WorkbenchComparisonSlot slot)
    {
        var text = slot.DisplayText;
        var hasText = !string.IsNullOrWhiteSpace(text);

        slot.StatusDot.Visibility = Visibility.Collapsed;
        slot.AdoptButton.Visibility = Visibility.Collapsed;
        slot.SummaryButton.Visibility = Visibility.Collapsed;
        slot.ActionButton.Visibility = Visibility.Collapsed;
        slot.ActionButton.ClearValue(Control.BackgroundProperty);
        slot.ActionButton.ClearValue(Control.BorderBrushProperty);
        slot.ActionButton.ClearValue(Control.ForegroundProperty);
        slot.ErrorBanner.Visibility = Visibility.Collapsed;
        slot.ExplanationPanel.Visibility = Visibility.Collapsed;
        slot.SummaryPanel.Visibility = Visibility.Collapsed;
        slot.GlossaryPanel.Visibility = Visibility.Collapsed;
        slot.GlossaryPanel.Children.Clear();
        slot.PlaceholderBlock.Visibility = Visibility.Collapsed;

        switch (slot.Stage)
        {
            case ComparisonSlotStage.Standby:
                slot.StatusDot.Visibility = Visibility.Visible;
                slot.StatusDot.SetResourceReference(Shape.FillProperty, "TextTertiaryBrush");
                slot.StatusTextBlock.Text = "手动";
                slot.StatusTextBlock.SetResourceReference(TextBlock.ForegroundProperty, "TextTertiaryBrush");
                slot.ActionButton.Content = "翻译";
                slot.ActionButton.ToolTip = "点击立即调用此引擎翻译";
                slot.ActionButton.SetResourceReference(Control.BackgroundProperty, "AccentSoftBrush");
                slot.ActionButton.SetResourceReference(Control.BorderBrushProperty, "AccentBorderBrush");
                slot.ActionButton.SetResourceReference(Control.ForegroundProperty, "AccentBrush");
                slot.ActionButton.Visibility = Visibility.Visible;
                slot.PlaceholderBlock.Text = "手动模式，点击「翻译」发起请求。";
                slot.PlaceholderBlock.Visibility = Visibility.Visible;
                slot.BodyTextBox.Visibility = Visibility.Collapsed;
                slot.BodyRichBox.Visibility = Visibility.Collapsed;
                slot.CopyButton.IsEnabled = false;
                slot.SpeakButton.IsEnabled = false;
                slot.CopyButton.Visibility = Visibility.Collapsed;
                slot.SpeakButton.Visibility = Visibility.Collapsed;
                break;

            case ComparisonSlotStage.Waiting:
                slot.StatusDot.Visibility = Visibility.Visible;
                slot.StatusDot.SetResourceReference(Shape.FillProperty, "TextTertiaryBrush");
                slot.StatusTextBlock.Text = "等待中";
                slot.StatusTextBlock.SetResourceReference(TextBlock.ForegroundProperty, "TextTertiaryBrush");
                slot.PlaceholderBlock.Text = "正在等待响应…";
                slot.PlaceholderBlock.Visibility = Visibility.Visible;
                slot.BodyTextBox.Visibility = Visibility.Collapsed;
                slot.BodyRichBox.Visibility = Visibility.Collapsed;
                slot.CopyButton.IsEnabled = false;
                slot.SpeakButton.IsEnabled = false;
                slot.CopyButton.Visibility = Visibility.Collapsed;
                slot.SpeakButton.Visibility = Visibility.Collapsed;
                break;

            case ComparisonSlotStage.Streaming:
                slot.StatusDot.Visibility = Visibility.Visible;
                slot.StatusDot.SetResourceReference(Shape.FillProperty, "AccentBrush");
                slot.StatusTextBlock.Text = "生成中…";
                slot.StatusTextBlock.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
                if (hasText)
                {
                    slot.BodyRichBox.Visibility = Visibility.Collapsed;
                    slot.BodyTextBox.Visibility = Visibility.Visible;
                    slot.BodyTextBox.Text = text;
                }
                else
                {
                    slot.PlaceholderBlock.Text = "正在连接引擎…";
                    slot.PlaceholderBlock.Visibility = Visibility.Visible;
                    slot.BodyTextBox.Visibility = Visibility.Collapsed;
                    slot.BodyRichBox.Visibility = Visibility.Collapsed;
                }
                slot.CopyButton.IsEnabled = false;
                slot.SpeakButton.IsEnabled = false;
                slot.CopyButton.Visibility = Visibility.Collapsed;
                slot.SpeakButton.Visibility = Visibility.Collapsed;
                break;

            case ComparisonSlotStage.Completed:
                slot.StatusTextBlock.Text = slot.ElapsedMs is { } ms && ms > 0
                    ? TranslationElapsedText.ForMilliseconds(ms)
                    : "完成";
                slot.StatusTextBlock.SetResourceReference(TextBlock.ForegroundProperty, "TextTertiaryBrush");
                slot.AdoptButton.Visibility = hasText ? Visibility.Visible : Visibility.Collapsed;
                slot.SummaryButton.Visibility = slot.Route?.SupportsSummary == true && hasText
                    ? Visibility.Visible
                    : Visibility.Collapsed;
                slot.SummaryButton.Content = "要点";
                if (slot.IsSummaryExpanded)
                {
                    slot.SummaryButton.SetResourceReference(Control.BackgroundProperty, "AccentSoftBrush");
                    slot.SummaryButton.SetResourceReference(Control.BorderBrushProperty, "AccentBorderBrush");
                    slot.SummaryButton.SetResourceReference(Control.ForegroundProperty, "AccentBrush");
                }
                else
                {
                    slot.SummaryButton.ClearValue(Control.BackgroundProperty);
                    slot.SummaryButton.ClearValue(Control.BorderBrushProperty);
                    slot.SummaryButton.ClearValue(Control.ForegroundProperty);
                }
                RenderCardBodyText(slot, text, resultActionsEnabled: hasText);
                slot.CopyButton.Visibility = hasText ? Visibility.Visible : Visibility.Collapsed;
                slot.SpeakButton.Visibility = hasText ? Visibility.Visible : Visibility.Collapsed;
                slot.CopyButton.IsEnabled = hasText;
                slot.SpeakButton.IsEnabled = hasText;
                if (slot.Route?.SupportsSummary == true && slot.IsSummaryExpanded)
                {
                    slot.SummaryPanel.Visibility = Visibility.Visible;
                    if (!string.IsNullOrWhiteSpace(slot.SummaryError))
                    {
                        slot.SummaryTextBlock.Text = slot.SummaryError;
                        slot.SummaryTextBlock.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
                    }
                    else if (!string.IsNullOrWhiteSpace(slot.SummaryText))
                    {
                        slot.SummaryTextBlock.Text = slot.SummaryText;
                        slot.SummaryTextBlock.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
                    }
                    else
                    {
                        slot.SummaryTextBlock.Text = "正在提炼要点…";
                        slot.SummaryTextBlock.SetResourceReference(TextBlock.ForegroundProperty, "TextTertiaryBrush");
                    }
                }
                var protectedTerms = slot.Session?.ProtectedTerms;
                if (protectedTerms is { Count: > 0 })
                {
                    foreach (var term in protectedTerms.Distinct().Take(6))
                    {
                        var chip = new Border
                        {
                            CornerRadius = new CornerRadius(4),
                            Padding = new Thickness(5, 1, 5, 1),
                            Margin = new Thickness(0, 0, 4, 0),
                            BorderThickness = new Thickness(1),
                        };
                        chip.SetResourceReference(Border.BackgroundProperty, "AccentSoftBrush");
                        chip.SetResourceReference(Border.BorderBrushProperty, "AccentBorderBrush");
                        var label = new TextBlock
                        {
                            Text = term,
                            FontSize = 10.5,
                        };
                        label.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
                        chip.Child = label;
                        slot.GlossaryPanel.Children.Add(chip);
                    }
                    slot.GlossaryPanel.Visibility = Visibility.Visible;
                }
                if (!string.IsNullOrWhiteSpace(slot.Explanation))
                {
                    slot.ExplanationBlock.Text = slot.Explanation;
                    slot.ExplanationPanel.Visibility = Visibility.Visible;
                }
                break;

            case ComparisonSlotStage.Partial:
                slot.StatusTextBlock.Text = "部分结果";
                slot.StatusTextBlock.SetResourceReference(TextBlock.ForegroundProperty, "WarningBrush");
                slot.ActionButton.Content = "重试";
                slot.ActionButton.Visibility = Visibility.Visible;
                if (hasText)
                {
                    RenderCardBodyText(slot, text, resultActionsEnabled: false);
                }
                else
                {
                    slot.BodyTextBox.Visibility = Visibility.Collapsed;
                    slot.BodyRichBox.Visibility = Visibility.Collapsed;
                }
                ShowSlotErrorBanner(slot, slot.ErrorMessage ?? "响应未完整结束", isWarning: true);
                slot.CopyButton.Visibility = hasText ? Visibility.Visible : Visibility.Collapsed;
                slot.SpeakButton.Visibility = Visibility.Collapsed;
                slot.CopyButton.IsEnabled = hasText;
                slot.SpeakButton.IsEnabled = false;
                break;

            case ComparisonSlotStage.Cancelled:
                slot.StatusTextBlock.Text = "已取消";
                slot.StatusTextBlock.SetResourceReference(TextBlock.ForegroundProperty, "TextTertiaryBrush");
                slot.ActionButton.Content = "重试";
                slot.ActionButton.Visibility = Visibility.Visible;
                if (hasText)
                {
                    RenderCardBodyText(slot, text, resultActionsEnabled: false);
                    ShowSlotErrorBanner(slot, "已取消，内容不完整", isWarning: true);
                }
                else
                {
                    slot.PlaceholderBlock.Text = "已取消，点击「重试」可单独重译。";
                    slot.PlaceholderBlock.Visibility = Visibility.Visible;
                    slot.BodyTextBox.Visibility = Visibility.Collapsed;
                    slot.BodyRichBox.Visibility = Visibility.Collapsed;
                }
                slot.CopyButton.Visibility = hasText ? Visibility.Visible : Visibility.Collapsed;
                slot.SpeakButton.Visibility = Visibility.Collapsed;
                slot.CopyButton.IsEnabled = hasText;
                slot.SpeakButton.IsEnabled = false;
                break;

            case ComparisonSlotStage.Blocked:
            case ComparisonSlotStage.Failed:
            default:
                var isBlocked = slot.Stage == ComparisonSlotStage.Blocked;
                slot.StatusTextBlock.Text = isBlocked ? "不可用" : "失败";
                slot.StatusTextBlock.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
                if (!isBlocked)
                {
                    slot.ActionButton.Content = "重试";
                    slot.ActionButton.Visibility = Visibility.Visible;
                }
                slot.BodyTextBox.Visibility = Visibility.Collapsed;
                slot.BodyRichBox.Visibility = Visibility.Collapsed;
                var msg = slot.ErrorMessage;
                if (string.IsNullOrWhiteSpace(msg))
                {
                    msg = isBlocked ? "该引擎当前不可用。" : "该引擎未能完成本次翻译。";
                }
                else if (!isBlocked)
                {
                    msg = TranslationPanelWindow.FriendlyError(msg);
                }
                ShowSlotErrorBanner(slot, msg, isWarning: false);
                slot.CopyButton.Visibility = Visibility.Collapsed;
                slot.SpeakButton.Visibility = Visibility.Collapsed;
                slot.CopyButton.IsEnabled = false;
                slot.SpeakButton.IsEnabled = false;
                break;
        }
        UpdateComparisonSelectionVisuals();
    }

    private void RenderCardBodyText(WorkbenchComparisonSlot slot, string text, bool resultActionsEnabled)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            slot.BodyRichBox.Visibility = Visibility.Collapsed;
            slot.BodyTextBox.Visibility = Visibility.Visible;
            slot.BodyTextBox.Text = string.Empty;
            return;
        }
        try
        {
            MarkdownPresenter.RenderToFlowDocument(
                slot.BodyRichBox.Document,
                text,
                Application.Current?.Resources ?? Resources,
                resultActionsEnabled: resultActionsEnabled);
            slot.BodyRichBox.Document.LineHeight = 22.0;
            var sourceForGlossary = !string.IsNullOrWhiteSpace(_comparisonSource)
                ? _comparisonSource
                : TranslateInput.Text;
            HighlightGlossaryTermsInFlowDocument(
                slot.BodyRichBox.Document,
                FindMatchedGlossaryEntries(sourceForGlossary));
            slot.BodyRichBox.Visibility = Visibility.Visible;
            slot.BodyTextBox.Visibility = Visibility.Collapsed;
        }
        catch
        {
            slot.BodyRichBox.Visibility = Visibility.Collapsed;
            slot.BodyTextBox.Visibility = Visibility.Visible;
            slot.BodyTextBox.Text = text;
        }
    }

    private static void ShowSlotErrorBanner(WorkbenchComparisonSlot slot, string message, bool isWarning)
    {
        var fg = isWarning ? "WarningBrush" : "DangerBrush";
        var bg = isWarning ? "WarningSoftBrush" : "DangerSoftBrush";
        slot.ErrorBanner.SetResourceReference(Border.BackgroundProperty, bg);
        slot.ErrorBanner.SetResourceReference(Border.BorderBrushProperty, fg);
        slot.ErrorTextBlock.SetResourceReference(TextBlock.ForegroundProperty, fg);
        slot.ErrorTextBlock.Text = message;
        slot.ErrorBanner.Visibility = Visibility.Visible;
    }

    private WorkbenchComparisonSlot? PrimaryComparisonSlot()
    {
        if (_comparisonSlots.Count == 0)
        {
            return null;
        }
        if (_selectedComparisonIndex >= 0 && _selectedComparisonIndex < _comparisonSlots.Count)
        {
            var selected = _comparisonSlots[_selectedComparisonIndex];
            if (!string.IsNullOrWhiteSpace(selected.DisplayText))
            {
                return selected;
            }
        }
        return _comparisonSlots.FirstOrDefault(s => s.Stage == ComparisonSlotStage.Completed && !string.IsNullOrWhiteSpace(s.DisplayText))
            ?? _comparisonSlots.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s.DisplayText))
            ?? _comparisonSlots[0];
    }

    private void UpdateComparisonFooterActions()
    {
        if (_comparisonSlots.Count == 0)
        {
            return;
        }
        var primary = PrimaryComparisonSlot();
        var hasCopyable = primary is not null &&
                          !string.IsNullOrWhiteSpace(primary.DisplayText) &&
                          primary.Stage is ComparisonSlotStage.Completed or ComparisonSlotStage.Partial or ComparisonSlotStage.Cancelled;
        var hasCompleted = primary is { Stage: ComparisonSlotStage.Completed } &&
                           !string.IsNullOrWhiteSpace(primary.DisplayText);
        TranslateResultCopyButton.IsEnabled = hasCopyable;
        TranslateResultSpeakButton.IsEnabled = hasCompleted;
        TranslateStarButton.IsEnabled = hasCompleted;
    }

    private void UpdateComparisonBatchStatus()
    {
        if (_comparisonSlots.Count == 0)
        {
            return;
        }
        var total = _comparisonSlots.Count;
        var completed = _comparisonSlots.Count(s => s.Stage == ComparisonSlotStage.Completed);
        var inFlight = _comparisonSlots.FirstOrDefault(s => s.Stage is ComparisonSlotStage.Waiting or ComparisonSlotStage.Streaming);
        if (inFlight is not null)
        {
            TranslateStatus.Text = $"正在并行翻译 · {completed}/{total} 完成";
            return;
        }
        var standby = _comparisonSlots.Count(s => s.Stage == ComparisonSlotStage.Standby);
        TranslateStatus.Text = standby > 0
            ? $"对比完成 · {completed}/{total} 完成（{standby} 路手动）"
            : $"对比完成 · {completed}/{total} 完成";
    }

    private static BrandVisual ResolveBrandVisualForRoute(ComparisonRouteSnapshot route)
    {
        if (route.Profile is { } profile)
        {
            return ResolveBrandVisualForProfile(profile);
        }
        if (route.FreeProvider is { } free)
        {
            return ServicesSection.ResolveBrandVisual(FreeBrandKey(free));
        }
        if (route.CustomApi is { } custom)
        {
            return ServicesSection.ResolveBrandVisual(CustomBrandKey(custom.Name, custom.Endpoint));
        }
        return ResolveBrandVisualForRef(route.Reference);
    }

    private static BrandVisual ResolveBrandVisualForRef(ComparisonEngineRef reference)
    {
        switch (reference.Kind)
        {
            case ComparisonEngineKind.FreeProvider:
                if (Enum.TryParse<FreeEngineProvider>(reference.Id, true, out var fp))
                {
                    return ServicesSection.ResolveBrandVisual(FreeBrandKey(fp));
                }
                return ServicesSection.ResolveBrandVisual("route:auto");

            case ComparisonEngineKind.Profile:
                try
                {
                    var profile = ProfileManager.Load().Profiles
                        .FirstOrDefault(p => string.Equals(p.Id, reference.Id, StringComparison.Ordinal));
                    if (profile is not null)
                    {
                        return ResolveBrandVisualForProfile(profile);
                    }
                }
                catch { }
                return ServicesSection.ResolveBrandVisual("custom");

            case ComparisonEngineKind.CustomApi:
                try
                {
                    var custom = CustomTranslationApi.LoadAll()
                        .FirstOrDefault(c => string.Equals(c.Id, reference.Id, StringComparison.Ordinal));
                    if (custom is not null)
                    {
                        return ServicesSection.ResolveBrandVisual(CustomBrandKey(custom.Name, custom.Endpoint));
                    }
                }
                catch { }
                return ServicesSection.ResolveBrandVisual("custom");

            default:
                return ServicesSection.ResolveBrandVisual("custom");
        }
    }

    private static BrandVisual ResolveBrandVisualForProfile(ProviderProfile profile)
    {
        switch (profile.ResolvedExecutionKind)
        {
            case EngineExecutionKind.ChatGptDirect:
                return ServicesSection.ResolveBrandVisual("openai");
            case EngineExecutionKind.CodexAppServer:
                return ServicesSection.ResolveBrandVisual("codex");
            case EngineExecutionKind.OmpRpc:
                var up = profile.CliConnection?.UpstreamProviderId ?? string.Empty;
                if (up.Contains("anthropic", StringComparison.OrdinalIgnoreCase) || up.Contains("claude", StringComparison.OrdinalIgnoreCase))
                    return ServicesSection.ResolveBrandVisual("claude");
                if (up.Contains("gemini", StringComparison.OrdinalIgnoreCase) || up.Contains("google", StringComparison.OrdinalIgnoreCase))
                    return ServicesSection.ResolveBrandVisual("gemini");
                if (up.Contains("openai", StringComparison.OrdinalIgnoreCase))
                    return ServicesSection.ResolveBrandVisual("openai");
                return ServicesSection.ResolveBrandVisual("omp");
        }

        var url = profile.ApiBaseUrl ?? string.Empty;
        if (url.Contains("deepseek", StringComparison.OrdinalIgnoreCase)) return ServicesSection.ResolveBrandVisual("deepseek");
        if (url.Contains("openai.com", StringComparison.OrdinalIgnoreCase)) return ServicesSection.ResolveBrandVisual("openai");
        if (url.Contains("anthropic.com", StringComparison.OrdinalIgnoreCase)) return ServicesSection.ResolveBrandVisual("claude");
        if (url.Contains("generativelanguage.googleapis.com", StringComparison.OrdinalIgnoreCase)) return ServicesSection.ResolveBrandVisual("gemini");
        if (url.Contains("bigmodel.cn", StringComparison.OrdinalIgnoreCase)) return ServicesSection.ResolveBrandVisual("zhipu");
        if (url.Contains("siliconflow", StringComparison.OrdinalIgnoreCase)) return ServicesSection.ResolveBrandVisual("siliconflow");
        if (url.Contains("api.groq.com", StringComparison.OrdinalIgnoreCase)) return ServicesSection.ResolveBrandVisual("groq");
        if (url.Contains("openrouter.ai", StringComparison.OrdinalIgnoreCase)) return ServicesSection.ResolveBrandVisual("openrouter");
        if (url.Contains(":11434", StringComparison.OrdinalIgnoreCase)) return ServicesSection.ResolveBrandVisual("ollama");
        if (url.Contains(":1234", StringComparison.OrdinalIgnoreCase)) return ServicesSection.ResolveBrandVisual("lm-studio");
        if (url.Contains(":4000", StringComparison.OrdinalIgnoreCase)) return ServicesSection.ResolveBrandVisual("litellm");

        var text = $"{profile.Name} {profile.TextModel} {url}";
        if (text.Contains("deepseek", StringComparison.OrdinalIgnoreCase)) return ServicesSection.ResolveBrandVisual("deepseek");
        if (text.Contains("claude", StringComparison.OrdinalIgnoreCase)) return ServicesSection.ResolveBrandVisual("claude");
        if (text.Contains("gemini", StringComparison.OrdinalIgnoreCase)) return ServicesSection.ResolveBrandVisual("gemini");
        if (text.Contains("ollama", StringComparison.OrdinalIgnoreCase)) return ServicesSection.ResolveBrandVisual("ollama");
        if (text.Contains("openai", StringComparison.OrdinalIgnoreCase) || text.Contains("gpt-", StringComparison.OrdinalIgnoreCase))
            return ServicesSection.ResolveBrandVisual("openai");

        return ServicesSection.ResolveBrandVisual(profile.ProviderType switch
        {
            ProviderType.AnthropicMessages => "claude",
            ProviderType.GeminiGenerateContent => "gemini",
            ProviderType.OpenAiResponses => "openai",
            _ => "custom",
        });
    }

    private static string FreeBrandKey(FreeEngineProvider provider) => provider switch
    {
        FreeEngineProvider.Bing => "route:bing",
        FreeEngineProvider.Youdao => "route:youdao",
        FreeEngineProvider.MyMemory => "route:mymemory",
        FreeEngineProvider.Yandex => "route:yandex",
        FreeEngineProvider.Google => "route:google",
        _ => "route:auto",
    };

    private static string CustomBrandKey(string? name, string? endpoint)
    {
        var combined = $"{name} {endpoint}";
        if (combined.Contains("deepl", StringComparison.OrdinalIgnoreCase)) return "route:deepl";
        if (combined.Contains("libre", StringComparison.OrdinalIgnoreCase)) return "route:libre";
        if (combined.Contains("caiyun", StringComparison.OrdinalIgnoreCase) || combined.Contains("彩云", StringComparison.OrdinalIgnoreCase))
            return "route:caiyun";
        return "custom";
    }

    // ================= Single-route reading style & conservative sentence alignment =================

    private void ReadingStyleToggle_Click(object sender, RoutedEventArgs e)
    {
        _readingComfortable = !_readingComfortable;
        ApplySingleRouteTypography();
        UpdateReadingToolbarControls(_currentState);
    }

    private void ReadingSentenceAlign_Click(object sender, RoutedEventArgs e)
    {
        _sentenceAlignActive = !_sentenceAlignActive;
        if (_currentState.IsFinalLayerVisible && !string.IsNullOrWhiteSpace(_currentState.FinalText))
        {
            RenderSingleRouteFinalContent(_currentState.FinalText, _currentState.AreResultActionsEnabled);
        }
        UpdateReadingToolbarControls(_currentState);
    }

    private void ApplySingleRouteTypography()
    {
        var fontSize = _readingComfortable ? 16.0 : 14.5;
        TranslateRichResult.FontSize = fontSize;
        TranslateResult.FontSize = fontSize;
        TranslateStreamResult.FontSize = fontSize;
        if (TranslateRichResult.Document is not null)
        {
            TranslateRichResult.Document.LineHeight = _readingComfortable ? 27.0 : 22.0;
        }
    }

    private void UpdateReadingToolbarControls(TranslateUiState state)
    {
        if (ReadingStyleToggleButton is null || ReadingSentenceAlignButton is null)
        {
            return;
        }
        var isComparison = _comparisonSlots.Count > 0;
        ReadingStyleToggleButton.Visibility = isComparison ? Visibility.Collapsed : Visibility.Visible;
        if (_readingComfortable)
        {
            ReadingStyleToggleButton.SetResourceReference(Control.BackgroundProperty, "AccentSoftBrush");
            ReadingStyleToggleButton.SetResourceReference(Control.BorderBrushProperty, "AccentBorderBrush");
            ReadingStyleToggleButton.SetResourceReference(Control.ForegroundProperty, "AccentBrush");
        }
        else
        {
            ReadingStyleToggleButton.ClearValue(Control.BackgroundProperty);
            ReadingStyleToggleButton.ClearValue(Control.BorderBrushProperty);
            ReadingStyleToggleButton.ClearValue(Control.ForegroundProperty);
        }

        if (isComparison ||
            _holdingSummary ||
            state.Phase != TranslateUiPhase.Completed ||
            string.IsNullOrWhiteSpace(state.FinalText))
        {
            ReadingSentenceAlignButton.Visibility = Visibility.Collapsed;
            return;
        }

        var safe = TryBuildSafeSentencePairs(
            TranslateInput.Text,
            state.FinalText,
            out var pairs,
            out var srcCount,
            out var dstCount);
        if (safe)
        {
            ReadingSentenceAlignButton.Visibility = Visibility.Visible;
            ReadingSentenceAlignButton.IsEnabled = true;
            ReadingSentenceAlignButton.ToolTip = $"按顺序对照 {pairs.Count} 组分句。请核对译文是否调整了句序。";
            if (_sentenceAlignActive)
            {
                ReadingSentenceAlignButton.SetResourceReference(Control.BackgroundProperty, "AccentSoftBrush");
                ReadingSentenceAlignButton.SetResourceReference(Control.BorderBrushProperty, "AccentBorderBrush");
                ReadingSentenceAlignButton.SetResourceReference(Control.ForegroundProperty, "AccentBrush");
            }
            else
            {
                ReadingSentenceAlignButton.ClearValue(Control.BackgroundProperty);
                ReadingSentenceAlignButton.ClearValue(Control.BorderBrushProperty);
                ReadingSentenceAlignButton.ClearValue(Control.ForegroundProperty);
            }
        }
        else if (srcCount >= 2 || dstCount >= 2)
        {
            ReadingSentenceAlignButton.Visibility = Visibility.Visible;
            ReadingSentenceAlignButton.IsEnabled = false;
            ReadingSentenceAlignButton.ClearValue(Control.BackgroundProperty);
            ReadingSentenceAlignButton.ClearValue(Control.BorderBrushProperty);
            ReadingSentenceAlignButton.ClearValue(Control.ForegroundProperty);
            ReadingSentenceAlignButton.ToolTip = srcCount != dstCount
                ? $"原文（{srcCount} 句）与译文（{dstCount} 句）分句数量不一致，为避免错位暂不启用逐句联动"
                : "包含列表、代码块或复杂结构，为避免错位已保持整段排版";
        }
        else
        {
            ReadingSentenceAlignButton.Visibility = Visibility.Collapsed;
        }
    }

    private void RenderSingleRouteFinalContent(string finalText, bool resultActionsEnabled)
    {
        ApplySingleRouteTypography();

        if (_sentenceAlignActive &&
            !_holdingSummary &&
            _comparisonSlots.Count == 0 &&
            _currentState.Phase == TranslateUiPhase.Completed &&
            TryBuildSafeSentencePairs(TranslateInput.Text, finalText, out var pairs, out _, out _))
        {
            RenderSentenceLedger(pairs);
            TranslateSentenceLedger.Visibility = Visibility.Visible;
            TranslateRichResult.Visibility = Visibility.Collapsed;
            TranslateResult.Visibility = Visibility.Collapsed;
            return;
        }

        _sentenceAlignActive = false;
        TranslateSentenceLedger.Visibility = Visibility.Collapsed;
        TranslateSentenceLedger.Children.Clear();
        try
        {
            MarkdownPresenter.RenderToFlowDocument(
                TranslateRichResult.Document,
                finalText,
                Application.Current?.Resources ?? Resources,
                resultActionsEnabled: resultActionsEnabled);
            HighlightGlossaryTermsInFlowDocument(
                TranslateRichResult.Document,
                FindMatchedGlossaryEntries(TranslateInput.Text));
            ApplySingleRouteTypography();
            TranslateRichResult.Visibility = Visibility.Visible;
            TranslateResult.Visibility = Visibility.Collapsed;
        }
        catch
        {
            TranslateRichResult.Visibility = Visibility.Collapsed;
            TranslateResult.Visibility = Visibility.Visible;
        }
    }

    private void RenderSentenceLedger(IReadOnlyList<(string Source, string Target)> pairs)
    {
        TranslateSentenceLedger.Children.Clear();
        var fontSize = _readingComfortable ? 15.5 : 14.5;
        for (var i = 0; i < pairs.Count; i++)
        {
            var pair = pairs[i];
            var rowBorder = new Border
            {
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(10, 7, 10, 7),
                Margin = new Thickness(0, 0, 0, 6),
                BorderThickness = new Thickness(1),
                Background = Brushes.Transparent,
            };
            rowBorder.SetResourceReference(Border.BorderBrushProperty, "BorderSubtleBrush");

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var indexPill = new Border
            {
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(5, 1, 5, 1),
                Margin = new Thickness(0, 2, 8, 0),
                VerticalAlignment = VerticalAlignment.Top,
            };
            indexPill.SetResourceReference(Border.BackgroundProperty, "SurfaceMutedBrush");
            var indexLabel = new TextBlock
            {
                Text = (i + 1).ToString(),
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
            };
            indexLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextTertiaryBrush");
            indexPill.Child = indexLabel;
            Grid.SetColumn(indexPill, 0);
            grid.Children.Add(indexPill);

            var contentStack = new StackPanel();
            var targetBlock = new TextBlock
            {
                Text = pair.Target,
                FontSize = fontSize,
                LineHeight = _readingComfortable ? 25.0 : 22.0,
                TextWrapping = TextWrapping.Wrap,
            };
            targetBlock.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            contentStack.Children.Add(targetBlock);

            var sourceHintBlock = new TextBlock
            {
                Text = pair.Source,
                FontSize = 11.5,
                Margin = new Thickness(0, 3, 0, 0),
                TextWrapping = TextWrapping.Wrap,
                Visibility = Visibility.Collapsed,
            };
            sourceHintBlock.SetResourceReference(TextBlock.ForegroundProperty, "TextTertiaryBrush");
            contentStack.Children.Add(sourceHintBlock);

            Grid.SetColumn(contentStack, 1);
            grid.Children.Add(contentStack);
            rowBorder.Child = grid;

            void SetActive(bool active)
            {
                if (active)
                {
                    rowBorder.SetResourceReference(Border.BackgroundProperty, "AccentSoftBrush");
                    rowBorder.SetResourceReference(Border.BorderBrushProperty, "AccentBorderBrush");
                    indexPill.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
                    indexLabel.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryTextBrush");
                    sourceHintBlock.Visibility = Visibility.Visible;
                }
                else
                {
                    rowBorder.Background = Brushes.Transparent;
                    rowBorder.SetResourceReference(Border.BorderBrushProperty, "BorderSubtleBrush");
                    indexPill.SetResourceReference(Border.BackgroundProperty, "SurfaceMutedBrush");
                    indexLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextTertiaryBrush");
                    sourceHintBlock.Visibility = Visibility.Collapsed;
                }
            }

            rowBorder.MouseEnter += (_, _) => SetActive(true);
            rowBorder.MouseLeave += (_, _) => SetActive(false);
            rowBorder.MouseLeftButtonDown += (_, _) =>
            {
                var found = TranslateInput.Text.IndexOf(pair.Source, StringComparison.Ordinal);
                if (found >= 0)
                {
                    TranslateInput.Focus();
                    TranslateInput.Select(found, pair.Source.Length);
                }
                SetActive(true);
            };

            TranslateSentenceLedger.Children.Add(rowBorder);
        }
    }

    internal static bool TryBuildSafeSentencePairs(
        string? source,
        string? target,
        out IReadOnlyList<(string Source, string Target)> pairs,
        out int sourceCount,
        out int targetCount)
    {
        pairs = [];
        sourceCount = 0;
        targetCount = 0;
        if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(target))
        {
            return false;
        }
        var srcTrimmed = source.Trim();
        var dstTrimmed = target.Trim();
        if (ContainsStructuredMarkdownOrCode(srcTrimmed) || ContainsStructuredMarkdownOrCode(dstTrimmed))
        {
            return false;
        }

        var srcParas = SplitParagraphs(srcTrimmed);
        var dstParas = SplitParagraphs(dstTrimmed);
        if (srcParas.Count != dstParas.Count)
        {
            sourceCount = srcParas.Sum(p => SplitSafeSentences(p).Count);
            targetCount = dstParas.Sum(p => SplitSafeSentences(p).Count);
            return false;
        }

        var allSrc = new List<string>();
        var allDst = new List<string>();
        var paragraphsMatch = true;
        for (var i = 0; i < srcParas.Count; i++)
        {
            var s = SplitSafeSentences(srcParas[i]);
            var d = SplitSafeSentences(dstParas[i]);
            paragraphsMatch &= s.Count == d.Count;
            allSrc.AddRange(s);
            allDst.AddRange(d);
        }

        sourceCount = allSrc.Count;
        targetCount = allDst.Count;
        if (!paragraphsMatch || allSrc.Count < 2 || allSrc.Count > 24)
        {
            return false;
        }

        var paired = new List<(string Source, string Target)>(allSrc.Count);
        for (var i = 0; i < allSrc.Count; i++)
        {
            paired.Add((allSrc[i], allDst[i]));
        }
        pairs = paired;
        return true;

        static bool ContainsStructuredMarkdownOrCode(string text)
        {
            if (text.Contains("```", StringComparison.Ordinal) || text.Contains('\t'))
            {
                return true;
            }
            var lines = text.Split('\n');
            foreach (var rawLine in lines)
            {
                var line = rawLine.TrimStart();
                if (line.StartsWith('#') ||
                    line.StartsWith('>') ||
                    line.StartsWith("- ", StringComparison.Ordinal) ||
                    line.StartsWith("* ", StringComparison.Ordinal) ||
                    line.StartsWith("+ ", StringComparison.Ordinal) ||
                    System.Text.RegularExpressions.Regex.IsMatch(line, @"^\d+[.)]\s"))
                {
                    return true;
                }
            }
            return false;
        }

        static List<string> SplitParagraphs(string text) =>
            text.Replace("\r\n", "\n").Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

        static List<string> SplitSafeSentences(string paragraph)
        {
            var normalized = paragraph.Replace("\r\n", " ").Replace('\n', ' ').Trim();
            var result = new List<string>();
            if (string.IsNullOrEmpty(normalized))
            {
                return result;
            }
            var start = 0;
            for (var i = 0; i < normalized.Length; i++)
            {
                var c = normalized[i];
                var isEnd = c is '。' or '！' or '？' or '!' or '?' or '.';
                if (!isEnd)
                {
                    continue;
                }
                if (c == '.')
                {
                    // Guard decimals, abbreviations (e.g., i.e., Mr., Dr., vs.), and ellipses.
                    if (i > 0 && i + 1 < normalized.Length && char.IsDigit(normalized[i - 1]) && char.IsDigit(normalized[i + 1]))
                    {
                        continue;
                    }
                    if (i + 1 < normalized.Length && normalized[i + 1] == '.')
                    {
                        continue;
                    }
                    if (IsKnownAbbreviation(normalized, i))
                    {
                        continue;
                    }
                    if (i + 1 < normalized.Length && !char.IsWhiteSpace(normalized[i + 1]) && normalized[i + 1] is not ('"' or '\'' or ')' or '”' or '’' or '）'))
                    {
                        continue;
                    }
                }
                while (i + 1 < normalized.Length && normalized[i + 1] is '"' or '\'' or '”' or '’' or ')' or '）')
                {
                    i++;
                }
                var segment = normalized[start..(i + 1)].Trim();
                if (!string.IsNullOrEmpty(segment))
                {
                    result.Add(segment);
                }
                start = i + 1;
            }
            if (start < normalized.Length)
            {
                var tail = normalized[start..].Trim();
                if (!string.IsNullOrEmpty(tail))
                {
                    result.Add(tail);
                }
            }
            return result;
        }

        static bool IsKnownAbbreviation(string text, int dotIndex)
        {
            var tokenStart = dotIndex;
            while (tokenStart > 0 && (char.IsLetterOrDigit(text[tokenStart - 1]) || text[tokenStart - 1] == '.'))
            {
                tokenStart--;
            }
            var token = text[tokenStart..(dotIndex + 1)];
            return token.Equals("e.g.", StringComparison.OrdinalIgnoreCase) ||
                   token.Equals("i.e.", StringComparison.OrdinalIgnoreCase) ||
                   token.Equals("etc.", StringComparison.OrdinalIgnoreCase) ||
                   token.Equals("vs.", StringComparison.OrdinalIgnoreCase) ||
                   token.Equals("Dr.", StringComparison.OrdinalIgnoreCase) ||
                   token.Equals("Mr.", StringComparison.OrdinalIgnoreCase) ||
                   token.Equals("Mrs.", StringComparison.OrdinalIgnoreCase) ||
                   token.Equals("Ms.", StringComparison.OrdinalIgnoreCase) ||
                   token.Equals("Prof.", StringComparison.OrdinalIgnoreCase);
        }
    }

    private static IReadOnlyList<GlossaryEntry> FindMatchedGlossaryEntries(string? source)
    {
        if (string.IsNullOrWhiteSpace(source))
        {
            return [];
        }
        try
        {
            return GlossaryStore.Load()
                .Where(e => e.Enabled &&
                            !string.IsNullOrWhiteSpace(e.SourceTerm) &&
                            source.Contains(e.SourceTerm, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(e => e.SourceTerm.Length)
                .ToArray();
        }
        catch
        {
            return [];
        }
    }
}
