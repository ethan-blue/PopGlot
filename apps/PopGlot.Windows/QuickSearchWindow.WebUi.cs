using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using PopGlot.Windows.Services;

namespace PopGlot.Windows;

public partial class QuickSearchWindow
{
    private const double WebUiCompactWidth = 468.0;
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
    private bool _suppressWebUiHeightAdjust;
    private bool _webUiStreamLayerActive;
    private bool _webUiSnapshotQueued;
    private double _lastWebUiCompactContentHeight;
    private long _cachedRecentWordsRevision = -1;
    private string[] _cachedRecentWords = [];
    private System.Windows.Controls.ContextMenu? _webUiLangMenu;
    private System.Windows.Controls.ContextMenu? _webUiStyleMenu;
    private bool _webUiPopoverOpen;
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
        if (_isClosed || _webUiFailed) return;

        if (Application.Current is App && !App.SuppressStartupForTests &&
            WebUiHostContainer is { Child: null } host)
        {
            CompactWebUiHost.ShowSurfaceStatus(host, _webUiEnabled
                ? "正在打开极速查词…"
                : "此窗口需要 Microsoft Edge WebView2 Runtime。");
        }
        if (!_webUiEnabled)
        {
            return;
        }
        _ = EnsureWebUiInitializedAsync();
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

    private void OnWebUiFocusRequested()
    {
        if (!IsWebUiActive || _webView is null || !IsVisible || IsPrewarming || _reveal.Pending)
        {
            return;
        }
        _webView.Focusable = true;
        _webView.Focus();
        CompactWebUiHost.PostSnapshot(_webView, new { type = "focusInput", selectAll = true }, allowResume: true);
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
        if (_isClosed || !_webUiEnabled) return;
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(ResetWebUiFailureForReuse);
            return;
        }
        if (_isClosed || !_webUiFailed || !CanRetryWebUiRecovery()) return;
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
        if (_isClosed || !_webUiEnabled) return;
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(OnHiddenToTray);
            return;
        }
        if (_isClosed || IsVisible || IsPrewarming || _webView is null) return;
        if (_webUiPageReady)
        {
            CompactWebUiHost.PostSnapshot(_webView, new { type = "closePopover" }, allowResume: false);
            CompactWebUiHost.PostSnapshot(_webView, new { type = "resetForHide" }, allowResume: false);
        }
        CompactWebUiHost.SetMemoryUsageTargetLevel(_webView, CoreWebView2MemoryUsageTargetLevel.Low);
    }

    internal Task SuspendForIdleAsync() =>
        CompactWebUiHost.TrySuspendViewForIdleAsync(
            this,
            _webView,
            () => !_isClosed && _webUiEnabled && _webUiReady && _webUiPageReady && !IsPrewarming);

    internal void TeardownWebUiForDeepIdle()
    {
        if (_isClosed || !_webUiEnabled) return;
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(TeardownWebUiForDeepIdle);
            return;
        }
        if (_isClosed || IsVisible || IsPrewarming || _webUiInitializing || _webView is null) return;
        _webUiTornDownForIdle = true;
        _webUiThemeDirtyWhileHidden = false;
        _webUiSnapshotDirtyWhileHidden = false;
        _webUiSnapshotQueued = false;
        _webUiStreamLayerActive = false;
        _chrome.Invalidate();
        DisposeWebUi();
    }

    private void OnWebUiVisibilityChanged(bool isVisible)
    {
        if (!_webUiEnabled || _isClosed)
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
                CompactWebUiHost.ShowSurfaceStatus(host, "正在打开极速查词…");
            }
            _ = EnsureWebUiInitializedAsync();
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
        if (_isClosed || !_webUiEnabled || _webUiFailed || WebUiHostContainer is null)
        {
            return false;
        }
        if (_webUiReady)
        {
            if (_webUiPageReady)
            {
                WebUiHostContainer.Visibility = Visibility.Visible;
                if (_windowMode == QuickSearchWindowMode.Compact)
                {
                    SetCompactWindowWidth(WebUiCompactWidth);
                }
                PushWebUiSnapshot();
            }
            return true;
        }
        if (_webUiInitializing)
        {
            return false;
        }
        if (!CompactWebUiHost.HasSurfaceAssets("quicksearch.html"))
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
            CompactWebUiHost.AttachNonClientMoveTracking(
                this,
                onUserMoveStarted: () => _userMoved = true,
                onCaptionDoubleClick: () =>
                {
                    if (!_isClosed && IsWebUiActive)
                    {
                        ToggleWindowMode();
                        if (_windowMode == QuickSearchWindowMode.Compact && _lastWebUiCompactContentHeight > 0)
                        {
                            ApplyWebUiCompactLayoutHeight(_lastWebUiCompactContentHeight);
                        }
                        PushWebUiSnapshot();
                    }
                });
            createdView = CompactWebUiHost.CreateConfiguredWebView(focusable: true);
            createdView.Visibility = Visibility.Hidden;
            _webView = createdView;
            if (WebUiHostContainer.Child is Grid loading)
                loading.Children.Add(createdView);
            else
                WebUiHostContainer.Child = createdView;
            WebUiHostContainer.Visibility = Visibility.Visible;

            var ok = await CompactWebUiHost.InitializeSurfaceAsync(
                createdView,
                CompactWebUiHost.QuickSearchOrigin,
                OnWebUiMessage,
                onNavigationCompleted: () =>
                {
                    if (_isClosed || token.IsCancellationRequested) return;
                    _webUiReady = true;
                },
                onSurfaceFailed: () =>
                {
                    if (!_isClosed && ReferenceEquals(_webView, createdView))
                        ShowWebUiFailure();
                },
                token);

            if (!ok || _isClosed || token.IsCancellationRequested || !ReferenceEquals(_webView, createdView))
            {
                if (!_isClosed && ReferenceEquals(_webView, createdView))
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
            if (!_isClosed && ReferenceEquals(_webView, createdView))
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
        _webUiStreamLayerActive = false;
        if (WebUiHostContainer is { } host)
            CompactWebUiHost.ShowSurfaceStatus(host, "无法打开极速查词。请检查 Microsoft Edge WebView2 Runtime。");
        if (_webView is not null)
        {
            try { _webView.Dispose(); } catch { }
            _webView = null;
        }
        if (_windowMode == QuickSearchWindowMode.Compact)
        {
            SetCompactWindowWidth(CompactWindowWidth);
        }
    }


    private void PushWebUiSnapshot()
    {
        if (_isClosed || !_webUiEnabled || !_webUiPageReady || _webView is null)
        {
            return;
        }
        _webUiStreamLayerActive = _state.IsResultVisible &&
                                  !_state.IsDimmingPreviousResult &&
                                  _state.IsStreamLayerVisible &&
                                  _state.Stage == QuickSearchUiStage.Streaming;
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
        if (_isClosed || !_webUiEnabled || !_webUiPageReady || _webView is null)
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

    private void PushWebUiStreamDelta(string text)
    {
        if (_isClosed || !_webUiEnabled || !_webUiPageReady || _webView is null)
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
            text,
        }, allowResume: true);
    }

    private void PostWebUiToast(string message)
    {
        if (_isClosed || !_webUiEnabled || !_webUiPageReady || _webView is null || string.IsNullOrWhiteSpace(message))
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
        var core = TryGetCoreSettingsSafely();
        var sourceTag = _sessionSourceLanguage ?? core?.SourceLanguage ?? LanguageCatalog.Auto;
        var targetTag = _sessionTargetLanguage ?? core?.TargetLanguage ?? "zh-CN";
        var isHighContrast = ThemeService.HighContrastTestOverride ?? SystemParameters.HighContrast;
        var queryText = SearchBox?.Text ?? string.Empty;
        var trimmedQuery = queryText.Trim();

        object? structuredDict = null;
        string finalText = _state.FinalRenderedText ?? string.Empty;
        string? resultTitle = null;

        if (_state.IsRichBoxVisible && !_richRenderFailed && !string.IsNullOrWhiteSpace(finalText) &&
            TryParseNativeDictionaryEntry(_state.CurrentQuery, finalText, _state.Phonetic, out var dictEntry, preserveInlineMarkdown: true))
        {
            resultTitle = _state.CurrentQuery;
            structuredDict = new
            {
                phoneticLine = dictEntry.PhoneticLine,
                senses = dictEntry.Senses.Select(s => new { pos = s.Pos, meaning = s.Meaning }).ToArray(),
                formsLine = dictEntry.FormsLine,
                examples = dictEntry.Examples.Select(ex => new { source = ex.Source, target = ex.Target }).ToArray(),
            };
        }
        else if (_state.IsResultVisible && !string.IsNullOrWhiteSpace(_state.ResultQuery))
        {
            resultTitle = _state.ResultQuery;
        }

        string? dictBadge = DictionaryModeBadge?.Visibility == Visibility.Visible
            ? DictionaryModeBadgeText?.Text
            : null;
        string? dictBadgeTooltip = DictionaryModeBadge?.Visibility == Visibility.Visible
            ? DictionaryModeBadge.ToolTip as string
            : null;

        object? errorObj = ErrorCard?.Visibility == Visibility.Visible
            ? new
            {
                title = ErrorTitle?.Text ?? "需要处理",
                detail = ErrorDetail?.Text ?? string.Empty,
            }
            : null;

        var word = trimmedQuery;
        var isStarred = false;
        if (!string.IsNullOrWhiteSpace(word) && HasCurrentResultIdentity)
        {
            try
            {
                isStarred = _vocabulary.IsStarred(word, sourceTag, targetTag);
            }
            catch
            {
                isStarred = false;
            }
        }

        string[] recentWords = [];
        if (!_state.IsResultVisible)
        {
            try
            {
                var rev = _history.Revision;
                if (rev != _cachedRecentWordsRevision)
                {
                    _cachedRecentWords = _history.GetRecent(24)
                        .Select(h => h.Source?.Trim())
                        .Where(s => !string.IsNullOrWhiteSpace(s) && s!.Length <= 28 && !s.Contains('\n'))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .Take(6)
                        .Cast<string>()
                        .ToArray();
                    _cachedRecentWordsRevision = rev;
                }
                recentWords = _cachedRecentWords;
            }
            catch
            {
                recentWords = [];
            }
        }

        var statusTone = _state.PendingNotice is not null && _state.IsPendingNoticeError
            ? "danger"
            : _state.IsIncompleteBadgeVisible
                ? (_state.IsPartialWarningTone ? "warn" : "danger")
                : _state.Stage switch
                {
                    QuickSearchUiStage.Failed => "danger",
                    QuickSearchUiStage.Cancelled or QuickSearchUiStage.Partial => "warn",
                    QuickSearchUiStage.Streaming or QuickSearchUiStage.Finalizing => "pulse",
                    QuickSearchUiStage.Completed => "ok",
                    _ => "dim",
                };

        var sendChrome = _chrome.Refresh(null, isHighContrast);

        return new
        {
            type = "snapshot",
            revealSeq = _reveal.Sequence,
            theme = ThemeService.IsDark ? "dark" : "light",
            highContrast = isHighContrast,
            mode = _windowMode == QuickSearchWindowMode.Expanded ? "expanded" : "compact",
            pinned = PinToggle?.IsChecked == true,
            engineBrandKey = _chrome.BrandKey,
            engineLabel = RouteSelectorLabel?.Text ?? "选择模型",
            engineTooltip = RouteSelectorButton?.ToolTip as string,
            routeBusy = _switchingRoute,
            routeMenu = sendChrome ? CompactWebUiHost.BuildRouteMenuSnapshot(false) : null,
            styleMenu = sendChrome ? CompactWebUiHost.BuildStyleMenuSnapshot(_chrome.HasAiComparisonRoute) : null,
            languageMenu = sendChrome ? CompactWebUiHost.BuildLanguageMenuSnapshot() : null,
            query = queryText,
            sourceLang = new
            {
                tag = sourceTag,
                @short = CompactWebUiHost.ShortLanguageLabel(sourceTag),
                name = LanguageCatalog.DisplayName(sourceTag),
            },
            targetLang = new
            {
                tag = targetTag,
                @short = CompactWebUiHost.ShortLanguageLabel(targetTag),
                name = LanguageCatalog.DisplayName(targetTag),
            },
            langBadgeText = CompactLangPillText?.Text ?? $"{CompactWebUiHost.ShortLanguageLabel(sourceTag)} → {CompactWebUiHost.ShortLanguageLabel(targetTag)}",
            styleLabel = StyleSelectorLabel?.Text ?? "准确",
            styleEnabled = StyleSelectorButton?.IsEnabled ?? true,
            styleTooltip = StyleSelectorButton?.ToolTip as string ?? TranslationStyleMenu.SupportedToolTip,
            stage = _state.Stage.ToString().ToLowerInvariant(),
            isProgressVisible = _state.IsProgressVisible,
            isResultVisible = _state.IsResultVisible,
            isDimmingPreviousResult = _state.IsDimmingPreviousResult,
            isStreamLayerVisible = _state.IsStreamLayerVisible || (_state.IsRichBoxVisible && _richRenderFailed),
            isStreamIndicatorVisible = _state.IsStreamIndicatorVisible,
            isIncompleteBadgeVisible = _state.IsIncompleteBadgeVisible,
            incompleteBadgeText = _state.IncompleteBadgeText,
            incompleteTone = _state.IsPartialWarningTone ? "warn" : "danger",
            resultTitle,
            dictionaryBadge = dictBadge,
            dictionaryBadgeTooltip = dictBadgeTooltip,
            phonetic = _state.Phonetic,
            streamText = _state.IsRichBoxVisible && _richRenderFailed ? finalText : (_state.AccumulatedText ?? string.Empty),
            finalText,
            structuredDict,
            explanation = _state.Explanation,
            explanationExpanded = _windowMode == QuickSearchWindowMode.Expanded || _isCompactExplanationExpanded,
            error = errorObj,
            canCopy = _state.CanCopy && HasCurrentResultIdentity,
            canSpeak = _state.CanSpeak && HasCurrentResultIdentity,
            canStar = _state.CanStar && HasCurrentResultIdentity,
            starred = isStarred,
            speaking = TtsService.IsSpeaking,
            recentWords,
            glossaryHits = CompactWebUiHost.ResolveGlossaryHits(_state.CurrentQuery),
            footer = new
            {
                statusText = _state.Stage == QuickSearchUiStage.Streaming
                    ? _state.PendingNotice ?? _pendingStyleNotice ?? _state.StatusText
                    : FooterStatus?.Text ?? _state.StatusText,
                statusTone,
                showEnableAiLivePrompt = EnableAiLiveButton?.Visibility == Visibility.Visible,
                latencyText = RouteLatencyBadge?.Visibility == Visibility.Visible ? RouteLatencyText?.Text : null,
                latencyTooltip = RouteLatencyBadge?.ToolTip as string,
            },
            hotkeys = sendChrome ? CompactWebUiHost.BuildHotkeysSnapshot() : null,
        };
    }

    private double CompactLayoutHeight(double contentHeightDip)
    {
        _lastWebUiCompactContentHeight = contentHeightDip;
        var cursor = ScreenGeometry.CursorPixels();
        var workArea = ScreenGeometry.WorkAreaForPixel(cursor);
        var scale = ScreenGeometry.ScaleOfMonitorAtPixel(cursor);
        var scaleY = scale.Y > 0 ? scale.Y : 1.0;
        var workAreaHeightDip = workArea.Height / scaleY;
        var maxAllowed = Math.Min(CompactWindowMaxHeight, Math.Max(110, workAreaHeightDip - 40));
        return Math.Clamp(Math.Ceiling(contentHeightDip) + 2.0, 82.0, maxAllowed);
    }

    private void ApplyWebUiCompactLayoutHeight(double contentHeightDip)
    {
        if (_isClosed || !IsWebUiActive || _windowMode != QuickSearchWindowMode.Compact ||
            IsInDpiTransition || !double.IsFinite(contentHeightDip) || contentHeightDip <= 0) return;
        var targetHeight = CompactLayoutHeight(contentHeightDip);
        if (SizeToContent == SizeToContent.Manual && Math.Abs(Height - targetHeight) < 1.0)
        {
            return;
        }
        _suppressWebUiHeightAdjust = true;
        try
        {
            if (SizeToContent == SizeToContent.Height)
            {
                SizeToContent = SizeToContent.Manual;
            }
            Height = targetHeight;
        }
        finally
        {
            _suppressWebUiHeightAdjust = false;
        }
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
        if (_isClosed) return;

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
                if (_windowMode == QuickSearchWindowMode.Compact)
                {
                    SetCompactWindowWidth(WebUiCompactWidth);
                }
                _chrome.Invalidate();
                PushWebUiSnapshot();
                if (IsPrewarming)
                {
                    FlushQueuedWebUiSnapshot();
                    _reveal.FinishPrewarm();
                    break;
                }
                OnWebUiFocusRequested();
                break;

            case "revealReady":
                _reveal.Acknowledge(root);
                break;

            case "layoutHeight":
                if (!IsVisible || IsPrewarming || _reveal.Pending) break;
                if (root.TryGetProperty("height", out var hEl) && hEl.TryGetDouble(out var hVal))
                {
                    ApplyWebUiCompactLayoutHeight(hVal);
                }
                break;

            case "dragWindow":
                _userMoved = true;
                CompactWebUiHost.BeginDragWindow(this, root);
                break;

            case "resizeWindow":
                _userMoved = true;
                CompactWebUiHost.BeginResizeWindow(this, root);
                break;

            case "toggleWindowMode":
                ToggleWindowMode();
                if (_windowMode == QuickSearchWindowMode.Compact && _lastWebUiCompactContentHeight > 0)
                {
                    ApplyWebUiCompactLayoutHeight(_lastWebUiCompactContentHeight);
                }
                PushWebUiSnapshot();
                break;

            case "togglePin":
                PinToggle.IsChecked = !(PinToggle.IsChecked == true);
                PushWebUiSnapshot();
                break;

            case "closeWindow":
                Close();
                break;

            case "queryInput":
                if (root.TryGetProperty("text", out var qEl) && qEl.ValueKind == JsonValueKind.String)
                {
                    var composing = root.TryGetProperty("composing", out var compEl) && compEl.ValueKind == JsonValueKind.True;
                    Ui.SetIsComposing(SearchBox, composing);
                    var text = qEl.GetString() ?? string.Empty;
                    if (!string.Equals(SearchBox.Text, text, StringComparison.Ordinal))
                    {
                        SearchBox.Text = text;
                    }
                }
                break;

            case "submitTranslate":
                if (root.TryGetProperty("text", out var subTxtEl) && subTxtEl.ValueKind == JsonValueKind.String)
                {
                    var latestText = subTxtEl.GetString() ?? string.Empty;
                    if (!string.Equals(SearchBox.Text, latestText, StringComparison.Ordinal))
                    {
                        SearchBox.Text = latestText;
                    }
                }
                if (!string.IsNullOrWhiteSpace(SearchBox.Text))
                {
                    Ui.SetIsComposing(SearchBox, false);
                    _debounceTimer.Stop();
                    _state.OnQueryTextChanged(SearchBox.Text);
                    await PerformTranslateAsync();
                }
                break;

            case "clearQuery":
                SearchClear_Click(this, new RoutedEventArgs());
                PushWebUiSnapshot();
                break;

            case "pickRecent":
                if (root.TryGetProperty("word", out var wEl) && wEl.ValueKind == JsonValueKind.String)
                {
                    var word = wEl.GetString()?.Trim();
                    if (!string.IsNullOrEmpty(word))
                    {
                        SearchBox.Text = word;
                        _debounceTimer.Stop();
                        _state.OnQueryTextChanged(word);
                        await PerformTranslateAsync();
                    }
                }
                break;

            case "swapLang":
                LangBadgeButton_Click(this, new RoutedEventArgs());
                PushWebUiSnapshot();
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
                    FooterStatus.Text = $"切换风格失败：{ex.Message}";
                    PostWebUiToast(FooterStatus.Text);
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

            case "openSourceLangMenu":
                OpenWebUiLanguageMenu(isSource: true, root);
                break;

            case "openTargetLangMenu":
                OpenWebUiLanguageMenu(isSource: false, root);
                break;

            case "openRouteMenu":
                OpenWebUiRouteMenu(root);
                break;

            case "openStyleMenu":
                OpenWebUiStyleMenu(root);
                break;

            case "openSettings":
                var page = root.TryGetProperty("page", out var pEl) && pEl.ValueKind == JsonValueKind.String
                    ? pEl.GetString()
                    : null;
                OpenSettings(page);
                break;

            case "openInMain":
                OpenInMain_Click(this, new RoutedEventArgs());
                break;

            case "copySource":
                if (!string.IsNullOrWhiteSpace(SearchBox.Text))
                {
                    var ok = await UiHelpers.CopyToClipboardAsync(SearchBox.Text);
                    FooterStatus.Text = ok ? "已复制原文到剪贴板" : "剪贴板被占用，未复制";
                    PostWebUiToast(FooterStatus.Text);
                    PushWebUiSnapshot();
                }
                break;

            case "copyResult":
                await CopyResultFromWebAsync();
                break;

            case "speak":
                SpeakCurrent();
                break;

            case "toggleStar":
                Star_Click(this, new RoutedEventArgs());
                PostWebUiToast(FooterStatus.Text);
                PushWebUiSnapshot();
                break;

            case "toggleExplanation":
                ExplanationToggle_Click(this, new RoutedEventArgs());
                PushWebUiSnapshot();
                break;

            case "retry":
                await PerformTranslateAsync();
                break;

            case "enableAiLive":
                EnableAiLiveButton_Click(this, new RoutedEventArgs());
                PushWebUiSnapshot();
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

    private async Task CopyResultFromWebAsync()
    {
        if (_isClosed || !_state.CanCopy || !HasCurrentResultIdentity) return;
        _currentResultAutoTriggered = false;
        var textToCopy = !string.IsNullOrWhiteSpace(_state.FinalRenderedText)
            ? _state.FinalRenderedText
            : _state.AccumulatedText;
        if (string.IsNullOrWhiteSpace(textToCopy)) return;
        var clean = MarkdownPresenter.ToPlainText(textToCopy, preserveListStructure: true);
        var ok = await UiHelpers.CopyToClipboardAsync(clean);
        FooterStatus.Text = ok ? "已复制译文到剪贴板" : "剪贴板被占用，未复制";
        PostWebUiToast(ok ? "已复制译文" : FooterStatus.Text);
        PushWebUiSnapshot();
    }

    private void OpenWebUiLanguageMenu(bool isSource, JsonElement root)
    {
        if (WebUiHostContainer is null) return;
        var settings = TryGetCoreSettingsSafely();
        var current = isSource
            ? (_sessionSourceLanguage ?? settings?.SourceLanguage ?? LanguageCatalog.Auto)
            : (_sessionTargetLanguage ?? settings?.TargetLanguage ?? "zh-CN");
        var options = isSource ? LanguageCatalog.Sources : LanguageCatalog.Targets;
        var menu = CompactWebUiHost.BuildLanguageContextMenu(options, current, option =>
        {
            if (isSource) SourceLangCombo.SelectedItem = option;
            else TargetLangCombo.SelectedItem = option;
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
        if (_isClosed || WebUiHostContainer is null || !RouteSelectorButton.IsEnabled) return;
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
                OnWebUiFocusRequested();
            };
            CompactWebUiHost.ShowContextMenuAtWebRect(this, WebUiHostContainer, menu, root);
        }
        catch
        {
            _routeMenu = null;
            _state.PostPendingNotice("无法读取引擎配置，请在设置中检查。", error: true);
            SyncUiWithState();
        }
    }

    private void OpenWebUiStyleMenu(JsonElement root)
    {
        if (_isClosed || WebUiHostContainer is null || !StyleSelectorButton.IsEnabled) return;
        if (root.ValueKind != JsonValueKind.Object) root = EmptyWebUiObjectJson;
        if (_webUiStyleMenu is { IsOpen: true })
        {
            _webUiStyleMenu.IsOpen = false;
            return;
        }
        RefreshStyleSelector();
        var menu = TranslationStyleMenu.Build(
            styleChosen: template => _ = ChooseStyleAsync(template),
            reportStatus: message =>
            {
                FooterStatus.Text = message;
                PostWebUiToast(message);
                PushWebUiSnapshot();
            },
            managePrompts: () => OpenSettings("Prompt"));
        if (menu is null) return;
        _webUiStyleMenu = menu;
        _openDropDowns++;
        menu.Closed += (_, _) =>
        {
            _openDropDowns = Math.Max(0, _openDropDowns - 1);
            if (ReferenceEquals(_webUiStyleMenu, menu)) _webUiStyleMenu = null;
        };
        CompactWebUiHost.ShowContextMenuAtWebRect(this, WebUiHostContainer, menu, root);
    }

    private void HandleWebUiEscape()
    {
        if (_webUiLangMenu is { IsOpen: true }) { _webUiLangMenu.IsOpen = false; return; }
        if (_routeMenu is { IsOpen: true }) { _routeMenu.IsOpen = false; return; }
        if (_webUiStyleMenu is { IsOpen: true }) { _webUiStyleMenu.IsOpen = false; return; }
        if (_cts is { IsCancellationRequested: false })
        {
            CancelRunningRequest();
            return;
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
                    if (!string.Equals(SearchBox.Text, latestText, StringComparison.Ordinal))
                    {
                        SearchBox.Text = latestText;
                    }
                }
                if (!string.IsNullOrWhiteSpace(SearchBox.Text))
                {
                    Ui.SetIsComposing(SearchBox, false);
                    _debounceTimer.Stop();
                    _state.OnQueryTextChanged(SearchBox.Text);
                    await PerformTranslateAsync();
                }
                break;
            case "retry":
                if (!string.IsNullOrWhiteSpace(SearchBox.Text))
                {
                    _debounceTimer.Stop();
                    _state.OnQueryTextChanged(SearchBox.Text);
                    await PerformTranslateAsync();
                }
                break;
            case "star":
                if (_state.CanStar && HasCurrentResultIdentity)
                {
                    Star_Click(this, new RoutedEventArgs());
                    PostWebUiToast(FooterStatus.Text);
                    PushWebUiSnapshot();
                }
                break;
            case "swap":
                if (LangBadgeButton.IsEnabled)
                {
                    LangBadgeButton_Click(this, new RoutedEventArgs());
                }
                break;
            case "copyResult":
                await CopyResultFromWebAsync();
                break;
            case "speak":
                if (TtsService.IsSpeaking)
                {
                    TtsService.Stop();
                }
                else if (_state.CanSpeak && HasCurrentResultIdentity)
                {
                    SpeakCurrent();
                }
                break;
            case "model":
                if (!TryOpenWebUiPopover("route"))
                {
                    OpenWebUiRouteMenu(root);
                }
                break;
            case "style":
                if (_windowMode == QuickSearchWindowMode.Expanded && StyleSelectorButton.IsEnabled)
                {
                    if (!TryOpenWebUiPopover("style"))
                    {
                        OpenWebUiStyleMenu(root);
                    }
                }
                break;
            case "settings":
            case "workbench":
            case "library":
            case "engines":
            case "theme":
                if (Application.Current is App app)
                {
                    var mapped = action switch
                    {
                        "settings" => InterfaceAction.Settings,
                        "library" => InterfaceAction.Library,
                        "engines" => InterfaceAction.Engines,
                        "theme" => InterfaceAction.Theme,
                        _ => InterfaceAction.Workbench,
                    };
                    app.NavigateFromShortcut(mapped);
                }
                break;
        }
    }
}
