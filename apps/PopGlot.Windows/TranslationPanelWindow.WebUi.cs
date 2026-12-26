using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using PopGlot.Windows.Services;

namespace PopGlot.Windows;

public partial class TranslationPanelWindow
{
    private WebView2? _webView;
    private readonly CompactWebUiHost.CompactReveal _reveal = new();
    private readonly CompactWebUiHost.ChromeCache _chrome = new();
    internal bool IsPrewarming => _reveal.Prewarming;

    internal void BeginBackgroundPrewarm()
    {
        if (_webUiEnabled && !App.SuppressStartupForTests) _reveal.Prewarm(this);
    }
    private CancellationTokenSource? _webUiCts;
    private readonly bool _webUiEnabled = CompactWebUiHost.ShouldAutoEnableByDefault();
    private bool _webUiInitializing;
    private bool _webUiReady;
    private bool _webUiPageReady;
    private bool _webUiFailed;
    private bool _webUiTornDownForIdle;
    private bool _webUiThemeDirtyWhileHidden;
    private bool _webUiSnapshotDirtyWhileHidden;
    private int _webUiRecoveryAttempts;
    private long _lastWebUiFailureTicks;
    private const int MaxWebUiRecoveryAttempts = 3;
    private const long WebUiRecoveryCooldownMs = 60_000;
    private bool _selectionReadInFlight;
    private bool _updatingSourceFromWebUi;
    private bool _singleCardCopiedFeedback;
    private int? _copiedComparisonCardIndex;
    private long _copyFeedbackGeneration;
    private System.Windows.Controls.ContextMenu? _webUiLangMenu;
    private bool _webUiPopoverOpen;
    private bool _webUiSnapshotQueued;
    private readonly Dictionary<int, string> _webUiEditedTranslations = new();
    private string? _lastSnapshotSourceSignature;
    private static readonly JsonElement EmptyWebUiObjectJson = JsonDocument.Parse("{}").RootElement.Clone();

    private void SetWebUiPopoverOpen(bool open)
    {
        if (open == _webUiPopoverOpen)
        {
            return;
        }
        _webUiPopoverOpen = open;
        if (open)
        {
            _openDropDowns++;
        }
        else
        {
            _openDropDowns = Math.Max(0, _openDropDowns - 1);
        }
    }

    internal bool TryOpenWebUiPopover(string kind)
    {
        if (!IsWebUiActive || _webView is null)
        {
            return false;
        }
        CompactWebUiHost.PostSnapshot(_webView, new { type = "openPopover", kind });
        return true;
    }

    internal bool IsWebUiActive => _webUiEnabled && _webUiReady && _webUiPageReady && WebUiHostContainer?.Visibility == Visibility.Visible;

    internal WebView2? WebViewForTest => _webView;

    private void OnWebUiLoaded()
    {
        if (_closing || _webUiFailed) return;

        if (Application.Current is App && !App.SuppressStartupForTests &&
            WebUiHostContainer is { Child: null } host)
        {
            CompactWebUiHost.ShowSurfaceStatus(host, _webUiEnabled
                ? "正在打开翻译浮窗…"
                : "此窗口需要 Microsoft Edge WebView2 Runtime。");
        }
        if (!_webUiEnabled || _selectionReadInFlight)
        {
            return;
        }
        _ = EnsureWebUiInitializedAsync();
    }

    private void OnWebUiAllowKeyboardInteraction()
    {
        if (_webView is null)
        {
            if (_webUiEnabled && IsLoaded && !_closing && !_selectionReadInFlight)
            {
                _ = EnsureWebUiInitializedAsync();
            }
            return;
        }

        _webView.Focusable = true;
        if (IsWebUiActive && IsActive)
        {
            _webView.Focus();
        }
    }

    private void OnWebUiThemeChanged()
    {
        if (!IsVisible && !IsPrewarming)
        {
            _webUiThemeDirtyWhileHidden = true;
            _chrome.Invalidate();
            return;
        }
        if (_webView is not null)
        {
            CompactWebUiHost.SyncPreferredColorScheme(_webView);
        }
        PushWebUiSnapshot();
    }

    private bool CanRetryWebUiRecovery()
    {
        if (!_webUiFailed) return false;
        var now = Environment.TickCount64;
        if (_webUiRecoveryAttempts >= MaxWebUiRecoveryAttempts)
        {
            if (now - _lastWebUiFailureTicks < WebUiRecoveryCooldownMs)
            {
                return false;
            }
            _webUiRecoveryAttempts = 0;
        }
        return true;
    }

    internal void ResetWebUiFailureForReuse()
    {
        if (_closing || !_webUiEnabled) return;
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(ResetWebUiFailureForReuse);
            return;
        }
        if (_closing || !_webUiFailed || !CanRetryWebUiRecovery()) return;
        _webUiFailed = false;
        _webUiTornDownForIdle = false;
        _chrome.Invalidate();
        if (WebUiHostContainer is { } host)
        {
            host.Child = null;
            host.Visibility = Visibility.Collapsed;
        }
    }

    internal void OnHiddenToTray()
    {
        if (_closing || !_webUiEnabled) return;
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(OnHiddenToTray);
            return;
        }
        if (_closing || IsVisible || IsPrewarming || _webView is null) return;
        CompactWebUiHost.SetMemoryUsageTargetLevel(_webView, CoreWebView2MemoryUsageTargetLevel.Low);
    }

    internal Task SuspendForIdleAsync() =>
        CompactWebUiHost.TrySuspendViewForIdleAsync(
            this,
            _webView,
            () => !_closing && _webUiEnabled && _webUiReady && _webUiPageReady && !IsPrewarming);

    internal void TeardownWebUiForDeepIdle()
    {
        if (_closing || !_webUiEnabled) return;
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(TeardownWebUiForDeepIdle);
            return;
        }
        if (_closing || IsVisible || IsPrewarming || _webUiInitializing || _webView is null) return;
        _webUiTornDownForIdle = true;
        _webUiThemeDirtyWhileHidden = false;
        _webUiSnapshotDirtyWhileHidden = false;
        _webUiSnapshotQueued = false;
        _chrome.Invalidate();
        DisposeWebUi();
    }

    private void OnWebUiVisibilityChanged(bool isVisible)
    {
        if (!_webUiEnabled || _closing)
        {
            return;
        }
        if (!isVisible)
        {
            _reveal.Cancel();
            SetWebUiPopoverOpen(false);
            if (_webUiPageReady && _webView is not null)
            {
                CompactWebUiHost.PostSnapshot(_webView, new { type = "closePopover" }, allowResume: false);
                // Clear stale translation DOM while hidden so the next hotkey summon
                // never flashes the previous translation for 1-2 frames.
                CompactWebUiHost.PostSnapshot(_webView, new { type = "resetForHide" }, allowResume: false);
                CompactWebUiHost.SetMemoryUsageTargetLevel(_webView, CoreWebView2MemoryUsageTargetLevel.Low);
            }
            return;
        }

        if (_webUiFailed && CanRetryWebUiRecovery())
        {
            ResetWebUiFailureForReuse();
        }
        if (_webUiTornDownForIdle || (_webView is null && IsLoaded && !_webUiInitializing && !_webUiFailed))
        {
            _webUiTornDownForIdle = false;
            if (Application.Current is App && !App.SuppressStartupForTests &&
                WebUiHostContainer is { Child: null } host)
            {
                CompactWebUiHost.ShowSurfaceStatus(host, "正在打开翻译浮窗…");
            }
            if (!_selectionReadInFlight)
            {
                _ = EnsureWebUiInitializedAsync();
            }
            return;
        }
        if (_webUiPageReady && _webView is not null)
        {
            CompactWebUiHost.ResumeFromIdle(_webView, makeVisible: true);
            if (_webUiThemeDirtyWhileHidden)
            {
                _webUiThemeDirtyWhileHidden = false;
                CompactWebUiHost.SyncPreferredColorScheme(_webView);
                _webUiSnapshotDirtyWhileHidden = true;
            }
            if (_webUiSnapshotDirtyWhileHidden)
            {
                _webUiSnapshotDirtyWhileHidden = false;
                PushWebUiSnapshot();
            }
        }
    }

    private void DisposeWebUi()
    {
        SetWebUiPopoverOpen(false);
        _webUiPageReady = false;
        _webUiReady = false;
        _reveal.Cancel();
        var cts = _webUiCts;
        _webUiCts = null;
        if (cts is not null)
        {
            try { cts.Cancel(); } catch (ObjectDisposedException) { }
            cts.Dispose();
        }
        if (WebUiHostContainer is not null)
        {
            WebUiHostContainer.Visibility = Visibility.Collapsed;
            WebUiHostContainer.Child = null;
        }
        var view = _webView;
        _webView = null;
        if (view is not null && !_webUiInitializing)
        {
            try { view.Dispose(); } catch { }
        }
    }

    private async Task<bool> EnsureWebUiInitializedAsync()
    {
        if (_closing || !_webUiEnabled || _webUiFailed || WebUiHostContainer is null)
        {
            return false;
        }
        if (_webUiReady)
        {
            if (_webUiPageReady)
            {
                WebUiHostContainer.Visibility = Visibility.Visible;
                ApplyWebUiFloatingDimensions();
                PushWebUiSnapshot();
            }
            return true;
        }
        if (_webUiInitializing)
        {
            return false;
        }
        if (!CompactWebUiHost.HasSurfaceAssets("floating.html"))
        {
            ShowWebUiFailure();
            return false;
        }

        _webUiInitializing = true;
        _webUiCts?.Cancel();
        _webUiCts?.Dispose();
        var cts = new CancellationTokenSource();
        var token = cts.Token;
        _webUiCts = cts;
        WebView2? createdView = null;

        try
        {
            CompactWebUiHost.EnableRoundedWindowCorners(this);
            CompactWebUiHost.AttachNonClientMoveTracking(this, () =>
            {
                _userMoved = true;
                AllowKeyboardInteraction();
            });
            createdView = CompactWebUiHost.CreateConfiguredWebView(focusable: _readyForKeyboard);
            createdView.Visibility = Visibility.Hidden;
            _webView = createdView;
            if (WebUiHostContainer.Child is Grid loading)
                loading.Children.Add(createdView);
            else
                WebUiHostContainer.Child = createdView;
            WebUiHostContainer.Visibility = Visibility.Visible;

            var ok = await CompactWebUiHost.InitializeSurfaceAsync(
                createdView,
                CompactWebUiHost.FloatingOrigin,
                OnWebUiMessage,
                onNavigationCompleted: () =>
                {
                    if (_closing || token.IsCancellationRequested) return;
                    _webUiReady = true;
                },
                onSurfaceFailed: () =>
                {
                    if (!_closing && ReferenceEquals(_webView, createdView))
                        ShowWebUiFailure();
                },
                token);

            if (!ok || _closing || token.IsCancellationRequested || !ReferenceEquals(_webView, createdView))
            {
                if (!_closing && ReferenceEquals(_webView, createdView))
                {
                    ShowWebUiFailure();
                }
                else
                {
                    try { createdView.Dispose(); } catch { }
                }
                return false;
            }
            return true;
        }
        catch
        {
            if (!_closing && ReferenceEquals(_webView, createdView))
            {
                ShowWebUiFailure();
            }
            else if (createdView is not null)
            {
                try { createdView.Dispose(); } catch { }
            }
            return false;
        }
        finally
        {
            _webUiInitializing = false;
        }
    }

    private void ShowWebUiFailure()
    {
        _reveal.FinishPrewarm();
        _webUiRecoveryAttempts++;
        _lastWebUiFailureTicks = Environment.TickCount64;
        _webUiFailed = true;
        _webUiReady = false;
        _webUiPageReady = false;
        _webUiTornDownForIdle = false;
        if (WebUiHostContainer is { } host)
            CompactWebUiHost.ShowSurfaceStatus(host, "无法打开翻译浮窗。请检查 Microsoft Edge WebView2 Runtime。");
        if (_webView is not null)
        {
            try { _webView.Dispose(); } catch { }
            _webView = null;
        }
    }

    internal const double DefaultFloatingWidthDip = 440.0;
    internal const double MinFloatingWidthDip = 380.0;
    private const double ReuseInitialHeightDip = 148.0;

    private void EnsureFloatingWidthHealthy()
    {
        if (_closing) return;
        if (IsWebUiActive)
        {
            if (MinWidth > MinFloatingWidthDip || MinWidth < MinFloatingWidthDip)
            {
                MinWidth = MinFloatingWidthDip;
            }
            if (!_userMoved && (double.IsNaN(Width) || Width < MinFloatingWidthDip || Math.Abs(Width - 460.0) < 1.0))
            {
                Width = DefaultFloatingWidthDip;
            }
            else if (double.IsNaN(Width) || Width < MinFloatingWidthDip)
            {
                Width = MinFloatingWidthDip;
            }
        }
        else if (double.IsNaN(Width) || Width < MinWidth)
        {
            Width = Math.Max(460.0, MinWidth);
        }
    }

    private void ResetWebUiFloatingGeometryForReuse()
    {
        if (_webUiEnabled && !_webUiFailed)
        {
            MinWidth = MinFloatingWidthDip;
            Width = DefaultFloatingWidthDip;
            if (MinHeight > 112) MinHeight = 112;
            Height = Math.Max(MinHeight, ReuseInitialHeightDip);
        }
        else
        {
            Width = Math.Max(460.0, MinWidth);
            Height = MinHeight;
        }
    }

    private void ApplyWebUiFloatingDimensions()
    {
        if (_closing || !IsWebUiActive) return;
        MinWidth = MinFloatingWidthDip;
        if (!_userMoved && (double.IsNaN(Width) || Width < MinFloatingWidthDip || Math.Abs(Width - 460.0) < 1.0))
        {
            Width = DefaultFloatingWidthDip;
        }
        if (MinHeight > 112) MinHeight = 112;
    }

    private double FloatingLayoutHeight(double contentHeightDip)
    {
        var workArea = ScreenGeometry.WorkAreaForAnchor(_anchorPixels);
        var scale = ScreenGeometry.ScaleOfMonitorAtPixel(new Point(_anchorPixels.Left, _anchorPixels.Top));
        var scaleY = scale.Y > 0 ? scale.Y : 1.0;
        var workAreaHeightDip = workArea.Height / scaleY;
        var maxAllowed = Math.Min(520.0, Math.Max(160.0, workAreaHeightDip - 48.0));
        return Math.Clamp(Math.Ceiling(contentHeightDip) + 2.0, 114.0, maxAllowed);
    }

    private void ApplyWebUiFloatingLayoutHeight(double contentHeightDip)
    {
        if (_closing || !IsWebUiActive || !double.IsFinite(contentHeightDip) || contentHeightDip <= 0) return;
        var targetHeight = FloatingLayoutHeight(contentHeightDip);
        if (Math.Abs(Height - targetHeight) >= 1.0)
        {
            Height = targetHeight;
        }
    }


    private void PushWebUiSnapshot()
    {
        if (_closing || !_webUiEnabled || !_webUiPageReady || _webView is null)
        {
            return;
        }
        if (_webUiSnapshotQueued)
        {
            return;
        }
        _webUiSnapshotQueued = true;
        _ = Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Render, new Action(FlushQueuedWebUiSnapshot));
    }

    private void FlushQueuedWebUiSnapshot()
    {
        if (!_webUiSnapshotQueued)
        {
            return;
        }
        _webUiSnapshotQueued = false;
        if (_closing || !_webUiEnabled || !_webUiPageReady || _webView is null)
        {
            return;
        }
        if (!IsVisible && !IsPrewarming && !_reveal.Pending)
        {
            _webUiSnapshotDirtyWhileHidden = true;
            return;
        }
        if (!CompactWebUiHost.PostSnapshot(_webView, BuildWebUiSnapshot(), allowResume: true))
        {
            _chrome.Invalidate();
        }
    }

    private void PushWebUiStreamDelta(int cardIndex, string text, string? statusText = null)
    {
        if (_closing || !_webUiEnabled || !_webUiPageReady || _webView is null)
        {
            return;
        }
        if (!IsVisible && !IsPrewarming)
        {
            _webUiSnapshotDirtyWhileHidden = true;
            return;
        }
        if (_webUiSnapshotQueued)
        {
            FlushQueuedWebUiSnapshot();
        }
        CompactWebUiHost.PostSnapshot(_webView, new
        {
            type = "streamDelta",
            index = cardIndex,
            text,
            statusText,
        }, allowResume: true);
    }

    private void PostWebUiToast(string message)
    {
        if (_closing || !_webUiEnabled || !_webUiPageReady || _webView is null || string.IsNullOrWhiteSpace(message))
        {
            return;
        }
        if (!IsVisible && !IsPrewarming)
        {
            return;
        }
        CompactWebUiHost.PostSnapshot(_webView, new { type = "toast", message }, allowResume: true);
    }

    private object BuildWebUiSnapshot()
    {
        var sourceText = SourceInputBox?.Text ?? string.Empty;
        var sourceTag = SourceLanguage;
        var targetTag = TargetLanguage;
        var isHighContrast = ThemeService.HighContrastTestOverride ?? SystemParameters.HighContrast;
        var isBusy = Progress?.Visibility == Visibility.Visible;
        var sig = $"{sourceTag}|{targetTag}|{sourceText}";
        if (!string.Equals(_lastSnapshotSourceSignature, sig, StringComparison.Ordinal))
        {
            _webUiEditedTranslations.Clear();
            _lastSnapshotSourceSignature = sig;
        }
        var glossaryHits = CompactWebUiHost.ResolveGlossaryHits(sourceText);

        var effectiveComparison = GetEffectiveComparisonSettings();
        var sendChrome = _chrome.Refresh(effectiveComparison, isHighContrast);
        var cards = _comparisonActive && _comparisonTabs.Count > 0
            ? BuildComparisonWebCards(glossaryHits)
            : [BuildSingleWebCard(glossaryHits)];

        object? fixedRegion = _isFixedRegionSession && !string.IsNullOrWhiteSpace(FixedRegionMetaText?.Text)
            ? BuildFixedRegionSnapshot()
            : null;

        object? batchBanner = _comparisonActive && ComparisonBatchBanner?.Visibility == Visibility.Visible
            ? new
            {
                message = ComparisonBatchBannerText?.Text ?? string.Empty,
                showSettings = ComparisonBatchSettingsBtn?.Visibility == Visibility.Visible,
            }
            : null;

        var statusTone = ResolveFooterStatusTone();
        var routeLabel = RouteSelectorLabel?.Text ?? "模型";
        var styleLabel = StyleSelectorLabel?.Text ?? "准确";
        var styleEnabled = StyleSelectorButton?.IsEnabled == true || _chrome.HasAiComparisonRoute;

        return new
        {
            type = "snapshot",
            revealSeq = _reveal.Sequence,
            theme = ThemeService.IsDark ? "dark" : "light",
            highContrast = isHighContrast,
            pinned = PinToggle?.IsChecked == true,
            pinTooltip = PinToggle?.ToolTip as string ?? "置顶浮窗",
            sourceKind = HeaderModeTag?.Text ?? _sourceKind,
            sourceKindDetail = SourceKindLabel?.Text ?? string.Empty,
            sourceLabel = SourceLabel?.Text ?? "原文",
            sourceLang = new
            {
                tag = sourceTag,
                shortName = CompactWebUiHost.ShortLanguageLabel(sourceTag),
                @short = CompactWebUiHost.ShortLanguageLabel(sourceTag),
                name = LanguageCatalog.DisplayName(sourceTag),
            },
            targetLang = new
            {
                tag = targetTag,
                @short = CompactWebUiHost.ShortLanguageLabel(targetTag),
                name = LanguageCatalog.DisplayName(targetTag),
            },
            sourceText,
            sourcePlaceholder = SourceInputBox?.GetValue(Ui.PlaceholderProperty) as string ?? InterfaceKeys.TranslateSourcePlaceholder,
            sourceExpanded = _sourceExpanded,
            isLocalOcr = _isLocalOcrSession,
            showOcrEnglishNotice = OcrEnglishNoticeBar?.Visibility == Visibility.Visible,
            fixedRegion,
            busy = isBusy,
            comparisonActive = _comparisonActive || (effectiveComparison?.IsComparisonActive == true),
            batchBanner,
            cards,
            translateKeyName = InterfaceKeys.TranslateKeyName,
            routeMenu = sendChrome ? CompactWebUiHost.BuildRouteMenuSnapshot(true, effectiveComparison) : null,
            styleMenu = sendChrome ? CompactWebUiHost.BuildStyleMenuSnapshot(_chrome.HasAiComparisonRoute) : null,
            languageMenu = sendChrome ? CompactWebUiHost.BuildLanguageMenuSnapshot() : null,
            footer = new
            {
                statusText = !_comparisonActive && _gate.Stage == TranslationPanelStage.Streaming && _lastStreamRenderTicks != 0
                    ? "正在生成…" : StatusText?.Text ?? string.Empty,
                statusTone,
                routeText = RouteText?.Text ?? string.Empty,
                routeTooltip = RouteText?.ToolTip as string,
                routeIdleHint = (RouteText?.Opacity ?? 1.0) < 0.9,
                styleLabel,
                styleEnabled,
                styleTooltip = StyleSelectorButton?.ToolTip as string ?? TranslationStyleMenu.SupportedToolTip,
                routeLabel,
                routeTooltip2 = RouteSelectorButton?.ToolTip as string,
                routeBusy = _switchingRoute,
            },
            speaking = TtsService.IsSpeaking,
            hotkeys = sendChrome ? CompactWebUiHost.BuildHotkeysSnapshot() : null,
        };
    }

    private object? BuildFixedRegionSnapshot()
    {
        var meta = FixedRegionMetaText?.Text ?? string.Empty;
        var parts = meta.Split(" · ", StringSplitOptions.TrimEntries);
        var name = parts.Length > 0 ? parts[0] : "固定区域";
        var width = 0;
        var height = 0;
        if (parts.Length > 1)
        {
            var dims = parts[1].Split('×');
            if (dims.Length == 2)
            {
                _ = int.TryParse(dims[0], out width);
                _ = int.TryParse(dims[1], out height);
            }
        }
        return new
        {
            name,
            width,
            height,
            clamped = parts.Length > 2,
        };
    }

    private object BuildSingleWebCard(WebUiGlossaryHit[] glossaryHits)
    {
        var brandKey = _chrome.BrandKey;
        var modelTag = _chrome.ModelTag;

        var stage = _gate.Stage switch
        {
            TranslationPanelStage.Preparing => "waiting",
            TranslationPanelStage.Streaming or TranslationPanelStage.Finalizing => "streaming",
            TranslationPanelStage.Completed => "completed",
            TranslationPanelStage.FailedWithPartial => "partial",
            TranslationPanelStage.FailedWithoutPartial => "failed",
            TranslationPanelStage.CancelledWithPartial or TranslationPanelStage.CancelledWithoutPartial => "cancelled",
            _ => "idle",
        };

        var cardStatusText = stage switch
        {
            "waiting" => StatusText?.Text ?? "翻译中…",
            "streaming" => "翻译中…",
            "completed" => _translationRoute,
            "partial" => "⚠ 内容不完整",
            "failed" => "✕ 未完成",
            "cancelled" => "⚠ 已取消",
            _ => string.Empty,
        };

        var statusTone = stage switch
        {
            "waiting" or "streaming" => "accent",
            "completed" => "ok",
            "partial" or "cancelled" => "warn",
            "failed" => "danger",
            _ => "dim",
        };

        var hasEdit = _webUiEditedTranslations.TryGetValue(0, out var singleEdited);
        var cardText = hasEdit ? singleEdited! : (_translation ?? string.Empty);
        var hasUsableText = !string.IsNullOrWhiteSpace(cardText);
        var isMarkdown = stage == "completed" && _translationIsMarkdown && !hasEdit;
        var explanationText = ExplanationBox?.Visibility == Visibility.Visible ? ExplanationText?.Text : null;
        var warningText = WarningBox?.Visibility == Visibility.Visible ? WarningText?.Text : null;
        var protectedTerms = TermsList?.Visibility == Visibility.Visible && TermsList.ItemsSource is IEnumerable<string> terms
            ? terms.ToArray()
            : Array.Empty<string>();
        var hasBaseCopy = _gate.CanCopy;
        var hasBaseActions = _gate.CanPerformResultActions;
        var hasBaseWriteBack = hasBaseActions && ReplaceInSourceWindowRequested is not null;
        var canEdit = stage is not ("idle" or "waiting" or "streaming") && (hasBaseCopy || hasEdit);

        return new
        {
            index = 0,
            selected = true,
            brandKey,
            displayName = string.IsNullOrWhiteSpace(EngineBadge?.Text) ? _chrome.RouteLabel : EngineBadge.Text,
            modelTag,
            stage,
            expanded = true,
            statusText = cardStatusText,
            statusTooltip = RouteText?.ToolTip as string,
            statusTone,
            copied = _singleCardCopiedFeedback,
            waitingHint = "正在请求翻译…",
            text = cardText,
            isMarkdown,
            canEdit,
            hasBaseCopy,
            hasBaseActions,
            hasBaseWriteBack,
            phonetic = PhoneticText?.Visibility == Visibility.Visible ? PhoneticText.Text.Trim('[', ']') : null,
            explanation = explanationText,
            warning = warningText,
            protectedTerms,
            glossaryHits,
            errorActionSettings = ErrorSettingsButton?.Visibility == Visibility.Visible,
            canCopy = ResultCopyBtn?.IsEnabled == true && hasUsableText,
            canSpeak = ResultSpeakBtn?.IsEnabled == true && hasUsableText,
            canStar = StarToggle?.IsEnabled == true && hasUsableText,
            starred = StarToggle?.IsChecked == true,
            canWriteBack = ResultWriteBackBtn?.IsEnabled == true && ReplaceInSourceWindowRequested is not null && hasUsableText,
            canRetry = true,
            canSummarize = ShowSummaryChoice?.Visibility == Visibility.Visible,
            showCompareButton = true,
            summary = new
            {
                visible = SummaryDrawer?.Visibility == Visibility.Visible,
                running = _summaryLifecycle.IsRunning,
                complete = _summaryComplete,
                text = _summaryStreamText ?? string.Empty,
                meta = SummaryDrawerMetaText?.Text ?? string.Empty,
                canCopy = SummaryCopyBtn?.IsEnabled == true,
                canSpeak = SummarySpeakBtn?.IsEnabled == true,
            },
        };
    }

    private object[] BuildComparisonWebCards(WebUiGlossaryHit[] glossaryHits)
    {
        var list = new object[_comparisonTabs.Count];
        for (var i = 0; i < _comparisonTabs.Count; i++)
        {
            var tab = _comparisonTabs[i];
            var brandKey = CompactWebUiHost.MapCompactBrandKey(ResolveBrandKeyForComparisonRoute(tab.Route));
            var modelTag = tab.Route.Profile is not null
                ? TextRouteMenu.CompactModelName(tab.Route.ShortDetail)
                : (tab.Route.ShortDetail ?? string.Empty).Trim();
            if (string.Equals(modelTag, tab.Route.DisplayName, StringComparison.OrdinalIgnoreCase))
            {
                modelTag = string.Empty;
            }

            var stage = tab.Stage switch
            {
                ComparisonSlotStage.Standby => "standby",
                ComparisonSlotStage.Waiting => "waiting",
                ComparisonSlotStage.Streaming => "streaming",
                ComparisonSlotStage.Completed => "completed",
                ComparisonSlotStage.Partial => "partial",
                ComparisonSlotStage.Failed => "failed",
                ComparisonSlotStage.Blocked => "blocked",
                ComparisonSlotStage.Cancelled => "cancelled",
                _ => "waiting",
            };

            var tone = tab.Stage switch
            {
                ComparisonSlotStage.Standby => "dim",
                ComparisonSlotStage.Waiting or ComparisonSlotStage.Streaming => "accent",
                ComparisonSlotStage.Completed => "ok",
                ComparisonSlotStage.Partial or ComparisonSlotStage.Cancelled => "warn",
                ComparisonSlotStage.Failed or ComparisonSlotStage.Blocked => "danger",
                _ => "dim",
            };

            var hasEdit = _webUiEditedTranslations.ContainsKey(tab.Index);
            var cardText = GetComparisonResultForAction(tab);
            var hasUsableText = !string.IsNullOrWhiteSpace(cardText);
            var hasBaseCopy = HasBaseCopyableComparisonText(tab);
            var hasBaseActions = IsCleanBaseComparisonDone(tab);
            var hasBaseWriteBack = hasBaseActions && ReplaceInSourceWindowRequested is not null;
            var canEdit = tab.Stage is ComparisonSlotStage.Completed or ComparisonSlotStage.Partial or ComparisonSlotStage.Cancelled &&
                (hasBaseCopy || hasEdit);
            var isMarkdown = tab.Stage == ComparisonSlotStage.Completed && !hasEdit;
            var explanation = tab.BodyExplanation.Visibility == Visibility.Visible
                ? tab.BodyExplanation.Text
                : (tab.BodyErrorRow.Visibility == Visibility.Visible ? tab.BodyErrorHint.Text : null);
            var protectedTerms = tab.BodyTermsList.Visibility == Visibility.Visible && tab.BodyTermsList.ItemsSource is IEnumerable<string> terms
                ? terms.ToArray()
                : Array.Empty<string>();

            list[i] = new
            {
                index = tab.Index,
                selected = tab.Index == _selectedComparisonIndex,
                brandKey,
                displayName = tab.Route.DisplayName,
                modelTag,
                stage,
                expanded = tab.IsExpanded,
                statusText = tab.Stage switch
                {
                    ComparisonSlotStage.Waiting => "等待中",
                    ComparisonSlotStage.Streaming => "翻译中…",
                    _ => tab.StatusLabel.Text ?? string.Empty,
                },
                statusTooltip = tab.StatusLabel.ToolTip as string,
                statusTone = tone,
                copied = tab.WasAutoCopied || _copiedComparisonCardIndex == tab.Index,
                waitingHint = tab.WaitingHintText.Text ?? "等待引擎响应…",
                text = cardText,
                isMarkdown,
                canEdit,
                hasBaseCopy,
                hasBaseActions,
                hasBaseWriteBack,
                phonetic = (string?)null,
                explanation,
                warning = (string?)null,
                protectedTerms,
                glossaryHits,
                errorActionSettings = tab.BodyOpenSettingsButton.Visibility == Visibility.Visible,
                canCopy = tab.CopyCardButton.IsEnabled && hasUsableText,
                canSpeak = tab.SpeakCardButton.IsEnabled && hasUsableText,
                canStar = false,
                starred = false,
                canWriteBack = tab.WriteBackCardButton.IsEnabled && ReplaceInSourceWindowRequested is not null && hasUsableText,
                canRetry = tab.RetrySlotButton.Visibility == Visibility.Visible,
                canSummarize = tab.SummaryCardButton.Visibility == Visibility.Visible || tab.IsSummaryExpanded,
                showCompareButton = false,
                summary = new
                {
                    visible = tab.IsSummaryExpanded,
                    running = tab.SummaryCoordinator.IsRunning,
                    complete = tab.IsSummaryComplete,
                    text = tab.SummaryStreamText ?? string.Empty,
                    meta = tab.BodySummaryMetaText.Text ?? string.Empty,
                    canCopy = tab.BodySummaryCopyButton.IsEnabled,
                    canSpeak = tab.BodySummarySpeakButton.IsEnabled,
                },
            };
        }
        return list;
    }

    private string ResolveFooterStatusTone()
    {
        if (Progress?.Visibility == Visibility.Visible)
        {
            return "pulse";
        }
        if (_comparisonActive)
        {
            var hasFailed = _comparisonTabs.Any(t => t.Stage is ComparisonSlotStage.Failed or ComparisonSlotStage.Blocked);
            var hasCompleted = _comparisonTabs.Any(t => t.Stage == ComparisonSlotStage.Completed);
            if (hasFailed && !hasCompleted) return "danger";
            if (hasFailed) return "warn";
            if (hasCompleted) return "ok";
            return "dim";
        }
        return _gate.Stage switch
        {
            TranslationPanelStage.Completed => "ok",
            TranslationPanelStage.FailedWithoutPartial or TranslationPanelStage.FailedWithPartial => "danger",
            TranslationPanelStage.CancelledWithoutPartial or TranslationPanelStage.CancelledWithPartial => "warn",
            TranslationPanelStage.Preparing or TranslationPanelStage.Streaming or TranslationPanelStage.Finalizing => "pulse",
            _ => "dim",
        };
    }

    private void OnWebUiMessage(string type, JsonElement root) =>
        _ = OnWebUiMessageSafeAsync(type, root);

    private async Task OnWebUiMessageSafeAsync(string type, JsonElement root)
    {
        try
        {
            await OnWebUiMessageCoreAsync(type, root);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _ = DiagnosticsLog.Log(ex, DiagnosticsLog.DiagnosticsStage.Translation);
        }
    }

    private async Task OnWebUiMessageCoreAsync(string type, JsonElement root)
    {
        if (_closing) return;

        switch (type)
        {
            case "ready":
                _webUiReady = true;
                _webUiPageReady = true;
                _webUiFailed = false;
                _webUiTornDownForIdle = false;
                _webUiRecoveryAttempts = 0;
                _lastWebUiFailureTicks = 0;
                if (_webView is not null) _webView.Visibility = Visibility.Visible;
                if (WebUiHostContainer?.Child is Grid loading && loading.Children[0] is TextBlock status)
                    loading.Children.Remove(status);
                if (WebUiHostContainer is not null && _webUiEnabled)
                {
                    WebUiHostContainer.Visibility = Visibility.Visible;
                }
                ApplyWebUiFloatingDimensions();
                _chrome.Invalidate();
                PushWebUiSnapshot();
                if (IsPrewarming)
                {
                    FlushQueuedWebUiSnapshot();
                    _reveal.FinishPrewarm();
                    break;
                }
                if (_readyForKeyboard && _webView is not null && IsActive)
                {
                    _webView.Focusable = true;
                    _webView.Focus();
                }
                break;

            case "revealReady":
                _reveal.Acknowledge(root);
                break;

            case "layoutHeight":
                if (!IsVisible || IsPrewarming || _reveal.Pending) break;
                if (root.TryGetProperty("height", out var hEl) && hEl.TryGetDouble(out var hVal))
                {
                    ApplyWebUiFloatingLayoutHeight(hVal);
                }
                break;

            case "editTranslation":
                if (root.TryGetProperty("text", out var edTxtEl) && edTxtEl.ValueKind == JsonValueKind.String)
                {
                    var edIdx = root.TryGetProperty("index", out var edIdxEl) && edIdxEl.TryGetInt32(out var parsedEdIdx) ? parsedEdIdx : 0;
                    var edited = edTxtEl.GetString() ?? string.Empty;
                    _webUiEditedTranslations[edIdx] = edited;
                    if (_comparisonActive)
                    {
                        if (edIdx >= 0 && edIdx < _comparisonTabs.Count)
                        {
                            var tab = _comparisonTabs[edIdx];
                            UpdateCardVisuals(tab);
                            if (edIdx == _selectedComparisonIndex)
                            {
                                SyncSelectedComparisonToolbarState();
                            }
                            StatusText.Text = string.IsNullOrWhiteSpace(edited)
                                ? $"{tab.Route.DisplayName} 译文已清空"
                                : $"已微调 {tab.Route.DisplayName} 译文";
                        }
                    }
                    else if (edIdx == 0)
                    {
                        _translation = edited;
                        SyncSingleWebEditActionState();
                        StatusText.Text = string.IsNullOrWhiteSpace(edited)
                            ? "译文已清空，可继续编辑或重试"
                            : (string.IsNullOrWhiteSpace(_translationStatus) ? "已微调译文" : _translationStatus);
                    }
                }
                break;

            case "dragWindow":
                _userMoved = true;
                AllowKeyboardInteraction();
                CompactWebUiHost.BeginDragWindow(this, root);
                break;

            case "resizeWindow":
                _userMoved = true;
                AllowKeyboardInteraction();
                CompactWebUiHost.BeginResizeWindow(this, root);
                break;

            case "togglePin":
                PinToggle.IsChecked = !(PinToggle.IsChecked == true);
                PushWebUiSnapshot();
                break;

            case "openSourceLangMenu":
                OpenWebUiLanguageMenu(isSource: true, root);
                break;

            case "openTargetLangMenu":
                OpenWebUiLanguageMenu(isSource: false, root);
                break;

            case "swapLang":
                SwapLangButton_Click(this, new RoutedEventArgs());
                PushWebUiSnapshot();
                break;

            case "openInMain":
                ExpandButton_Click(this, new RoutedEventArgs());
                break;

            case "openSettings":
                var page = root.TryGetProperty("page", out var pageEl) && pageEl.ValueKind == JsonValueKind.String
                    ? pageEl.GetString()
                    : null;
                _openSettings?.Invoke(page);
                break;

            case "closeWindow":
                Close();
                break;

            case "toggleSourceExpanded":
                SetSourceExpanded(!_sourceExpanded, focusEditor: !_sourceExpanded);
                if (_sourceExpanded && _webView is not null)
                {
                    CompactWebUiHost.PostSnapshot(_webView, new { type = "focusSource" });
                }
                break;

            case "sourceEdit":
                if (root.TryGetProperty("text", out var txtEl) && txtEl.ValueKind == JsonValueKind.String)
                {
                    var newText = txtEl.GetString() ?? string.Empty;
                    if (!string.Equals(SourceInputBox.Text, newText, StringComparison.Ordinal))
                    {
                        _updatingSourceFromWebUi = true;
                        try
                        {
                            SourceInputBox.Text = newText;
                        }
                        finally
                        {
                            _updatingSourceFromWebUi = false;
                        }
                    }
                }
                break;

            case "mergeLines":
                MergeLines_Click(this, new RoutedEventArgs());
                PushWebUiSnapshot();
                break;

            case "speakSource":
                SourceSpeak_Click(this, new RoutedEventArgs());
                break;

            case "copySource":
                if (!string.IsNullOrWhiteSpace(SourceInputBox.Text))
                {
                    var ok = await TrySetClipboardAsync(SourceInputBox.Text);
                    StatusText.Text = ok ? "已复制原文到剪贴板" : "复制失败，剪贴板被占用";
                    PostWebUiToast(StatusText.Text);
                    PushWebUiSnapshot();
                }
                break;

            case "clearSource":
                SourceClear_Click(this, new RoutedEventArgs());
                PushWebUiSnapshot();
                break;

            case "retranslate":
                await RetranslateCurrentTextAsync(forceRefresh: true);
                break;

            case "retry":
                Retry_Click(this, new RoutedEventArgs());
                break;

            case "recaptureFixedRegion":
                RecaptureFixedRegionRequested?.Invoke();
                break;

            case "reselectFixedRegion":
                ReselectFixedRegionRequested?.Invoke();
                break;

            case "dismissOcrEnglishTip":
                _ocrEnglishTipDismissed = true;
                OcrEnglishNoticeBar.Visibility = Visibility.Collapsed;
                UpdateReadingBudget();
                PushWebUiSnapshot();
                break;

            case "selectCard":
                if (_comparisonActive && TryReadCardIndex(root, out var selIdx))
                {
                    SelectComparisonCard(selIdx, syncTab: true);
                    PushWebUiSnapshot();
                }
                break;

            case "toggleCardExpanded":
                if (_comparisonActive && TryReadCardIndex(root, out var togIdx))
                {
                    OnCardHeaderClicked(togIdx);
                    PushWebUiSnapshot();
                }
                break;

            case "triggerCard":
                if (_comparisonActive && TryReadCardIndex(root, out var trigIdx))
                {
                    await TriggerOrRetryComparisonSlotAsync(trigIdx, keepFocusOnCard: false);
                }
                break;

            case "toggleCardSummary":
                if (_comparisonActive && TryReadCardIndex(root, out var sumIdx))
                {
                    await ToggleComparisonCardSummaryAsync(_comparisonTabs[sumIdx]);
                }
                else if (!_comparisonActive)
                {
                    await TriggerPanelSummaryOrCollapseAsync();
                }
                break;

            case "collapseCardSummary":
                if (_comparisonActive && TryReadCardIndex(root, out var colIdx))
                {
                    var tab = _comparisonTabs[colIdx];
                    CollapseComparisonCardSummary(tab, cancelRunning: tab.SummaryCoordinator.IsRunning);
                    PushWebUiSnapshot();
                }
                else if (!_comparisonActive)
                {
                    CollapseSummaryDrawer(cancelRunning: _summaryLifecycle.IsRunning, clearText: false);
                    PushWebUiSnapshot();
                }
                break;

            case "copyCard":
            {
                var hasEditedOverride = root.TryGetProperty("editedText", out var cpEd) && cpEd.ValueKind == JsonValueKind.String;
                var editedOverride = hasEditedOverride ? (cpEd.GetString() ?? string.Empty) : null;
                if (_comparisonActive && TryReadCardIndex(root, out var cpyIdx))
                {
                    await CopyComparisonCardFromWebAsync(_comparisonTabs[cpyIdx], hasEditedOverride, editedOverride);
                }
                else if (!_comparisonActive)
                {
                    await CopySingleCardFromWebAsync(hasEditedOverride, editedOverride);
                }
                break;
            }

            case "speakCard":
                if (_comparisonActive && TryReadCardIndex(root, out var spkIdx))
                {
                    SpeakComparisonCard(_comparisonTabs[spkIdx]);
                }
                else if (!_comparisonActive)
                {
                    if (TtsService.IsSpeaking)
                    {
                        TtsService.Stop();
                    }
                    else if (_gate.CanPerformResultActions && string.IsNullOrWhiteSpace(_translation))
                    {
                        StatusText.Text = "译文为空，无法朗读";
                        PostWebUiToast("译文为空，无法朗读");
                    }
                    else
                    {
                        ResultSpeak_Click(this, new RoutedEventArgs());
                    }
                }
                break;

            case "writeBackCard":
            {
                var hasEditedOverride = root.TryGetProperty("editedText", out var wbEd) && wbEd.ValueKind == JsonValueKind.String;
                var editedOverride = hasEditedOverride ? (wbEd.GetString() ?? string.Empty) : null;
                if (_comparisonActive && TryReadCardIndex(root, out var wbIdx))
                {
                    var tab = _comparisonTabs[wbIdx];
                    if (!IsCleanBaseComparisonDone(tab))
                    {
                        break;
                    }
                    var effectiveText = ResolveCardTextForWebAction(wbIdx, hasEditedOverride, editedOverride, GetComparisonTabText(tab));
                    if (string.IsNullOrWhiteSpace(effectiveText))
                    {
                        StatusText.Text = $"{tab.Route.DisplayName} 译文为空，无法写回原窗口";
                        PostWebUiToast("译文为空，无法写回");
                        PushWebUiSnapshot();
                    }
                    else
                    {
                        await WriteBackTranslationAsync(effectiveText, tab.Route.DisplayName);
                        PushWebUiSnapshot();
                    }
                }
                else if (!_comparisonActive)
                {
                    if (!_gate.CanPerformResultActions)
                    {
                        break;
                    }
                    var effectiveText = ResolveCardTextForWebAction(0, hasEditedOverride, editedOverride, _translation);
                    if (string.IsNullOrWhiteSpace(effectiveText))
                    {
                        StatusText.Text = "译文为空，无法写回原窗口";
                        PostWebUiToast("译文为空，无法写回");
                        PushWebUiSnapshot();
                    }
                    else
                    {
                        await WriteBackTranslationAsync(effectiveText);
                        PushWebUiSnapshot();
                    }
                }
                break;
            }

            case "copyCardSummary":
                if (_comparisonActive && TryReadCardIndex(root, out var csIdx))
                {
                    await CopyComparisonCardSummaryFromWebAsync(_comparisonTabs[csIdx]);
                }
                else if (!_comparisonActive && !string.IsNullOrWhiteSpace(_summaryStreamText))
                {
                    var clean = MarkdownPresenter.ToPlainText(_summaryStreamText, preserveListStructure: true);
                    var ok = await TrySetClipboardAsync(clean);
                    StatusText.Text = ok ? "已复制要点" : "复制失败，剪贴板被占用";
                    PostWebUiToast(StatusText.Text);
                    PushWebUiSnapshot();
                }
                break;

            case "speakCardSummary":
                if (_comparisonActive && TryReadCardIndex(root, out var ssIdx))
                {
                    var tab = _comparisonTabs[ssIdx];
                    if (tab.IsSummaryComplete && !string.IsNullOrWhiteSpace(tab.SummaryStreamText))
                    {
                        SpeakOrStop(MarkdownPresenter.ToPlainText(tab.SummaryStreamText), TargetLanguage);
                    }
                }
                else if (!_comparisonActive)
                {
                    SummarySpeak_Click(this, new RoutedEventArgs());
                }
                break;

            case "compareQuick":
                CompareQuickButton_Click(this, new RoutedEventArgs());
                break;

            case "toggleStar":
                if (!_comparisonActive && _gate.CanPerformResultActions && string.IsNullOrWhiteSpace(_translation))
                {
                    StatusText.Text = "译文为空，无法收藏";
                    PostWebUiToast("译文为空，无法收藏");
                    PushWebUiSnapshot();
                    break;
                }
                StarToggle_Click(this, new RoutedEventArgs());
                break;

            case "copyTerm":
                if (root.TryGetProperty("term", out var termEl) && termEl.ValueKind == JsonValueKind.String)
                {
                    var term = termEl.GetString();
                    if (!string.IsNullOrWhiteSpace(term))
                    {
                        var ok = await TrySetClipboardAsync(term);
                        StatusText.Text = ok ? $"已复制术语：{term}" : "复制失败，剪贴板被占用";
                        PostWebUiToast(StatusText.Text);
                        PushWebUiSnapshot();
                    }
                }
                break;

            case "popoverState":
            {
                var isOpen = root.TryGetProperty("open", out var openEl) && openEl.ValueKind == JsonValueKind.True;
                SetWebUiPopoverOpen(isOpen);
                break;
            }

            case "selectRoute":
            {
                var kind = root.TryGetProperty("kind", out var kEl) && kEl.ValueKind == JsonValueKind.String ? kEl.GetString() : null;
                var id = root.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String ? idEl.GetString() : null;
                if (string.IsNullOrWhiteSpace(kind) || string.IsNullOrWhiteSpace(id)) break;
                if (string.Equals(kind, "Profile", StringComparison.OrdinalIgnoreCase))
                {
                    await SwitchProfileRouteAsync(id);
                }
                else if (string.Equals(kind, "CustomApi", StringComparison.OrdinalIgnoreCase))
                {
                    await SwitchCustomApiRouteAsync(id);
                }
                else if (string.Equals(kind, "FreeProvider", StringComparison.OrdinalIgnoreCase) &&
                         Enum.TryParse<FreeEngineProvider>(id, ignoreCase: true, out var freeProvider))
                {
                    await SwitchPublicRouteAsync(freeProvider);
                }
                break;
            }

            case "toggleComparison":
                ToggleComparisonModeFromMenu();
                break;

            case "selectStyle":
            {
                var templateId = root.TryGetProperty("templateId", out var tidEl) && tidEl.ValueKind == JsonValueKind.String
                    ? tidEl.GetString()
                    : null;
                if (string.IsNullOrWhiteSpace(templateId)) break;
                try
                {
                    var templates = CoreBridge.ListPromptTemplates();
                    var chosen = templates.FirstOrDefault(t =>
                        t.Enabled && string.Equals(t.Id, templateId, StringComparison.Ordinal));
                    if (chosen is not null)
                    {
                        await ChooseStyleAsync(chosen);
                    }
                }
                catch (Exception ex)
                {
                    StatusText.Text = $"切换风格失败：{ex.Message}";
                    PostWebUiToast(StatusText.Text);
                    PushWebUiSnapshot();
                }
                break;
            }

            case "setSourceLang":
                if (root.TryGetProperty("tag", out var srcTagEl) && srcTagEl.ValueKind == JsonValueKind.String)
                {
                    SourceLangCombo.SelectedItem = LanguageCatalog.ResolveSource(srcTagEl.GetString());
                    PushWebUiSnapshot();
                }
                break;

            case "setTargetLang":
                if (root.TryGetProperty("tag", out var tgtTagEl) && tgtTagEl.ValueKind == JsonValueKind.String)
                {
                    TargetLangCombo.SelectedItem = LanguageCatalog.ResolveTarget(tgtTagEl.GetString());
                    PushWebUiSnapshot();
                }
                break;

            case "openStyleMenu":
                OpenWebUiStyleMenu(root);
                break;

            case "openRouteMenu":
                OpenWebUiRouteMenu(root);
                break;

            case "escape":
                HandleWebUiEscape();
                break;

            case "hotkey":
                if (root.TryGetProperty("action", out var actEl) && actEl.ValueKind == JsonValueKind.String)
                {
                    await HandleWebUiHotkeyAsync(actEl.GetString()!, root);
                }
                break;
        }
    }

    private bool TryReadCardIndex(JsonElement root, out int index)
    {
        index = -1;
        return root.TryGetProperty("index", out var el) &&
               el.ValueKind == JsonValueKind.Number &&
               el.TryGetInt32(out index) &&
               index >= 0 &&
               index < _comparisonTabs.Count;
    }

    private async Task TriggerPanelSummaryOrCollapseAsync()
    {
        if (_summaryDrawerExpanded && _holdingSummary)
        {
            CollapseSummaryDrawer(cancelRunning: true, clearText: false);
            PushWebUiSnapshot();
            return;
        }
        await TriggerPanelSummaryAsync();
    }

    private void SyncSingleWebEditActionState()
    {
        if (_comparisonActive)
        {
            return;
        }
        var hasUsableText = !string.IsNullOrWhiteSpace(_translation);
        ResultCopyBtn.IsEnabled = _gate.CanCopy && hasUsableText;
        ResultSpeakBtn.IsEnabled = _gate.CanPerformResultActions && hasUsableText;
        StarToggle.IsEnabled = _gate.CanPerformResultActions && hasUsableText;
        ResultWriteBackBtn.IsEnabled = _gate.CanPerformResultActions && hasUsableText;
    }

    private string ResolveCardTextForWebAction(
        int cardIndex,
        bool hasEditedOverride,
        string? editedOverride,
        string originalText)
    {
        if (hasEditedOverride)
        {
            var edited = editedOverride ?? string.Empty;
            _webUiEditedTranslations[cardIndex] = edited;
            if (!_comparisonActive && cardIndex == 0)
            {
                _translation = edited;
                SyncSingleWebEditActionState();
            }
            return edited;
        }
        if (_webUiEditedTranslations.TryGetValue(cardIndex, out var stored))
        {
            return stored;
        }
        return originalText;
    }

    private async Task CopySingleCardFromWebAsync(bool hasEditedOverride = false, string? editedOverride = null)
    {
        if (!_gate.CanCopy)
        {
            return;
        }
        var text = ResolveCardTextForWebAction(0, hasEditedOverride, editedOverride, _translation);
        if (string.IsNullOrWhiteSpace(text))
        {
            StatusText.Text = "译文为空，没有可复制的内容";
            PostWebUiToast("译文为空，无法复制");
            PushWebUiSnapshot();
            return;
        }
        if (!ResultCopyBtn.IsEnabled || !CanCopyCurrentResult)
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
            PostWebUiToast("已复制译文");
            var gen = ++_copyFeedbackGeneration;
            _copiedComparisonCardIndex = null;
            _singleCardCopiedFeedback = true;
            PushWebUiSnapshot();
            await Task.Delay(1400);
            if (!_closing && gen == _copyFeedbackGeneration)
            {
                _singleCardCopiedFeedback = false;
                PushWebUiSnapshot();
            }
        }
        else
        {
            StatusText.Text = "复制失败，剪贴板被占用";
            PostWebUiToast(StatusText.Text);
            PushWebUiSnapshot();
        }
    }

    private async Task CopyComparisonCardFromWebAsync(
        ComparisonTabState tab,
        bool hasEditedOverride = false,
        string? editedOverride = null)
    {
        if (!HasBaseCopyableComparisonText(tab))
        {
            return;
        }
        var text = ResolveCardTextForWebAction(tab.Index, hasEditedOverride, editedOverride, GetComparisonTabText(tab));
        if (string.IsNullOrWhiteSpace(text))
        {
            StatusText.Text = $"{tab.Route.DisplayName} 译文为空，没有可复制的内容";
            PostWebUiToast("译文为空，无法复制");
            PushWebUiSnapshot();
            return;
        }
        if (!HasCopyableComparisonText(tab))
        {
            return;
        }
        var clean = MarkdownPresenter.ToPlainText(text, preserveListStructure: true);
        if (await TrySetClipboardAsync(clean))
        {
            StatusText.Text = $"已复制 {tab.Route.DisplayName} 译文";
            PostWebUiToast(StatusText.Text);
            var gen = ++_copyFeedbackGeneration;
            _singleCardCopiedFeedback = false;
            _copiedComparisonCardIndex = tab.Index;
            PushWebUiSnapshot();
            await Task.Delay(1400);
            if (!_closing && gen == _copyFeedbackGeneration)
            {
                _copiedComparisonCardIndex = null;
                PushWebUiSnapshot();
            }
        }
        else
        {
            StatusText.Text = "复制失败，剪贴板被占用";
            PostWebUiToast(StatusText.Text);
            PushWebUiSnapshot();
        }
    }

    private async Task CopyComparisonCardSummaryFromWebAsync(ComparisonTabState tab)
    {
        if (string.IsNullOrWhiteSpace(tab.SummaryStreamText))
        {
            return;
        }
        var clean = MarkdownPresenter.ToPlainText(tab.SummaryStreamText, preserveListStructure: true);
        var ok = await TrySetClipboardAsync(clean);
        StatusText.Text = ok
            ? (!tab.IsSummaryComplete && !tab.SummaryCoordinator.IsRunning ? "内容不完整 · 已复制要点" : $"已复制 {tab.Route.DisplayName} 要点")
            : "复制失败，剪贴板被占用";
        PostWebUiToast(StatusText.Text);
        PushWebUiSnapshot();
    }

    private void OpenWebUiLanguageMenu(bool isSource, JsonElement root)
    {
        if (WebUiHostContainer is null) return;
        var options = isSource ? LanguageCatalog.Sources : LanguageCatalog.Targets;
        var current = isSource ? SourceLanguage : TargetLanguage;
        var menu = CompactWebUiHost.BuildLanguageContextMenu(options, current, option =>
        {
            if (isSource)
            {
                SourceLangCombo.SelectedItem = option;
            }
            else
            {
                TargetLangCombo.SelectedItem = option;
            }
        });
        _webUiLangMenu = menu;
        _openDropDowns++;
        menu.Closed += (_, _) =>
        {
            _openDropDowns = Math.Max(0, _openDropDowns - 1);
            if (ReferenceEquals(_webUiLangMenu, menu)) _webUiLangMenu = null;
        };
        CompactWebUiHost.ShowContextMenuAtWebRect(this, WebUiHostContainer, menu, root);
    }

    private void OpenWebUiRouteMenu(JsonElement root)
    {
        if (WebUiHostContainer is null || !RouteSelectorButton.IsEnabled) return;
        if (root.ValueKind != JsonValueKind.Object) root = EmptyWebUiObjectJson;
        if (_routeMenu is { IsOpen: true })
        {
            _routeMenu.IsOpen = false;
            return;
        }
        try
        {
            var menu = BuildTextRouteMenu();
            _routeMenu = menu;
            _openDropDowns++;
            menu.Closed += (_, _) =>
            {
                _openDropDowns = Math.Max(0, _openDropDowns - 1);
                if (ReferenceEquals(_routeMenu, menu)) _routeMenu = null;
            };
            CompactWebUiHost.ShowContextMenuAtWebRect(this, WebUiHostContainer, menu, root);
        }
        catch
        {
            _routeMenu = null;
            StatusText.Text = "无法读取引擎配置，请在设置中检查。";
            PushWebUiSnapshot();
        }
    }

    private void OpenWebUiStyleMenu(JsonElement root)
    {
        if (WebUiHostContainer is null || !StyleSelectorButton.IsEnabled) return;
        if (root.ValueKind != JsonValueKind.Object) root = EmptyWebUiObjectJson;
        RefreshStyleSelector();
        var menu = TranslationStyleMenu.Build(
            styleChosen: template => _ = ChooseStyleAsync(template),
            reportStatus: message =>
            {
                StatusText.Text = message;
                PushWebUiSnapshot();
            },
            managePrompts: () => _openSettings?.Invoke("Prompt"));
        if (menu is null) return;
        _styleMenu = menu;
        _openDropDowns++;
        menu.Closed += (_, _) =>
        {
            _openDropDowns = Math.Max(0, _openDropDowns - 1);
            if (ReferenceEquals(_styleMenu, menu)) _styleMenu = null;
        };
        CompactWebUiHost.ShowContextMenuAtWebRect(this, WebUiHostContainer, menu, root);
    }

    private void HandleWebUiEscape()
    {
        if (_webUiLangMenu is { IsOpen: true }) { _webUiLangMenu.IsOpen = false; return; }
        if (_routeMenu is { IsOpen: true }) { _routeMenu.IsOpen = false; return; }
        if (_styleMenu is { IsOpen: true }) { _styleMenu.IsOpen = false; return; }
        if (_comparisonActive && CancelRunningComparisonSummaries()) return;
        if (_holdingSummary)
        {
            if (_summaryLifecycle.IsRunning) { CancelSummary(); return; }
            if (_operation is { IsCancellationRequested: false }) { CancelOperation(); return; }
        }
        else
        {
            if (_operation is { IsCancellationRequested: false }) { CancelOperation(); return; }
            if (_summaryLifecycle.IsRunning) { CancelSummary(); return; }
        }
        Hide();
    }

    private async Task HandleWebUiHotkeyAsync(string action, JsonElement root = default)
    {
        switch (action)
        {
            case "translate":
                if (root.ValueKind == JsonValueKind.Object &&
                    root.TryGetProperty("text", out var trTxtEl) &&
                    trTxtEl.ValueKind == JsonValueKind.String)
                {
                    var latestText = trTxtEl.GetString() ?? string.Empty;
                    if (!string.Equals(SourceInputBox.Text, latestText, StringComparison.Ordinal))
                    {
                        _updatingSourceFromWebUi = true;
                        try
                        {
                            SourceInputBox.Text = latestText;
                        }
                        finally
                        {
                            _updatingSourceFromWebUi = false;
                        }
                    }
                }
                await TranslateSourceInputAsync();
                break;
            case "retry":
                Retry_Click(this, new RoutedEventArgs());
                break;
            case "star":
                if (!_comparisonActive && _gate.CanPerformResultActions && string.IsNullOrWhiteSpace(_translation))
                {
                    StatusText.Text = "译文为空，无法收藏";
                    PostWebUiToast("译文为空，无法收藏");
                    break;
                }
                StarToggle_Click(this, new RoutedEventArgs());
                break;
            case "swap":
                if (SwapLangButton.IsEnabled)
                {
                    SwapLangButton_Click(this, new RoutedEventArgs());
                }
                break;
            case "copyResult":
                if (_comparisonActive)
                {
                    if (SelectedComparisonTab is { } selected)
                    {
                        await CopyComparisonCardFromWebAsync(selected);
                    }
                }
                else
                {
                    await CopySingleCardFromWebAsync();
                }
                break;
            case "speak":
                if (_comparisonActive && SelectedComparisonTab is { } tab)
                {
                    SpeakComparisonCard(tab);
                }
                else if (TtsService.IsSpeaking)
                {
                    TtsService.Stop();
                }
                else if (ResultSpeakBtn.IsEnabled)
                {
                    ResultSpeak_Click(this, new RoutedEventArgs());
                }
                else if (_gate.CanPerformResultActions && string.IsNullOrWhiteSpace(_translation))
                {
                    StatusText.Text = "译文为空，无法朗读";
                    PostWebUiToast("译文为空，无法朗读");
                }
                break;
            case "model":
                if (!TryOpenWebUiPopover("route"))
                {
                    OpenWebUiRouteMenu(root);
                }
                break;
            case "style":
                if (!TryOpenWebUiPopover("style"))
                {
                    OpenWebUiStyleMenu(root);
                }
                break;
            case "settings":
                _openSettings?.Invoke(null);
                break;
            case "workbench":
                if (Application.Current is App wbApp) wbApp.NavigateFromShortcut(InterfaceAction.Workbench);
                break;
            case "library":
                if (Application.Current is App libApp) libApp.NavigateFromShortcut(InterfaceAction.Library);
                break;
            case "engines":
                if (Application.Current is App engApp) engApp.NavigateFromShortcut(InterfaceAction.Engines);
                break;
            case "theme":
                if (Application.Current is App themeApp) themeApp.NavigateFromShortcut(InterfaceAction.Theme);
                break;
        }
    }
}
