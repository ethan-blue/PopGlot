using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using PopGlot.Windows.Services;

namespace PopGlot.Windows;

internal enum TranslationSessionState
{
    ReadingSelection,
    Capturing,
    Recognizing,
    Translating,
    Completed,
    Failed,
    Cancelled,
}

internal static class TranslationSessionStateText
{
    public static string Describe(TranslationSessionState state) => state switch
    {
        TranslationSessionState.ReadingSelection => "正在读取选中的文字",
        TranslationSessionState.Capturing => "正在准备截图",
        TranslationSessionState.Recognizing => "正在识别画面文字",
        TranslationSessionState.Translating => "正在翻译",
        TranslationSessionState.Completed => "翻译完成",
        TranslationSessionState.Failed => "需要处理",
        TranslationSessionState.Cancelled => "已取消",
        _ => throw new ArgumentOutOfRangeException(nameof(state)),
    };
}

/// <summary>
/// The floating result card shown for selection, screenshot, and typed input.
/// </summary>
public partial class TranslationPanelWindow : Window
{
    private Rect _anchorPixels;
    private readonly VocabularyStore? _vocabulary;
    private readonly Func<ShellSettings> _shellSettings;
    private readonly Action<string?>? _openSettings;
    // The fifth argument is the session's REAL state: expanding must never
    // upgrade an unfinished panel result to a Completed one in the workbench.
    private readonly Action<string, string?, string?, string?, TranslationSessionState>? _openInMain;
    private readonly TranslationCoordinator _coordinator;
    private readonly TranslationPanelStreamGate _gate = new();
    private readonly EventHandler _themeChangedHandler;
    // The XAML binds both speak icons' Fill to the button Foreground.
    // Speaking replaces those expressions with dynamic AccentBrush
    // references, so the original bindings are captured here for the stop
    // path: ClearValue would erase the expressions for good and leave the
    // idle icons with no fill (the expression itself is the local value).
    private readonly System.Windows.Data.Binding? _sourceSpeakIconFillBinding;
    private readonly System.Windows.Data.Binding? _resultSpeakIconFillBinding;
    // Same contract for the copy-success feedback on both copy icons.
    private readonly System.Windows.Data.Binding? _sourceCopyIconFillBinding;
    private readonly System.Windows.Data.Binding? _resultCopyIconFillBinding;
    private readonly System.Windows.Data.Binding? _summaryCopyIconFillBinding;
    private readonly System.Windows.Data.Binding? _summarySpeakIconFillBinding;

    private CancellationTokenSource? _operation;
    // T9.21：程序化写入原文（划词/截图/取字/会话恢复）不是用户编辑，
    // 不得触发「改原文即取消」；用户键入编辑则取消在途请求并围栏 epoch。
    private bool _sourceWriteSuspended;
    private bool _sourceExpanded;
    private bool _suppressSourceToggle;
    private int _languageSavesPending;
    private readonly SummaryLifecycleCoordinator _summaryLifecycle = new();
    private bool _holdingSummary;
    private bool _summaryDrawerExpanded;
    private long _summaryViewGeneration;
    private string _summaryStreamText = string.Empty;
    private bool _summaryComplete;
    private string _translationBadge = string.Empty;
    private string _translationRoute = string.Empty;
    private string _translationStatus = string.Empty;
    private TranslationSession? _translationSession;
    private Func<CancellationToken, long, Task>? _retry;
    private byte[]? _screenshot;
    private Drawing.Bitmap? _screenshotBitmap;
    private bool _userEditedRecognizedSource;
    private bool _isLocalOcrSession;
    private bool _ocrEnglishTipDismissed;
    private string _translation = string.Empty;
    private readonly StringBuilder _streamBuilder = new();
    private string? _translationSource;
    private readonly ReadingModeState _reading = new();
    private readonly TranslationRoundTripCache _roundTripCache = new();
    private string _translationNote = string.Empty;
    private string _sourceKind = "划词";
    private bool _userMoved;
    private Point? _lockedTopLeftPixels;
    // DPI transitions reposition exactly once, at ApplicationIdle: during the
    // WM_DPICHANGED transition itself the window's own scale is stale.
    private bool _dpiRepositionPending;
    private bool _languageChangeSuspended = true;
    private bool _readyForKeyboard;
    private bool _isFixedRegionSession;

    internal Action? RouteChanged { get; set; }
    internal Action? RecaptureFixedRegionRequested { get; set; }
    internal Action? ReselectFixedRegionRequested { get; set; }
    internal Action<string, string?, string?, IReadOnlyList<ComparisonSlotTransferItem>>? OpenComparisonInMainRequested { get; init; }
    internal Func<string, Task<bool>>? ReplaceInSourceWindowRequested { get; set; }
    internal bool IsFixedRegionSession => _isFixedRegionSession;
    internal bool IsReadyForKeyboard => _readyForKeyboard;
    internal bool IsClosing => _closing;
    private bool _closing;
    private string _sessionId = Guid.NewGuid().ToString("N");
    private int _openDropDowns;
    private long _inputAcquisitionMs;
    /// <summary>P02: the trace of the in-flight operation, for the UI-level
    /// cancel-request mark. Cleared when a new operation begins.</summary>
    private Services.InteractionTrace? _operationTrace;
    private long _lastStreamRenderTicks;
    private bool _translationIsMarkdown;
    private bool _resetGeometryOnShow;
    // 风格预提示（免费引擎或截图视觉直译）：随本次操作传入或于截图操作
    // 起点就地设置，准备态状态文本不得瞬间覆盖它；真实流式文本或终态
    // 一旦落地即让位。
    private string? _pendingStyleNotice;

    internal TranslationPanelWindow(
        Rect anchorPixels,
        HistoryStore history,
        Func<ShellSettings> shellSettings,
        Action<string?>? openSettings = null,
        Action<string, string?, string?, string?, TranslationSessionState>? openInMain = null,
        VocabularyStore? vocabulary = null,
        TranslationCoordinator? coordinator = null)
    {
        _anchorPixels = anchorPixels;
        _vocabulary = vocabulary;
        _shellSettings = shellSettings;
        _openSettings = openSettings;
        _openInMain = openInMain;
        _coordinator = coordinator ?? new TranslationCoordinator(history, vocabulary);

        InitializeComponent();
        if (_webUiEnabled)
        {
            MinWidth = MinFloatingWidthDip;
            Width = DefaultFloatingWidthDip;
            MinHeight = 112;
            Height = ReuseInitialHeightDip;
        }
        ApplyCompactThemeTokens();
        InterfaceKeys.RefreshHints(this);
        RefreshPinTooltip();
        Ui.AttachCompositionTracker(SourceInputBox);
        _sourceSpeakIconFillBinding = SourceSpeakIcon.GetBindingExpression(System.Windows.Shapes.Shape.FillProperty)?.ParentBinding;
        _resultSpeakIconFillBinding = ResultSpeakIcon.GetBindingExpression(System.Windows.Shapes.Shape.FillProperty)?.ParentBinding;
        _sourceCopyIconFillBinding = SourceCopyIcon.GetBindingExpression(System.Windows.Shapes.Shape.FillProperty)?.ParentBinding;
        _resultCopyIconFillBinding = ResultCopyIcon.GetBindingExpression(System.Windows.Shapes.Shape.FillProperty)?.ParentBinding;
        _summaryCopyIconFillBinding = SummaryCopyIcon.GetBindingExpression(System.Windows.Shapes.Shape.FillProperty)?.ParentBinding;
        _summarySpeakIconFillBinding = SummarySpeakIcon.GetBindingExpression(System.Windows.Shapes.Shape.FillProperty)?.ParentBinding;

        SourceLangCombo.ItemsSource = LanguageCatalog.Sources;
        TargetLangCombo.ItemsSource = LanguageCatalog.Targets;
        var stored = CoreBridge.GetSettings();
        SourceLangCombo.SelectedItem = LanguageCatalog.ResolveSource(stored.SourceLanguage);
        TargetLangCombo.SelectedItem = LanguageCatalog.ResolveTarget(stored.TargetLanguage);
        _languageChangeSuspended = false;

        TrackDropDown(SourceLangCombo);
        TrackDropDown(TargetLangCombo);
        IsVisibleChanged += OnIsVisibleChanged;
        CoreBridge.LanguagePairChanged += OnLanguagePairChanged;

        TtsService.SpeakingStateChanged += OnTtsSpeakingStateChanged;

        // Opaque window now: DWM rounds the corners and draws the shadow,
        // and the immersive-dark attribute keeps the frame theme-correct.
        _themeChangedHandler = (_, _) =>
        {
            if (Dispatcher.CheckAccess())
            {
                ApplyCompactThemeTokens();
                ThemeService.ApplyWindowChrome(this);
                RefreshSingleEngineBrandVisual();
                RefreshComparisonCardThemes();
                OnWebUiThemeChanged();
            }
            else
            {
                _ = Dispatcher.BeginInvoke(() =>
                {
                    ApplyCompactThemeTokens();
                    ThemeService.ApplyWindowChrome(this);
                    RefreshSingleEngineBrandVisual();
                    RefreshComparisonCardThemes();
                    OnWebUiThemeChanged();
                });
            }
        };
        ThemeService.ApplyWindowChrome(this);
        ThemeService.ThemeChanged += _themeChangedHandler;

        Activated += (_, _) => _readyForKeyboard = true;
        Loaded += OnLoaded;
        SizeChanged += (_, _) =>
        {
            if (_reveal.Pending || IsPrewarming || !IsVisible) return;
            if (!IsWebUiActive) UpdateReadingBudget();
            PositionNearAnchor();
        };
        Closed += (_, _) =>
        {
            _closing = true;
            CoreBridge.LanguagePairChanged -= OnLanguagePairChanged;
            ThemeService.ThemeChanged -= _themeChangedHandler;
            TtsService.SpeakingStateChanged -= OnTtsSpeakingStateChanged;
            CancelOperation();
        };

        RenderIdle();
        SetSourceExpanded(false);
        UpdateSourcePreviewText();
        RefreshStyleSelector();
        RefreshSummaryCapability();
    }

    /// <summary>
    /// Resets per-session presentation and repositions the live window (and its
    /// warm WebView2 surface) near <paramref name="anchorPixels"/> so subsequent
    /// selection/screenshot popups avoid tearing down and recreating WebView2.
    /// </summary>
    internal void PrepareForReuse(Rect anchorPixels, Func<string, Task<bool>>? replaceInSourceWindow)
    {
        _reveal.FinishPrewarm();
        ResetWebUiFailureForReuse();
        CancelOperation();
        CancelSummary();
        ClearComparisonState();

        _anchorPixels = anchorPixels;
        ReplaceInSourceWindowRequested = replaceInSourceWindow;
        _sessionId = Guid.NewGuid().ToString("N");
        _sourceKind = "划词";
        _userMoved = false;
        _lockedTopLeftPixels = null;
        _readyForKeyboard = false;
        _isFixedRegionSession = false;
        _screenshot = null;
        _screenshotBitmap?.Dispose();
        _screenshotBitmap = null;
        _userEditedRecognizedSource = false;
        _isLocalOcrSession = false;
        _ocrEnglishTipDismissed = false;
        _translation = string.Empty;
        _translationSource = null;
        _translationNote = string.Empty;
        _translationBadge = string.Empty;
        _translationRoute = string.Empty;
        _translationStatus = string.Empty;
        _translationSession = null;
        _retry = null;
        _pendingStyleNotice = null;
        _operationTrace = null;
        _lastStreamRenderTicks = 0;
        _singleCardCopiedFeedback = false;
        _copiedComparisonCardIndex = null;
        _webUiEditedTranslations.Clear();
        _selectionReadInFlight = false;
        _holdingSummary = false;
        _summaryDrawerExpanded = false;
        _summaryStreamText = string.Empty;
        _summaryComplete = false;
        _reading.CaptureTranslation(string.Empty, string.Empty);

        PinToggle.IsChecked = false;
        RefreshPinTooltip();
        SetSourceKindLabel(null);
        FixedRegionBar.Visibility = Visibility.Collapsed;
        OcrEnglishNoticeBar.Visibility = Visibility.Collapsed;
        ExplanationBox.Visibility = Visibility.Collapsed;
        WarningBox.Visibility = Visibility.Collapsed;
        TermsList.Visibility = Visibility.Collapsed;
        PhoneticText.Visibility = Visibility.Collapsed;
        SummaryDrawer.Visibility = Visibility.Collapsed;
        ErrorSettingsButton.Visibility = Visibility.Collapsed;

        WriteSourceText(string.Empty);
        SetSourceExpanded(false);
        UpdateSourcePreviewText();
        if (IsVisible || !_webUiEnabled)
        {
            RefreshStyleSelector();
            RefreshSummaryCapability();
        }

        _resetGeometryOnShow = true;
        RenderIdle();
    }


    private void FitInitialHeightToSource(string? source)
    {
        if (_userMoved || (_webUiEnabled && !_webUiFailed))
        {
            return;
        }

        // Open long selections with room to read the answer, not just the
        // source. The monitor work area caps the preferred height below;
        // user-resized windows retain their chosen size.
        var length = source?.Trim().Length ?? 0;
        var nextHeight = length switch
        {
            <= 80 => (int)MinHeight,
            <= 420 => 480,
            <= 900 => 560,
            _ => 640,
        };
        var scale = ScreenGeometry.ScaleOfMonitorAtPixel(new Point(_anchorPixels.Left, _anchorPixels.Top));
        var workArea = ScreenGeometry.WorkAreaForAnchor(_anchorPixels);
        nextHeight = (int)Math.Min(nextHeight, Math.Max(MinHeight, workArea.Height / scale.Y - 24));
        if (Math.Abs(Height - nextHeight) > 0.5)
        {
            Height = nextHeight;
            _lockedTopLeftPixels = null;
            PositionNearAnchor();
        }
        else
        {
            Height = nextHeight;
        }
    }

    // Reserve the majority of the reading surface for the translation. Fixed
    // source/explanation caps previously consumed almost all of a small panel.
    // The explanation is part of the result (语义解释 / 可能原因 / 建议动作): its
    // old ceiling of 72 px squeezed those into two lines behind a nested
    // scrollbar, so it now takes three quarters of the spare height (32–260 px) while the
    // translation row keeps the remaining `*` share.
    private void UpdateReadingBudget()
    {
        if (IsWebUiActive) return;
        var height = ActualHeight > 0 ? ActualHeight : Height;
        var spare = Math.Max(0, height - 380);
        var sourceMax = _isLocalOcrSession
            ? Math.Clamp(64 + spare * 0.22, 64, 128)
            : Math.Clamp(52 + spare * 0.20, 52, 112);
        SourceInputBox.MaxHeight = sourceMax;
        ExplanationScrollViewer.MaxHeight = Math.Clamp(32 + spare * 0.35, 32, 160);

        if (_comparisonActive)
        {
            ResultTextRow.Height = new GridLength(1, GridUnitType.Star);
            ResultTextRow.MaxHeight = double.PositiveInfinity;
            BottomSpacerRow.Height = new GridLength(0);
            TextLayerGrid.MaxHeight = double.PositiveInfinity;
            TranslationTextBox.MaxHeight = double.PositiveInfinity;
            TranslationRichBox.MaxHeight = double.PositiveInfinity;
            SummaryDrawerScroll.MaxHeight = Math.Clamp(88 + spare * 0.25, 88, 150);
            return;
        }

        ResultTextRow.Height = GridLength.Auto;
        BottomSpacerRow.Height = new GridLength(1, GridUnitType.Star);
        var sourceEditorReserve = SourceEditorPanel.Visibility == Visibility.Visible
            ? sourceMax + 40d
            : 0d;
        var extraSourceBars =
            (FixedRegionBar.Visibility == Visibility.Visible ? 32d : 0d) +
            (OcrEnglishNoticeBar.Visibility == Visibility.Visible ? 30d : 0d) +
            (PhoneticText.Visibility == Visibility.Visible ? 20d : 0d);
        var explanationReserve =
            ExplanationBox.Visibility == Visibility.Visible ||
            WarningBox.Visibility == Visibility.Visible ||
            TermsList.Visibility == Visibility.Visible
                ? ExplanationScrollViewer.MaxHeight + 6d
                : 0d;
        var summaryMax = Math.Clamp(88 + spare * 0.25, 88, 150);
        SummaryDrawerScroll.MaxHeight = summaryMax;
        var summaryReserve = SummaryDrawer.Visibility == Visibility.Visible
            ? summaryMax + 34d
            : 0d;
        var textMax = Math.Max(100d, height - 152d - sourceEditorReserve - extraSourceBars - explanationReserve - summaryReserve);
        ResultTextRow.MaxHeight = textMax;
        TextLayerGrid.MaxHeight = textMax;
        TranslationTextBox.MaxHeight = textMax;
        TranslationRichBox.MaxHeight = textMax;
    }

    private void OnTtsSpeakingStateChanged(object? sender, bool isSpeaking)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_closing)
            {
                return;
            }
            if (isSpeaking)
            {
                // Dynamic reference: a static FindResource brush goes stale
                // when the theme flips while speech is running.
                SourceSpeakIcon.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "AccentBrush");
                ResultSpeakIcon.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "AccentBrush");
                SummarySpeakIcon.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "AccentBrush");
            }
            else
            {
                // Re-apply the captured Foreground bindings instead of
                // ClearValue: the binding expressions ARE the local values,
                // so clearing them would leave the idle icons with no fill.
                if (_sourceSpeakIconFillBinding is not null)
                {
                    SourceSpeakIcon.SetBinding(System.Windows.Shapes.Shape.FillProperty, _sourceSpeakIconFillBinding);
                }
                if (_resultSpeakIconFillBinding is not null)
                {
                    ResultSpeakIcon.SetBinding(System.Windows.Shapes.Shape.FillProperty, _resultSpeakIconFillBinding);
                }
                if (_summarySpeakIconFillBinding is not null)
                {
                    SummarySpeakIcon.SetBinding(System.Windows.Shapes.Shape.FillProperty, _summarySpeakIconFillBinding);
                }
            }
            SourceSpeakBtn.ToolTip = isSpeaking ? "停止朗读" : "朗读原文";
            ResultSpeakBtn.ToolTip = $"{(isSpeaking ? "停止朗读" : "朗读译文")} ({InterfaceKeys.SpeakHotkey.DisplayName})";
            SummarySpeakBtn.ToolTip = isSpeaking ? "停止朗读" : "朗读要点";
            // The accessibility name follows the ToolTip so screen readers
            // announce the action the click will actually perform right now.
            System.Windows.Automation.AutomationProperties.SetName(SourceSpeakBtn, (string)SourceSpeakBtn.ToolTip);
            System.Windows.Automation.AutomationProperties.SetName(ResultSpeakBtn, isSpeaking ? "停止朗读" : "朗读译文");
            System.Windows.Automation.AutomationProperties.SetName(SummarySpeakBtn, isSpeaking ? "停止朗读" : "朗读要点");
            PushWebUiSnapshot();
        });
    }

    private string SourceLanguage =>
        (SourceLangCombo.SelectedItem as LanguageOption)?.Tag ?? LanguageCatalog.Auto;

    private string TargetLanguage =>
        (TargetLangCombo.SelectedItem as LanguageOption)?.Tag ?? "zh-CN";

    internal Border StreamIndicatorPill => StreamIndicator;
    internal TextBlock StatusTextBlock => StatusText;
    internal TextBox StreamTextBox => TranslationTextBox;
    internal RichTextBox FinalRichBox => TranslationRichBox;
    internal bool IsHoldingSummary => _holdingSummary;
    internal string SummaryStreamText => _summaryStreamText;
    internal bool IsSummaryComplete => _summaryComplete;

    // ================= Entry points =================

    private void SetSourceKindLabel(string? text)
    {
        if (HeaderModeTag is not null)
        {
            HeaderModeTag.Text = _sourceKind switch
            {
                "取字" => "OCR",
                var s when !string.IsNullOrWhiteSpace(s) => s,
                _ => "划词",
            };
        }
        if (string.IsNullOrWhiteSpace(text))
        {
            SourceKindLabel.Text = string.Empty;
            SourceKindLabel.Visibility = Visibility.Collapsed;
            return;
        }
        SourceKindLabel.Text = text;
        SourceKindLabel.Visibility = Visibility.Visible;
    }

    internal bool IsSourceExpanded => _sourceExpanded;

    internal void SetSourceExpanded(bool expanded, bool focusEditor = false)
    {
        _sourceExpanded = expanded;
        _suppressSourceToggle = true;
        try
        {
            SourceToggleButton.IsChecked = expanded;
        }
        finally
        {
            _suppressSourceToggle = false;
        }

        SourceEditorPanel.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        SourceToggleCue.Text = expanded ? "收起" : "展开";
        if (SourceChevronIcon.RenderTransform is RotateTransform rotate)
        {
            rotate.Angle = expanded ? 0 : -90;
        }
        System.Windows.Automation.AutomationProperties.SetName(
            SourceToggleButton,
            expanded ? "收起原文" : "展开原文");
        UpdateSourcePreviewText();
        UpdateReadingBudget();
        if (expanded && focusEditor)
        {
            SourceInputBox.Focus();
        }
        PushWebUiSnapshot();
    }

    private void SourceToggleButton_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressSourceToggle)
        {
            return;
        }
        SetSourceExpanded(SourceToggleButton.IsChecked == true, focusEditor: false);
    }

    private async void SourceRetranslate_Click(object sender, RoutedEventArgs e)
    {
        await RetranslateCurrentTextAsync(forceRefresh: true);
    }

    private void UpdateSourcePreviewText()
    {
        if (SourcePreviewText is null || SourceInputBox is null)
        {
            return;
        }
        var raw = SourceInputBox.Text;
        if (string.IsNullOrWhiteSpace(raw))
        {
            SourcePreviewText.Text = "输入或粘贴待翻译文本…";
            SourcePreviewText.Opacity = 0.65;
            return;
        }
        var singleLine = CollapsePreviewWhitespace(raw);
        SourcePreviewText.Text = singleLine;
        SourcePreviewText.Opacity = 1.0;
    }

    private static string CollapsePreviewWhitespace(string text)
    {
        var sb = new StringBuilder(Math.Min(text.Length, 240));
        var prevSpace = true;
        foreach (var ch in text)
        {
            if (char.IsWhiteSpace(ch))
            {
                if (!prevSpace && sb.Length > 0)
                {
                    sb.Append(' ');
                    prevSpace = true;
                }
            }
            else
            {
                sb.Append(ch);
                prevSpace = false;
                if (sb.Length >= 220)
                {
                    break;
                }
            }
        }
        return sb.ToString().Trim();
    }

    private void SetFixedRegionBanner(FixedCaptureRegion? region, bool wasClamped = false)
    {
        if (region is null)
        {
            _isFixedRegionSession = false;
            FixedRegionBar.Visibility = Visibility.Collapsed;
            FixedRegionMetaText.Text = string.Empty;
            return;
        }
        _isFixedRegionSession = true;
        FixedRegionMetaText.Text = wasClamped
            ? $"{region.Name} · {region.Width}×{region.Height} · {FixedRegionResolver.ClampedStatusHint}"
            : $"{region.Name} · {region.Width}×{region.Height}";
        FixedRegionStatusDot.SetResourceReference(
            Border.BackgroundProperty,
            wasClamped ? "WarningBrush" : "AccentBrush");
        FixedRegionBar.Visibility = Visibility.Visible;
        PushWebUiSnapshot();
    }

    private void RecaptureFixedRegion_Click(object sender, RoutedEventArgs e) =>
        RecaptureFixedRegionRequested?.Invoke();

    private void ReselectFixedRegion_Click(object sender, RoutedEventArgs e) =>
        ReselectFixedRegionRequested?.Invoke();

    private void OcrEnglishNoticeDismiss_Click(object sender, RoutedEventArgs e)
    {
        _ocrEnglishTipDismissed = true;
        OcrEnglishNoticeBar.Visibility = Visibility.Collapsed;
        UpdateReadingBudget();
    }

    private void ActivateLocalOcrSourceUi(string? recognizedText)
    {
        _isLocalOcrSession = true;
        SourceInputBox.MinHeight = 56;
        SourceLabel.Text = "识别原文";
        SetSourceKindLabel(_sourceKind == "取字"
            ? "· 本机 OCR 取字 · 改字按 Enter 重译"
            : "· 本机 OCR · 改字按 Enter 重译");
        OcrEnglishNoticeBar.Visibility = !WindowsOcrService.HasEnglishOcrInstalled() && !_ocrEnglishTipDismissed
            ? Visibility.Visible
            : Visibility.Collapsed;
        SetSourceExpanded(true);
        if (!string.IsNullOrWhiteSpace(recognizedText))
        {
            FitInitialHeightToSource(recognizedText);
        }
        UpdateReadingBudget();
    }

    private void DeactivateLocalOcrSourceUi()
    {
        _isLocalOcrSession = false;
        SourceInputBox.MinHeight = 52;
        OcrEnglishNoticeBar.Visibility = Visibility.Collapsed;
        UpdateReadingBudget();
    }

    private bool HasScreenshotSource => (_screenshot is { Length: > 0 }) || _screenshotBitmap is not null;

    private void ClearScreenshotSources()
    {
        _screenshot = null;
        _screenshotBitmap?.Dispose();
        _screenshotBitmap = null;
    }

    /// <summary>
    /// Stage 1 soft-idle memory hygiene: releases cached screenshot bytes and
    /// GDI+ Bitmap, and breaks any retry closure still capturing screenshot data
    /// so hidden reusable panels never retain multi-megabyte images while idle.
    /// </summary>
    internal void ReleaseIdleScreenshotResources()
    {
        if (_closing)
        {
            return;
        }

        var hadScreenshot = HasScreenshotSource || _sourceKind is "截图" or "固定区域" or "取字";
        ClearScreenshotSources();
        if (hadScreenshot)
        {
            var text = (!string.IsNullOrWhiteSpace(_translationSource)
                ? _translationSource
                : SourceInputBox?.Text)?.Trim();
            _retry = !string.IsNullOrEmpty(text)
                ? (token, ep) => TranslateTextAsync(text, token, ep, forceRefresh: true)
                : null;
        }
    }

    private void SetScreenshotBytes(byte[]? image)
    {
        _screenshotBitmap?.Dispose();
        _screenshotBitmap = null;
        _screenshot = image;
    }

    private void SetScreenshotBitmap(Drawing.Bitmap bitmap)
    {
        _screenshot = null;
        if (!ReferenceEquals(_screenshotBitmap, bitmap))
        {
            _screenshotBitmap?.Dispose();
            _screenshotBitmap = bitmap;
        }
    }

    internal async Task StartSelectionAsync(
        ClipboardSelectionService selectionService,
        nint targetWindow = 0,
        Services.InteractionTrace? trace = null)
    {
        ArgumentNullException.ThrowIfNull(selectionService);
        _sourceKind = "划词";
        SetSourceKindLabel("· 划词");
        SetFixedRegionBanner(null);
        ClearScreenshotSources();
        _userEditedRecognizedSource = false;
        _adHocComparisonSettings = null;
        DeactivateLocalOcrSourceUi();
        SetSourceExpanded(false);
        await RunOperationAsync(async (cancellation, epoch) =>
        {
            RenderState(TranslationSessionState.ReadingSelection);
            SourceLabel.Text = "所选文字";
            var inputTimer = Stopwatch.StartNew();
            _selectionReadInFlight = true;
            string source;
            try
            {
                source = await selectionService.ReadSelectionAsync(cancellation, targetWindow);
            }
            finally
            {
                _selectionReadInFlight = false;
            }
            inputTimer.Stop();
            _inputAcquisitionMs = inputTimer.ElapsedMilliseconds;
            WriteSourceText(source);
            FitInitialHeightToSource(source);

            // Only now take focus: activating earlier would have moved the
            // foreground window away from the app we just sent Ctrl+C to.
            AllowKeyboardInteraction();

            _retry = (token, ep) => TranslateTextAsync(source, token, ep, forceRefresh: true);
            await TranslateTextAsync(source, cancellation, epoch, trace);
        });
    }

    internal async Task StartScreenshotAsync(byte[] image, Services.InteractionTrace? trace = null)
    {
        ArgumentNullException.ThrowIfNull(image);
        _sourceKind = "截图";
        SetSourceKindLabel("· 截图");
        SetFixedRegionBanner(null);
        SetScreenshotBytes(image);
        _userEditedRecognizedSource = false;
        _adHocComparisonSettings = null;
        DeactivateLocalOcrSourceUi();
        SetSourceExpanded(false);
        SourceLabel.Text = "画面文字";
        AllowKeyboardInteraction();
        _retry = (token, ep) => TranslateScreenshotAsync(image, token, ep);
        await RunOperationAsync((cancellation, epoch) => TranslateScreenshotAsync(image, cancellation, epoch, trace));
    }

    internal async Task StartFixedRegionScreenshotAsync(
        byte[] image,
        FixedCaptureRegion region,
        bool wasClamped = false,
        bool stealFocus = false,
        Services.InteractionTrace? trace = null)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(region);
        _sourceKind = "固定区域";
        SetSourceKindLabel("· 固定区域");
        SetFixedRegionBanner(region, wasClamped);
        SetScreenshotBytes(image);
        _userEditedRecognizedSource = false;
        _adHocComparisonSettings = null;
        DeactivateLocalOcrSourceUi();
        SetSourceExpanded(false);
        SourceLabel.Text = "画面文字";
        if (stealFocus)
        {
            AllowKeyboardInteraction();
        }
        _retry = (token, ep) => TranslateScreenshotAsync(image, token, ep);
        await RunOperationAsync((cancellation, epoch) => TranslateScreenshotAsync(image, cancellation, epoch, trace));
    }

    internal async Task StartScreenshotOcrBitmapAsync(Drawing.Bitmap bitmap, Services.InteractionTrace? trace = null)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        _sourceKind = "取字";
        SetSourceKindLabel("· 本机 OCR 取字");
        SetFixedRegionBanner(null);
        SetScreenshotBitmap(bitmap);
        _userEditedRecognizedSource = false;
        _adHocComparisonSettings = null;
        ActivateLocalOcrSourceUi(null);
        SourceLabel.Text = "画面提取文字";
        AllowKeyboardInteraction();
        _retry = (token, ep) => RecognizeOcrBitmapAsync(bitmap, token, ep);
        await RunOperationAsync((cancellation, epoch) => RecognizeOcrBitmapAsync(bitmap, cancellation, epoch, trace));
        if (trace is not null)
        {
            trace.SetOutcome("ocr-only");
            Services.InteractionTraceCollector.Publish(trace);
        }
    }

    private Task RecognizeOcrBitmapAsync(Drawing.Bitmap bitmap, CancellationToken cancellationToken, long epoch, Services.InteractionTrace? trace = null)
    {
        // Clone synchronously on the UI thread while _screenshotBitmap is guaranteed
        // alive so a subsequent PrepareForReuse/OnClosed Dispose() can never cause
        // a GDI+ use-after-free while the background OCR Task.Run is still reading.
        var workingCopy = (Drawing.Bitmap)bitmap.Clone();
        return RecognizeOcrCoreAsync(
            async () =>
            {
                using (workingCopy)
                {
                    return await WindowsOcrService.RecognizeBitmapAsync(workingCopy, SourceLanguage, cancellationToken);
                }
            },
            epoch,
            trace);
    }

    internal async Task StartScreenshotOcrAsync(byte[] image, Services.InteractionTrace? trace = null)
    {
        ArgumentNullException.ThrowIfNull(image);
        _sourceKind = "取字";
        SetSourceKindLabel("· 本机 OCR 取字");
        SetFixedRegionBanner(null);
        SetScreenshotBytes(image);
        _userEditedRecognizedSource = false;
        _adHocComparisonSettings = null;
        ActivateLocalOcrSourceUi(null);
        SourceLabel.Text = "画面提取文字";
        AllowKeyboardInteraction();
        _retry = (token, ep) => RecognizeOcrAsync(image, token, ep);
        await RunOperationAsync((cancellation, epoch) => RecognizeOcrAsync(image, cancellation, epoch, trace));
        // P02: an OCR-only run has no translation session to close the trace;
        // publish once the interaction is terminal.
        if (trace is not null)
        {
            trace.SetOutcome("ocr-only");
            Services.InteractionTraceCollector.Publish(trace);
        }
    }

    private Task RecognizeOcrAsync(byte[] image, CancellationToken cancellationToken, long epoch, Services.InteractionTrace? trace = null) =>
        RecognizeOcrCoreAsync(
            () => WindowsOcrService.RecognizeTextAsync(image, SourceLanguage, cancellationToken),
            epoch,
            trace);

    private async Task RecognizeOcrCoreAsync(Func<Task<string>> recognizeAsync, long epoch, Services.InteractionTrace? trace = null)
    {
        RenderState(TranslationSessionState.Recognizing);
        SetResultActionsEnabled(false);
        trace?.Mark(TracePoint.OcrStarted);
        string recognized;
        try
        {
            recognized = await recognizeAsync();
        }
        finally
        {
            trace?.Mark(TracePoint.OcrEnded);
        }
        if (string.IsNullOrWhiteSpace(recognized))
        {
            throw new InvalidOperationException("未能在所选区域识别出有效文字。");
        }

        // The recognized text is the original text: it is shown, stored and
        // auto-copied verbatim. Visual Pangu spacing must never be written
        // back into the original (it used to insert spaces inside paths).
        _translationSource = recognized;
        _userEditedRecognizedSource = false;
        WriteSourceText(recognized);
        ActivateLocalOcrSourceUi(recognized);
        _gate.OnCompleted(recognized);
        SetTranslationContent(recognized, isMarkdown: false);
        SetResultActionsEnabled(true);
        await TrySetClipboardAsync(recognized);

        RenderState(TranslationSessionState.Completed);
        EngineBadge.Text = "离线 OCR 取字";
        SetBadgeTone(failed: false);
        StatusText.Text = "已提取文字并复制";
        SetRouteText($"{recognized.Length} 字符");
    }

    internal async Task StartTextAsync(string text)
    {
        _inputAcquisitionMs = 0;
        _sourceKind = "输入";
        SetSourceKindLabel("· 输入");
        SetFixedRegionBanner(null);
        SourceLabel.Text = "原文";
        _userEditedRecognizedSource = false;
        _adHocComparisonSettings = null;
        DeactivateLocalOcrSourceUi();
        WriteSourceText(text ?? string.Empty);
        FitInitialHeightToSource(text);
        ClearScreenshotSources();
        AllowKeyboardInteraction();

        if (string.IsNullOrWhiteSpace(text))
        {
            _gate.ResetToIdle();
            RenderIdle();
            SetSourceExpanded(true, focusEditor: true);
            return;
        }
        SetSourceExpanded(false);
        _retry = (token, ep) => TranslateTextAsync(text, token, ep, forceRefresh: true);
        await RunOperationAsync((cancellation, epoch) => TranslateTextAsync(text, cancellation, epoch));
    }

    internal void ShowImmediateFailure(string message)
    {
        AllowKeyboardInteraction();
        RenderFailure(message);
        SetSourceExpanded(true, focusEditor: true);
        SourceInputBox.SelectAll();
    }

    // ================= Operation plumbing =================

    private async Task RunOperationAsync(Func<CancellationToken, long, Task> operation, string? styleNotice = null)
    {
        // Every operation owns its notice: the text-entry path passes a
        // free-engine pre-flight notice, and the screenshot path states the
        // vision-direct style fact for itself (set inside
        // TranslateScreenshotAsync so start, retry and language-change reruns
        // all carry it). Entry points with nothing at stake start clean.
        _pendingStyleNotice = styleNotice;
        CancelOperation();
        var retry = _retry;
        SyncLanguagePair();
        _retry = retry;
        var (epoch, _) = _gate.BeginNewOperation();
        // A new operation starts from a clean slate: the previous attempt's
        // text — including a previously rendered failure message — must never
        // resurface as this attempt's "partial" content when this attempt
        // also fails or is cancelled before anything streams.
        _translation = string.Empty;
        _singleCardCopiedFeedback = false;
        _copiedComparisonCardIndex = null;
        _webUiEditedTranslations.Clear();
        var cancellation = new CancellationTokenSource();
        _operation = cancellation;
        SetLanguageDirectionEnabled(false);
        try
        {
            await operation(cancellation.Token, epoch);
        }
        catch (OperationCanceledException)
        {
            if (epoch == _gate.CurrentEpoch)
            {
                _gate.OnCancelled(_translation);
                if (!_closing && IsVisible)
                {
                    if (_gate.HasPartialText)
                    {
                        RenderCancelledWithPartial(_translation);
                    }
                    else
                    {
                        RenderCancelledWithoutPartial();
                    }
                    if (!_holdingSummary)
                    {
                        Progress.Visibility = Visibility.Collapsed;
                    }
                }
            }
        }
        catch (Exception exception)
        {
            if (!_closing && epoch == _gate.CurrentEpoch)
            {
                _gate.OnFailed(exception.Message, _translation);
                if (_gate.HasPartialText)
                {
                    RenderFailedWithPartial(_translation, exception.Message);
                }
                else
                {
                    RenderFailure(exception.Message);
                }
            }
        }
        finally
        {
            if (ReferenceEquals(_operation, cancellation))
            {
                _operation = null;
                SetLanguageDirectionEnabled(true);
            }
            cancellation.Dispose();
        }
    }

    private void SetLanguageDirectionEnabled(bool enabled)
    {
        // 保持顶部语言下拉框始终可切换：用户切换目标语言时直接取消旧请求并整批重译。
        _ = enabled;
        SourceLangCombo.IsEnabled = true;
        TargetLangCombo.IsEnabled = true;
        SwapLangButton.IsEnabled = true;
    }

    private void CollapseSummaryDrawer(bool cancelRunning = false, bool clearText = false)
    {
        if (cancelRunning && _summaryLifecycle.IsRunning)
        {
            CancelSummary();
        }
        _summaryDrawerExpanded = false;
        _holdingSummary = false;
        ShowSummaryChoice.IsChecked = false;
        SummaryDrawer.Visibility = Visibility.Collapsed;
        if (clearText)
        {
            _summaryStreamText = string.Empty;
            _summaryComplete = false;
            SummaryTextBox.Text = string.Empty;
            SummaryRichBox.Document.Blocks.Clear();
            SummaryDrawerMetaText.Text = string.Empty;
            SummaryCopyBtn.IsEnabled = false;
            SummarySpeakBtn.IsEnabled = false;
        }
        UpdateReadingBudget();
        PushWebUiSnapshot();
    }

    private void ShowTranslation_Click(object sender, RoutedEventArgs e) => ShowStoredTranslation();

    internal void ShowStoredTranslation()
    {
        SetSummaryStatusDetail(null);
        var wasHoldingSummary = _holdingSummary;
        CollapseSummaryDrawer(cancelRunning: false, clearText: false);
        if (_comparisonActive)
        {
            SyncSelectedComparisonToolbarState();
            return;
        }
        _reading.ShowTranslation();
        ShowTranslationChoice.IsChecked = true;
        UpdateReadingBudget();
        if (!wasHoldingSummary)
        {
            return;
        }
        if (_gate.Stage is TranslationPanelStage.Preparing or TranslationPanelStage.Streaming or TranslationPanelStage.Finalizing)
        {
            StatusText.Text = "正在翻译";
            return;
        }
        StatusText.Text = _gate.Stage switch
        {
            TranslationPanelStage.CancelledWithPartial => "已取消 · 内容不完整",
            TranslationPanelStage.CancelledWithoutPartial => "翻译已取消",
            TranslationPanelStage.FailedWithPartial => "内容不完整 · " + _gate.ErrorMessage,
            TranslationPanelStage.FailedWithoutPartial => _gate.ErrorMessage ?? "翻译失败",
            _ => string.IsNullOrWhiteSpace(_translation) ? "还没有译文" : _translationStatus,
        };
    }

    private void ShowCompletedNotes(TranslationSession session)
    {
        var notes = new[] { session.Explanation }
            .Concat(TranslationStatusText.FilterUserFacingWarnings(session.Warnings))
            .Where(note => !string.IsNullOrWhiteSpace(note));
        ShowIfPresent(ExplanationText, string.Join("\n", notes), value => value, ExplanationBox);
        WarningText.Text = string.Empty;
        WarningBox.Visibility = Visibility.Collapsed;
        UpdateReadingBudget();
    }


    private async void ShowSummary_Click(object sender, RoutedEventArgs e)
    {
        if (_comparisonActive)
        {
            ShowSummaryChoice.IsChecked = false;
            await ToggleSelectedComparisonSummaryAsync();
            return;
        }
        if (_summaryDrawerExpanded && _holdingSummary)
        {
            CollapseSummaryDrawer(cancelRunning: true, clearText: false);
            return;
        }
        await TriggerPanelSummaryAsync();
    }

    private void SummaryDrawerHeader_Click(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject dep && FindAncestorButton(dep) is not null)
        {
            return;
        }
        CollapseSummaryDrawer(cancelRunning: _summaryLifecycle.IsRunning, clearText: false);
    }

    private void SummaryCollapse_Click(object sender, RoutedEventArgs e) =>
        CollapseSummaryDrawer(cancelRunning: _summaryLifecycle.IsRunning, clearText: false);

    private async void SummaryCopy_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_summaryStreamText))
        {
            return;
        }
        var clean = MarkdownPresenter.ToPlainText(_summaryStreamText, preserveListStructure: true);
        if (await TrySetClipboardAsync(clean))
        {
            StatusText.Text = !_summaryComplete && !_summaryLifecycle.IsRunning
                ? "内容不完整 · 已复制要点"
                : "已复制要点";
            ShowCopyFeedback(SummaryCopyIcon);
            await Task.Delay(1400);
            if (!_closing)
            {
                EndCopyFeedback(SummaryCopyIcon, _summaryCopyIconFillBinding);
            }
        }
        else
        {
            StatusText.Text = "复制失败，剪贴板被占用";
        }
    }

    private void SummarySpeak_Click(object sender, RoutedEventArgs e)
    {
        if (_summaryComplete && !string.IsNullOrWhiteSpace(_summaryStreamText))
        {
            SpeakOrStop(MarkdownPresenter.ToPlainText(_summaryStreamText), TargetLanguage);
        }
    }

    internal async Task TriggerPanelSummaryAsync()
    {
        var source = SourceInputBox.Text.Trim();
        if (source.Length == 0)
        {
            StatusText.Text = ReadingRequestCopy.NeedSource;
            ShowSummaryChoice.IsChecked = false;
            return;
        }

        var explicitProfileId = SelectedComparisonSummaryProfileId();
        var capability = _comparisonActive
            ? RouteCapabilityService.EvaluateByProfileId(explicitProfileId)
            : RouteCapabilityService.EvaluateCurrent();
        if (capability.State is RouteCapabilityState.Unsupported or RouteCapabilityState.NeedsConfiguration)
        {
            StatusText.Text = capability.Reason;
            ShowSummaryChoice.IsChecked = false;
            return;
        }

        var sourceLang = SourceLanguage;
        var targetLang = TargetLanguage;
        if (_summaryLifecycle.TryGetRunningSummary(source, sourceLang, targetLang, out var runningText, explicitProfileId))
        {
            BeginPanelSummaryReading();
            PaintPanelSummaryStream(runningText, running: true);
            return;
        }

        var generation = ++_summaryViewGeneration;
        var started = false;
        BeginPanelSummaryReading();
        await _summaryLifecycle.ExecuteSummaryAsync(
            _coordinator,
            _reading,
            source,
            sourceLang,
            targetLang,
            isHoldingSummary: () => _holdingSummary && generation == _summaryViewGeneration,
            getCurrentSource: () => SourceInputBox.Text,
            getCurrentTargetLanguage: () => TargetLanguage,
            onStarting: () => started = true,
            onSuccess: outcome =>
            {
                if (_closing || generation != _summaryViewGeneration ||
                    !IsPanelSummaryIdentityCurrent(outcome.Identity)) return;
                _summaryStreamText = outcome.SummaryText;
                _summaryComplete = true;
                if (!_holdingSummary) return;
                PaintPanelSummary(outcome.SummaryText, outcome.Notes);
                var elapsed = started
                    ? ReadingRequestCopy.Finished(outcome.ElapsedMs)
                    : ReadingRequestCopy.Cached;
                SummaryDrawerMetaText.Text = string.IsNullOrWhiteSpace(outcome.EngineLabel)
                    ? elapsed
                    : $"{outcome.EngineLabel} · {elapsed}";
                SummaryDrawerMetaText.ToolTip = $"引擎：{outcome.EngineLabel}\n模型：{outcome.Identity.ModelName}";
            },
            onError: error =>
            {
                if (_closing || generation != _summaryViewGeneration) return;
                if (_summaryLifecycle.TryGetRunningSummary(source, sourceLang, targetLang, out var partial, explicitProfileId))
                {
                    _summaryStreamText = partial;
                }
                else if (!string.IsNullOrWhiteSpace(error.PartialText))
                {
                    _summaryStreamText = error.PartialText;
                }
                _summaryComplete = false;
                if (_holdingSummary) FinishPanelSummaryError(error.Message, error.WasCancelled);
            },
            onDelta: text =>
            {
                if (_closing || generation != _summaryViewGeneration || !_holdingSummary) return;
                PaintPanelSummaryStream(text, running: true);
            },
            explicitProfileId: explicitProfileId);
    }

    private bool IsPanelSummaryIdentityCurrent(SummaryRequestIdentity identity) =>
        identity.Source == SourceInputBox.Text.Trim() &&
        identity.SourceLanguage == SourceLanguage &&
        identity.TargetLanguage == TargetLanguage &&
        identity.ConfigVersion == ProfileManager.Revision &&
        (!_comparisonActive || string.Equals(identity.EngineProfileId, SelectedComparisonSummaryProfileId(), StringComparison.Ordinal));

    internal void FinishPanelSummaryError(string message, bool wasCancelled = false)
    {
        _summaryComplete = false;
        var hasPartial = !string.IsNullOrWhiteSpace(_summaryStreamText);
        if (hasPartial)
        {
            PaintPanelSummaryStream(_summaryStreamText, running: false);
            SummaryDrawerMetaText.Text = wasCancelled ? "要点已取消 · 内容不完整" : "要点未完整结束";
            SummaryDrawerMetaText.ToolTip = message;
        }
        else
        {
            CollapseSummaryDrawer(cancelRunning: false, clearText: false);
            StatusText.Text = wasCancelled ? "要点已取消" : "要点未完成";
            SetSummaryStatusDetail(wasCancelled
                ? message
                : $"{message}\n请检查连接或设置后重试。");
        }
    }

    private void SetSummaryStatusDetail(string? detail)
    {
        StatusText.ToolTip = detail;
        System.Windows.Automation.AutomationProperties.SetHelpText(StatusText, detail ?? string.Empty);
    }

    internal void PaintPanelSummaryStream(string text, bool running)
    {
        SetSummaryStatusDetail(null);
        _summaryStreamText = text;
        _summaryComplete = false;
        _summaryDrawerExpanded = true;
        SummaryDrawer.Visibility = Visibility.Visible;
        ShowSummaryChoice.IsChecked = true;
        SummaryRichBox.Visibility = Visibility.Collapsed;
        SummaryTextBox.Visibility = Visibility.Visible;
        if (text.StartsWith(SummaryTextBox.Text, StringComparison.Ordinal))
            SummaryTextBox.AppendText(text[SummaryTextBox.Text.Length..]);
        else
            SummaryTextBox.Text = text;
        SummaryDrawerScroll.ScrollToEnd();
        SummaryDrawerMetaText.Text = running ? ReadingRequestCopy.Preparing : "内容不完整";
        SummaryDrawerMetaText.ToolTip = null;
        SummaryCopyBtn.IsEnabled = !string.IsNullOrWhiteSpace(text);
        SummarySpeakBtn.IsEnabled = false;
        UpdateReadingBudget();
        PushWebUiSnapshot();
    }

    internal void BeginPanelSummaryReading()
    {
        _reading.CaptureTranslation(_translation, _translationNote);
        _holdingSummary = true;
        _summaryDrawerExpanded = true;
        ShowSummaryChoice.IsChecked = true;
        SummaryDrawer.Visibility = Visibility.Visible;
        _summaryStreamText = string.Empty;
        _summaryComplete = false;
        SummaryTextBox.Text = string.Empty;
        PaintPanelSummaryStream(string.Empty, running: true);
    }

    private void PaintPanelSummary(string text, string note)
    {
        SetSummaryStatusDetail(null);
        _summaryStreamText = text;
        _summaryComplete = true;
        _holdingSummary = true;
        _summaryDrawerExpanded = true;
        ShowSummaryChoice.IsChecked = true;
        SummaryDrawer.Visibility = Visibility.Visible;
        SummaryTextBox.Text = text;
        if (string.IsNullOrWhiteSpace(text))
        {
            SummaryRichBox.Visibility = Visibility.Collapsed;
            SummaryTextBox.Visibility = Visibility.Visible;
        }
        else
        {
            try
            {
                MarkdownPresenter.RenderToFlowDocument(
                    SummaryRichBox.Document,
                    text,
                    Application.Current?.Resources ?? Resources);
                SummaryRichBox.Visibility = Visibility.Visible;
                SummaryTextBox.Visibility = Visibility.Collapsed;
            }
            catch
            {
                SummaryRichBox.Visibility = Visibility.Collapsed;
                SummaryTextBox.Visibility = Visibility.Visible;
            }
        }
        SummaryDrawerMetaText.Text = string.IsNullOrWhiteSpace(note)
            ? ReadingRequestCopy.SummaryReadyHint
            : note;
        SummaryCopyBtn.IsEnabled = !string.IsNullOrWhiteSpace(text);
        SummarySpeakBtn.IsEnabled = !string.IsNullOrWhiteSpace(text);
        UpdateReadingBudget();
        PushWebUiSnapshot();
    }

    private async Task TranslateTextAsync(
        string source, CancellationToken cancellation, long epoch, Services.InteractionTrace? trace = null,
        bool forceRefresh = false)
    {
        _operationTrace = trace;
        if (string.IsNullOrWhiteSpace(source))
        {
            return;
        }
        var sourceLanguage = SourceLanguage;
        var targetLanguage = TargetLanguage;
        if (_sourceKind == "划词")
        {
            var (resolvedSource, resolvedTarget) = LanguageCatalog.ResolveSelectionDirection(
                source, sourceLanguage, targetLanguage);
            if (resolvedSource != sourceLanguage || resolvedTarget != targetLanguage)
            {
                sourceLanguage = resolvedSource;
                targetLanguage = resolvedTarget;
                _languageChangeSuspended = true;
                try
                {
                    SourceLangCombo.SelectedItem = LanguageCatalog.ResolveSource(sourceLanguage);
                    TargetLangCombo.SelectedItem = LanguageCatalog.ResolveTarget(targetLanguage);
                }
                finally { _languageChangeSuspended = false; }
                PersistLanguagePair();
            }
        }
        else if (LanguageCatalog.Normalize(sourceLanguage) == LanguageCatalog.Auto)
        {
            var autoTarget = LanguageCatalog.ResolveAutoTarget(source, targetLanguage);
            if (autoTarget != targetLanguage)
            {
                targetLanguage = autoTarget;
                _languageChangeSuspended = true;
                try { TargetLangCombo.SelectedItem = LanguageCatalog.ResolveTarget(targetLanguage); }
                finally { _languageChangeSuspended = false; }
                PersistLanguagePair();
            }
        }
        var configVersion = ProfileManager.Revision;
        var styleIdentity = TranslationStyleMenu.ActiveIdentity();
        cancellation.ThrowIfCancellationRequested();
        if (ShouldUseComparisonMode())
        {
            await StartComparisonTextAsync(source, sourceLanguage, targetLanguage, cancellation, epoch, trace);
            return;
        }
        ClearComparisonState();
        if (!forceRefresh && styleIdentity is not null && _roundTripCache.TryGet(
                source, sourceLanguage, targetLanguage, configVersion, styleIdentity, out var cached))
        {
            var cachedSession = cached.CreateSession(
                source, sourceLanguage, targetLanguage,
                _sourceKind == "划词" ? TranslationInputSource.Selection : TranslationInputSource.Manual);
            await HandleCachedSessionResultAsync(source, cachedSession, epoch, pipelineNote: string.Empty);
            return;
        }
        RenderPreparingState("正在翻译");
        TranslationTextBox.Clear();
        TranslationTextBox.SetValue(Ui.PlaceholderProperty, "正在翻译…");
        ExplanationBox.Visibility = Visibility.Collapsed;
        cancellation.ThrowIfCancellationRequested();

        var progress = new Progress<TranslationStreamUpdate>(update =>
        {
            if (!_gate.ShouldAcceptUpdate(update.Epoch, _closing, IsLoaded || IsVisible))
            {
                return;
            }
            OnStreamUpdate(update, trace);
        });

        var session = await _coordinator.TranslateTextAsync(
            source,
            sourceLanguage,
            targetLanguage,
            _sourceKind == "划词" ? TranslationInputSource.Selection : TranslationInputSource.Manual,
            cancellationToken: cancellation,
            onStageChanged: stage =>
            {
                if (!_gate.ShouldAcceptUpdate(epoch, _closing, IsLoaded || IsVisible) || IsTerminalStage(_gate.Stage)) return;
                _gate.OnStageChanged(stage);
                OnStageChanged(stage);
            },
            progress: progress,
            epoch: epoch,
            trace: trace);

        if (!_gate.ShouldAcceptTerminal(epoch, _closing))
        {
            return;
        }
        if (session.IsCleanCompletion && styleIdentity is not null &&
            configVersion == ProfileManager.Revision &&
            string.Equals(styleIdentity, TranslationStyleMenu.ActiveIdentity(), StringComparison.Ordinal))
        {
            _roundTripCache.Set(
                source, sourceLanguage, targetLanguage, session.TranslatedText,
                TranslationRoundTripCache.ExplanationFor(session), configVersion, styleIdentity,
                session.PipelineLabel, session.PromptTemplateName);
        }

        await HandleSessionResultAsync(source, session, epoch, pipelineNote: string.Empty);
    }

    private async Task TranslateScreenshotAsync(
        byte[] image, CancellationToken cancellation, long epoch, Services.InteractionTrace? trace = null)
    {
        _operationTrace = trace;
        if (ShouldUseComparisonMode())
        {
            await StartComparisonScreenshotAsync(image, cancellation, epoch, trace);
            return;
        }
        ClearComparisonState();
        // Honesty before the request goes out: when the resolved screenshot
        // route is vision-direct, the active TEXT style will not take part
        // (0.1.6 has no vision prompt support). Stated up front, rides above
        // the preparing statuses, and never blocks, reroutes or re-sends
        // anything. OCR/VisionOcr pipelines translate through the text
        // provider and honour the style, so they stay silent here.
        _pendingStyleNotice = TranslationStyleMenu.PreScreenshotNotice();
        RenderPreparingState("正在识别画面文字");
        WriteSourceText(string.Empty);
        SourceInputBox.SetValue(Ui.PlaceholderProperty, $"正在识别截图画面…（{image.Length / 1024.0:0.#} KiB）");
        TranslationTextBox.Clear();
        TranslationTextBox.SetValue(Ui.PlaceholderProperty, "等待画面文字识别后翻译…");
        ExplanationBox.Visibility = Visibility.Collapsed;
        cancellation.ThrowIfCancellationRequested();

        var progress = new Progress<TranslationStreamUpdate>(update =>
        {
            if (!_gate.ShouldAcceptUpdate(update.Epoch, _closing, IsLoaded || IsVisible))
            {
                return;
            }
            OnStreamUpdate(update, trace);
        });

        var session = await _coordinator.TranslateScreenshotAsync(
            image,
            SourceLanguage,
            TargetLanguage,
            cancellationToken: cancellation,
            onStageChanged: stage =>
            {
                if (!_gate.ShouldAcceptUpdate(epoch, _closing, IsLoaded || IsVisible) || IsTerminalStage(_gate.Stage)) return;
                _gate.OnStageChanged(stage);
                OnStageChanged(stage);
            },
            progress: progress,
            epoch: epoch,
            trace: trace);

        if (!_gate.ShouldAcceptTerminal(epoch, _closing))
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(session.TargetLanguage) &&
            LanguageCatalog.Normalize(session.TargetLanguage) != TargetLanguage)
        {
            _languageChangeSuspended = true;
            try { TargetLangCombo.SelectedItem = LanguageCatalog.ResolveTarget(session.TargetLanguage); }
            finally { _languageChangeSuspended = false; }
            PersistLanguagePair();
        }

        SourceInputBox.SetValue(Ui.PlaceholderProperty, Services.InterfaceKeys.TranslateSourcePlaceholder);
        var recognized = string.IsNullOrWhiteSpace(session.Transcription)
            ? (!string.IsNullOrWhiteSpace(session.SourceText) ? session.SourceText : "（模型未回传识别文本）")
            : session.Transcription;
        _translationSource = recognized;
        _userEditedRecognizedSource = false;
        WriteSourceText(recognized);
        if (session.PipelineKind is TranslationPipelineKind.OcrUserText or TranslationPipelineKind.OcrFreeText)
        {
            ActivateLocalOcrSourceUi(recognized);
        }
        else
        {
            DeactivateLocalOcrSourceUi();
            SetSourceKindLabel(_sourceKind == "固定区域" ? "· 固定区域" : "· 截图");
        }

        await HandleSessionResultAsync(recognized, session, epoch, pipelineNote: session.RoutingReason ?? string.Empty);
    }

    private static bool IsTerminalStage(TranslationPanelStage stage) =>
        stage is TranslationPanelStage.Completed
            or TranslationPanelStage.CancelledWithPartial
            or TranslationPanelStage.CancelledWithoutPartial
            or TranslationPanelStage.FailedWithPartial
            or TranslationPanelStage.FailedWithoutPartial;

    private void OnStreamUpdate(TranslationStreamUpdate update, Services.InteractionTrace? trace = null)
    {
        if (IsTerminalStage(_gate.Stage) || !_gate.ApplyUpdate(update))
        {
            return;
        }

        if (update.Kind == TranslationStreamUpdateKind.Reset)
        {
            _lastStreamRenderTicks = 0;
            _streamBuilder.Clear();
            _translation = string.Empty;
            _webUiEditedTranslations.Remove(0);
            _reading.CaptureTranslation(_translation, _translationNote);
            if (!IsWebUiActive)
            {
                TranslationTextBox.Text = string.Empty;
                ResultSkeleton.Visibility = Visibility.Visible;
                TranslationTextBox.Visibility = Visibility.Collapsed;
                TranslationRichBox.Visibility = Visibility.Collapsed;
                StreamIndicator.Visibility = Visibility.Collapsed;
                SetResultActionsEnabled(false);
            }
            PushWebUiSnapshot();
            return;
        }

        if (update.Kind == TranslationStreamUpdateKind.Delta)
        {
            if (!update.HasMaterializedAccumulatedText &&
                update.DeltaStartOffset == _streamBuilder.Length)
            {
                _streamBuilder.Append(update.Delta);
            }
            else
            {
                _streamBuilder.Clear();
                _streamBuilder.Append(update.AccumulatedText ?? string.Empty);
            }
            // Preserve the first delta, then coalesce intermediate updates to one per frame.
            var firstDelta = _lastStreamRenderTicks == 0;
            var now = Stopwatch.GetTimestamp();
            var elapsedMs = Stopwatch.GetElapsedTime(_lastStreamRenderTicks, now).TotalMilliseconds;
            if (!firstDelta && elapsedMs < 16)
            {
                return;
            }
            _lastStreamRenderTicks = now;
            _translation = _streamBuilder.ToString();
            _reading.CaptureTranslation(_translation, _translationNote);
            // P02: the first delta that actually lands in the visible text
            // (past the throttle) is the applied point; the next render
            // callback after it is the render opportunity.
            if (trace is not null && !trace.IsMarked(Services.TracePoint.FirstVisibleDeltaApplied))
            {
                trace.Mark(Services.TracePoint.FirstVisibleDeltaApplied);
                Services.InteractionTraceWindow.MarkAtNextRenderCallback(
                    trace, Services.TracePoint.FirstDeltaRenderCallback);
            }

            _pendingStyleNotice = null;
            if (IsWebUiActive)
            {
                if (firstDelta)
                {
                    // Replace the waiting skeleton with the streaming card immediately.
                    PushWebUiSnapshot();
                    FlushQueuedWebUiSnapshot();
                }
                else
                {
                    PushWebUiStreamDelta(0, _translation, "正在生成…");
                }
                return;
            }

            if (ResultSkeleton.Visibility == Visibility.Visible)
            {
                ResultSkeleton.Visibility = Visibility.Collapsed;
                TranslationTextBox.Visibility = Visibility.Visible;
                TranslationRichBox.Visibility = Visibility.Collapsed;
            }
            StreamIndicator.Visibility = Visibility.Visible;

            // Stick-to-bottom: follow the stream only while the reader sits at
            // the bottom, so scrolling up to re-read is never overridden.
            var stickToBottom = Ui.IsScrolledToBottom(Ui.FindScrollViewer(TranslationTextBox));
            // Append only the new suffix: reassigning Text wholesale on every
            // pump tick forces a full re-layout and makes the bottom edge
            // strobe while the window hugs its growing content.
            if (_translation.StartsWith(TranslationTextBox.Text, StringComparison.Ordinal))
            {
                TranslationTextBox.AppendText(_translation[TranslationTextBox.Text.Length..]);
            }
            else
            {
                TranslationTextBox.Text = _translation;
            }
            if (stickToBottom)
            {
                TranslationTextBox.ScrollToEnd();
            }
            SetResultActionsEnabled(false);
            StatusText.Text = "正在生成…";
            PushWebUiSnapshot();
        }
    }

    private void OnStageChanged(TranslationSessionStage stage)
    {
        // 预提示待决期间，准备态文本（选择模型/翻译/生成…）不覆盖它。
        switch (stage)
        {
            case TranslationSessionStage.OcrRunning:
                // OcrRunning 之下若还挂着视觉直译预提示，只可能是视觉线路
                // 已回退到本地 OCR：此后由文本模型翻译，风格必然生效，
                // 「本次不会应用所选风格」就成了假话。立即撤下提示并回到
                // 诚实的处理中状态，终态文本也不得再被它顶替。
                _pendingStyleNotice = null;
                ActivateLocalOcrSourceUi(null);
                StatusText.Text = "正在识别画面文字";
                if (!IsWebUiActive) StreamIndicator.Visibility = Visibility.Collapsed;
                break;
            case TranslationSessionStage.Routing:
                StatusText.Text = _pendingStyleNotice ?? "正在选择最佳模型";
                if (!IsWebUiActive) StreamIndicator.Visibility = Visibility.Collapsed;
                break;
            case TranslationSessionStage.Translating:
                StatusText.Text = _pendingStyleNotice ?? "正在翻译";
                if (!IsWebUiActive) StreamIndicator.Visibility = Visibility.Collapsed;
                break;
            case TranslationSessionStage.Streaming:
                StatusText.Text = _pendingStyleNotice ?? "正在生成…";
                if (!IsWebUiActive) StreamIndicator.Visibility = Visibility.Visible;
                break;
            case TranslationSessionStage.Finalizing:
                StatusText.Text = _pendingStyleNotice ?? "正在整理译文…";
                if (!IsWebUiActive) StreamIndicator.Visibility = Visibility.Collapsed;
                break;
        }
        PushWebUiSnapshot();
    }

    private Task HandleSessionResultAsync(string source, TranslationSession session, long epoch, string pipelineNote) =>
        HandleSessionResultCoreAsync(source, session, epoch, pipelineNote, isCached: false);

    private Task HandleCachedSessionResultAsync(string source, TranslationSession session, long epoch, string pipelineNote) =>
        HandleSessionResultCoreAsync(source, session, epoch, pipelineNote, isCached: true);

    private async Task HandleSessionResultCoreAsync(
        string source, TranslationSession session, long epoch, string pipelineNote, bool isCached)
    {
        _translationSource = source;
        _translationSession = session;
        _translationBadge = session.PipelineLabel ?? "翻译";
        // 0.1.27：页脚不再拼引擎名，只保留用时与截图隐私事实。
        _translationRoute = isCached
            ? TranslationRoundTripCache.ReusedFact
            : TranslationElapsedText.ForTiming(session.Timing);
        if (session.InputSource == TranslationInputSource.Screenshot)
            _translationRoute += session.ImageUploaded ? " · 图片已进入视觉请求" : " · 图片未上传";
        _translationStatus = isCached
            ? TranslationRoundTripCache.ReusedStatus
            : string.IsNullOrWhiteSpace(pipelineNote)
                ? TranslationSessionStateText.Describe(TranslationSessionState.Completed) : pipelineNote;
        // C10 结构化时间点：划词读取耗时随会话记录；绘制滞后从本方法
        // （协调器返回、UI 接管）起算，到终态渲染完成为止。
        session.Timing = session.Timing with
        {
            SelectionReadMs = (ulong)Math.Max(0, _inputAcquisitionMs),
        };
        var paintLagTimer = Stopwatch.StartNew();
        if (session.Stage == TranslationSessionStage.Cancelled)
        {
            Progress.Visibility = Visibility.Collapsed;
            _gate.OnCancelled(session.TranslatedText);
            if (_gate.HasPartialText)
            {
                RenderCancelledWithPartial(session.TranslatedText);
            }
            else
            {
                RenderCancelledWithoutPartial();
            }
            return;
        }

        if (!session.IsCleanCompletion || session.Stage == TranslationSessionStage.Failed)
        {
            Progress.Visibility = Visibility.Collapsed;
            // A Partial keeps its visible text but lands here on purpose: the
            // gate records FailedWithPartial so result actions, auto-copy and
            // starring stay blocked while the retained text stays readable.
            var userWarnings = TranslationStatusText.FilterUserFacingWarnings(session.Warnings).ToList();
            var message = session.Error?.Message
                ?? (userWarnings.Count > 0 ? string.Join("\n", userWarnings)
                    : session.Stage == TranslationSessionStage.Partial
                        ? "译文不完整，未执行自动复制等动作"
                        : "翻译未完成");
            var suggestion = session.Error?.ActionableSuggestion;
            var fullMessage = string.IsNullOrWhiteSpace(suggestion) ? message : $"{message} {suggestion}".Trim();
            _gate.OnFailed(fullMessage, session.TranslatedText);
            if (_gate.HasPartialText)
            {
                var statusCopy = TranslationStatusText.Resolve(
                    session.Stage, _gate.HasPartialText, fullMessage, session.Warnings);
                if (statusCopy.Category is TranslationStatusCategory.OutputTruncated or TranslationStatusCategory.ConnectionClosed)
                {
                    RenderIncompleteWithPartial(session.TranslatedText, fullMessage, statusCopy);
                }
                else
                {
                    RenderFailedWithPartial(session.TranslatedText, fullMessage, statusCopy);
                }
            }
            else
            {
                RenderFailure(fullMessage, session.Error?.Kind ?? TranslationErrorKind.Unknown);
            }
            return;
        }

        _gate.OnCompleted(session.TranslatedText);
        await RenderFinalSuccessAsync(source, session, pipelineNote, isCached);
        // C10：终态已渲染——滞后期结束。写在此处（方法尾部）即"painted"时刻。
        session.Timing = session.Timing with
        {
            PaintedLagMs = (ulong)paintLagTimer.ElapsedMilliseconds,
        };
    }

    // ================= Rendering =================

    private void RenderPreparingState(string status)
    {
        SetSummaryStatusDetail(null);
        _lastStreamRenderTicks = 0;
        _streamBuilder.Clear();
        if (!IsWebUiActive)
        {
            // T9.28：新请求复位结果滚动，长译文滚到底后再译短文也能看到开头。
            Ui.FindScrollViewer(TranslationTextBox)?.ScrollToTop();
            Ui.FindScrollViewer(TranslationRichBox)?.ScrollToTop();
        }
        _reading.ShowTranslation();
        ShowTranslationChoice.IsChecked = true;
        // 预提示待决时压过「正在翻译/正在识别画面文字」等准备态。
        StatusText.Text = _pendingStyleNotice ?? status;
        Progress.Visibility = Visibility.Visible;
        if (!IsWebUiActive)
        {
            ResultSkeleton.Visibility = Visibility.Visible;
            TranslationTextBox.SetResourceReference(Control.ForegroundProperty, "CpFgBrush");
            TranslationTextBox.Visibility = Visibility.Collapsed;
            TranslationRichBox.Visibility = Visibility.Collapsed;
            StreamIndicator.Visibility = Visibility.Collapsed;
        }
        ExplanationBox.Visibility = Visibility.Collapsed;
        WarningBox.Visibility = Visibility.Collapsed;
        TermsList.Visibility = Visibility.Collapsed;
        PhoneticText.Visibility = Visibility.Collapsed;
        EngineBadge.Text = "翻译中";
        SetBadgeTone(failed: false);
        StatusDot.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
        SetResultActionsEnabled(false);
        // 准备态开始：空闲快捷键提示立即让位给真实状态。
        SetRouteText(string.Empty);
        UpdateReadingBudget();
        PushWebUiSnapshot();
    }

    private void RenderCancelledWithPartial(string partialText)
    {
        _translation = partialText;
        _reading.CaptureTranslation(_translation, _translationNote);
        Progress.Visibility = Visibility.Collapsed;
        if (!IsWebUiActive)
        {
            ResultSkeleton.Visibility = Visibility.Collapsed;
            TranslationRichBox.Visibility = Visibility.Collapsed;
            TranslationTextBox.Visibility = Visibility.Visible;
            TranslationTextBox.SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");
            TranslationTextBox.Text = partialText;
            StreamIndicator.Visibility = Visibility.Collapsed;
        }
        SetResultActionsEnabled(false);
        ResultCopyBtn.IsEnabled = !string.IsNullOrWhiteSpace(partialText);

        WarningText.Text = "已取消，内容不完整";
        WarningBox.SetResourceReference(Border.BackgroundProperty, "WarningSoftBrush");
        WarningBox.SetResourceReference(Border.BorderBrushProperty, "WarningBrush");
        WarningText.SetResourceReference(TextBlock.ForegroundProperty, "WarningBrush");
        WarningBox.Visibility = Visibility.Visible;
        EngineBadge.Text = "已取消";
        EngineBadge.SetResourceReference(TextBlock.ForegroundProperty, "WarningBrush");
        StatusDot.SetResourceReference(Border.BackgroundProperty, "WarningBrush");
        StatusText.Text = "翻译已取消 · 内容不完整";
        SetRouteText("已取消");
        ExplanationBox.Visibility = Visibility.Collapsed;
        TermsList.Visibility = Visibility.Collapsed;
        PhoneticText.Visibility = Visibility.Collapsed;
        UpdateReadingBudget();
        PushWebUiSnapshot();
    }

    private void RenderCancelledWithoutPartial()
    {
        _translation = string.Empty;
        _reading.CaptureTranslation(_translation, _translationNote);
        Progress.Visibility = Visibility.Collapsed;
        if (!IsWebUiActive)
        {
            ResultSkeleton.Visibility = Visibility.Collapsed;
            TranslationRichBox.Visibility = Visibility.Collapsed;
            // 无 partial 的取消收起空结果区：空框与“译文将显示在这里”占位符是
            // 对一次没有发生的翻译的空承诺；终态只保留在徽标与状态行上。
            TranslationTextBox.Visibility = Visibility.Collapsed;
            TranslationTextBox.Text = string.Empty;
            StreamIndicator.Visibility = Visibility.Collapsed;
        }
        SetResultActionsEnabled(false);

        WarningBox.Visibility = Visibility.Collapsed;
        EngineBadge.Text = "已取消";
        EngineBadge.SetResourceReference(TextBlock.ForegroundProperty, "TextTertiaryBrush");
        StatusDot.SetResourceReference(Border.BackgroundProperty, "TextTertiaryBrush");
        StatusText.Text = "翻译已取消";
        SetRouteText(string.Empty);
        ExplanationBox.Visibility = Visibility.Collapsed;
        TermsList.Visibility = Visibility.Collapsed;
        PhoneticText.Visibility = Visibility.Collapsed;
        UpdateReadingBudget();
        PushWebUiSnapshot();
    }

    private void RenderIncompleteWithPartial(
        string partialText,
        string reason,
        TranslationStatusCopy statusCopy) =>
        RenderFailedWithPartial(partialText, reason, statusCopy);

    private void RenderFailedWithPartial(
        string partialText,
        string errorMessage,
        TranslationStatusCopy? statusCopy = null)
    {
        _translation = partialText;
        _translationNote = errorMessage;
        _reading.CaptureTranslation(_translation, _translationNote);
        statusCopy ??= TranslationStatusText.Resolve(
            TranslationSessionStage.Failed, !string.IsNullOrWhiteSpace(partialText), errorMessage, warnings: null);
        Progress.Visibility = Visibility.Collapsed;
        if (!IsWebUiActive)
        {
            ResultSkeleton.Visibility = Visibility.Collapsed;
            TranslationRichBox.Visibility = Visibility.Collapsed;
            TranslationTextBox.Visibility = Visibility.Visible;
            TranslationTextBox.SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");
            TranslationTextBox.Text = partialText;
            StreamIndicator.Visibility = Visibility.Collapsed;
        }
        SetResultActionsEnabled(false);
        ResultCopyBtn.IsEnabled = !string.IsNullOrWhiteSpace(partialText);

        var tone = statusCopy.IsWarningTone ? "WarningBrush" : "DangerBrush";
        var softTone = statusCopy.IsWarningTone ? "WarningSoftBrush" : "DangerSoftBrush";
        WarningBox.SetResourceReference(Border.BackgroundProperty, softTone);
        WarningBox.SetResourceReference(Border.BorderBrushProperty, tone);
        WarningText.SetResourceReference(TextBlock.ForegroundProperty, tone);
        WarningText.Text = statusCopy.BannerText ?? string.Empty;
        WarningBox.Visibility = statusCopy.BannerText is null ? Visibility.Collapsed : Visibility.Visible;
        ExplanationText.Text = errorMessage;
        ExplanationText.SetResourceReference(Control.ForegroundProperty, "TextSecondaryBrush");
        ExplanationText.Visibility = Visibility.Visible;
        ExplanationBox.Visibility = Visibility.Visible;
        ErrorSettingsButton.Visibility = Visibility.Visible;
        EngineBadge.Text = statusCopy.BadgeText;
        EngineBadge.SetResourceReference(TextBlock.ForegroundProperty, tone);
        StatusDot.SetResourceReference(Border.BackgroundProperty, tone);
        StatusText.Text = statusCopy.StatusText;
        SetRouteText(statusCopy.RetryGuidance ?? "可检查网络或设置后重试");
        TermsList.Visibility = Visibility.Collapsed;
        PhoneticText.Visibility = Visibility.Collapsed;
        UpdateReadingBudget();
        PushWebUiSnapshot();
    }

    private void RenderIdle()
    {
        StatusText.Text = $"输入后按 {Services.InterfaceKeys.TranslateKeyName} 翻译";
        Progress.Visibility = Visibility.Collapsed;
        // 空闲态的低对比一次性快捷键提示：进入准备/流式后立即让位给真实状态。
        var retryHint = Services.InterfaceKeys.RetryHotkey.IsValid ? $" · {Services.InterfaceKeys.RetryHotkey.DisplayName} 重试" : string.Empty;
        SetRouteText($"Enter 换行{retryHint} · Esc 关闭", idleHint: true);
        StatusDot.SetResourceReference(Border.BackgroundProperty, "TextTertiaryBrush");
        if (!IsWebUiActive)
        {
            ResultSkeleton.Visibility = Visibility.Collapsed;
            TranslationRichBox.Visibility = Visibility.Collapsed;
            TranslationTextBox.SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");
            TranslationTextBox.Visibility = Visibility.Visible;
            TranslationTextBox.Text = string.Empty;
            StreamIndicator.Visibility = Visibility.Collapsed;
            TranslationTextBox.SetValue(Ui.PlaceholderProperty, "译文将显示在这里…");
        }
        SetResultActionsEnabled(false);
        UpdateReadingBudget();
        PushWebUiSnapshot();
    }

    private void RenderState(TranslationSessionState state)
    {
        StatusText.Text = TranslationSessionStateText.Describe(state);
        var busy = state is TranslationSessionState.ReadingSelection
            or TranslationSessionState.Capturing
            or TranslationSessionState.Recognizing
            or TranslationSessionState.Translating;
        Progress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        // The result area shows a skeleton instead of an empty promise while
        // the request is in flight.
        if (!IsWebUiActive) ResultSkeleton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        if (busy)
        {
            if (!IsWebUiActive)
            {
                // Never layer placeholder text or a previous result under the
                // skeleton bars; that caused the visible strike-through/covered
                // glyphs in the selection popup.
                TranslationTextBox.Visibility = Visibility.Collapsed;
                TranslationRichBox.Visibility = Visibility.Collapsed;
                StreamIndicator.Visibility = Visibility.Collapsed;
            }
            // 流式/准备期间空闲快捷键提示必须让位（清空右槽）。
            SetRouteText(string.Empty);
        }

        // Dynamic references: the dot's tone must follow the live theme — a
        // static FindResource brush keeps the color of whatever theme was
        // active when the state rendered.
        StatusDot.SetResourceReference(
            Border.BackgroundProperty,
            state switch
            {
                TranslationSessionState.Failed => "DangerBrush",
                TranslationSessionState.Cancelled => "TextTertiaryBrush",
                _ => "AccentBrush",
            });
        PushWebUiSnapshot();
    }

    private void SetTranslationContent(string text, bool isMarkdown = true)
    {
        _translation = text;
        _translationIsMarkdown = isMarkdown;
        if (IsWebUiActive) return;
        TranslationTextBox.Text = text;
        StreamIndicator.Visibility = Visibility.Collapsed;
        if (string.IsNullOrWhiteSpace(text))
        {
            TranslationRichBox.Document.Blocks.Clear();
            TranslationRichBox.Visibility = Visibility.Collapsed;
            TranslationTextBox.Visibility = Visibility.Visible;
        }
        else if (isMarkdown)
        {
            try
            {
                MarkdownPresenter.RenderToFlowDocument(TranslationRichBox.Document, text, Application.Current?.Resources ?? Resources);
                TranslationRichBox.Visibility = Visibility.Visible;
                TranslationTextBox.Visibility = Visibility.Collapsed;
            }
            catch
            {
                TranslationRichBox.Visibility = Visibility.Collapsed;
                TranslationTextBox.Visibility = Visibility.Visible;
            }
        }
        else
        {
            TranslationRichBox.Visibility = Visibility.Collapsed;
            TranslationTextBox.Visibility = Visibility.Visible;
        }
    }

    /// <summary>
    /// The translation finished while the summary is on screen. Keep the
    /// clipboard and star side effects, and leave the summary text where it is.
    /// </summary>
    private async Task FinishTranslationBehindSummaryAsync(string source)
    {
        RefreshStarStateAsync(source);
        await AutoCopyCompletedTranslationAsync(updateStatusOnSuccess: false);
    }

    private void RefreshStarStateAsync(string source)
    {
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (!_closing && _vocabulary is not null)
            {
                var starred = _vocabulary.IsStarred(source, SourceLanguage, TargetLanguage);
                UpdateStarIcon(starred);
            }
        });
    }

    private async Task<bool> AutoCopyCompletedTranslationAsync(bool updateStatusOnSuccess)
    {
        var settings = _shellSettings();
        if (!_gate.ShouldTriggerAutoCopy(settings.CopyTranslationAutomatically))
        {
            return false;
        }
        var clean = MarkdownPresenter.ToPlainText(_translation, preserveListStructure: true);
        if (await TrySetClipboardAsync(clean))
        {
            if (updateStatusOnSuccess && !_holdingSummary)
            {
                StatusText.Text = "翻译完成 · 已自动复制译文";
            }
            return true;
        }
        return false;
    }

    private async Task RenderFinalSuccessAsync(
        string source, TranslationSession session, string pipelineNote, bool isCached = false)
    {
        // Only clean completions reach this method (HandleSessionResultAsync
        // routes everything else to the partial/failure renderers).
        _translation = session.TranslatedText;
        _translationIsMarkdown = true;
        _translationNote = session.Explanation;
        _reading.CaptureTranslation(session.TranslatedText, session.Explanation);
        _reading.ShowTranslation();
        ShowTranslationChoice.IsChecked = true;
        Progress.Visibility = Visibility.Collapsed;
        if (!IsWebUiActive)
        {
            ResultSkeleton.Visibility = Visibility.Collapsed;
            StreamIndicator.Visibility = Visibility.Collapsed;
            TranslationTextBox.SetResourceReference(Control.ForegroundProperty, "CpFgBrush");
        }
        ExplanationText.SetResourceReference(Control.ForegroundProperty, "CpFgMutedBrush");
        ErrorSettingsButton.Visibility = Visibility.Collapsed;

        if (!IsWebUiActive)
        {
            try
            {
                MarkdownPresenter.RenderToFlowDocument(TranslationRichBox.Document, session.TranslatedText, Application.Current?.Resources ?? Resources,
                    resultActionsEnabled: session.IsCleanCompletion);
                TranslationRichBox.Visibility = Visibility.Visible;
                TranslationTextBox.Visibility = Visibility.Collapsed;
            }
            catch
            {
                TranslationTextBox.Text = session.TranslatedText;
                TranslationTextBox.Visibility = Visibility.Visible;
                TranslationRichBox.Visibility = Visibility.Collapsed;
            }
        }

        SetResultActionsEnabled(true);

        // Phonetic is romanization of the source; it is a distinct field from
        // Transcription so a screenshot's OCR text is never rendered as one.
        ShowIfPresent(PhoneticText, session.Phonetic, value => $"[{value}]");

        TermsList.ItemsSource = session.ProtectedTerms;
        TermsList.Visibility = session.ProtectedTerms.Count == 0
            ? Visibility.Collapsed
            : Visibility.Visible;

        ShowCompletedNotes(session);
        UpdateReadingBudget();

        EngineBadge.Text = session.PipelineLabel ?? "翻译完成";
        EngineBadge.ToolTip = string.IsNullOrWhiteSpace(session.PromptTemplateName)
            ? $"引擎：{session.PipelineLabel}"
            : $"引擎：{session.PipelineLabel}\n风格：{session.PromptTemplateName}";
        EngineBadge.SetResourceReference(TextBlock.ForegroundProperty, "CpFgBrush");
        StatusDot.SetResourceReference(Border.BackgroundProperty, "CpOkBrush");

        // The result badge identifies the engine; the footer keeps route + timing and screenshot privacy.
        var footerParts = new List<string>();
        if (session.InputSource == TranslationInputSource.Screenshot)
        {
            footerParts.Add(session.ImageUploaded ? "图片已进入视觉请求" : "图片未上传");
        }
        footerParts.Add(isCached
            ? TranslationRoundTripCache.ReusedFact
            : TranslationElapsedText.FormatRouteLatency(session.PipelineLabel, null, session.Timing));
        SetRouteText(string.Join(" · ", footerParts));
        var stagesTip = isCached ? string.Empty : TranslationElapsedText.DescribeStagesTooltip(session.Timing);
        RouteText.ToolTip = string.IsNullOrWhiteSpace(stagesTip)
            ? (string.IsNullOrWhiteSpace(RouteText.Text) ? null : RouteText.Text)
            : stagesTip;
        StatusText.Text = isCached
            ? TranslationRoundTripCache.ReusedStatus
            : string.IsNullOrWhiteSpace(pipelineNote)
                ? TranslationSessionStateText.Describe(TranslationSessionState.Completed)
                : pipelineNote;

        // PERF-HOTKEY-02: Move vocabulary star check out of the critical first-frame rendering path
        // to avoid holding lock(_gate) during initial render.
        RefreshStarStateAsync(source);
        if (!isCached)
        {
            await AutoCopyCompletedTranslationAsync(updateStatusOnSuccess: true);
        }

        // Honest provenance, typed not string-matched: the free engine (plain
        // text or OCR + free text → PromptSupport.NotSupported) and the
        // vision-direct route (no text stage → NotApplicable) never received
        // the active TEXT style. 0.1.6 states both with one shared short
        // status per kind, decided by the TYPED support fact — never by
        // matching the PipelineLabel display string.
        if (!isCached && !_holdingSummary && session.PromptSupport is TranslationPromptSupport.NotSupported or TranslationPromptSupport.NotApplicable &&
            TranslationStyleMenu.TryGetActiveTemplate() is { } activeStyle &&
            activeStyle.Id != TranslationStyleMenu.FaithfulTemplateId)
        {
            var copied = StatusText.Text.Contains("已自动复制", StringComparison.Ordinal);
            StatusText.Text = TranslationStyleMenu.StyleStatusFor(session.PromptSupport) +
                (copied ? " · 已自动复制译文" : "。");
        }
        PushWebUiSnapshot();
    }

    private static void ShowIfPresent(System.Windows.Controls.TextBox target, string value, Func<string, string> format, UIElement? container = null)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            target.Visibility = Visibility.Collapsed;
            if (container is not null)
            {
                container.Visibility = Visibility.Collapsed;
            }
            target.Text = string.Empty;
            return;
        }
        target.Text = format(value.Trim());
        target.Visibility = Visibility.Visible;
        if (container is not null)
        {
            container.Visibility = Visibility.Visible;
        }
    }

    private static void ShowIfPresent(MarkdownText target, string value, Func<string, string> format, UIElement? container = null)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            target.Visibility = Visibility.Collapsed;
            if (container is not null)
            {
                container.Visibility = Visibility.Collapsed;
            }
            target.Text = string.Empty;
            return;
        }
        target.Text = format(value.Trim());
        target.Visibility = Visibility.Visible;
        if (container is not null)
        {
            container.Visibility = Visibility.Visible;
        }
    }

    private static void ShowIfPresent(TextBlock target, string value, Func<string, string> format, UIElement? container = null)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            target.Visibility = Visibility.Collapsed;
            if (container is not null) container.Visibility = Visibility.Collapsed;
            target.Text = string.Empty;
            return;
        }
        target.Text = format(value.Trim());
        target.Visibility = Visibility.Visible;
        if (container is not null) container.Visibility = Visibility.Visible;
    }

    private void RenderFailure(string message, TranslationErrorKind kind = TranslationErrorKind.Unknown)
    {
        RenderState(TranslationSessionState.Failed);
        SetTranslationContent(FriendlyError(message, kind), isMarkdown: false);
        TranslationTextBox.SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");
        // The headline is deliberately short; the raw provider message stays
        // available underneath because it is what makes the problem fixable.
        ExplanationText.Text = message;
        ExplanationText.SetResourceReference(Control.ForegroundProperty, "TextSecondaryBrush");
        ExplanationText.Visibility = Visibility.Visible;
        ExplanationBox.Visibility = Visibility.Visible;
        ErrorSettingsButton.Visibility = Visibility.Visible;
        PhoneticText.Visibility = Visibility.Collapsed;
        TermsList.Visibility = Visibility.Collapsed;
        WarningBox.Visibility = Visibility.Collapsed;
        EngineBadge.Text = "未完成";
        SetBadgeTone(failed: true);
        if (kind == TranslationErrorKind.SameLanguagePair)
        {
            StatusText.Text = message;
            SetRouteText(string.Empty);
        }
        else
        {
            SetRouteText("可检查网络或设置后重试");
        }
        SetResultActionsEnabled(false);
        UpdateReadingBudget();
        PushWebUiSnapshot();
    }

    private void SetResultActionsEnabled(bool enabled)
    {
        ResultCopyBtn.IsEnabled = enabled;
        ResultSpeakBtn.IsEnabled = enabled;
        StarToggle.IsEnabled = enabled;
        ResultWriteBackBtn.IsEnabled = enabled;
    }

    /// <summary>
    /// Keeps the result badge from claiming success in red-dot states. The
    /// tone is a dynamic resource reference, so the badge also follows a
    /// theme switch after the state has rendered.
    /// </summary>
    private void SetBadgeTone(bool failed) => SetResultTone(failed, partial: false);

    /// <summary>
    /// Partial results get their own warning tone so an unverified translation
    /// never looks identical to a clean success.
    /// </summary>
    private void SetResultTone(bool failed, bool partial)
    {
        var strong = failed ? "DangerBrush" : partial ? "WarningBrush" : "TextTertiaryBrush";
        EngineBadge.SetResourceReference(TextBlock.ForegroundProperty, strong);
    }

    internal static string FriendlyError(string message) =>
        FriendlyError(message, TranslationErrorKind.Unknown);

    /// <summary>
    /// C17：结构化分类优先——协调器已把异常分类成 <see cref="TranslationErrorKind"/>，
    /// kind 直查 headline（稳定、可测试）；文本匹配只给 Unknown 兜底（例如
    /// 还没经过协调器分类的原始异常），且原有匹配顺序保持不变。
    /// </summary>
    internal static string FriendlyError(string message, TranslationErrorKind kind) => kind switch
    {
        TranslationErrorKind.RateLimited => "翻译请求被限流，请稍后重试",
        TranslationErrorKind.OfflineOnly or TranslationErrorKind.NetworkDisabled => "模型网络目前未启用",
        TranslationErrorKind.Timeout => "模型响应超时",
        TranslationErrorKind.Transport => "这次没有翻译成功",
        TranslationErrorKind.Configuration => "还差一步：配置模型密钥",
        TranslationErrorKind.Unauthorized => "密钥无效或没有权限",
        // 截图线路不可用（模式与缺环不一致）与「OCR 识别不出文字」共用 OcrFailed
        // 类型；头条必须按真实原因分开，不能把「视觉模式没有图片服务」说成
        // 「本地 OCR 没能识别出文字」。原文在下方解释区完整保留。
        TranslationErrorKind.OcrFailed when IsUnavailableScreenshotRoute(message) => "截图翻译线路不可用",
        TranslationErrorKind.OcrFailed => "本地 OCR 没能识别出文字",
        TranslationErrorKind.ServerError => "翻译引擎服务端错误，请稍后重试",
        TranslationErrorKind.ParseError => "翻译引擎返回了无法解析的响应",
        TranslationErrorKind.Sensitive => "内容含疑似敏感信息，已跳过",
        TranslationErrorKind.SameLanguagePair => message,
        // 取消/空输入/未知落到文本匹配或兜底：取消有专属文案路径，空输入
        // 不会成会话，Unknown 里可能藏着上面词典能识别的措辞。
        _ => FriendlyErrorByMessage(message),
    };

    /// <summary>协调器为「截图线路不可用」生成的稳定文案前缀（见 TranslationCoordinator.DescribeUnavailableScreenshotRoute）。</summary>
    internal static bool IsUnavailableScreenshotRoute(string message) =>
        message.StartsWith("截图翻译方式设为", StringComparison.Ordinal) ||
        message.StartsWith("没有可用的截图翻译线路", StringComparison.Ordinal);

    private static string FriendlyErrorByMessage(string message)
    {
        // Ordered from most specific to least: rate-limit and offline messages
        // also mention keys and networks, so they must match first.
        // T9.27：预算/切分拒绝有专属头条，不再落到通用「这次没有翻译成功」。
        if (message.Contains("翻译预算", StringComparison.Ordinal) ||
            message.Contains("无法安全切分", StringComparison.Ordinal) ||
            message.Contains("内容过长", StringComparison.Ordinal))
        {
            return "内容超出单次翻译上限，请缩短后分批提交";
        }
        if (message.Contains("429", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("限流", StringComparison.Ordinal) ||
            message.Contains("受限", StringComparison.Ordinal))
        {
            return "翻译请求被限流，请稍后重试";
        }
        if (message.Contains("安全离线模式", StringComparison.Ordinal))
        {
            return "安全离线模式已开启";
        }
        if (message.Contains("API Key", StringComparison.OrdinalIgnoreCase))
        {
            return "还差一步：配置模型密钥";
        }
        if (message.Contains("鉴权", StringComparison.Ordinal) ||
            message.Contains("401", StringComparison.Ordinal) ||
            message.Contains("403", StringComparison.Ordinal))
        {
            return "密钥无效或没有权限";
        }
        if (message.Contains("未授权上传", StringComparison.Ordinal) ||
            message.Contains("上传截图", StringComparison.Ordinal))
        {
            return "截图上传未获授权";
        }
        if (message.Contains("OCR", StringComparison.OrdinalIgnoreCase))
        {
            return "本地 OCR 没能识别出文字";
        }
        if (message.Contains("超时", StringComparison.Ordinal) ||
            message.Contains("timed out", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("timeout", StringComparison.OrdinalIgnoreCase))
        {
            return "模型响应超时";
        }
        if (message.Contains("网络访问未启用", StringComparison.Ordinal) ||
            message.Contains("模型网络目前未启用", StringComparison.Ordinal) ||
            message.Contains("网络未启用", StringComparison.Ordinal) ||
            message.Contains("网络翻译已关闭", StringComparison.Ordinal) ||
            message.Contains("联网已关闭", StringComparison.Ordinal) ||
            message.Contains("网络已关闭", StringComparison.Ordinal) ||
            message.Contains("Safe", StringComparison.OrdinalIgnoreCase))
        {
            return "模型网络目前未启用";
        }
        if (message.Contains("选中", StringComparison.Ordinal) ||
            message.Contains("选区", StringComparison.Ordinal))
        {
            return "没有读到选中的文字";
        }
        if (message.Contains("500", StringComparison.Ordinal) ||
            message.Contains("502", StringComparison.Ordinal) ||
            message.Contains("503", StringComparison.Ordinal) ||
            message.Contains("504", StringComparison.Ordinal) ||
            message.Contains("Internal Server", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("Bad Gateway", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("Service Unavailable", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("服务不可用", StringComparison.Ordinal) ||
            message.Contains("服务器错误", StringComparison.Ordinal))
        {
            return "翻译引擎服务端错误，请稍后重试";
        }
        if (message.Contains("坏响应", StringComparison.Ordinal) ||
            message.Contains("格式错误", StringComparison.Ordinal) ||
            message.Contains("解析失败", StringComparison.Ordinal) ||
            message.Contains("反序列化", StringComparison.Ordinal) ||
            message.Contains("invalid response", StringComparison.OrdinalIgnoreCase))
        {
            return "翻译引擎返回了无法解析的响应";
        }
        return "这次没有翻译成功";
    }

    // ================= Commands =================

    private async void Retry_Click(object sender, RoutedEventArgs e)
    {
        if (_comparisonActive)
        {
            await RetrySelectedComparisonTabAsync();
            return;
        }
        var retry = _retry;
        if (retry is null)
        {
            var text = SourceInputBox.Text.Trim();
            if (string.IsNullOrEmpty(text))
            {
                // T9.32：空输入点重试不再静默无反应，与工作台同口径提示。
                StatusText.Text = "请先输入要翻译的内容。";
                return;
            }
            retry = (token, ep) => TranslateTextAsync(text, token, ep, forceRefresh: true);
            _retry = retry;
        }
        await RunOperationAsync(retry);
    }

    /// <summary>
    /// Begins the copy-success feedback: check glyph on the live accent.
    /// </summary>
    private void ShowCopyFeedback(System.Windows.Shapes.Path icon)
    {
        icon.Data = (Geometry)FindResource("IconCheck");
        icon.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "AccentBrush");
    }

    /// <summary>
    /// Ends the copy-success feedback: restores the icon's XAML Foreground
    /// binding. The binding expression IS the local value, so ClearValue
    /// would erase it for good and leave the idle icon with no fill. A null
    /// capture (abnormal XAML) falls back to the theme-following
    /// TextSecondaryBrush instead of silently leaving the accent stuck on.
    /// </summary>
    private void EndCopyFeedback(System.Windows.Shapes.Path icon, System.Windows.Data.Binding? originalFillBinding)
    {
        icon.Data = (Geometry)FindResource("IconCopy");
        if (originalFillBinding is not null)
        {
            icon.SetBinding(System.Windows.Shapes.Shape.FillProperty, originalFillBinding);
        }
        else
        {
            icon.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "TextSecondaryBrush");
        }
    }

    private async void ResultCopy_Click(object sender, RoutedEventArgs e)
    {
        var text = _translation;
        if (!ResultCopyBtn.IsEnabled || string.IsNullOrWhiteSpace(text) || !CanCopyCurrentResult)
        {
            return;
        }
        var epoch = _gate.CurrentEpoch;
        var clean = MarkdownPresenter.ToPlainText(text, preserveListStructure: true);
        var copied = await TrySetClipboardAsync(clean);
        if (_closing || epoch != _gate.CurrentEpoch) return;
        if (copied)
        {
            StatusText.Text = "已复制译文到剪贴板";
            ShowCopyFeedback(ResultCopyIcon);
            await Task.Delay(1400);
            EndCopyFeedback(ResultCopyIcon, _resultCopyIconFillBinding);
        }
        else
        {
            StatusText.Text = "复制失败，剪贴板被占用";
        }
    }

    private async void ResultWriteBack_Click(object sender, RoutedEventArgs e)
    {
        if (!ResultWriteBackBtn.IsEnabled || string.IsNullOrWhiteSpace(_translation) || !CanPerformCurrentResultActions)
        {
            return;
        }
        await WriteBackTranslationAsync(_translation);
    }

    private async Task WriteBackTranslationAsync(string rawText, string? engineName = null)
    {
        var clean = MarkdownPresenter.ToPlainText(rawText, preserveListStructure: true);
        if (string.IsNullOrWhiteSpace(clean))
        {
            StatusText.Text = "译文为空，无法写回原窗口";
            PostWebUiToast("译文为空，无法写回");
            return;
        }
        if (ReplaceInSourceWindowRequested is null)
        {
            StatusText.Text = "当前会话不支持写回原窗口";
            PostWebUiToast(StatusText.Text);
            return;
        }
        StatusText.Text = "正在写回原窗口…";
        try
        {
            var replaced = await ReplaceInSourceWindowRequested(clean);
            if (_closing) return;
            StatusText.Text = replaced
                ? (string.IsNullOrWhiteSpace(engineName) ? "已写回原窗口" : $"已将 {engineName} 译文写回原窗口")
                : "原窗口已不可替换，请手动复制译文";
            PostWebUiToast(StatusText.Text);
        }
        catch (Exception ex)
        {
            if (!_closing)
            {
                StatusText.Text = $"写回失败：{ex.Message}";
                PostWebUiToast(StatusText.Text);
            }
        }
    }

    private async void SourceCopy_Click(object sender, RoutedEventArgs e)
    {
        var text = SourceInputBox.Text;
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }
        if (await TrySetClipboardAsync(text))
        {
            StatusText.Text = "已复制原文到剪贴板";
            ShowCopyFeedback(SourceCopyIcon);
            await Task.Delay(1400);
            EndCopyFeedback(SourceCopyIcon, _sourceCopyIconFillBinding);
        }
        else
        {
            StatusText.Text = "复制失败，剪贴板被占用";
        }
    }

    private async void TermChip_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Content is string term && !string.IsNullOrWhiteSpace(term))
        {
            if (await TrySetClipboardAsync(term))
            {
                StatusText.Text = $"已复制术语：{term}";
            }
            else
            {
                StatusText.Text = "复制失败，剪贴板被占用";
            }
        }
    }

    /// <summary>
    /// The gate is the authority on what this panel's result actually is.
    /// Its stage is passed through verbatim so the workbench can never
    /// upgrade a cancelled/failed (partial) result to a Completed one —
    /// unsafe expansions are refused downstream by keeping the result
    /// actions gated there.
    /// </summary>
    internal TranslationSessionState CurrentSessionState =>
        _comparisonActive && SelectedComparisonTab is { } tab
            ? tab.Stage switch
            {
                ComparisonSlotStage.Completed => TranslationSessionState.Completed,
                ComparisonSlotStage.Partial or ComparisonSlotStage.Failed or ComparisonSlotStage.Blocked => TranslationSessionState.Failed,
                _ => TranslationSessionState.Cancelled,
            }
            : _gate.Stage switch
            {
                TranslationPanelStage.Completed => TranslationSessionState.Completed,
                TranslationPanelStage.FailedWithPartial or
                TranslationPanelStage.FailedWithoutPartial => TranslationSessionState.Failed,
                _ => TranslationSessionState.Cancelled,
            };

    private void ExpandButton_Click(object sender, RoutedEventArgs e)
    {
        var text = SourceInputBox.Text;
        var sourceLang = SourceLanguage;
        var targetLang = TargetLanguage;
        var translation = !_comparisonActive && _webUiEditedTranslations.TryGetValue(0, out var singleEdited)
            ? singleEdited
            : _translation;

        if (_comparisonActive && _comparisonTabs.Count > 0)
        {
            var transferItems = BuildComparisonTransferItems();
            var hasComparisonContent = !string.IsNullOrWhiteSpace(text) ||
                transferItems.Any(item => !string.IsNullOrWhiteSpace(item.Text));
            if (!hasComparisonContent)
            {
                return;
            }
            if (OpenComparisonInMainRequested is not null)
            {
                OpenComparisonInMainRequested.Invoke(text, targetLang, sourceLang, transferItems);
                Close();
                return;
            }
        }

        // Nothing to hand over (fresh, cleared panel): expanding would only
        // wipe the workbench with an empty non-Completed state, so refuse.
        if (string.IsNullOrWhiteSpace(text) && string.IsNullOrWhiteSpace(translation))
        {
            return;
        }
        var state = CurrentSessionState;
        // The main window receives the current session — with its real
        // state — before the panel disappears: nothing is re-translated and
        // the result never flickers.
        _openInMain?.Invoke(text, targetLang, sourceLang, translation, state);
        Close();
    }

    private void SourceClear_Click(object sender, RoutedEventArgs e)
    {
        CancelOperation();
        _adHocComparisonSettings = null;
        ClearComparisonState();
        CancelSummary();
        CollapseSummaryDrawer(cancelRunning: false, clearText: true);
        _reading.ClearSummaryDisplay();
        _translationSession = null;
        _gate.ResetToIdle();
        _webUiEditedTranslations.Clear();
        SourceInputBox.Clear();
        SetTranslationContent(string.Empty);
        _retry = null;
        ClearScreenshotSources();
        _userEditedRecognizedSource = false;
        DeactivateLocalOcrSourceUi();
        SourceLabel.Text = "原文";
        SetSourceKindLabel("· 输入");
        PhoneticText.Visibility = Visibility.Collapsed;
        ExplanationText.Visibility = Visibility.Collapsed;
        ExplanationBox.Visibility = Visibility.Collapsed;
        TermsList.Visibility = Visibility.Collapsed;
        WarningBox.Visibility = Visibility.Collapsed;
        EngineBadge.Text = "译文";
        SetBadgeTone(failed: false);
        SetResultActionsEnabled(false);
        ResetRetryButtonLabel();
        RenderIdle();
        RefreshRouteSelection();
        RefreshSummaryCapability();
        SetSourceExpanded(true, focusEditor: true);
    }

    private void MergeLines_Click(object sender, RoutedEventArgs e)
    {
        var merged = MergeHardLineBreaks(SourceInputBox.Text);
        if (merged == SourceInputBox.Text)
        {
            return;
        }
        CancelOperation();
        WriteSourceText(merged);
        StatusText.Text = $"已合并断行，按 {Services.InterfaceKeys.TranslateKeyName} 重译";
        SourceInputBox.CaretIndex = merged.Length;
        SourceInputBox.Focus();
    }

    /// <summary>
    /// Joins the hard line breaks that PDF and e-book copies leave behind:
    /// blank lines stay paragraph breaks, a CJK line fuses directly to the
    /// next one, and anything else joins with a single space so Latin words
    /// never stick together. Trailing hyphens undo when the next line starts
    /// with a lowercase word.
    /// </summary>
    internal static string MergeHardLineBreaks(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || !text.Contains('\n'))
        {
            return text ?? string.Empty;
        }

        var normalized = text.Replace("\r\n", "\n").Replace("\r", "\n").Trim();
        var paragraphs = normalized.Split(new[] { "\n\n" }, StringSplitOptions.None);
        var merged = new StringBuilder(normalized.Length);

        for (var paragraphIndex = 0; paragraphIndex < paragraphs.Length; paragraphIndex++)
        {
            if (paragraphIndex > 0)
            {
                merged.Append("\n\n");
            }
            var lines = paragraphs[paragraphIndex].Split('\n');
            for (var lineIndex = 0; lineIndex < lines.Length; lineIndex++)
            {
                var line = lines[lineIndex].Trim();
                if (line.Length == 0)
                {
                    continue;
                }
                if (merged.Length == 0 || merged[^1] == '\n')
                {
                    merged.Append(line);
                    continue;
                }

                var last = merged[^1];
                if (last is '-' or '–' && line[0] is >= 'a' and <= 'z')
                {
                    // "transla-\ntion" was one word before the page broke it.
                    merged.Length--;
                    merged.Append(line);
                }
                else if (JoinsTight(last) || JoinsTight(line[0]))
                {
                    merged.Append(line);
                }
                else
                {
                    merged.Append(' ').Append(line);
                }
            }
        }
        return merged.ToString();
    }

    private static bool JoinsTight(char c) =>
        (c >= '\u2E80' && c <= '\u9FFF') ||  // CJK radicals, kana, punctuation, ideographs
        (c >= '\uF900' && c <= '\uFAFF') ||  // CJK compatibility ideographs
        (c >= '\uFF00' && c <= '\uFFEF');    // fullwidth forms

    private void SourceSpeak_Click(object sender, RoutedEventArgs e)
    {
        var text = SourceInputBox.Text.Trim();
        if (!string.IsNullOrWhiteSpace(text))
        {
            SpeakOrStop(text, SourceLanguage);
        }
    }

    private void ResultSpeak_Click(object sender, RoutedEventArgs e)
    {
        if (!CanPerformCurrentResultActions || string.IsNullOrWhiteSpace(_translation))
        {
            return;
        }
        var clean = MarkdownPresenter.ToPlainText(_translation);
        SpeakOrStop(clean, TargetLanguage);
    }

    private void SpeakOrStop(string? text, string languageTag)
    {
        if (TtsService.IsSpeaking)
        {
            TtsService.Stop();
            return;
        }
        TtsService.Speak(text, languageTag);
    }

    private async void StarToggle_Click(object sender, RoutedEventArgs e)
    {
        if (!CanPerformCurrentResultActions || _vocabulary is null) return;
        var source = SourceInputBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(_translation)) return;

        var clean = MarkdownPresenter.ToPlainText(_translation);
        var result = await _vocabulary.ToggleStarAsync(
            source,
            clean,
            PhoneticText.Text.Trim('[', ']'),
            ExplanationText.Text,
            SourceLanguage,
            TargetLanguage);

        // A failed write must not light the star: reflect the store's actual
        // state and say what went wrong.
        StatusText.Text = result.Persisted
            ? (result.Starred ? "已加入生词本" : "已从生词本移除")
            : result.DescribeFailureZh();
        PostWebUiToast(StatusText.Text);
        UpdateStarIcon(result.Persisted
            ? result.Starred
            : _vocabulary.IsStarred(source, SourceLanguage, TargetLanguage));
    }

    private void UpdateStarIcon(bool starred)
    {
        StarToggle.IsChecked = starred;
        var starKey = Services.InterfaceKeys.StarHotkey.IsValid ? $" ({Services.InterfaceKeys.StarHotkey.DisplayName})" : string.Empty;
        StarToggle.ToolTip = starred ? $"从生词本移除{starKey}" : $"收藏到生词本{starKey}";
        // The accessibility name must follow the dynamic state so screen
        // readers announce the action the click will actually perform.
        System.Windows.Automation.AutomationProperties.SetName(StarToggle, (string)StarToggle.ToolTip);
        PushWebUiSnapshot();
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e) => _openSettings?.Invoke(null);

    private void OpenEngineSettings_Click(object sender, RoutedEventArgs e) => _openSettings?.Invoke("Provider");

    // ================= Global translation-style selector =================

    /// <summary>
    /// Repaints the shared style selector from local state. The built-in free
    /// engine disables the selector with the honest wording; an unreadable
    /// local state keeps it visible with an honest caveat instead.
    /// </summary>
    private void RefreshStyleSelector()
    {
        try
        {
            RefreshRouteSelection();
            RefreshSingleEngineBrandVisual();
            TranslationStyleMenu.ApplyTo(StyleSelectorButton);
            if (!StyleSelectorButton.IsEnabled &&
                CompactWebUiHost.HasAnyAiComparisonRoute(GetEffectiveComparisonSettings()))
            {
                StyleSelectorButton.IsEnabled = true;
                StyleSelectorButton.Visibility = Visibility.Visible;
                var active = TranslationStyleMenu.TryGetActiveTemplate();
                var styleName = active is not null ? TranslationStyleMenu.ShortLabel(active) : "准确";
                StyleSelectorButton.ToolTip = $"当前风格：{styleName}\n点击选择风格 ({InterfaceKeys.StyleHotkey.DisplayName})";
            }
            StyleSelectorLabel.Text = TranslationStyleMenu.ActiveLabel();
            PushWebUiSnapshot();
        }
        catch (Exception)
        {
            // The selector is additive UI; never break the panel over it.
        }
    }

    private void RefreshSingleEngineBrandVisual()
    {
        if (SingleBrandBadge is null || SingleBrandIcon is null)
        {
            return;
        }
        var key = ResolveCurrentSingleBrandKey();
        var visual = BrandVisualCatalog.Resolve(key);
        SingleBrandBadge.SetResourceReference(Border.BackgroundProperty, "CpSubtleBrush");
        SingleBrandIcon.Data = ResolveCompactBrandGeometry(key, visual.Icon);
        SingleBrandIcon.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "CpFgMutedBrush");
    }

    private System.Windows.Controls.ContextMenu? _routeMenu;
    private bool _switchingRoute;

    internal void RefreshRouteSelection()
    {
        if (RouteSelectorButton is null || RouteSelectorLabel is null) return;
        try
        {
            var effectiveComparison = GetEffectiveComparisonSettings();
            if (effectiveComparison is not null && effectiveComparison.IsComparisonActive)
            {
                var routes = _coordinator.ResolveComparisonRoutes(effectiveComparison);
                var names = string.Join(" · ", routes.Select(r => r.DisplayName));
                if (RouteSelectorIcon is not null && TryFindResource("IconLayout") is Geometry layoutGeo)
                {
                    RouteSelectorIcon.Data = layoutGeo;
                }
                RouteSelectorLabel.Text = $"{routes.Count} 路";
                RouteSelectorButton.ToolTip = $"多引擎同时翻译：{names}\n点击切换线路或关闭对比 ({InterfaceKeys.ModelHotkey.DisplayName})";
                RouteSelectorButton.IsEnabled = !_switchingRoute;
                PushWebUiSnapshot();
                return;
            }
            if (RouteSelectorIcon is not null && TryFindResource("IconProvider") is Geometry providerGeo)
            {
                RouteSelectorIcon.Data = providerGeo;
            }
            var route = TextRouteMenu.ReadCurrent();
            RouteSelectorLabel.Text = route.Label;
            RouteSelectorButton.ToolTip = (route.Detail ?? string.Empty) +
                $"\n点击切换模型 ({InterfaceKeys.ModelHotkey.DisplayName}) · 切换后立即重译";
        }
        catch (Exception)
        {
            RouteSelectorLabel.Text = "配置不可用";
            RouteSelectorButton.ToolTip = "无法读取引擎配置，请打开设置检查。";
        }
        RouteSelectorButton.IsEnabled = !_switchingRoute;
        PushWebUiSnapshot();
    }

    internal System.Windows.Controls.ContextMenu BuildTextRouteMenu()
    {
        var menu = TextRouteMenu.Create(id => _ = SwitchProfileRouteAsync(id), SwitchPublicRouteAsync, () => _openSettings?.Invoke("Provider"), SwitchCustomApiRouteAsync);
        AppendComparisonMenuItems(menu);
        return menu;
    }

    private void RouteSelector_Click(object sender, RoutedEventArgs e)
    {
        if (RouteSelectorButton is null || !RouteSelectorButton.IsEnabled) return;
        if (_routeMenu is { IsOpen: true })
        {
            _routeMenu.IsOpen = false;
            return;
        }
        try
        {
            var menu = BuildTextRouteMenu();
            _routeMenu = menu;
            menu.Closed += (_, _) =>
            {
                if (ReferenceEquals(_routeMenu, menu)) _routeMenu = null;
            };
            TranslationStyleMenu.Show(RouteSelectorButton, menu);
        }
        catch (Exception)
        {
            _routeMenu = null;
            StatusText.Text = "无法读取引擎配置，请在设置中检查。";
        }
    }

    private Task SwitchProfileRouteAsync(string id) => ChangeTextRouteAsync(() =>
    {
        var ok = ProfileManager.TrySwitchActiveProfile(id, out var error);
        return (ok, error);
    });

    private Task SwitchPublicRouteAsync(FreeEngineProvider provider) => ChangeTextRouteAsync(() =>
    {
        var ok = ProfileManager.TrySwitchToFreeEngine(provider, out var error);
        return (ok, error);
    });

    private Task SwitchCustomApiRouteAsync(string customApiId) => ChangeTextRouteAsync(() =>
    {
        var ok = ProfileManager.TrySwitchToCustomTranslationApi(customApiId, out var error);
        return (ok, error);
    });

    private async Task ChangeTextRouteAsync(Func<(bool Ok, string Error)> change)
    {
        if (_switchingRoute) return;
        CancelOperation();
        if (_summaryLifecycle.IsRunning)
        {
            CancelSummary();
        }
        _switchingRoute = true;
        if (RouteSelectorButton is not null) RouteSelectorButton.IsEnabled = false;
        StatusText.Text = "正在切换…";
        try
        {
            var result = await Task.Run(() =>
            {
                var currentComparison = ComparisonSettings.NormalizeOrEmpty(ShellSettingsStore.Load().TranslationComparison);
                if (currentComparison.Enabled)
                {
                    ShellSettingsStore.Update(s => s with
                    {
                        TranslationComparison = (s.TranslationComparison ?? ComparisonSettings.Empty) with { Enabled = false },
                    });
                }
                return change();
            });
            if (result.Ok)
            {
                _adHocComparisonSettings = null;
                CancelComparisonWork(collapseTabs: true);
                StatusText.Text = "已切换模型";
                PostWebUiToast("已切换模型");
                if (_screenshotBitmap is { } bitmap && _sourceKind == "取字" && !_userEditedRecognizedSource)
                {
                    _retry = (token, ep) => RecognizeOcrBitmapAsync(bitmap, token, ep);
                    _ = RunOperationAsync((cancellation, ep) => RecognizeOcrBitmapAsync(bitmap, cancellation, ep));
                }
                else if (_screenshot is { Length: > 0 } screenshot && !_userEditedRecognizedSource)
                {
                    if (_sourceKind == "取字")
                    {
                        _retry = (token, ep) => RecognizeOcrAsync(screenshot, token, ep);
                        _ = RunOperationAsync((cancellation, ep) => RecognizeOcrAsync(screenshot, cancellation, ep));
                    }
                    else
                    {
                        _retry = (token, ep) => TranslateScreenshotAsync(screenshot, token, ep);
                        _ = RunOperationAsync((cancellation, ep) => TranslateScreenshotAsync(screenshot, cancellation, ep));
                    }
                }
                else
                {
                    var text = SourceInputBox.Text?.Trim();
                    if (!string.IsNullOrWhiteSpace(text) && text != "（模型未回传识别文本）")
                    {
                        _ = RetranslateCurrentTextAsync(forceRefresh: true);
                    }
                }
            }
            else
            {
                StatusText.Text = result.Error;
                PostWebUiToast(result.Error);
            }
        }
        catch (Exception exception)
        {
            StatusText.Text = $"切换失败：{exception.Message}";
            PostWebUiToast(StatusText.Text);
        }
        finally
        {
            _switchingRoute = false;
            RefreshRouteSelection();
            RefreshStyleSelector();
            RefreshSummaryCapability();
            RouteChanged?.Invoke();
        }
    }

    private void RefreshSummaryCapability()
    {
        if (_comparisonActive)
        {
            var explicitProfileId = SelectedComparisonSummaryProfileId();
            if (explicitProfileId is null)
            {
                if (_holdingSummary) CollapseSummaryDrawer(cancelRunning: true, clearText: false);
                ShowSummaryChoice.Visibility = Visibility.Collapsed;
                return;
            }
            var tabCapability = RouteCapabilityService.EvaluateByProfileId(explicitProfileId);
            var tabCanSummarize = tabCapability.State is RouteCapabilityState.Available or RouteCapabilityState.Unknown;
            ShowSummaryChoice.IsEnabled = tabCanSummarize || _holdingSummary;
            ShowSummaryChoice.ToolTip = tabCanSummarize ? "提炼核心要点" : tabCapability.Reason;
            ShowSummaryChoice.Visibility = tabCanSummarize || _holdingSummary ? Visibility.Visible : Visibility.Collapsed;
            return;
        }
        var capability = RouteCapabilityService.EvaluateCurrent();
        var canSummarize = capability.State is RouteCapabilityState.Available or RouteCapabilityState.Unknown;
        ShowSummaryChoice.IsEnabled = canSummarize || _holdingSummary;
        ShowSummaryChoice.ToolTip = canSummarize
            ? "提炼核心要点"
            : capability.Reason;
        if (!canSummarize && _summaryLifecycle.IsRunning)
        {
            CancelSummary();
        }
        var isPublicRoute = capability.RouteKind == RouteKind.FreeEngine;
        if (isPublicRoute && _holdingSummary) CollapseSummaryDrawer(cancelRunning: true, clearText: false);
        var shouldShow = !isPublicRoute && (canSummarize || _holdingSummary);
        ShowSummaryChoice.Visibility = shouldShow ? Visibility.Visible : Visibility.Collapsed;
        PushWebUiSnapshot();
    }

    private void StyleSelector_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button) return;
        RefreshStyleSelector();
        var menu = TranslationStyleMenu.Build(
            styleChosen: template => _ = ChooseStyleAsync(template),
            reportStatus: message => StatusText.Text = message,
            managePrompts: () => _openSettings?.Invoke("Prompt"));
        if (menu is null) return;
        _styleMenu = menu;
        menu.Closed += (_, _) => { if (ReferenceEquals(_styleMenu, menu)) _styleMenu = null; };
        TranslationStyleMenu.Show(button, menu);
    }

    private System.Windows.Controls.ContextMenu? _styleMenu;

    private async Task ChooseStyleAsync(PromptTemplateDto template)
    {
        var applied = await TranslationStyleMenu.ChooseStyleAsync(
            template,
            StyleSelectorLabel,
            message =>
            {
                StatusText.Text = message;
                PostWebUiToast(message);
            },
            () => SourceInputBox.Text?.Trim(),
            RetranslateCurrentTextAsync);
        RefreshStyleSelector();
        if (!applied)
        {
            PushWebUiSnapshot();
        }
    }

    private Task RetranslateCurrentTextAsync() => RetranslateCurrentTextAsync(forceRefresh: false);

    private async Task RetranslateCurrentTextAsync(bool forceRefresh)
    {
        if (_screenshotBitmap is { } bitmap && _sourceKind == "取字" && !_userEditedRecognizedSource)
        {
            _retry = (token, ep) => RecognizeOcrBitmapAsync(bitmap, token, ep);
            await RunOperationAsync((cancellation, ep) => RecognizeOcrBitmapAsync(bitmap, cancellation, ep));
            return;
        }
        if (_screenshot is { Length: > 0 } screenshot && !_userEditedRecognizedSource)
        {
            if (_sourceKind == "取字")
            {
                _retry = (token, ep) => RecognizeOcrAsync(screenshot, token, ep);
                await RunOperationAsync((cancellation, ep) => RecognizeOcrAsync(screenshot, cancellation, ep));
            }
            else
            {
                _retry = (token, ep) => TranslateScreenshotAsync(screenshot, token, ep);
                await RunOperationAsync((cancellation, ep) => TranslateScreenshotAsync(screenshot, cancellation, ep));
            }
            return;
        }
        var text = SourceInputBox.Text?.Trim();
        if (string.IsNullOrWhiteSpace(text) || text == "（模型未回传识别文本）") return;
        ClearScreenshotSources();
        _retry = (token, ep) => TranslateTextAsync(text, token, ep, forceRefresh: true);
        var styleNotice = NotifyStyleBeforeTranslate();
        await RunOperationAsync((cancellation, ep) => TranslateTextAsync(text, cancellation, ep, forceRefresh: forceRefresh), styleNotice);
    }

    /// <summary>
    /// Honest pre-flight notice when the route cannot be proven to honour the
    /// active style. Stated before the request goes out; the request itself
    /// is never blocked. Returns the notice so the operation keeps it above
    /// the preparing statuses instead of being instantly overwritten.
    /// </summary>
    private string? NotifyStyleBeforeTranslate()
    {
        if (TranslationStyleMenu.PreTranslateNotice() is { } styleNotice)
        {
            StatusText.Text = styleNotice;
            RefreshStyleSelector();
            return styleNotice;
        }
        return null;
    }

    private void SourceInputBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        UpdateSourcePreviewText();
        // Programmatic source writes (selection/screenshot/OCR/session restore)
        // are not user edits and must not cancel the running request.
        if (_sourceWriteSuspended) return;
        CancelAllComparisonSummaries();
        if (_summaryLifecycle.IsRunning || _holdingSummary)
        {
            CancelSummary();
            CollapseSummaryDrawer(cancelRunning: false, clearText: true);
            _reading.ClearSummaryDisplay();
        }
        // Result delivery and session restore may synchronize the source box
        // after setting the result. That is not an edit to a different source.
        if (string.Equals(SourceInputBox.Text.Trim(), _translationSource?.Trim(), StringComparison.Ordinal)) return;
        _userEditedRecognizedSource = true;
        // T9.21：流式中编辑原文与工作台同契约——取消旧请求并围栏 epoch，
        // 让排队回调失效，避免把旧译文当成新原文的结果。
        if (_operation is not null)
        {
            CancelOperation();
            _gate.BeginNewOperation();
        }
        if (_operation is null && string.IsNullOrEmpty(_translation) && !_holdingSummary &&
            _gate.Stage == TranslationPanelStage.Idle && !_comparisonActive)
        {
            return;
        }
        ClearResultForLanguageChange(preserveScreenshot: false);
        _gate.ResetToIdle();
        ClearScreenshotSources();
        if (!_isLocalOcrSession)
        {
            _sourceKind = "输入";
            SetSourceKindLabel("· 输入");
        }
        RenderIdle();
        StatusText.Text = _isLocalOcrSession
            ? "原文已修改，按 Enter 重译"
            : $"原文已修改，按 {Services.InterfaceKeys.TranslateKeyName} 翻译";
        if (!_updatingSourceFromWebUi)
        {
            PushWebUiSnapshot();
        }
    }

    private async void SourceInputBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }
        var isTranslateShortcut = Keyboard.Modifiers == ModifierKeys.Control ||
            (_isLocalOcrSession && Keyboard.Modifiers == ModifierKeys.None);
        if (!isTranslateShortcut)
        {
            return;
        }
        // IME composition confirm: the composition owns this Enter.
        if (Ui.IsImeComposing(SourceInputBox, e))
        {
            return;
        }
        e.Handled = true;
        await TranslateSourceInputAsync();
    }

    private async Task TranslateSourceInputAsync()
    {
        var text = SourceInputBox.Text.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return;
        }
        _sourceKind = _sourceKind is "截图" or "固定区域" ? _sourceKind : "输入";
        ClearScreenshotSources();
        _userEditedRecognizedSource = true;
        _retry = (token, ep) => TranslateTextAsync(text, token, ep, forceRefresh: true);
        var styleNotice = NotifyStyleBeforeTranslate();
        await RunOperationAsync((cancellation, ep) => TranslateTextAsync(text, cancellation, ep), styleNotice);
    }

    private void Language_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_languageChangeSuspended || !IsLoaded)
        {
            return;
        }
        PersistLanguagePair();
        var keepScreenshot = HasScreenshotSource && !_userEditedRecognizedSource;
        if (_operation is not null)
        {
            CancelOperation();
        }
        ClearResultForLanguageChange(preserveScreenshot: keepScreenshot);
        if (keepScreenshot || !string.IsNullOrWhiteSpace(SourceInputBox.Text))
        {
            _ = RetranslateCurrentTextAsync(forceRefresh: false);
        }
        else
        {
            StatusText.Text = $"语言已更新，按 {Services.InterfaceKeys.TranslateKeyName} 翻译";
        }
    }

    private void SwapLangButton_Click(object sender, RoutedEventArgs e)
    {
        CancelSummary();
        CollapseSummaryDrawer(cancelRunning: false, clearText: true);

        var (source, target) = LanguageCatalog.Swap(SourceLanguage, TargetLanguage);

        // Move the finished translation into the source box first, so the
        // re-translation runs on the swapped text rather than the original.
        // The result store keeps Markdown for rich display/history. The source
        // editor is plain text, so move the readable clipboard representation
        // across while retaining list numbers, bullets and indentation.
        var swapped = MarkdownPresenter.ToPlainText(
            _translation,
            preserveListStructure: true);
        if (!string.IsNullOrWhiteSpace(swapped))
        {
            WriteSourceText(swapped);
            SetTranslationContent(string.Empty);
            ClearScreenshotSources();
            _userEditedRecognizedSource = true;
            DeactivateLocalOcrSourceUi();
            _sourceKind = "输入";
        }

        _languageChangeSuspended = true;
        try
        {
            SourceLangCombo.SelectedItem = LanguageCatalog.ResolveSource(source);
            TargetLangCombo.SelectedItem = LanguageCatalog.ResolveTarget(target);
        }
        finally
        {
            _languageChangeSuspended = false;
        }
        PersistLanguagePair();

        var keepScreenshot = HasScreenshotSource && !_userEditedRecognizedSource;
        if (_operation is not null)
        {
            CancelOperation();
        }
        ClearResultForLanguageChange(preserveScreenshot: keepScreenshot);
        if (keepScreenshot || !string.IsNullOrWhiteSpace(SourceInputBox.Text))
        {
            _ = RetranslateCurrentTextAsync(forceRefresh: false);
        }
        else
        {
            StatusText.Text = "语言已交换";
        }
    }

    private void OnLanguagePairChanged(object? sender, EventArgs e)
    {
        if (!Dispatcher.HasShutdownStarted)
            _ = Dispatcher.BeginInvoke(new Action(() => { if (!_closing) SyncLanguagePair(); }));
    }

    private void SyncLanguagePair()
    {
        if (_languageChangeSuspended || _languageSavesPending > 0 ||
            _operation is not null || _summaryLifecycle.IsRunning) return;
        var settings = CoreBridge.GetSettings();
        var source = LanguageCatalog.ResolveSource(settings.SourceLanguage);
        var target = LanguageCatalog.ResolveTarget(settings.TargetLanguage);
        if (Equals(SourceLangCombo.SelectedItem, source) && Equals(TargetLangCombo.SelectedItem, target)) return;
        _languageChangeSuspended = true;
        try
        {
            SourceLangCombo.SelectedItem = source;
            TargetLangCombo.SelectedItem = target;
        }
        finally { _languageChangeSuspended = false; }
        ClearResultForLanguageChange(preserveScreenshot: !_userEditedRecognizedSource);
        StatusText.Text = $"语言已同步，按 {Services.InterfaceKeys.TranslateKeyName} 翻译";
    }

    private void ClearResultForLanguageChange(bool preserveScreenshot = false)
    {
        _webUiEditedTranslations.Clear();
        ClearComparisonState(preserveAdHocOverride: preserveScreenshot || _adHocComparisonSettings is not null);
        CancelSummary();
        CollapseSummaryDrawer(cancelRunning: false, clearText: true);
        _reading.ClearSummaryDisplay();
        _translationSession = null;
        _reading.CaptureTranslation(string.Empty, string.Empty);
        _translationNote = string.Empty;
        ShowTranslationChoice.IsChecked = true;
        SetTranslationContent(string.Empty);
        SetResultActionsEnabled(false);
        ExplanationText.Text = string.Empty;
        ExplanationBox.Visibility = Visibility.Collapsed;
        WarningBox.Visibility = Visibility.Collapsed;
        TermsList.Visibility = Visibility.Collapsed;
        PhoneticText.Visibility = Visibility.Collapsed;
        if (!preserveScreenshot)
        {
            ClearScreenshotSources();
        }
        _retry = null;
        UpdateReadingBudget();
    }

    /// <summary>Remembers the pair without overwriting other settings.</summary>
    private async void PersistLanguagePair()
    {
        var source = SourceLanguage;
        var target = TargetLanguage;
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
            if (!_closing) StatusText.Text = "语言未能保存，请重试；当前窗口仍使用所选语言。";
        }
        finally
        {
            _languageSavesPending--;
            if (saved && !_closing) SyncLanguagePair();
        }
    }

    // Shared clipboard entry with the other surfaces (quick search, workbench,
    // library): one hardened writer, one place to audit or substitute.
    private static Task<bool> TrySetClipboardAsync(string text)
        => UiHelpers.CopyToClipboardAsync(text);

    /// <summary>
    /// Single writer for the footer's right slot: route/timing facts when a
    /// result exists, and a low-contrast one-shot shortcut hint while idle.
    /// Preparing/streaming paths clear the slot so real status always wins.
    /// </summary>
    private void SetRouteText(string text, bool idleHint = false)
    {
        RouteText.Text = text;
        RouteText.Opacity = idleHint ? 0.55 : 1.0;
    }

    // ================= Window behaviour =================

    public new void Show()
    {
        if (_webUiEnabled && !App.SuppressStartupForTests)
        {
            _reveal.Begin(this, height =>
            {
                var target = height > 0 ? FloatingLayoutHeight(height) : Height;
                if (_userMoved) Height = target;
                else PositionNearAnchor(target);
            });
        }
        if (_resetGeometryOnShow)
        {
            ResetWebUiFloatingGeometryForReuse();
            _resetGeometryOnShow = false;
        }
        if (_reveal.Pending)
        {
            EnsureFloatingWidthHealthy();
            PositionNearAnchor();
        }
        base.Show();
        // Coalesce the caller's synchronous Start* state with this summon.
        PushWebUiSnapshot();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // No window-level fade: animating the whole window's opacity breaks
        // ClearType on every glyph and makes text blur-then-sharpen.
        if (!_reveal.Pending && !IsPrewarming) PositionNearAnchor();
        OnWebUiLoaded();
    }

    /// <summary>A05: the gate approves automatic side effects only while the
    /// window is actually visible; every Hide/Show path flows through here.</summary>
    private void OnIsVisibleChanged(object? sender, DependencyPropertyChangedEventArgs e)
    {
        var visible = e.NewValue is true;
        if (IsPrewarming) return;
        _gate.WindowVisible = visible;
        OnWebUiVisibilityChanged(visible);
        if (visible)
        {
            // The panel lives across shows: the engine (and therefore style
            // support) may have changed since it was last on screen.
            SyncLanguagePair();
            RefreshStyleSelector();
            RefreshSummaryCapability();
        }
    }

    /// <summary>
    /// Lets the panel accept keys, and arms the focus-loss auto-close.
    /// </summary>
    /// <remarks>
    /// The window is created with <c>ShowActivated="False"</c> so reading a
    /// selection can synthesize Ctrl+C into whatever app the user was in.
    /// Escape and typing only work once we take focus, which is why that is
    /// deferred to here rather than done at Show() time.
    /// </remarks>
    private void AllowKeyboardInteraction()
    {
        if (_readyForKeyboard)
        {
            return;
        }
        _readyForKeyboard = true;
        Activate();
        Focus();
        OnWebUiAllowKeyboardInteraction();
    }

    protected override async void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.Escape)
        {
            // A06: transient surfaces own Escape first — an open context menu
            // or a language drop-down closes itself instead of the panel
            // reacting. This stays ahead of the IME check below: while a
            // menu is open, the Escape is aimed at the menu.
            if (_openDropDowns > 0 || IsContextMenuOpen() || _routeMenu is { IsOpen: true } || _styleMenu is { IsOpen: true })
            {
                if (_routeMenu is { IsOpen: true }) _routeMenu.IsOpen = false;
                if (_styleMenu is { IsOpen: true }) _styleMenu.IsOpen = false;
                return;
            }
            // E3: a live IME composition owns this Escape — hiding or
            // cancelling the panel out from under the composition would
            // strand its residue in the input box. Clear the residual
            // IsComposing flag safely (the box-level tracker repeats the
            // same reset when the tunnelling event reaches it, and the
            // IME's own composition-end events converge to false) and
            // leave the key unhandled so the IME can cancel its own
            // composition. The isolation suite drives the WPF-level
            // events only; real Microsoft Pinyin / Sogou behaviour stays
            // an explicit E3 manual verification TODO.
            if (Ui.GetIsComposing(SourceInputBox))
            {
                Ui.SetIsComposing(SourceInputBox, false);
                return;
            }
            e.Handled = true;
            // C05/R04 Esc ladder:
            // When reading summary, cancel summary first; if translation is also running, next Esc cancels it; final Esc hides panel.
            // When reading translation, cancel translation first; if summary is also running, next Esc cancels it; final Esc hides panel.
            // Running requests always cancel before window hiding, keeping partial results intact.
            if (_comparisonActive && CancelRunningComparisonSummaries())
            {
                return;
            }
            if (_holdingSummary)
            {
                if (_summaryLifecycle.IsRunning)
                {
                    CancelSummary();
                    return;
                }
                if (_operation is { IsCancellationRequested: false })
                {
                    CancelOperation();
                    return;
                }
            }
            else
            {
                if (_operation is { IsCancellationRequested: false })
                {
                    CancelOperation();
                    return;
                }
                if (_summaryLifecycle.IsRunning)
                {
                    CancelSummary();
                    return;
                }
            }
            Hide();
            return;
        }

        var action = InterfaceKeys.Resolve(InterfaceKeys.Normalize(e), Keyboard.Modifiers);
        switch (action)
        {
            case InterfaceAction.Star:
                e.Handled = true;
                StarToggle_Click(this, new RoutedEventArgs());
                return;
            case InterfaceAction.Retry:
                e.Handled = true;
                Retry_Click(this, new RoutedEventArgs());
                return;
            case InterfaceAction.CopyResult:
                if (_comparisonActive && SelectedComparisonTab is { } selectedTab && HasCopyableComparisonText(selectedTab))
                {
                    e.Handled = true;
                    await CopyComparisonCardAsync(selectedTab);
                    return;
                }
                if (ResultCopyBtn.IsEnabled && !string.IsNullOrWhiteSpace(_translation))
                {
                    e.Handled = true;
                    ResultCopy_Click(this, new RoutedEventArgs());
                    return;
                }
                return;
            case InterfaceAction.Model when RouteSelectorButton.IsEnabled:
                e.Handled = true;
                if (!TryOpenWebUiPopover("route"))
                {
                    RouteSelector_Click(RouteSelectorButton, new RoutedEventArgs());
                }
                return;
            case InterfaceAction.Style when StyleSelectorButton.IsEnabled:
                e.Handled = true;
                if (!TryOpenWebUiPopover("style"))
                {
                    StyleSelector_Click(StyleSelectorButton, new RoutedEventArgs());
                }
                return;
            case InterfaceAction.Swap when SwapLangButton.IsEnabled:
                e.Handled = true;
                SwapLangButton_Click(SwapLangButton, new RoutedEventArgs());
                return;
            case InterfaceAction.Translate:
                if (Ui.IsImeComposing(SourceInputBox, e)) return;
                e.Handled = true;
                await TranslateSourceInputAsync();
                return;
            case InterfaceAction.Speak when ResultSpeakBtn.IsEnabled:
                e.Handled = true;
                ResultSpeak_Click(this, new RoutedEventArgs());
                return;
            case InterfaceAction.Settings:
            case InterfaceAction.Workbench:
            case InterfaceAction.Library:
            case InterfaceAction.Engines:
            case InterfaceAction.Theme:
                if (Application.Current is App app)
                {
                    e.Handled = true;
                    app.NavigateFromShortcut(action);
                }
                return;
        }
    }

    protected override void OnDeactivated(EventArgs e)
    {
        base.OnDeactivated(e);
        // Closing the window itself raises WM_ACTIVATE; reacting here would
        // fight an in-progress close.
        if (_closing || !_readyForKeyboard || PinToggle.IsChecked == true || _openDropDowns > 0)
        {
            return;
        }
        if (!_shellSettings().ClosePanelOnFocusLoss)
        {
            return;
        }
        // A ComboBox drop-down or a text-box context menu lives in its own HWND
        // and deactivates this window. Hiding then would make the language
        // pickers unusable, so only react when focus really left the app.
        if (ForegroundBelongsToThisProcess())
        {
            return;
        }
        // C05/F08: auto-hide is a visibility change only — a running request
        // keeps going to its deadline and the session can be restored from
        // the tray. The window is never destroyed by focus loss.
        Hide();
    }

    /// <summary>
    /// C05: set by the host when the panel must really die (session
    /// replacement, app exit). Without it, a close request cancels the
    /// in-flight request, keeps the partial and hides instead.
    /// </summary>
    internal bool ForceClose { get; set; }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!ForceClose)
        {
            // C05: X/Alt+F4 cancel the in-flight request and keep the
            // partial; the panel hides and stays restorable from the tray.
            e.Cancel = true;
            CancelOperation();
            CancelSummary();
            Hide();
            return;
        }
        _closing = true;
        base.OnClosing(e);
    }

    private bool ForegroundBelongsToThisProcess()
    {
        var foreground = NativeMethods.GetForegroundWindow();
        return CompactWebUiHost.IsOwnOrWebViewProcessWindow(foreground, _webView);
    }

    private void TrackDropDown(ComboBox comboBox)
    {
        comboBox.DropDownOpened += (_, _) => _openDropDowns++;
        comboBox.DropDownClosed += (_, _) => _openDropDowns = Math.Max(0, _openDropDowns - 1);
    }

    /// <summary>A06: true while any ContextMenu inside this window is open —
    /// such a menu must consume Escape itself.</summary>
    private bool IsContextMenuOpen()
    {
        var queue = new Queue<System.Windows.Media.Visual>();
        queue.Enqueue(this);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(current);
            for (var i = 0; i < count; i++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(current, i);
                if (child is FrameworkElement { ContextMenu: { IsOpen: true } })
                {
                    return true;
                }
                if (child is System.Windows.Media.Visual visual)
                {
                    queue.Enqueue(visual);
                }
            }
        }
        return false;
    }

    private const int WmEnterSizeMove = 0x0231;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (PresentationSource.FromVisual(this) is HwndSource source)
        {
            source.AddHook(HwndHook);
        }
    }

    private nint HwndHook(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == WmEnterSizeMove)
        {
            _userMoved = true;
        }
        return 0;
    }

    /// <summary>
    /// E3 DPI: one re-clamp at ApplicationIdle after a WM_DPICHANGED — never a
    /// mid-transition reposition (the window's own scale is stale there), and
    /// the same single MoveToPixels writer as every other landing.
    /// </summary>
    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        if (_closing || _userMoved || _dpiRepositionPending)
        {
            return;
        }
        _dpiRepositionPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
        {
            _dpiRepositionPending = false;
            if (_closing || _userMoved || !IsVisible || _reveal.Pending || IsPrewarming)
            {
                return;
            }
            EnsureFloatingWidthHealthy();
            if (_webView is not null && _webUiPageReady)
            {
                CompactWebUiHost.PostSnapshot(_webView, new { type = "syncLayout" });
            }
            PositionNearAnchor();
        }));
    }

    private void PinToggle_Changed(object sender, RoutedEventArgs e)
    {
        var pinned = PinToggle.IsChecked == true;
        StatusText.Text = pinned ? "浮窗已固定" : "浮窗已取消固定";
        RefreshPinTooltip();
        PushWebUiSnapshot();
    }

    /// <summary>
    /// T9.25：固定按钮提示如实反映失焦策略。ClosePanelOnFocusLoss=false
    /// （默认）时失焦本就不收起，「固定」不改变行为——提示说明这一事实，
    /// 不暗示一个不存在的收起动作。不改变失焦策略语义。
    /// </summary>
    private void RefreshPinTooltip()
    {
        var pinned = PinToggle.IsChecked == true;
        var hidesOnFocusLoss = _shellSettings().ClosePanelOnFocusLoss;
        string tooltip;
        if (pinned)
        {
            tooltip = hidesOnFocusLoss ? "取消固定（失焦不隐藏）" : "取消固定（当前不会失焦收起）";
        }
        else
        {
            tooltip = hidesOnFocusLoss ? "固定浮窗（失焦不隐藏）" : "固定浮窗（当前不会失焦收起）";
        }
        PinToggle.ToolTip = tooltip;
        System.Windows.Automation.AutomationProperties.SetName(PinToggle, tooltip);
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed)
        {
            return;
        }
        // A dragged panel must stop chasing its anchor when it resizes.
        _userMoved = true;
        AllowKeyboardInteraction();
        DragMove();
    }

    private void PositionNearAnchor(double? revealHeight = null)
    {
        if (_userMoved)
        {
            return;
        }
        // Target-monitor scale from the anchor point — the window's own DPI is
        // mid-transition stale right after a WM_DPICHANGED.
        var scale = ScreenGeometry.ScaleOfMonitorAtPixel(new Point(
            _anchorPixels.Left + (_anchorPixels.Width / 2),
            _anchorPixels.Top + (_anchorPixels.Height / 2)));
        var widthDip = !_reveal.Pending && ActualWidth > 0 ? ActualWidth : Width > 0 ? Width : 460;
        var heightDip = revealHeight ?? (Height > 0 ? Height : ActualHeight > 0 ? ActualHeight : MinHeight);
        var sizePixels = new Size(widthDip * scale.X, heightDip * scale.Y);
        var workArea = ScreenGeometry.WorkAreaForAnchor(_anchorPixels);

        if (_lockedTopLeftPixels is null || revealHeight.HasValue)
        {
            var topLeft = WindowPositioner.NearAnchor(_anchorPixels, sizePixels, workArea);
            _lockedTopLeftPixels = topLeft;
            if (revealHeight.HasValue)
                ScreenGeometry.ResizeToPixels(this, new Rect(topLeft, sizePixels));
            else
                ScreenGeometry.MoveToPixels(this, topLeft);
            return;
        }

        // WIN-04: Once initial anchor position is locked, do not re-flip candidates during streaming.
        // Clamp vertically and horizontally within the work area (touching bottom shifts upward, no side flip).
        const double edge = 12;
        var currentX = _lockedTopLeftPixels.Value.X;
        var currentY = _lockedTopLeftPixels.Value.Y;
        var clampedX = Math.Clamp(currentX, workArea.Left + edge, Math.Max(workArea.Left + edge, workArea.Right - sizePixels.Width - edge));
        var clampedY = Math.Clamp(currentY, workArea.Top + edge, Math.Max(workArea.Top + edge, workArea.Bottom - sizePixels.Height - edge));
        ScreenGeometry.MoveToPixels(this, new Point(clampedX, clampedY));
    }

    private void CancelOperation()
    {
        CancelComparisonWork(collapseTabs: false);
        var operation = _operation;
        _operation = null;
        // P02: the UI-level cancel request, as close to the user's intent
        // (X / Esc / close hotkey / new request replacing this one) as the
        // panel can record it.
        _operationTrace?.Mark(Services.TracePoint.CancelRequested);
        if (operation is null)
        {
            return;
        }
        try
        {
            operation.Cancel();
            SetLanguageDirectionEnabled(true);
        }
        catch (ObjectDisposedException)
        {
            // The operation already completed and disposed its source.
        }
    }

    /// <summary>
    /// T9.21：程序化写入原文框（划词/截图/取字/会话恢复）不是用户编辑，
    /// 挂起 TextChanged 的「改原文即取消」分支，避免自我取消在途请求。
    /// </summary>
    private void WriteSourceText(string text)
    {
        _sourceWriteSuspended = true;
        try
        {
            SourceInputBox.Text = text;
        }
        finally
        {
            _sourceWriteSuspended = false;
        }
        UpdateSourcePreviewText();
    }

    private void CancelSummary()
    {
        var wasRunning = _summaryLifecycle.IsRunning;
        if (wasRunning && _summaryLifecycle.TryGetRunningSummary(
            SourceInputBox.Text, SourceLanguage, TargetLanguage, out var text))
        {
            _summaryStreamText = text;
        }
        ++_summaryViewGeneration;
        _summaryLifecycle.Cancel();
        if (wasRunning && _holdingSummary)
        {
            FinishPanelSummaryError(ReadingRequestCopy.SummaryCancelled, wasCancelled: true);
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    /// <summary>
    /// A05: the close hotkey is a user intent — it cancels the running
    /// request and hides, exactly like X/Alt+F4. Distinct from blur
    /// auto-hide, which keeps the request running but suspends automatic
    /// side effects while hidden.
    /// </summary>
    internal void CloseAsUserIntent()
    {
        CancelOperation();
        CancelSummary();
        CancelAllComparisonSummaries();
        var session = CreateSessionSnapshot();
        if (session is not null && !App.SharedSessionStore.TryStore(session, out var rejection))
        {
            // The panel is on its way out — no surface remains to show the
            // rejection, so the structured diagnostics entry is the record.
            App.LogSessionStoreRejection(rejection);
        }
        Hide();
    }

    /// <summary>
    /// N01: Captures an immutable snapshot of this window's current session for the session store.
    /// Strictly excludes image bytes per V2 & G05 rules.
    /// </summary>
    internal StoredSession? CreateSessionSnapshot()
    {
        var source = SourceInputBox?.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(source))
        {
            return null;
        }

        var origin = _sourceKind switch
        {
            "截图" or "固定区域" => SessionOrigin.ScreenshotVision,
            "取字" => SessionOrigin.ScreenshotOcr,
            _ => SessionOrigin.TranslationPanel
        };

        var resultText = !_comparisonActive && _webUiEditedTranslations.TryGetValue(0, out var editedSingle)
            ? editedSingle
            : (_translation ?? string.Empty);
        var hasResult = !string.IsNullOrWhiteSpace(resultText);
        var state = CurrentSessionState;
        if (state != TranslationSessionState.Completed)
        {
            if (_comparisonActive && SelectedComparisonTab is { } selectedTab)
            {
                var partial = GetComparisonResultForAction(selectedTab);
                if ((selectedTab.Stage is ComparisonSlotStage.Streaming or ComparisonSlotStage.Partial or ComparisonSlotStage.Cancelled) &&
                    !string.IsNullOrWhiteSpace(partial))
                {
                    resultText = partial;
                    hasResult = true;
                }
                else
                {
                    resultText = string.Empty;
                    hasResult = false;
                }
            }
            // 流式/整理中关闭时，异步取消回调还没机会把 gate 推进到
            // CancelledWithPartial：快照不能依赖它先完成。gate 是唯一权威，
            // 只要它握有真实流式文本，就必须立即按「已取消 · 不完整」保留。
            else if (_webUiEditedTranslations.ContainsKey(0))
            {
                // Preserve explicit user edit (including emptied) instead of reviving _gate.StreamedText.
            }
            else if (!string.IsNullOrWhiteSpace(_gate.StreamedText))
            {
                resultText = _gate.StreamedText;
                hasResult = true;
            }
            // 一次失败的新尝试会把「友好的失败标题」渲染进结果框（便于阅读），
            // 但那不是译文：会话库存必须只认真实的部分译文存粮，否则失败文案
            // 会在恢复/下一次快照里冒充本次尝试的翻译结果。
            else if (!_gate.HasPartialText)
            {
                resultText = string.Empty;
                hasResult = false;
            }
        }
        var isPartial = state != TranslationSessionState.Completed && hasResult;
        if (!hasResult)
        {
            resultText = string.Empty;
        }

        return StoredSession.Create(
            sessionId: _sessionId,
            origin: origin,
            sourceText: source,
            sourceLang: SourceLanguage,
            targetLang: TargetLanguage,
            engineProfileId: null,
            engineName: EngineBadge?.Text,
            state: state,
            resultText: resultText,
            explanationText: ExplanationText?.Visibility == Visibility.Visible ? ExplanationText.Text : null,
            isPartial: isPartial
        );
    }

    /// <summary>
    /// N01: Restores a session from the session store into this window.
    /// ZERO-RESEND CONTRACT: restores the existing text and actions; NEVER triggers a new request.
    /// </summary>
    internal void RestoreSession(StoredSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        _adHocComparisonSettings = null;
        _webUiEditedTranslations.Clear();
        ClearComparisonState();
        CollapseSummaryDrawer(cancelRunning: false, clearText: true);
        _sessionId = session.SessionId;
        SetFixedRegionBanner(null);
        _userEditedRecognizedSource = false;
        _isLocalOcrSession = session.Origin == SessionOrigin.ScreenshotOcr;
        OcrEnglishNoticeBar.Visibility = Visibility.Collapsed;
        SourceInputBox.MinHeight = _isLocalOcrSession ? 56 : 52;
        _sourceKind = session.Origin switch
        {
            SessionOrigin.ScreenshotVision => "截图",
            SessionOrigin.ScreenshotOcr => "取字",
            _ => "划词",
        };
        SetSourceKindLabel($"· {_sourceKind}");
        SetSourceExpanded(_isLocalOcrSession);
        RefreshSingleEngineBrandVisual();

        WriteSourceText(session.SourceText);
        _translation = session.ResultText ?? string.Empty;
        _translationSource = session.SourceText;

        _languageChangeSuspended = true;
        try
        {
            if (!string.IsNullOrEmpty(session.SourceLanguage))
            {
                SourceLangCombo.SelectedItem = LanguageCatalog.ResolveSource(session.SourceLanguage);
            }
            if (!string.IsNullOrEmpty(session.TargetLanguage))
            {
                TargetLangCombo.SelectedItem = LanguageCatalog.ResolveTarget(session.TargetLanguage);
            }
        }
        finally
        {
            _languageChangeSuspended = false;
        }

        Progress.Visibility = Visibility.Collapsed;
        if (!IsWebUiActive)
        {
            ResultSkeleton.Visibility = Visibility.Collapsed;
            StreamIndicator.Visibility = Visibility.Collapsed;
        }

        if (!string.IsNullOrEmpty(session.ResultText))
        {
            SetTranslationContent(session.ResultText, isMarkdown: true);
        }
        else
        {
            SetTranslationContent(string.Empty, isMarkdown: false);
        }

        if (!string.IsNullOrEmpty(session.ExplanationText))
        {
            ExplanationText.Text = session.ExplanationText;
            ExplanationBox.Visibility = Visibility.Visible;
        }
        else
        {
            ExplanationBox.Visibility = Visibility.Collapsed;
        }

        // Actions are decided by the session's real state, never by "there is
        // text": Completed restores the full action set, while Cancelled and
        // Failed keep only manual copy alive (and only while partial text
        // exists) — speak/star/auto-copy stay gated per G06/N04.
        if (session.State == TranslationSessionState.Completed && !session.IsPartial)
        {
            _gate.OnCompleted(_translation);
            EngineBadge.Text = string.IsNullOrEmpty(session.EngineName) ? "译文" : session.EngineName;
            SetResultTone(failed: false, partial: false);
            StatusText.Text = "已恢复最近翻译（未重发）";
            SetResultActionsEnabled(!string.IsNullOrWhiteSpace(_translation));
        }
        else if (session.State == TranslationSessionState.Failed)
        {
            // A failed session must never be relabelled「已取消」: its badge,
            // tone and wording keep saying the run did not finish.
            _gate.OnFailed(session.ExplanationText ?? "失败", _translation);
            EngineBadge.Text = "未完成";
            SetBadgeTone(failed: true);
            StatusText.Text = "已恢复失败会话（未重发）";
            SetResultActionsEnabled(false);
            ResultCopyBtn.IsEnabled = _gate.CanCopy;
        }
        else
        {
            _gate.OnCancelled(_translation);
            EngineBadge.Text = "已取消";
            SetResultTone(failed: false, partial: true);
            StatusText.Text = "已恢复未完成内容（未重发）";
            SetResultActionsEnabled(false);
            ResultCopyBtn.IsEnabled = _gate.CanCopy;
        }

        _retry = (token, ep) => TranslateTextAsync(session.SourceText, token, ep, forceRefresh: true);
        // 截图会话恢复后图片字节并不在会话存档里（隐私契约 V2/G05：快照
        // 严格不含图片）。重试因此只能是普通文字翻译：把这个事实直接写在
        // 重试按钮与状态槽上，绝不暗示会重发截图。
        if (session.Origin is SessionOrigin.ScreenshotVision or SessionOrigin.ScreenshotOcr)
        {
            var retryKey = Services.InterfaceKeys.RetryHotkey.IsValid ? $" ({Services.InterfaceKeys.RetryHotkey.DisplayName})" : string.Empty;
            RetryButton.ToolTip = $"以文本方式重译{retryKey}";
            System.Windows.Automation.AutomationProperties.SetName(RetryButton, "以文本方式重译");
            SetRouteText("截图未保存 · 重试将以文本方式重译");
        }
        else
        {
            ResetRetryButtonLabel();
        }
        UpdateReadingBudget();
        AllowKeyboardInteraction();
        PushWebUiSnapshot();
    }

    /// <summary>Restores the retry button's default wording for in-session
    /// (image-carrying or plain text) retries.</summary>
    private void ResetRetryButtonLabel()
    {
        var retryKey = Services.InterfaceKeys.RetryHotkey.IsValid ? $" ({Services.InterfaceKeys.RetryHotkey.DisplayName})" : string.Empty;
        RetryButton.ToolTip = $"重试{retryKey}";
        System.Windows.Automation.AutomationProperties.SetName(RetryButton, "重试翻译");
    }

    protected override void OnClosed(EventArgs e)
    {
        _closing = true;
        var session = CreateSessionSnapshot();
        if (session is not null && !App.SharedSessionStore.TryStore(session, out var rejection))
        {
            // The window is gone; the rejection can only be recorded.
            App.LogSessionStoreRejection(rejection);
        }
        ThemeService.ThemeChanged -= _themeChangedHandler;
        TtsService.Stop();
        CancelOperation();
        CancelSummary();
        _screenshotBitmap?.Dispose();
        _screenshotBitmap = null;
        CancelAllComparisonSummaries();
        // 面板关闭后重试不再可能发生：释放截图与重试闭包（闭包本身
        // 捕获同一份 PNG 字节数组），避免已关闭面板长期钉住数 MB 内存。
        _screenshot = null;
        _retry = null;
        DisposeWebUi();
        base.OnClosed(e);
    }

    private static partial class NativeMethods
    {
        [LibraryImport("user32.dll")]
        internal static partial nint GetForegroundWindow();

        [LibraryImport("user32.dll")]
        internal static partial uint GetWindowThreadProcessId(nint window, out uint processId);
    }
}
