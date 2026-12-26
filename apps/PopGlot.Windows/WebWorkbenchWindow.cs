using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using PopGlot.Windows.Services;
using MediaColor = System.Windows.Media.Color;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfImage = System.Windows.Controls.Image;

namespace PopGlot.Windows;

internal sealed partial class WebWorkbenchWindow : Window
{
    private const string Origin = VirtualHostOriginPrefix + "index.html";
    private const string VirtualHostOriginPrefix = $"https://{CompactWebUiHost.VirtualHostName}/";

    private readonly WebView2 _view = new();
    private readonly TranslationCoordinator _coordinator;
    private readonly Action<string> _navigate;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Grid _rootGrid = new();
    private readonly EventHandler _themeChangedHandler;
    private readonly Action _shellSettingsChangedHandler;
    private readonly Dictionary<string, CancellationTokenSource> _summaryCts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _activeSummaryRequestIds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IncrementalStreamCoalescer> _activeSummaryCoalescers = new(StringComparer.Ordinal);
    private readonly Dictionary<int, CancellationTokenSource> _laneCts = new();
    private readonly Dictionary<int, long> _activeLaneRequestIds = new();
    private readonly Dictionary<int, IncrementalStreamCoalescer> _activeLaneCoalescers = new();

    private CancellationTokenSource? _batchCts;
    private IncrementalStreamCoalescer? _activeBatchCoalescer;
    private long _activeBatchRequestId;
    private long _latestEngineCommitSeq;
    private ComparisonBatchResult? _lastBatch;
    private bool _webReady;
    private Task<(StateSnapshot Snapshot, (int ProfileRev, int CustomRev, int GlossaryRev, int ShellRev, int StyleRev, bool Offline) Stamp)>? _initialSnapshot;
    internal bool IsUiReady { get; private set; }
    internal InteractionTrace? StartupTrace { get; set; }
    internal bool ForceClose { get; set; }
    private bool _isClosed;
    private bool _ensuringCoreWebView;
    private bool _viewDisposed;
    private bool _disposeViewAfterEnsure;
    private bool _initializationFailedRaised;
    private bool _isDwmCloaked;
    private bool _isBackgroundPrewarming;
    private bool _userRequestedShow;
    private bool _hiddenToTrayNotified;
    private bool _dirtyThemeWhileHidden;
    private bool _dirtyHotkeysWhileHidden;
    private bool _dirtyStateSyncWhileHidden;
    private bool _dirtyShortcutConflictWhileHidden;
    private bool _dirtySettingsWhileHidden;
    private bool _dirtySurfaceWhileHidden;
    private int _lastSentGlossaryRevision = -1;
    private string _lastDraftSource = string.Empty;
    private string _lastDraftFrom = LanguageCatalog.Auto;
    private string _lastDraftTo = "zh-CN";
    private string _lastActiveSurface = "workbench";
    private CancellationTokenSource? _cloakFailsafeCts;
    private string? _pendingSurface;
    private string? _pendingEnginesView;
    private string? _pendingSettingsTab;
    private CustomTranslationApiOptions? _pendingCustomApiDraft;
    private PendingWorkbenchHandoff? _pendingHandoff;
    private string? _shortcutConflict;
    private WebUiHotkeysSnapshot? _lastSentHotkeys;
    private long _epoch;
    private int _shellSettingsVersion;
    private int _styleVersion;
    private (int ProfileRev, int CustomRev, int GlossaryRev, int ShellRev, int StyleRev, bool Offline)? _lastSyncedStamp;
    private long _stateSyncEpoch;

    internal event EventHandler? InitializationFailed;
    private readonly TextBlock _loadingStatus;
    internal event EventHandler? UiReady;
    internal event Action? RouteChanged;
    internal Action<string?>? OpenFloatingRequested { get; set; }

    private sealed record PendingWorkbenchHandoff(
        string Source,
        string? From,
        string? To,
        bool Translate,
        int? Routes,
        string? CarriedTranslation = null,
        IReadOnlyList<ComparisonSlotTransferItem>? CarriedComparisonItems = null);

    internal void SetShortcutConflict(string? message)
    {
        _shortcutConflict = message;
        if (_webReady && !_lifetime.IsCancellationRequested)
        {
            if (!IsVisible && !_isBackgroundPrewarming)
            {
                _dirtyShortcutConflictWhileHidden = true;
                return;
            }
            Send(new { type = "shortcutConflict", message }, _lifetime.Token);
        }
    }

    internal WebWorkbenchWindow(TranslationCoordinator coordinator, Action<string> navigate)
    {
        _coordinator = coordinator;
        _navigate = navigate;

        Title = "PopGlot";
        Width = 660;
        Height = 640;
        MinWidth = 440;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.Manual;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;

        var chrome = new WindowChrome
        {
            CaptionHeight = 0,
            CornerRadius = new CornerRadius(0),
            GlassFrameThickness = new Thickness(0),
            ResizeBorderThickness = new Thickness(6),
            UseAeroCaptionButtons = false,
        };
        WindowChrome.SetWindowChrome(this, chrome);
        CompactWebUiHost.EnableRoundedWindowCorners(this);

        TrySetResourceBackground(this, "SurfaceBrush");
        TrySetResourceForeground(this, "TextPrimaryBrush");
        try
        {
            Icon = BitmapFrame.Create(new Uri("pack://application:,,,/PopGlot;component/Assets/PopGlot-v5.ico", UriKind.Absolute));
        }
        catch
        {
            // Isolated test hosts without pack URI registration can run without a window icon.
        }

        _rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(_view, 0);
        _loadingStatus = new TextBlock
        {
            Text = "正在打开 PopGlot 工作台…",
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        TrySetResourceForeground(_loadingStatus, "TextPrimaryBrush");
        _view.Visibility = Visibility.Hidden;
        _rootGrid.Children.Add(_view);
        _rootGrid.Children.Add(_loadingStatus);
        Content = _rootGrid;

        SyncWebViewBackgroundColor();
        ThemeService.ApplyWindowChrome(this);

        _themeChangedHandler = (_, _) =>
        {
            if (_lifetime.IsCancellationRequested) return;
            _ = Dispatcher.BeginInvoke(() =>
            {
                if (_lifetime.IsCancellationRequested || _isClosed) return;
                if (!IsVisible && !_isBackgroundPrewarming)
                {
                    _dirtyThemeWhileHidden = true;
                    return;
                }
                ThemeService.ApplyWindowChrome(this);
                if (!_viewDisposed)
                {
                    CompactWebUiHost.SyncPreferredColorScheme(_view);
                }
                if (_webReady)
                {
                    Send(new
                    {
                        type = "theme",
                        theme = ThemeService.IsDark ? "dark" : "light",
                        highContrast = ThemeService.HighContrastTestOverride ?? SystemParameters.HighContrast,
                    }, _lifetime.Token);
                }
            });
        };
        ThemeService.ThemeChanged += _themeChangedHandler;
        _shellSettingsChangedHandler = () =>
        {
            Interlocked.Increment(ref _shellSettingsVersion);
            if (_webReady && !_lifetime.IsCancellationRequested)
            {
                _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
                {
                    if (!_webReady || _lifetime.IsCancellationRequested || _isClosed) return;
                    if (!IsVisible && !_isBackgroundPrewarming)
                    {
                        _dirtyHotkeysWhileHidden = true;
                        return;
                    }
                    var currentHotkeys = CompactWebUiHost.BuildHotkeysSnapshot();
                    if (!Equals(currentHotkeys, _lastSentHotkeys))
                    {
                        _lastSentHotkeys = currentHotkeys;
                        Send(new { type = "hotkeysSync", hotkeys = SerializeHotkeysSnapshot(currentHotkeys) }, _lifetime.Token);
                    }
                });
            }
        };
        ShellSettingsStore.Changed += _shellSettingsChangedHandler;
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is false)
            {
                SetHotkeysSuspendedCallback?.Invoke(false);
                if (!_isBackgroundPrewarming)
                {
                    OnHiddenToTray();
                }
            }
            else if (e.NewValue is true && !_isBackgroundPrewarming)
            {
                CompactWebUiHost.SetTaskbarTabVisible(this, true);
                ResumeFromIdleAndFlush();
            }
        };

        StateChanged += (_, _) => UpdateWindowStateChrome();
        Deactivated += (_, _) => SetHotkeysSuspendedCallback?.Invoke(false);
        PreviewKeyDown += (_, e) =>
        {
            var action = InterfaceKeys.Resolve(InterfaceKeys.Normalize(e), System.Windows.Input.Keyboard.Modifiers);
            if (!_view.IsKeyboardFocusWithin && action is InterfaceAction.Workbench or InterfaceAction.Library)
            {
                e.Handled = true;
                ShowSurface(action == InterfaceAction.Library ? "library" : "workbench");
            }
        };
        Activated += (_, _) =>
        {
            if (_webReady && !_lifetime.IsCancellationRequested)
            {
                if (!_view.IsKeyboardFocusWithin) _view.Focus();
                _ = PushStateSyncAsync(retranslate: false, force: false);
            }
        };
        Loaded += InitializeAsync;
        SourceInitialized += (_, _) =>
        {
            if (!IsUiReady && !_initializationFailedRaised)
            {
                CloakUntilReady();
            }
        };
        Closed += (_, _) =>
        {
            _isClosed = true;
            CancelCloakFailsafe();
            SetHotkeysSuspendedCallback?.Invoke(false);
            ThemeService.ThemeChanged -= _themeChangedHandler;
            ShellSettingsStore.Changed -= _shellSettingsChangedHandler;
            CancelAllInFlight();
            _lifetime.Cancel();
            _rootGrid.Children.Remove(_view);
            if (_ensuringCoreWebView)
            {
                _disposeViewAfterEnsure = true;
            }
            else
            {
                DisposeWebViewSafely();
            }
        };
    }

    private void DisposeWebViewSafely()
    {
        if (_viewDisposed) return;
        _viewDisposed = true;
        try { _view.Dispose(); } catch { }
    }

    private bool IsWebViewSuspended()
    {
        if (_viewDisposed) return false;
        try
        {
            return _view.CoreWebView2?.IsSuspended == true;
        }
        catch
        {
            return false;
        }
    }

    internal void OnHiddenToTray()
    {
        if (_isClosed || _lifetime.IsCancellationRequested || _viewDisposed) return;
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(OnHiddenToTray);
            return;
        }
        if (_isClosed || _lifetime.IsCancellationRequested || IsVisible || _isBackgroundPrewarming || _viewDisposed)
        {
            return;
        }
        CompactWebUiHost.SetMemoryUsageTargetLevel(_view, CoreWebView2MemoryUsageTargetLevel.Low);
        if (_webReady && !_hiddenToTrayNotified)
        {
            _hiddenToTrayNotified = true;
            PostWebMessage(JsonSerializer.Serialize(new { type = "releaseIdleCaches" }), _lifetime.Token, allowResume: false);
        }
    }

    internal Task SuspendForIdleAsync() =>
        CompactWebUiHost.TrySuspendViewForIdleAsync(
            this,
            _viewDisposed ? null : _view,
            () => !_isClosed && !_lifetime.IsCancellationRequested && _webReady && IsUiReady && !_isBackgroundPrewarming && !_viewDisposed);

    internal (string Source, string From, string To, string Surface)? CaptureIdleDraft()
    {
        if (!Dispatcher.CheckAccess())
        {
            return Dispatcher.Invoke(CaptureIdleDraft);
        }
        if (string.IsNullOrWhiteSpace(_lastDraftSource) &&
            string.Equals(_lastActiveSurface, "workbench", StringComparison.Ordinal))
        {
            return null;
        }
        return (_lastDraftSource, _lastDraftFrom, _lastDraftTo, _lastActiveSurface);
    }

    internal void RestoreIdleDraft(string source, string from, string to, string surface)
    {
        if (_lifetime.IsCancellationRequested || _isClosed) return;
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(() => RestoreIdleDraft(source, from, to, surface));
            return;
        }
        var normalizedSurface = NormalizeSurface(surface) ?? "workbench";
        var resolvedFrom = string.IsNullOrWhiteSpace(from) ? LanguageCatalog.Auto : LanguageCatalog.ResolveSource(from).Tag;
        var resolvedTo = string.IsNullOrWhiteSpace(to) ? "zh-CN" : LanguageCatalog.ResolveTarget(to).Tag;
        _lastDraftSource = source ?? string.Empty;
        _lastDraftFrom = resolvedFrom;
        _lastDraftTo = resolvedTo;
        _lastActiveSurface = normalizedSurface;

        if (!string.IsNullOrEmpty(_lastDraftSource))
        {
            OpenWithText(_lastDraftSource, resolvedFrom, resolvedTo, translate: false);
        }
        if (!string.Equals(normalizedSurface, "workbench", StringComparison.Ordinal))
        {
            if (string.IsNullOrEmpty(_lastDraftSource))
            {
                ShowSurface(normalizedSurface);
            }
            else
            {
                _pendingSurface = normalizedSurface;
                if (_webReady && !_lifetime.IsCancellationRequested && (!IsWebViewSuspended() || IsVisible))
                {
                    Send(new
                    {
                        type = "surface",
                        surface = normalizedSurface,
                        view = (string?)null,
                        customApiDraft = (object?)null,
                    }, _lifetime.Token);
                }
                else
                {
                    _dirtySurfaceWhileHidden = true;
                }
            }
        }
    }

    private void ResumeFromIdleAndFlush()
    {
        if (_isClosed || _lifetime.IsCancellationRequested || _viewDisposed) return;
        if (IsUiReady)
        {
            CompactWebUiHost.ResumeFromIdle(_view, makeVisible: true);
        }
        else if (_webReady)
        {
            CompactWebUiHost.ResumeFromIdle(_view, makeVisible: false);
        }

        if (!_webReady) return;

        if (_dirtyThemeWhileHidden)
        {
            _dirtyThemeWhileHidden = false;
            ThemeService.ApplyWindowChrome(this);
            CompactWebUiHost.SyncPreferredColorScheme(_view);
            Send(new
            {
                type = "theme",
                theme = ThemeService.IsDark ? "dark" : "light",
                highContrast = ThemeService.HighContrastTestOverride ?? SystemParameters.HighContrast,
            }, _lifetime.Token);
        }
        if (_dirtyShortcutConflictWhileHidden)
        {
            _dirtyShortcutConflictWhileHidden = false;
            Send(new { type = "shortcutConflict", message = _shortcutConflict }, _lifetime.Token);
        }
        if (_dirtyHotkeysWhileHidden)
        {
            _dirtyHotkeysWhileHidden = false;
            var currentHotkeys = CompactWebUiHost.BuildHotkeysSnapshot();
            if (!Equals(currentHotkeys, _lastSentHotkeys))
            {
                _lastSentHotkeys = currentHotkeys;
                Send(new { type = "hotkeysSync", hotkeys = SerializeHotkeysSnapshot(currentHotkeys) }, _lifetime.Token);
            }
        }
        if (_dirtyStateSyncWhileHidden)
        {
            _dirtyStateSyncWhileHidden = false;
            _ = PushStateSyncAsync(retranslate: false, force: false);
        }
        if (_dirtySettingsWhileHidden)
        {
            _dirtySettingsWhileHidden = false;
            RefreshSettingsState();
        }
        if (_pendingHandoff is { } handoff)
        {
            _pendingHandoff = null;
            SendWorkbenchHandoff(handoff);
        }
        if (_dirtySurfaceWhileHidden && _pendingSurface is { } deferredSurface)
        {
            _dirtySurfaceWhileHidden = false;
            Send(new
            {
                type = "surface",
                surface = deferredSurface,
                view = deferredSurface == "settings" ? _pendingSettingsTab : _pendingEnginesView,
                customApiDraft = SerializeCustomApiDraft(_pendingCustomApiDraft),
            }, _lifetime.Token);
            _pendingEnginesView = null;
            _pendingSettingsTab = null;
            _pendingCustomApiDraft = null;
        }
        if (_hiddenToTrayNotified)
        {
            _hiddenToTrayNotified = false;
            Send(new { type = "windowShown" }, _lifetime.Token);
        }
    }

    internal void ShowSurface(string surface, string? view = null, CustomTranslationApiOptions? customApiDraft = null)
    {
        var normalized = NormalizeSurface(surface);
        if (normalized is null)
        {
            return;
        }
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(() => ShowSurface(normalized, view, customApiDraft));
            return;
        }
        if (normalized != "settings")
        {
            SetHotkeysSuspendedCallback?.Invoke(false);
        }
        _pendingSurface = normalized;
        _lastActiveSurface = normalized;
        _pendingEnginesView = normalized == "engines" ? view : null;
        _pendingSettingsTab = normalized == "settings" ? view : null;
        _pendingCustomApiDraft = normalized == "engines" && view is not null && view.StartsWith("new-custom:", StringComparison.Ordinal)
            ? customApiDraft
            : null;
        if (normalized != "workbench")
        {
            _pendingHandoff = null;
        }
        if (_webReady && !_lifetime.IsCancellationRequested)
        {
            if (!IsVisible && !_isBackgroundPrewarming && IsWebViewSuspended())
            {
                _dirtySurfaceWhileHidden = true;
                return;
            }
            if (IsVisible && !_isBackgroundPrewarming)
            {
                ResumeFromIdleAndFlush();
            }
            _dirtySurfaceWhileHidden = false;
            Send(new
            {
                type = "surface",
                surface = normalized,
                view = normalized == "settings" ? _pendingSettingsTab : _pendingEnginesView,
                customApiDraft = SerializeCustomApiDraft(_pendingCustomApiDraft),
            }, _lifetime.Token);
            _pendingEnginesView = null;
            _pendingSettingsTab = null;
            _pendingCustomApiDraft = null;
        }
    }

    private static object? SerializeCustomApiDraft(CustomTranslationApiOptions? draft) => draft is null
        ? null
        : new
        {
            name = draft.Name ?? string.Empty,
            endpoint = draft.Endpoint ?? string.Empty,
            requestTemplate = draft.RequestTemplate ?? string.Empty,
            responsePointer = draft.ResponsePointer ?? string.Empty,
            apiKeyHeader = draft.ApiKeyHeader ?? string.Empty,
            apiKeyPrefix = draft.ApiKeyPrefix ?? string.Empty,
            isEnabled = draft.IsEnabled,
            brandKey = CompactWebUiHost.ResolveBrandKeyForCustom(draft.Name, draft.Endpoint),
        };

    internal void RefreshRouteState()
    {
        if (_lifetime.IsCancellationRequested) return;
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(RefreshRouteState);
            return;
        }
        if (_webReady && !_lifetime.IsCancellationRequested)
        {
            if (!IsVisible && !_isBackgroundPrewarming)
            {
                _dirtyStateSyncWhileHidden = true;
                return;
            }
            _ = PushStateSyncAsync(retranslate: false);
        }
    }

    internal void OpenWithText(
        string source,
        string? from = null,
        string? to = null,
        bool translate = true,
        int? routes = null,
        string? carriedTranslation = null,
        IReadOnlyList<ComparisonSlotTransferItem>? carriedComparisonItems = null)
    {
        if (_lifetime.IsCancellationRequested) return;
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(() => OpenWithText(source, from, to, translate, routes, carriedTranslation, carriedComparisonItems));
            return;
        }
        _lastDraftSource = source ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(from)) _lastDraftFrom = LanguageCatalog.ResolveSource(from).Tag;
        if (!string.IsNullOrWhiteSpace(to)) _lastDraftTo = LanguageCatalog.ResolveTarget(to).Tag;
        _lastActiveSurface = "workbench";
        var handoff = new PendingWorkbenchHandoff(
            source ?? string.Empty,
            from,
            to,
            translate,
            routes,
            carriedTranslation,
            carriedComparisonItems);
        if (_webReady && !_lifetime.IsCancellationRequested && (!IsWebViewSuspended() || IsVisible))
        {
            if (IsVisible && !_isBackgroundPrewarming)
            {
                ResumeFromIdleAndFlush();
            }
            SendWorkbenchHandoff(handoff);
        }
        else
        {
            _pendingSurface = "workbench";
            _pendingEnginesView = null;
            _pendingCustomApiDraft = null;
            _pendingHandoff = handoff;
        }
    }

    private void SendWorkbenchHandoff(PendingWorkbenchHandoff handoff)
    {
        CancelAllInFlight();
        _lastBatch = null;
        Interlocked.Increment(ref _epoch);

        var resolvedFrom = string.IsNullOrWhiteSpace(handoff.From)
            ? null
            : LanguageCatalog.ResolveSource(handoff.From).Tag;
        var resolvedTo = string.IsNullOrWhiteSpace(handoff.To)
            ? null
            : LanguageCatalog.ResolveTarget(handoff.To).Tag;
        var effectiveTranslate = handoff.Translate;
        var effectiveRoutes = handoff.Routes;
        UiResult[]? carriedResults = null;

        if (handoff.CarriedComparisonItems is { Count: >= ComparisonSettings.MinActiveEngines } rawItems)
        {
            var items = rawItems.Take(ComparisonSettings.MaxEngines).ToArray();
            var batchFrom = resolvedFrom ?? LanguageCatalog.Auto;
            var batchTo = resolvedTo ?? "zh-CN";
            resolvedFrom = batchFrom;
            resolvedTo = batchTo;
            effectiveRoutes = items.Length;
            effectiveTranslate = false;

            var refs = items
                .Select(item =>
                {
                    var isStandby = item.Stage == ComparisonSlotStage.Standby ||
                                    (item.Stage is ComparisonSlotStage.Waiting or ComparisonSlotStage.Streaming &&
                                     string.IsNullOrWhiteSpace(item.Text));
                    return item.Reference with { AutoExpand = !isStandby };
                })
                .ToArray();

            var resolvedRoutes = _coordinator.ResolveComparisonRoutes(new ComparisonSettings(true, refs));
            var routeByKey = resolvedRoutes.ToDictionary(r => r.Reference.CanonicalKey, StringComparer.Ordinal);
            var trimmedSource = (handoff.Source ?? string.Empty).Trim();
            var sessions = new TranslationSession?[items.Length];
            var uiResults = new UiResult[items.Length];
            var anyCompleted = false;

            for (var i = 0; i < items.Length; i++)
            {
                var item = items[i];
                var route = i < resolvedRoutes.Count &&
                            string.Equals(resolvedRoutes[i].Reference.CanonicalKey, item.Reference.CanonicalKey, StringComparison.Ordinal)
                    ? resolvedRoutes[i]
                    : routeByKey.TryGetValue(item.Reference.CanonicalKey, out var matched) ? matched : null;

                var standby = item.Stage == ComparisonSlotStage.Standby ||
                              (item.Stage is ComparisonSlotStage.Waiting or ComparisonSlotStage.Streaming &&
                               string.IsNullOrWhiteSpace(item.Text));
                var isPartial = item.Stage == ComparisonSlotStage.Partial ||
                                (item.Stage is ComparisonSlotStage.Waiting or ComparisonSlotStage.Streaming &&
                                 !string.IsNullOrWhiteSpace(item.Text));
                var isCancelled = item.Stage == ComparisonSlotStage.Cancelled;
                string? error = item.Stage switch
                {
                    ComparisonSlotStage.Failed or ComparisonSlotStage.Blocked =>
                        !string.IsNullOrWhiteSpace(item.ErrorMessage) ? item.ErrorMessage : "翻译未完成，请重试。",
                    ComparisonSlotStage.Cancelled =>
                        !string.IsNullOrWhiteSpace(item.ErrorMessage) ? item.ErrorMessage : "已取消",
                    ComparisonSlotStage.Partial =>
                        !string.IsNullOrWhiteSpace(item.ErrorMessage) ? item.ErrorMessage : "译文未完整返回，点击「重试」可重新翻译。",
                    ComparisonSlotStage.Waiting or ComparisonSlotStage.Streaming when !string.IsNullOrWhiteSpace(item.Text) =>
                        "展开时未完成，点击「重试」可重新翻译。",
                    _ => null,
                };
                var text = standby ? string.Empty : (item.Text ?? string.Empty);
                var elapsedMs = (long)(item.ElapsedMs ?? 0);
                var brandKey = route is not null
                    ? ResolveBrandKeyForRoute(route)
                    : ResolveBrandKeyForTransferItem(item);
                var label = !string.IsNullOrWhiteSpace(item.EngineName)
                    ? item.EngineName
                    : route?.DisplayName ?? $"引擎 {i + 1}";
                var detail = !string.IsNullOrWhiteSpace(item.ShortDetail)
                    ? item.ShortDetail
                    : route?.ShortDetail;

                uiResults[i] = new UiResult(
                    label,
                    text,
                    error,
                    Detail: detail,
                    Standby: standby,
                    BrandKey: brandKey,
                    ElapsedMs: elapsedMs,
                    SupportsSummary: route?.SupportsSummary ?? false,
                    ProfileId: route?.Profile?.Id,
                    IsPartial: isPartial,
                    IsCancelled: isCancelled,
                    IsMarkdown: item.Stage == ComparisonSlotStage.Completed && !string.IsNullOrWhiteSpace(text));

                var slotCompleted = item.Stage == ComparisonSlotStage.Completed && !string.IsNullOrWhiteSpace(text);
                anyCompleted |= slotCompleted;
                sessions[i] = new TranslationSession
                {
                    InputSource = TranslationInputSource.Manual,
                    SourceText = trimmedSource,
                    SourceLanguage = batchFrom,
                    TargetLanguage = batchTo,
                    Stage = item.Stage switch
                    {
                        ComparisonSlotStage.Completed when !string.IsNullOrWhiteSpace(text) => TranslationSessionStage.Completed,
                        ComparisonSlotStage.Partial => TranslationSessionStage.Partial,
                        ComparisonSlotStage.Waiting or ComparisonSlotStage.Streaming when !string.IsNullOrWhiteSpace(text) => TranslationSessionStage.Partial,
                        ComparisonSlotStage.Failed or ComparisonSlotStage.Blocked => TranslationSessionStage.Failed,
                        ComparisonSlotStage.Cancelled => TranslationSessionStage.Cancelled,
                        _ => TranslationSessionStage.Created,
                    },
                    TranslatedText = text,
                    Explanation = item.Explanation ?? string.Empty,
                    Error = error is not null ? new TranslationError(TranslationErrorKind.Unknown, error) : null,
                    Timing = new TranslationSessionTiming { TotalElapsedMs = item.ElapsedMs ?? 0 },
                    HistoryCommitted = slotCompleted,
                };
            }

            if (resolvedRoutes.Count == items.Length)
            {
                _lastBatch = new ComparisonBatchResult(
                    Epoch: Interlocked.Increment(ref _epoch),
                    SourceText: trimmedSource,
                    SourceLanguage: batchFrom,
                    TargetLanguage: batchTo,
                    InputSource: TranslationInputSource.Manual,
                    OcrElapsedMs: 0,
                    Routes: resolvedRoutes,
                    SlotSessions: sessions,
                    HistoryCommitted: anyCompleted);
            }

            carriedResults = uiResults;
        }
        else if (!string.IsNullOrWhiteSpace(handoff.CarriedTranslation))
        {
            var current = TextRouteMenu.ReadCurrent();
            var brandKey = ResolveCurrentSingleBrandKey(current.Profile);
            var profileId = current.Profile?.Id;
            var supportsSummary = _coordinator.EvaluateSummaryCapability(profileId).State == RouteCapabilityState.Available;
            var trimmedSource = (handoff.Source ?? string.Empty).Trim();
            var pairs = SentenceAlignment.TryBuildSafeSentencePairs(trimmedSource, handoff.CarriedTranslation, out var aligned, out _, out _)
                ? aligned.Select(pair => new SentencePair(pair.Source, pair.Target)).ToArray()
                : null;

            carriedResults =
            [
                new UiResult(
                    current.Label,
                    handoff.CarriedTranslation,
                    null,
                    Detail: current.Detail,
                    Pairs: pairs,
                    BrandKey: brandKey,
                    SupportsSummary: supportsSummary,
                    ProfileId: profileId,
                    IsMarkdown: true),
            ];
            effectiveRoutes = 1;
            effectiveTranslate = false;
        }

        Send(new
        {
            type = "openWorkbenchText",
            source = handoff.Source,
            from = resolvedFrom,
            to = resolvedTo,
            translate = effectiveTranslate,
            routes = effectiveRoutes,
            results = carriedResults,
        }, _lifetime.Token);
    }

    partial void HandleLibraryAndEngines(JsonElement request, ref bool handled);
    partial void HandleSettingsMessage(JsonElement request, ref bool handled);

    private static string? NormalizeSurface(string? raw) => (raw ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        "workbench" or "translate" => "workbench",
        "library" => "library",
        "engines" or "provider" => "engines",
        "settings" => "settings",
        "help" => "help",
        _ => null,
    };

    private void ToggleMaximize()
    {
        WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;
        UpdateWindowStateChrome();
    }

    private void UpdateWindowStateChrome()
    {
        var maximized = WindowState == WindowState.Maximized;
        _rootGrid.Margin = maximized ? SystemParameters.WindowResizeBorderThickness : new Thickness(0);
        if (_webReady && !_lifetime.IsCancellationRequested)
        {
            Send(new { type = "windowState", maximized }, _lifetime.Token);
        }
    }

    private void SyncWebViewBackgroundColor()
    {
        try
        {
            _view.DefaultBackgroundColor = ThemeService.IsDark
                ? System.Drawing.Color.FromArgb(255, 36, 36, 36)
                : System.Drawing.Color.White;
        }
        catch
        {
            // Ignore if underlying WebView2 surface is disposed.
        }
    }

    private static void TrySetResourceBackground(Control control, string key)
    {
        if (Application.Current?.TryFindResource(key) is not null)
        {
            control.SetResourceReference(Control.BackgroundProperty, key);
        }
    }

    private static void TrySetResourceBackground(Border border, string key)
    {
        if (Application.Current?.TryFindResource(key) is not null)
        {
            border.SetResourceReference(Border.BackgroundProperty, key);
        }
    }

    private static void TrySetResourceForeground(Control control, string key)
    {
        if (Application.Current?.TryFindResource(key) is not null)
        {
            control.SetResourceReference(Control.ForegroundProperty, key);
        }
    }

    private static void TrySetResourceForeground(TextBlock textBlock, string key)
    {
        if (Application.Current?.TryFindResource(key) is not null)
        {
            textBlock.SetResourceReference(TextBlock.ForegroundProperty, key);
        }
    }

    private static void TrySetResourceBorderBrush(Border border, string key)
    {
        if (Application.Current?.TryFindResource(key) is not null)
        {
            border.SetResourceReference(Border.BorderBrushProperty, key);
        }
    }

    private async void InitializeAsync(object sender, RoutedEventArgs args)
    {
        Loaded -= InitializeAsync;
        if (CompactWebUiHost.IsDisabledByEnvironment())
        {
            RaiseInitializationFailed("WebView2 已被环境变量 POPGLOT_DISABLE_WEBVIEW2 禁用。");
            return;
        }
        if (!CompactWebUiHost.HasSurfaceAssets("index.html"))
        {
            RaiseInitializationFailed("工作台界面文件缺失，请重新安装 PopGlot。");
            return;
        }
        try
        {
            _initialSnapshot = Task.Run(() =>
            {
                var stamp = CaptureStateSyncStamp();
                return (BuildStateSnapshot(), stamp);
            }, _lifetime.Token);
            StartupTrace?.Mark(TracePoint.WebViewEnvironmentStarted);
            var environment = await CompactWebUiHost.GetEnvironmentAsync();
            StartupTrace?.Mark(TracePoint.WebViewEnvironmentReady);
            if (_isClosed || _lifetime.IsCancellationRequested) return;

            _ensuringCoreWebView = true;
            try
            {
                try
                {
                    await _view.EnsureCoreWebView2Async(environment);
                }
                catch (Exception ex) when (ex is COMException or InvalidOperationException && !_isClosed && !_lifetime.IsCancellationRequested)
                {
                    CompactWebUiHost.EvictCurrentEnvironment(environment);
                    environment = await CompactWebUiHost.GetEnvironmentAsync();
                    if (_isClosed || _lifetime.IsCancellationRequested) return;
                    await _view.EnsureCoreWebView2Async(environment);
                }
                StartupTrace?.Mark(TracePoint.WebViewControllerReady);
            }
            finally
            {
                _ensuringCoreWebView = false;
                if (_isClosed || _disposeViewAfterEnsure)
                {
                    DisposeWebViewSafely();
                }
            }
            if (_isClosed || _lifetime.IsCancellationRequested || _viewDisposed) return;

            var core = _view.CoreWebView2;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            try
            {
                core.Settings.IsNonClientRegionSupportEnabled = true;
            }
            catch
            {
            }
            CompactWebUiHost.SyncPreferredColorScheme(_view);

            core.NavigationStarting += (_, navigation) =>
                navigation.Cancel = !string.Equals(navigation.Uri, Origin, StringComparison.Ordinal);
            core.NewWindowRequested += (_, request) => request.Handled = true;
            core.PermissionRequested += (_, request) => request.State = CoreWebView2PermissionState.Deny;
            var boundEnvironment = environment;
            core.ProcessFailed += (_, failure) =>
            {
                if (failure.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited)
                {
                    CompactWebUiHost.EvictCurrentEnvironment(boundEnvironment);
                }
                if (CompactWebUiHost.IsSurfaceProcessFailure(failure.ProcessFailedKind))
                    _ = Dispatcher.BeginInvoke(() =>
                    {
                        if (!_lifetime.IsCancellationRequested)
                            RaiseInitializationFailed();
                    });
            };
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, resource) =>
            {
                var uri = resource.Request.Uri ?? string.Empty;
                if (!uri.StartsWith(VirtualHostOriginPrefix, StringComparison.OrdinalIgnoreCase) &&
                    !uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                {
                    resource.Response = core.Environment.CreateWebResourceResponse(null, 403, "Forbidden", "");
                }
            };

            core.NavigationCompleted += (_, navArgs) =>
            {
                if (_lifetime.IsCancellationRequested) return;
                if (!navArgs.IsSuccess && navArgs.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
                {
                    RaiseInitializationFailed();
                }
            };

            core.SetVirtualHostNameToFolderMapping(
                CompactWebUiHost.VirtualHostName,
                CompactWebUiHost.WebUiDirectoryPath,
                CoreWebView2HostResourceAccessKind.DenyCors);

            core.WebMessageReceived += OnWebMessageReceived;
            StartupTrace?.Mark(TracePoint.WorkbenchNavigationStarted);
            core.Navigate(Origin);
            await Task.Delay(TimeSpan.FromSeconds(10), _lifetime.Token);
            if (!IsUiReady && !_lifetime.IsCancellationRequested)
                RaiseInitializationFailed();
        }
        catch (Exception) when (!_lifetime.IsCancellationRequested)
        {
            RaiseInitializationFailed();
        }
        catch (Exception) when (_lifetime.IsCancellationRequested)
        {
        }
    }

    private void CloakUntilReady()
    {
        CompactWebUiHost.SetWindowCloaked(this, true);
        _isDwmCloaked = true;
        if (_isBackgroundPrewarming)
        {
            CompactWebUiHost.SetTaskbarTabVisible(this, false);
            return;
        }
        StartCloakFailsafe();
    }

    private void StartCloakFailsafe()
    {
        CancelCloakFailsafe();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _cloakFailsafeCts = cts;
        _ = Task.Delay(1500, cts.Token).ContinueWith(_delayTask =>
        {
            if (!cts.IsCancellationRequested && !_isClosed)
            {
                _ = Dispatcher.BeginInvoke(new Action(UncloakNow));
            }
        }, CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
    }

    private void CancelCloakFailsafe()
    {
        if (_cloakFailsafeCts is { } cts)
        {
            _cloakFailsafeCts = null;
            try { cts.Cancel(); } catch (ObjectDisposedException) { }
            cts.Dispose();
        }
    }

    private void UncloakNow()
    {
        CancelCloakFailsafe();
        if (!_isDwmCloaked || _isClosed) return;
        _isDwmCloaked = false;
        CompactWebUiHost.SetWindowCloaked(this, false);
    }

    internal void BeginBackgroundPrewarm()
    {
        if (_isClosed || IsUiReady || IsVisible) return;
        _userRequestedShow = false;
        _isBackgroundPrewarming = true;
        ShowActivated = false;
        Show();
        CompactWebUiHost.SetTaskbarTabVisible(this, false);
    }

    internal void EnsureRevealedForUser()
    {
        if (_isClosed) return;
        _userRequestedShow = true;
        ShowActivated = true;
        if (_isBackgroundPrewarming)
        {
            _isBackgroundPrewarming = false;
            CompactWebUiHost.SetTaskbarTabVisible(this, true);
            if (IsUiReady)
            {
                ResumeFromIdleAndFlush();
                UncloakNow();
            }
            else if (_isDwmCloaked)
            {
                StartCloakFailsafe();
            }
            return;
        }
        if (IsUiReady)
        {
            ResumeFromIdleAndFlush();
            if (_isDwmCloaked)
            {
                UncloakNow();
            }
        }
    }

    private void RaiseInitializationFailed(string? message = null)
    {
        if (_initializationFailedRaised) return;
        _initializationFailedRaised = true;
        _webReady = false;
        var wasPrewarming = _isBackgroundPrewarming;
        _isBackgroundPrewarming = false;
        ShowActivated = true;
        if (wasPrewarming && IsVisible)
        {
            Hide();
        }
        UncloakNow();
        var fallback = new TextBlock
        {
            Text = message ?? "无法打开工作台。请检查 Microsoft Edge WebView2 Runtime，然后关闭窗口重试。",
            Margin = new Thickness(20),
            TextWrapping = TextWrapping.Wrap,
        };
        TrySetResourceForeground(fallback, "TextPrimaryBrush");
        Grid.SetRow(fallback, 0);
        _rootGrid.Children.Remove(_view);
        _rootGrid.Children.Remove(_loadingStatus);
        if (_ensuringCoreWebView)
        {
            _disposeViewAfterEnsure = true;
        }
        else
        {
            DisposeWebViewSafely();
        }
        _rootGrid.Children.Add(fallback);
        InitializationFailed?.Invoke(this, EventArgs.Empty);
    }

    private async void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs message)
    {
        if (message.Source != Origin || _lifetime.IsCancellationRequested)
        {
            return;
        }

        JsonDocument payload;
        try
        {
            payload = JsonDocument.Parse(message.WebMessageAsJson);
        }
        catch (JsonException)
        {
            return;
        }

        using (payload)
        {
            var request = payload.RootElement;
            if (request.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            try
            {
                var handled = false;
                HandleLibraryAndEngines(request, ref handled);
                if (!handled)
                {
                    HandleSettingsMessage(request, ref handled);
                }
                if (handled)
                {
                    return;
                }

                if (request.TryGetProperty("destination", out var destination) &&
                    destination.ValueKind == JsonValueKind.String)
                {
                    var dest = destination.GetString();
                    if (string.Equals(dest, "floating", StringComparison.Ordinal))
                    {
                        var sourceText = request.TryGetProperty("source", out var srcProp) &&
                            srcProp.ValueKind == JsonValueKind.String
                            ? srcProp.GetString()
                            : null;
                        if (OpenFloatingRequested is not null)
                        {
                            OpenFloatingRequested(sourceText);
                        }
                        else
                        {
                            _navigate("selection");
                        }
                        return;
                    }
                    if (!string.IsNullOrWhiteSpace(dest))
                    {
                        _navigate(dest);
                    }
                    return;
                }

                if (request.TryGetProperty("type", out var typeProp) && typeProp.ValueKind == JsonValueKind.String)
                {
                    await HandleTypedMessageAsync(typeProp.GetString()!, request);
                    return;
                }

                await HandleTranslationRequestAsync(request);
            }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
            {
            }
            catch (Exception)
            {
                Send(new { type = "error", message = "请求处理失败，请重试。" }, _lifetime.Token);
            }
        }
    }

    private async Task HandleTypedMessageAsync(string type, JsonElement request)
    {
        switch (type)
        {
            case "ready":
                await SendInitPayloadAsync();
                break;

            case "initialized" when _webReady && !IsUiReady:
                _rootGrid.Children.Remove(_loadingStatus);
                _view.Visibility = Visibility.Visible;
                StartupTrace?.Mark(TracePoint.WorkbenchInitialized);
                StartupTrace = null;
                IsUiReady = true;
                UiReady?.Invoke(this, EventArgs.Empty);
                if (_isBackgroundPrewarming && !_userRequestedShow)
                {
                    _isBackgroundPrewarming = false;
                    _ = Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
                    {
                        if (_isClosed || _userRequestedShow) return;
                        Hide();
                        UncloakNow();
                        ShowActivated = true;
                    });
                }
                else
                {
                    _isBackgroundPrewarming = false;
                    _ = Dispatcher.BeginInvoke(DispatcherPriority.Render, UncloakNow);
                }
                break;

            case "draftSnapshot":
                if (request.TryGetProperty("source", out var draftSrc) && draftSrc.ValueKind == JsonValueKind.String)
                {
                    _lastDraftSource = draftSrc.GetString() ?? string.Empty;
                }
                if (request.TryGetProperty("from", out var draftFrom) && draftFrom.ValueKind == JsonValueKind.String)
                {
                    var f = draftFrom.GetString();
                    if (!string.IsNullOrWhiteSpace(f)) _lastDraftFrom = LanguageCatalog.ResolveSource(f).Tag;
                }
                if (request.TryGetProperty("to", out var draftTo) && draftTo.ValueKind == JsonValueKind.String)
                {
                    var t = draftTo.GetString();
                    if (!string.IsNullOrWhiteSpace(t)) _lastDraftTo = LanguageCatalog.ResolveTarget(t).Tag;
                }
                if (request.TryGetProperty("surface", out var draftSurface) && draftSurface.ValueKind == JsonValueKind.String)
                {
                    var s = NormalizeSurface(draftSurface.GetString());
                    if (s is not null) _lastActiveSurface = s;
                }
                break;

            case "syncState":
                PushStateSync(retranslate: false);
                break;

            case "setTheme":
                if (request.TryGetProperty("theme", out var theme) && theme.ValueKind == JsonValueKind.String)
                {
                    if (theme.GetString() == "light") ThemeService.Apply(ThemePreference.Light);
                    if (theme.GetString() == "dark") ThemeService.Apply(ThemePreference.Dark);
                }
                break;

            case "setStyle":
            {
                var templateId = request.TryGetProperty("templateId", out var tid) && tid.ValueKind == JsonValueKind.String
                    ? tid.GetString()
                    : null;
                var retranslate = request.TryGetProperty("retranslate", out var rt) && rt.ValueKind == JsonValueKind.True;
                try
                {
                    await CoreBridge.SetActivePromptTemplateAsync(templateId);
                    Interlocked.Increment(ref _styleVersion);
                    PushStateSync(retranslate: retranslate);
                }
                catch (Exception ex)
                {
                    Send(new { type = "error", message = $"切换风格失败：{ex.Message}" }, _lifetime.Token);
                    PushStateSync(retranslate: false);
                }
                break;
            }

            case "switchEngine":
            {
                var kind = request.TryGetProperty("kind", out var k) && k.ValueKind == JsonValueKind.String ? k.GetString() : null;
                var id = request.TryGetProperty("id", out var i) && i.ValueKind == JsonValueKind.String ? i.GetString() : null;
                if (string.IsNullOrWhiteSpace(kind) || string.IsNullOrWhiteSpace(id)) return;

                var (ok, error) = await Task.Run(() => SwitchSingleEngine(kind, id));
                if (!ok)
                {
                    Send(new { type = "error", message = string.IsNullOrWhiteSpace(error) ? "切换引擎失败。" : error }, _lifetime.Token);
                    PushStateSync(retranslate: false);
                    return;
                }
                PushStateSync(retranslate: true);
                RouteChanged?.Invoke();
                break;
            }

            case "copy":
            {
                var text = request.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
                var targetKey = request.TryGetProperty("targetKey", out var tk) && tk.ValueKind == JsonValueKind.String ? tk.GetString() : null;
                var label = request.TryGetProperty("label", out var lb) && lb.ValueKind == JsonValueKind.String ? lb.GetString() : null;
                if (string.IsNullOrEmpty(text)) return;

                var ok = await WindowsSelectionClipboardAdapter.TryWriteTextAsync(text);
                var msg = ok
                    ? (string.IsNullOrWhiteSpace(label) ? "已复制到剪贴板" : $"已复制 {label} 译文")
                    : "剪贴板忙，可选中译文手动复制";
                Send(new { type = "clipboardResult", ok, targetKey, message = msg }, _lifetime.Token);
                break;
            }

            case "summarize":
                await HandleSummarizeAsync(request);
                break;

            case "dragWindow":
                CompactWebUiHost.BeginDragWindow(this, request);
                break;

            case "resizeWindow":
                CompactWebUiHost.BeginResizeWindow(this, request);
                break;

            case "windowMinimize":
                WindowState = WindowState.Minimized;
                break;

            case "windowMaximize":
            case "toggleMaximize":
                ToggleMaximize();
                break;

            case "windowClose":
                Close();
                break;

            case "speakText":
            {
                var text = request.TryGetProperty("text", out var st) && st.ValueKind == JsonValueKind.String ? st.GetString() : null;
                var lang = request.TryGetProperty("lang", out var lg) && lg.ValueKind == JsonValueKind.String ? lg.GetString() : null;
                if (TtsService.IsSpeaking)
                {
                    TtsService.Stop();
                }
                else if (!string.IsNullOrWhiteSpace(text))
                {
                    var clean = MarkdownPresenter.ToPlainText(text, preserveListStructure: true);
                    var resolvedLang = string.IsNullOrWhiteSpace(lang) || string.Equals(lang, "auto", StringComparison.OrdinalIgnoreCase)
                        ? CoreBridge.GetSettings().TargetLanguage
                        : lang;
                    TtsService.Speak(clean, resolvedLang);
                }
                break;
            }

            case "cancelSummary":
            {
                var targetKey = request.TryGetProperty("targetKey", out var tkProp) && tkProp.ValueKind == JsonValueKind.String
                    ? tkProp.GetString()
                    : null;
                long? cancelReqId = request.TryGetProperty("requestId", out var reqIdProp) &&
                                    reqIdProp.ValueKind == JsonValueKind.Number &&
                                    reqIdProp.TryGetInt64(out var parsedReqId)
                    ? parsedReqId
                    : null;
                if (string.IsNullOrWhiteSpace(targetKey))
                {
                    CancelAllSummaries(cancelReqId);
                }
                else
                {
                    CancelSummaryWork(targetKey, cancelReqId);
                }
                break;
            }

            case "cancelTranslation":
            {
                long cancelReqId = 0;
                int cancelLane = 0;
                var clear = request.TryGetProperty("clear", out var clrProp) && clrProp.ValueKind == JsonValueKind.True;
                var cancelSummaries = request.TryGetProperty("cancelSummaries", out var csProp) && csProp.ValueKind == JsonValueKind.True;
                var hasReqId = request.TryGetProperty("requestId", out var reqIdProp) &&
                               reqIdProp.ValueKind == JsonValueKind.Number &&
                               reqIdProp.TryGetInt64(out cancelReqId);
                var hasLane = request.TryGetProperty("lane", out var laneProp) &&
                              laneProp.ValueKind == JsonValueKind.Number &&
                              laneProp.TryGetInt32(out cancelLane);
                if (clear)
                {
                    CancelAllInFlight();
                    _lastBatch = null;
                    Interlocked.Increment(ref _epoch);
                }
                else if (hasLane)
                {
                    CancelLaneWork(cancelLane, hasReqId ? cancelReqId : null);
                    if (cancelSummaries) CancelSummaryWork($"lane:{cancelLane}", null);
                }
                else
                {
                    CancelBatchWork(hasReqId ? cancelReqId : null);
                    if (cancelSummaries) CancelAllSummaries(null);
                }
                break;
            }

            case "setWorkbenchEngines":
                await HandleSetWorkbenchEnginesAsync(request);
                break;

            case "resyncStream":
            {
                var lane = request.TryGetProperty("lane", out var laneProp) &&
                           laneProp.ValueKind == JsonValueKind.Number &&
                           laneProp.TryGetInt32(out var parsedLane)
                    ? parsedLane
                    : 0;
                var reqId = request.TryGetProperty("requestId", out var reqProp) &&
                            reqProp.ValueKind == JsonValueKind.Number &&
                            reqProp.TryGetInt64(out var parsedReqId)
                    ? parsedReqId
                    : 0L;
                if (lane == 0 && _activeBatchCoalescer is { } batchCoalescer &&
                    (reqId == 0 || _activeBatchRequestId == reqId))
                {
                    batchCoalescer.RequestResync();
                }
                else if (_activeLaneCoalescers.TryGetValue(lane, out var laneCoalescer) &&
                         (!_activeLaneRequestIds.TryGetValue(lane, out var activeLaneReqId) ||
                          reqId == 0 ||
                          activeLaneReqId == reqId))
                {
                    laneCoalescer.RequestResync();
                }
                break;
            }

            case "resyncSummary":
            {
                var targetKey = request.TryGetProperty("targetKey", out var tkProp) && tkProp.ValueKind == JsonValueKind.String
                    ? tkProp.GetString()
                    : null;
                long? reqId = request.TryGetProperty("requestId", out var reqProp) &&
                              reqProp.ValueKind == JsonValueKind.Number &&
                              reqProp.TryGetInt64(out var parsedReqId)
                    ? parsedReqId
                    : null;
                if (!string.IsNullOrWhiteSpace(targetKey) &&
                    _activeSummaryCoalescers.TryGetValue(targetKey, out var sumCoalescer) &&
                    _activeSummaryRequestIds.TryGetValue(targetKey, out var activeId) &&
                    (reqId is null || activeId == reqId.Value))
                {
                    sumCoalescer.RequestResync();
                }
                break;
            }
        }
    }

    private async Task HandleSetWorkbenchEnginesAsync(JsonElement request)
    {
        var retranslate = request.TryGetProperty("retranslate", out var rtProp) && rtProp.ValueKind == JsonValueKind.True;
        var reorderOnly = request.TryGetProperty("reorderOnly", out var roProp) && roProp.ValueKind == JsonValueKind.True;
        var seq = request.TryGetProperty("seq", out var seqProp) &&
                  seqProp.ValueKind == JsonValueKind.Number &&
                  seqProp.TryGetInt64(out var parsedSeq) &&
                  parsedSeq > 0
            ? parsedSeq
            : 0L;
        if (!request.TryGetProperty("keys", out var keysProp) || keysProp.ValueKind != JsonValueKind.Array)
        {
            return;
        }
        var keys = keysProp.EnumerateArray()
            .Where(x => x.ValueKind == JsonValueKind.String)
            .Select(x => x.GetString()!)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.Ordinal)
            .Take(ComparisonSettings.MaxEngines)
            .ToList();
        if (keys.Count == 0)
        {
            return;
        }

        if (seq > 0)
        {
            RecordMaxLong(ref _latestEngineCommitSeq, seq);
        }

        await _enginesWriteGate.WaitAsync(_lifetime.Token);
        try
        {
            if (_lifetime.IsCancellationRequested) return;
            if (seq > 0 && seq < Volatile.Read(ref _latestEngineCommitSeq))
            {
                return;
            }

            string? engineError;
            IReadOnlyList<string>? savedCanonicalKeys = null;
            bool isPermutation = false;
            try
            {
                (engineError, savedCanonicalKeys, isPermutation) =
                    await Task.Run(() => ApplyWorkbenchEngineSelection(keys), _lifetime.Token);
            }
            catch (Exception) when (!_lifetime.IsCancellationRequested)
            {
                engineError = "切换引擎失败，请重试。";
            }
            if (_lifetime.IsCancellationRequested) return;
            if (engineError is null)
            {
                var hasActiveStream = _activeBatchCoalescer is not null || _activeLaneCoalescers.Count > 0;
                if ((isPermutation || reorderOnly) && savedCanonicalKeys is not null)
                {
                    TryRemapLastBatch(savedCanonicalKeys);
                }
                if (hasActiveStream)
                {
                    // In-flight callbacks capture the pre-reorder/pre-removal lane index;
                    // cancel active streams so old chunks never write into a different engine's card.
                    CancelTranslationWork();
                }
                RouteChanged?.Invoke();
            }
            var effectiveRetranslate = engineError is null && retranslate && !reorderOnly &&
                (seq == 0 || seq == Volatile.Read(ref _latestEngineCommitSeq));
            await PushStateSyncAsync(retranslate: effectiveRetranslate, force: true, engineSeq: seq, engineError: engineError);
        }
        finally
        {
            _enginesWriteGate.Release();
        }
    }

    private void TryRemapLastBatch(IReadOnlyList<string> orderedCanonicalKeys)
    {
        if (_lastBatch is not { } previous ||
            previous.Routes.Count != orderedCanonicalKeys.Count ||
            previous.SlotSessions.Count != previous.Routes.Count)
        {
            return;
        }

        var oldIndexByKey = new Dictionary<string, int>(previous.Routes.Count, StringComparer.Ordinal);
        for (var i = 0; i < previous.Routes.Count; i++)
        {
            if (!oldIndexByKey.TryAdd(previous.Routes[i].Reference.CanonicalKey, i))
            {
                return;
            }
        }

        var permutation = new int[orderedCanonicalKeys.Count];
        var orderChanged = false;
        for (var i = 0; i < orderedCanonicalKeys.Count; i++)
        {
            if (!oldIndexByKey.TryGetValue(orderedCanonicalKeys[i], out var oldIndex))
            {
                return;
            }
            permutation[i] = oldIndex;
            if (oldIndex != i)
            {
                orderChanged = true;
            }
        }

        if (!orderChanged)
        {
            return;
        }

        var reorderedRoutes = new ComparisonRouteSnapshot[permutation.Length];
        var reorderedSessions = new TranslationSession?[permutation.Length];
        for (var i = 0; i < permutation.Length; i++)
        {
            var oldIndex = permutation[i];
            reorderedRoutes[i] = previous.Routes[oldIndex] with { Index = i };
            reorderedSessions[i] = previous.SlotSessions[oldIndex];
        }

        _lastBatch = previous with
        {
            Routes = reorderedRoutes,
            SlotSessions = reorderedSessions,
        };
    }

    private static (string? Error, IReadOnlyList<string>? SavedCanonicalKeys, bool IsPermutation) ApplyWorkbenchEngineSelection(IReadOnlyList<string> keys)
    {
        if (keys.Count == 1)
        {
            var parts = keys[0].Split(':', 2);
            if (parts.Length != 2) return ("不支持的引擎类型。", null, false);
            var previous = ComparisonSettings.NormalizeOrEmpty(ShellSettingsStore.Load().TranslationComparison);
            var (ok, error) = SwitchSingleEngine(parts[0], parts[1]);
            if (!ok) return (string.IsNullOrWhiteSpace(error) ? "切换引擎失败，请重试。" : error, null, false);
            if (previous.Enabled)
            {
                var remaining = previous.Engines?.Where(item => ToWorkbenchEngineKey(item) == keys[0]).ToArray();
                ShellSettingsStore.Update(current => current with
                {
                    TranslationComparison = ComparisonSettings.NormalizeForPersistence(
                        new ComparisonSettings(false, remaining)),
                });
            }
            return (null, null, false);
        }

        var config = ProfileManager.Load();
        var customApis = CustomTranslationApi.LoadAll();
        string? validationError = null;
        IReadOnlyList<string>? savedCanonicalKeys = null;
        bool isPermutation = false;
        ShellSettingsStore.Update(current =>
        {
            var prev = ComparisonSettings.NormalizeOrEmpty(current.TranslationComparison);
            var existingByKey = new Dictionary<string, ComparisonEngineRef>(StringComparer.Ordinal);
            foreach (var item in prev.Engines ?? [])
            {
                existingByKey.TryAdd(ToWorkbenchEngineKey(item), item);
                existingByKey.TryAdd(item.CanonicalKey, item);
            }
            var refs = new List<ComparisonEngineRef>(keys.Count);
            var seenCanonical = new HashSet<string>(StringComparer.Ordinal);
            foreach (var key in keys)
            {
                ComparisonEngineRef? resolved = null;
                if (existingByKey.TryGetValue(key, out var existing))
                {
                    resolved = existing;
                }
                else
                {
                    var parts = key.Split(':', 2);
                    if (parts.Length != 2) continue;
                    resolved = parts[0] switch
                    {
                        "Profile" => ComparisonEngineRef.ForProfile(parts[1]),
                        "CustomApi" => ComparisonEngineRef.ForCustomApi(parts[1]),
                        "FreeProvider" when Enum.TryParse<FreeEngineProvider>(parts[1], true, out var fp) &&
                                            ComparisonEngineRef.IsSupportedFreeProvider(fp) =>
                            ComparisonEngineRef.ForFreeProvider(fp),
                        _ => null,
                    };
                }
                if (resolved is not null && seenCanonical.Add(resolved.CanonicalKey))
                {
                    refs.Add(resolved);
                }
            }
            if (refs.Count != keys.Count ||
                refs.Any(reference => !ProfileManager.IsComparisonRefAvailable(reference, config, current, customApis)))
            {
                validationError = "有引擎已停用或不可用。请选择其他引擎后重试。";
                return current;
            }
            var nextCanonicalKeys = refs.Select(r => r.CanonicalKey).ToArray();
            var prevCanonicalKeys = (prev.Engines ?? []).Select(r => r.CanonicalKey).ToArray();
            isPermutation = prev.IsComparisonActive &&
                            prevCanonicalKeys.Length == nextCanonicalKeys.Length &&
                            prevCanonicalKeys.ToHashSet(StringComparer.Ordinal).SetEquals(nextCanonicalKeys);
            savedCanonicalKeys = nextCanonicalKeys;
            return current with
            {
                TranslationComparison = ComparisonSettings.NormalizeForPersistence(new ComparisonSettings(true, refs)),
            };
        });
        return (validationError, savedCanonicalKeys, isPermutation);
    }

    private static (bool Ok, string Error) SwitchSingleEngine(string kind, string id)
    {
        return kind switch
        {
            "Profile" => ProfileManager.TrySwitchActiveProfile(id, out var msg) ? (true, string.Empty) : (false, msg),
            "CustomApi" => ProfileManager.TrySwitchToCustomTranslationApi(id, out var msg) ? (true, string.Empty) : (false, msg),
            "FreeProvider" when Enum.TryParse<FreeEngineProvider>(id, true, out var fp) =>
                ProfileManager.TrySwitchToFreeEngine(fp, out var msg) ? (true, string.Empty) : (false, msg),
            _ => (false, "不支持的引擎类型。"),
        };
    }

    private async Task HandleSummarizeAsync(JsonElement request)
    {
        if (!request.TryGetProperty("targetKey", out var tkProp) || tkProp.ValueKind != JsonValueKind.String ||
            !request.TryGetProperty("requestId", out var reqProp) || !reqProp.TryGetInt64(out var requestId) ||
            !request.TryGetProperty("source", out var srcProp) || srcProp.ValueKind != JsonValueKind.String ||
            !request.TryGetProperty("from", out var fromProp) || fromProp.ValueKind != JsonValueKind.String ||
            !request.TryGetProperty("to", out var toProp) || toProp.ValueKind != JsonValueKind.String)
        {
            return;
        }

        var targetKey = tkProp.GetString()!;
        var source = srcProp.GetString()!.Trim();
        if (source.Length is 0 or > 100_000) return;

        var from = LanguageCatalog.ResolveSource(fromProp.GetString()).Tag;
        var to = LanguageCatalog.ResolveTarget(toProp.GetString()).Tag;
        var profileId = request.TryGetProperty("profileId", out var pidProp) && pidProp.ValueKind == JsonValueKind.String
            ? pidProp.GetString()
            : null;

        if (_summaryCts.TryGetValue(targetKey, out var previousCts))
        {
            previousCts.Cancel();
            previousCts.Dispose();
        }
        if (_activeSummaryCoalescers.Remove(targetKey, out var previousCoalescer))
        {
            previousCoalescer.Complete();
        }
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _summaryCts[targetKey] = cts;
        _activeSummaryRequestIds[targetKey] = requestId;
        var token = cts.Token;
        var coalescer = new IncrementalStreamCoalescer(
            DispatchOnUiThread,
            payload =>
            {
                if (!token.IsCancellationRequested &&
                    _activeSummaryRequestIds.TryGetValue(targetKey, out var activeId) &&
                    activeId == requestId)
                {
                    Send(payload, token);
                }
            },
            token);
        _activeSummaryCoalescers[targetKey] = coalescer;

        var streamBuffer = new System.Text.StringBuilder();
        try
        {
            var capability = _coordinator.EvaluateSummaryCapability(profileId);
            if (capability.State != RouteCapabilityState.Available)
            {
                coalescer.Complete();
                if (!_activeSummaryRequestIds.TryGetValue(targetKey, out var activeId) || activeId != requestId) return;
                Send(new
                {
                    type = "summaryResult",
                    targetKey,
                    requestId,
                    text = string.Empty,
                    notes = string.Empty,
                    error = capability.Reason,
                }, token);
                return;
            }

            var snapshot = _coordinator.CreateSummarySnapshot(
                source, from, to, TextTaskKind.Summarize, requestId, profileId);
            var response = await _coordinator.RunSummaryTaskAsync(
                snapshot,
                token,
                explicitProfileId: profileId,
                onDeltaIncremental: (delta, startOffset, _) =>
                {
                    if (token.IsCancellationRequested) return;
                    if (startOffset == streamBuffer.Length)
                    {
                        streamBuffer.Append(delta);
                    }
                    else
                    {
                        streamBuffer.Clear();
                        streamBuffer.Append(delta);
                    }

                    coalescer.EnqueueDelta(
                        delta,
                        startOffset,
                        () => streamBuffer.ToString(),
                        (chunk, offset, totalLen, seq, _) => new
                        {
                            type = "summaryDelta",
                            targetKey,
                            requestId,
                            delta = chunk,
                            offset,
                            totalLength = totalLen,
                            seq,
                        },
                        (_, seq, fullText, totalLen) => new
                        {
                            type = "summaryDelta",
                            targetKey,
                            requestId,
                            text = fullText,
                            offset = 0L,
                            totalLength = totalLen,
                            isSnapshot = true,
                            seq,
                        });
                });

            coalescer.Complete();
            if (token.IsCancellationRequested ||
                !_activeSummaryRequestIds.TryGetValue(targetKey, out var currentId) ||
                currentId != requestId)
            {
                return;
            }

            var summaryText = response.Result.TranslatedText ?? string.Empty;
            var note = SummaryLifecycleCoordinator.FormatSummaryNotes(response.Result);
            var incomplete = response.Result.IsPartial || string.IsNullOrWhiteSpace(summaryText);

            Send(new
            {
                type = "summaryResult",
                targetKey,
                requestId,
                text = summaryText,
                notes = note,
                isPartial = response.Result.IsPartial,
                isMarkdown = !string.IsNullOrWhiteSpace(summaryText),
                error = incomplete
                    ? SummaryLifecycleCoordinator.BuildIncompleteSummaryMessage(response.Result)
                    : (string?)null,
            }, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            coalescer.Complete();
        }
        catch (OperationCanceledException)
        {
            coalescer.Complete();
            if (_activeSummaryRequestIds.TryGetValue(targetKey, out var currentId) &&
                currentId == requestId)
            {
                var partialText = streamBuffer.Length > 0 ? streamBuffer.ToString() : string.Empty;
                var hasPartial = !string.IsNullOrWhiteSpace(partialText);
                Send(new
                {
                    type = "summaryResult",
                    targetKey,
                    requestId,
                    text = partialText,
                    notes = string.Empty,
                    isPartial = hasPartial,
                    isMarkdown = hasPartial,
                    error = "配置已变更，要点生成已取消。",
                }, token);
            }
        }
        catch (Exception ex)
        {
            coalescer.Complete();
            if (!token.IsCancellationRequested &&
                _activeSummaryRequestIds.TryGetValue(targetKey, out var currentId) &&
                currentId == requestId)
            {
                var partialText = streamBuffer.Length > 0 ? streamBuffer.ToString() : string.Empty;
                var hasPartial = !string.IsNullOrWhiteSpace(partialText);
                Send(new
                {
                    type = "summaryResult",
                    targetKey,
                    requestId,
                    text = partialText,
                    notes = string.Empty,
                    isPartial = hasPartial,
                    isMarkdown = hasPartial,
                    error = ex.Message,
                }, token);
            }
        }
        finally
        {
            if (_activeSummaryCoalescers.TryGetValue(targetKey, out var curCoalescer) &&
                ReferenceEquals(curCoalescer, coalescer))
            {
                _activeSummaryCoalescers.Remove(targetKey);
            }
            if (_activeSummaryRequestIds.TryGetValue(targetKey, out var curId) && curId == requestId)
            {
                _activeSummaryRequestIds.Remove(targetKey);
            }
            if (_summaryCts.TryGetValue(targetKey, out var curCts) && ReferenceEquals(curCts, cts))
            {
                _summaryCts.Remove(targetKey);
            }
            cts.Dispose();
        }
    }

    private async Task HandleTranslationRequestAsync(JsonElement request)
    {
        if (!request.TryGetProperty("source", out var sourceValue) || sourceValue.ValueKind != JsonValueKind.String ||
            !request.TryGetProperty("from", out var fromValue) || fromValue.ValueKind != JsonValueKind.String ||
            !request.TryGetProperty("to", out var toValue) || toValue.ValueKind != JsonValueKind.String ||
            !request.TryGetProperty("routes", out var routesValue) || routesValue.ValueKind != JsonValueKind.Number ||
            !routesValue.TryGetInt32(out var count) || count is < 1 or > ComparisonSettings.MaxEngines)
        {
            return;
        }

        var source = sourceValue.GetString()!.Trim();
        if (source.Length is 0 or > 100_000) return;

        var from = LanguageCatalog.ResolveSource(fromValue.GetString()).Tag;
        var to = LanguageCatalog.ResolveTarget(toValue.GetString()).Tag;
        _lastDraftSource = source;
        _lastDraftFrom = from;
        _lastDraftTo = to;
        _lastActiveSurface = "workbench";
        var clientRequestId = request.TryGetProperty("requestId", out var reqIdProp) &&
            reqIdProp.ValueKind == JsonValueKind.Number && reqIdProp.TryGetInt64(out var parsedReqId)
            ? parsedReqId
            : 0L;

        var hasLane = request.TryGetProperty("lane", out var laneValue);
        if (hasLane)
        {
            if (laneValue.ValueKind != JsonValueKind.Number || !laneValue.TryGetInt32(out var lane) ||
                lane < 0 || lane >= count)
            {
                Reply([new("多路对照", "", "原文或线路已变更，请重新运行对照。")], clientRequestId, _lifetime.Token);
                return;
            }

            var previous = _lastBatch;
            if (previous is null ||
                previous.SourceText != source ||
                previous.SourceLanguage != from ||
                previous.TargetLanguage != to ||
                previous.Routes.Count != count)
            {
                var resolvedRoutes = ResolveWorkbenchComparisonRoutes();
                if (resolvedRoutes.Count < count || lane >= resolvedRoutes.Count)
                {
                    Reply([new("多路对照", "", "多路对比配置已变更，请确认首页选中的引擎后重试。")], clientRequestId, _lifetime.Token);
                    return;
                }

                var sessions = new TranslationSession?[resolvedRoutes.Count];
                var sameContext = previous is not null &&
                    previous.SourceText == source &&
                    previous.SourceLanguage == from &&
                    previous.TargetLanguage == to;
                if (sameContext && previous is not null)
                {
                    var previousByKey = new Dictionary<string, TranslationSession>(previous.Routes.Count, StringComparer.Ordinal);
                    for (var oldIdx = 0; oldIdx < previous.Routes.Count && oldIdx < previous.SlotSessions.Count; oldIdx++)
                    {
                        if (previous.SlotSessions[oldIdx] is { } existingSession)
                        {
                            previousByKey[previous.Routes[oldIdx].Reference.CanonicalKey] = existingSession;
                        }
                    }
                    for (var newIdx = 0; newIdx < resolvedRoutes.Count; newIdx++)
                    {
                        if (previousByKey.TryGetValue(resolvedRoutes[newIdx].Reference.CanonicalKey, out var matched))
                        {
                            sessions[newIdx] = matched;
                        }
                    }
                }

                previous = new ComparisonBatchResult(
                    Epoch: Interlocked.Increment(ref _epoch),
                    SourceText: source,
                    SourceLanguage: from,
                    TargetLanguage: to,
                    InputSource: TranslationInputSource.Manual,
                    OcrElapsedMs: 0,
                    Routes: resolvedRoutes,
                    SlotSessions: sessions,
                    HistoryCommitted: sameContext && previous!.HistoryCommitted);
                _lastBatch = previous;
            }

            if (_laneCts.TryGetValue(lane, out var oldLaneCts))
            {
                oldLaneCts.Cancel();
                oldLaneCts.Dispose();
            }
            if (_activeLaneCoalescers.Remove(lane, out var oldLaneCoalescer))
            {
                oldLaneCoalescer.Complete();
            }
            var laneCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            _laneCts[lane] = laneCts;
            _activeLaneRequestIds[lane] = clientRequestId;
            var laneToken = laneCts.Token;
            var epoch = Interlocked.Increment(ref _epoch);
            var laneCoalescer = new IncrementalStreamCoalescer(
                DispatchOnUiThread,
                payload =>
                {
                    if (!laneToken.IsCancellationRequested &&
                        _activeLaneRequestIds.TryGetValue(lane, out var activeId) &&
                        (clientRequestId == 0 || activeId == clientRequestId))
                    {
                        Send(payload, laneToken);
                    }
                },
                laneToken);
            _activeLaneCoalescers[lane] = laneCoalescer;

            try
            {
                var route = previous.Routes[lane];
                var progress = new Progress<ComparisonSlotUpdate>(update =>
                {
                    if (laneToken.IsCancellationRequested) return;
                    EnqueueComparisonSlotUpdate(laneCoalescer, route, lane, update, clientRequestId);
                });

                var peerConcreteFreeProviders = route.FreeProvider == FreeEngineProvider.Auto
                    ? TranslationCoordinator.CollectConcreteFreeProviders(previous.Routes)
                    : null;
                var resultSession = await _coordinator.RetryComparisonRouteAsync(
                    route, source, from, to, TranslationInputSource.Manual,
                    epoch, attemptId: 1, progress: progress, cancellationToken: laneToken,
                    commitHistoryIfEligible: !previous.HistoryCommitted,
                    excludedAutoFreeProviders: peerConcreteFreeProviders);

                laneCoalescer.Complete();
                if (laneToken.IsCancellationRequested ||
                    !_activeLaneRequestIds.TryGetValue(lane, out var curLaneReqId) ||
                    (clientRequestId != 0 && curLaneReqId != clientRequestId) ||
                    !TryUpdateSlotSession(previous.Epoch, lane, route.Reference.CanonicalKey, resultSession, out var updatedBatch))
                {
                    return;
                }
                ReplyBatch(updatedBatch, clientRequestId, laneToken);
            }
            catch (OperationCanceledException) when (laneToken.IsCancellationRequested)
            {
                laneCoalescer.Complete();
            }
            catch (Exception)
            {
                laneCoalescer.Complete();
                if (!laneToken.IsCancellationRequested &&
                    (!_activeLaneRequestIds.TryGetValue(lane, out var curLaneReqId) || clientRequestId == 0 || curLaneReqId == clientRequestId))
                {
                    Reply([new("多路对照", "", "此路重试未完成，请检查引擎配置后重试。")], clientRequestId, laneToken);
                }
            }
            finally
            {
                if (_activeLaneCoalescers.TryGetValue(lane, out var cur) && ReferenceEquals(cur, laneCoalescer))
                {
                    _activeLaneCoalescers.Remove(lane);
                }
                if (_activeLaneRequestIds.TryGetValue(lane, out var activeReqId) && activeReqId == clientRequestId)
                {
                    _activeLaneRequestIds.Remove(lane);
                }
                if (_laneCts.TryGetValue(lane, out var curCts) && ReferenceEquals(curCts, laneCts))
                {
                    _laneCts.Remove(lane);
                    curCts.Dispose();
                }
            }
            return;
        }

        // Full single or multi-route translation: cancel prior batch and lane work.
        CancelTranslationWork();
        var batchCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _batchCts = batchCts;
        _activeBatchRequestId = clientRequestId;
        var token = batchCts.Token;
        var runEpoch = Interlocked.Increment(ref _epoch);

        try
        {
            if (count == 1)
            {
                _lastBatch = null;
                var current = TextRouteMenu.ReadCurrent();
                var brandKey = ResolveCurrentSingleBrandKey(current.Profile);
                var profileId = current.Profile?.Id;
                var supportsSummary = _coordinator.EvaluateSummaryCapability(profileId).State == RouteCapabilityState.Available;
                var singleCoalescer = new IncrementalStreamCoalescer(
                    DispatchOnUiThread,
                    payload =>
                    {
                        if (!token.IsCancellationRequested &&
                            (clientRequestId == 0 || _activeBatchRequestId == clientRequestId))
                        {
                            Send(payload, token);
                        }
                    },
                    token);
                _activeBatchCoalescer = singleCoalescer;

                var singleMeta = new UiResult(
                    current.Label,
                    string.Empty,
                    null,
                    Detail: current.Detail,
                    BrandKey: brandKey,
                    SupportsSummary: supportsSummary,
                    ProfileId: profileId);
                var progress = new Progress<TranslationStreamUpdate>(update =>
                {
                    if (token.IsCancellationRequested) return;
                    if (update.Kind is not (TranslationStreamUpdateKind.Delta or TranslationStreamUpdateKind.Reset))
                    {
                        return;
                    }

                    if (update.Kind == TranslationStreamUpdateKind.Reset)
                    {
                        singleCoalescer.FlushImmediateSnapshot(
                            string.Empty,
                            true,
                            (running, seq, fullText, _) => new
                            {
                                Lane = 0,
                                Result = singleMeta with { Text = fullText },
                                Running = running,
                                RequestId = clientRequestId,
                                IsSnapshot = true,
                                Seq = seq,
                            });
                        return;
                    }

                    singleCoalescer.EnqueueDelta(
                        update.Delta,
                        update.DeltaStartOffset,
                        () => update.AccumulatedText,
                        (chunk, offset, totalLen, seq, includeMeta) => new
                        {
                            Lane = 0,
                            Delta = chunk,
                            Offset = offset,
                            TotalLength = totalLen,
                            Seq = seq,
                            Running = true,
                            RequestId = clientRequestId,
                            Meta = includeMeta ? singleMeta : null,
                        },
                        (running, seq, fullText, _) => new
                        {
                            Lane = 0,
                            Result = singleMeta with { Text = fullText },
                            Running = running,
                            RequestId = clientRequestId,
                            IsSnapshot = true,
                            Seq = seq,
                        });
                });

                var result = await _coordinator.TranslateTextAsync(
                    source, from, to, TranslationInputSource.Manual, token,
                    progress: progress, epoch: runEpoch);

                singleCoalescer.Complete();
                if (token.IsCancellationRequested ||
                    (clientRequestId != 0 && _activeBatchRequestId != clientRequestId))
                {
                    return;
                }

                var pairs = SentenceAlignment.TryBuildSafeSentencePairs(source, result.TranslatedText, out var aligned, out _, out _)
                    ? aligned.Select(pair => new SentencePair(pair.Source, pair.Target)).ToArray()
                    : null;

                var singleLabel = string.Equals(current.Label, EngineWording.AutoEngineName, StringComparison.Ordinal) &&
                                  !string.IsNullOrWhiteSpace(result.PipelineLabel)
                    ? result.PipelineLabel
                    : current.Label;
                var uiResult = ToResult(singleLabel, result) with
                {
                    Detail = singleLabel == current.Label ? current.Detail : string.Empty,
                    Pairs = pairs,
                    BrandKey = brandKey,
                    SupportsSummary = supportsSummary,
                    ProfileId = profileId,
                };
                Reply([uiResult], clientRequestId, token);
            }
            else
            {
                _lastBatch = null;
                var routes = ResolveWorkbenchComparisonRoutes();
                if (routes.Count != count)
                {
                    const string message = "多路对比配置已变更，请确认首页选中的引擎后重试。";
                    Reply([new("多路对照", "", message)], clientRequestId, token);
                    return;
                }

                var slotIndexToLane = new Dictionary<int, int>(routes.Count);
                for (var idx = 0; idx < routes.Count; idx++)
                {
                    slotIndexToLane[routes[idx].Index] = idx;
                    var laneCoalescer = new IncrementalStreamCoalescer(
                        DispatchOnUiThread,
                        payload =>
                        {
                            if (!token.IsCancellationRequested &&
                                (clientRequestId == 0 || _activeBatchRequestId == clientRequestId))
                            {
                                Send(payload, token);
                            }
                        },
                        token);
                    _activeLaneCoalescers[idx] = laneCoalescer;
                }

                var progress = new Progress<ComparisonSlotUpdate>(update =>
                {
                    if (token.IsCancellationRequested) return;
                    if (!slotIndexToLane.TryGetValue(update.SlotIndex, out var laneIndex)) return;
                    if (_activeLaneCoalescers.TryGetValue(laneIndex, out var laneCoalescer))
                    {
                        EnqueueComparisonSlotUpdate(laneCoalescer, routes[laneIndex], laneIndex, update, clientRequestId);
                    }
                });

                var batch = await _coordinator.TranslateComparisonTextAsync(
                    source, from, to, TranslationInputSource.Manual,
                    resolvedRoutes: routes, epoch: runEpoch, progress: progress, cancellationToken: token);

                CompleteBatchStreamCoalescers();
                if (!token.IsCancellationRequested &&
                    (clientRequestId == 0 || _activeBatchRequestId == clientRequestId))
                {
                    _lastBatch = batch;
                    ReplyBatch(batch, clientRequestId, token);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            CompleteBatchStreamCoalescers();
        }
        catch (Exception)
        {
            CompleteBatchStreamCoalescers();
            if (!token.IsCancellationRequested &&
                (clientRequestId == 0 || _activeBatchRequestId == clientRequestId))
            {
                Reply([new("翻译", "", "翻译未完成，请检查引擎配置后重试。")], clientRequestId, token);
            }
        }
        finally
        {
            if (ReferenceEquals(_batchCts, batchCts))
            {
                CompleteBatchStreamCoalescers();
                _batchCts = null;
                batchCts.Dispose();
            }
        }
    }

    private void CompleteBatchStreamCoalescers()
    {
        if (_activeBatchCoalescer is not null)
        {
            _activeBatchCoalescer.Complete();
            _activeBatchCoalescer = null;
        }
        foreach (var coalescer in _activeLaneCoalescers.Values)
        {
            coalescer.Complete();
        }
        _activeLaneCoalescers.Clear();
    }

    private void CancelBatchWork(long? requestId)
    {
        if (requestId is { } rid && rid > 0)
        {
            if (_activeBatchRequestId == rid)
            {
                CancelTranslationWork();
                _lastBatch = null;
                Interlocked.Increment(ref _epoch);
                return;
            }
            var matchingLanes = _activeLaneRequestIds
                .Where(kvp => kvp.Value == rid)
                .Select(kvp => kvp.Key)
                .ToArray();
            foreach (var lane in matchingLanes)
            {
                CancelLaneWork(lane, rid);
            }
            return;
        }
        CancelTranslationWork();
        _lastBatch = null;
        Interlocked.Increment(ref _epoch);
    }

    private void CancelLaneWork(int lane, long? requestId)
    {
        if (requestId is { } rid && rid > 0 &&
            (!_activeLaneRequestIds.TryGetValue(lane, out var activeRid) || activeRid != rid))
        {
            return;
        }
        _activeLaneRequestIds.Remove(lane);
        if (_activeLaneCoalescers.Remove(lane, out var coalescer))
        {
            coalescer.Complete();
        }
        if (_laneCts.Remove(lane, out var cts))
        {
            try { cts.Cancel(); }
            catch (ObjectDisposedException) { }
            cts.Dispose();
        }
        Interlocked.Increment(ref _epoch);
    }

    private void CancelTranslationWork()
    {
        _activeBatchRequestId = 0;
        CompleteBatchStreamCoalescers();
        if (_batchCts is not null)
        {
            try { _batchCts.Cancel(); }
            catch (ObjectDisposedException) { }
            _batchCts.Dispose();
            _batchCts = null;
        }
        _activeLaneRequestIds.Clear();
        foreach (var cts in _laneCts.Values)
        {
            try { cts.Cancel(); }
            catch (ObjectDisposedException) { }
            cts.Dispose();
        }
        _laneCts.Clear();
    }

    internal void CancelSummaryWork(string targetKey, long? requestId = null)
    {
        if (!_activeSummaryRequestIds.TryGetValue(targetKey, out var activeId))
        {
            return;
        }
        if (requestId is not null && activeId != requestId.Value)
        {
            return;
        }
        _activeSummaryRequestIds.Remove(targetKey);
        if (_activeSummaryCoalescers.Remove(targetKey, out var coalescer))
        {
            coalescer.Complete();
        }
        if (_summaryCts.Remove(targetKey, out var cts))
        {
            try { cts.Cancel(); }
            catch (ObjectDisposedException) { }
            cts.Dispose();
        }
    }

    internal void CancelAllSummaries(long? requestId = null)
    {
        foreach (var targetKey in _activeSummaryRequestIds.Keys.ToArray())
        {
            CancelSummaryWork(targetKey, requestId);
        }
    }

    private void CancelAllInFlight()
    {
        CancelTranslationWork();
        CancelAllSummaries();
    }

    private static void RecordMaxLong(ref long location, long value)
    {
        long current;
        while (value > (current = Volatile.Read(ref location)))
        {
            if (Interlocked.CompareExchange(ref location, value, current) == current)
            {
                break;
            }
        }
    }

    private IReadOnlyList<ComparisonRouteSnapshot> ResolveWorkbenchComparisonRoutes()
    {
        var configured = ComparisonSettings.NormalizeOrEmpty(ShellSettingsStore.Current.TranslationComparison);
        return configured.IsComparisonActive ? _coordinator.ResolveComparisonRoutes(configured) : [];
    }

    private async Task SendInitPayloadAsync()
    {
        StartupTrace?.Mark(TracePoint.WorkbenchPageReady);
        var snapshotTask = _initialSnapshot;
        _initialSnapshot = null;
        var (statePayload, stamp) = await Task.Run(async () =>
        {
            if (snapshotTask is not null)
            {
                try
                {
                    var (snapshot, earlyStamp) = await snapshotTask.ConfigureAwait(false);
                    if (earlyStamp == CaptureStateSyncStamp()) return (snapshot, earlyStamp);
                }
                catch (Exception) when (!_lifetime.IsCancellationRequested)
                {
                    // Retry if the early read failed.
                }
            }
            var currentStamp = CaptureStateSyncStamp();
            return (BuildStateSnapshot(), currentStamp);
        }, _lifetime.Token);
        if (_lifetime.IsCancellationRequested) return;
        _webReady = true;
        if (IsActive && !_view.IsKeyboardFocusWithin) _view.Focus();
        _lastSyncedStamp = stamp with { Offline = statePayload.OfflineMode };
        if (statePayload.Glossary is not null)
        {
            Volatile.Write(ref _lastSentGlossaryRevision, stamp.GlossaryRev);
        }
        var sources = LanguageCatalog.Sources.Select(s => new { tag = s.Tag, displayName = s.DisplayName }).ToArray();
        var targets = LanguageCatalog.Targets.Select(t => new { tag = t.Tag, displayName = t.DisplayName }).ToArray();
        var hotkeys = CompactWebUiHost.BuildHotkeysSnapshot();
        _lastSentHotkeys = hotkeys;

        var initialSurface = _pendingSurface ?? "workbench";
        StartupTrace?.Mark(TracePoint.WorkbenchInitSent);
        Send(new
        {
            type = "init",
            theme = ThemeService.IsDark ? "dark" : "light",
            highContrast = ThemeService.HighContrastTestOverride ?? SystemParameters.HighContrast,
            offlineMode = statePayload.OfflineMode,
            sources,
            targets,
            defaultSrcLang = LanguageCatalog.Auto,
            defaultTgtLang = "zh-CN",
            styles = statePayload.Styles,
            activeStyleId = statePayload.ActiveStyleId,
            styleSupport = statePayload.StyleSupport,
            engines = statePayload.Engines,
            activeEngineKey = statePayload.ActiveEngineKey,
            comparisonRoutes = statePayload.ComparisonRoutes,
            glossary = statePayload.Glossary ?? [],
            defaultRoutes = statePayload.WbRoutes,
            wbRoutes = statePayload.WbRoutes,
            maxComparisonEngines = ComparisonSettings.MaxEngines,
            hotkeys = SerializeHotkeysSnapshot(hotkeys),
            windowMaximized = WindowState == WindowState.Maximized,
            initialSurface,
            initialEnginesView = _pendingSurface == "settings" ? _pendingSettingsTab : _pendingEnginesView,
            initialCustomApiDraft = SerializeCustomApiDraft(_pendingCustomApiDraft),
            shortcutConflict = _shortcutConflict,
        }, _lifetime.Token);
        _pendingEnginesView = null;
        _pendingSettingsTab = null;
        _pendingCustomApiDraft = null;
        if (_pendingHandoff is { } handoff)
        {
            _pendingHandoff = null;
            SendWorkbenchHandoff(handoff);
            if (!string.Equals(initialSurface, "workbench", StringComparison.Ordinal))
            {
                Send(new
                {
                    type = "surface",
                    surface = initialSurface,
                    view = (string?)null,
                    customApiDraft = (object?)null,
                }, _lifetime.Token);
            }
        }
    }

    private void PushStateSync(bool retranslate, bool force = true, long engineSeq = 0, string? engineError = null)
    {
        var currentStamp = CaptureStateSyncStamp();
        if (!force && !retranslate && _lastSyncedStamp == currentStamp)
        {
            return;
        }
        var includeGlossary = currentStamp.GlossaryRev != Volatile.Read(ref _lastSentGlossaryRevision);
        var snapshot = BuildStateSnapshot(includeGlossary);
        SendStateSnapshot(snapshot, currentStamp, retranslate, engineSeq, engineError);
    }

    private async Task PushStateSyncAsync(bool retranslate, bool force = false, long engineSeq = 0, string? engineError = null)
    {
        try
        {
            var lastSynced = _lastSyncedStamp;
            var startEpoch = Volatile.Read(ref _stateSyncEpoch);
            var lastGlossaryRev = Volatile.Read(ref _lastSentGlossaryRevision);
            var (snapshot, currentStamp) = await Task.Run(() =>
            {
                var stamp = CaptureStateSyncStamp();
                var payload = force || retranslate || lastSynced != stamp
                    ? BuildStateSnapshot(includeGlossary: stamp.GlossaryRev != lastGlossaryRev)
                    : null;
                return (payload, stamp);
            }, _lifetime.Token).ConfigureAwait(false);
            if (snapshot is null || _lifetime.IsCancellationRequested || _isClosed)
            {
                return;
            }
            await Dispatcher.InvokeAsync(() =>
            {
                if (_lifetime.IsCancellationRequested || _isClosed)
                {
                    return;
                }
                if (engineSeq == 0 && Volatile.Read(ref _stateSyncEpoch) != startEpoch)
                {
                    return;
                }
                SendStateSnapshot(snapshot, currentStamp, retranslate, engineSeq, engineError);
            });
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (engineSeq == 0 && !force)
        {
            DiagnosticsLog.Log(exception, DiagnosticsLog.DiagnosticsStage.Settings);
        }
    }

    private void SendStateSnapshot(
        StateSnapshot snapshot,
        (int ProfileRev, int CustomRev, int GlossaryRev, int ShellRev, int StyleRev, bool Offline) currentStamp,
        bool retranslate,
        long engineSeq,
        string? engineError)
    {
        Interlocked.Increment(ref _stateSyncEpoch);
        _lastSyncedStamp = currentStamp with { Offline = snapshot.OfflineMode };
        if (snapshot.Glossary is not null)
        {
            Volatile.Write(ref _lastSentGlossaryRevision, currentStamp.GlossaryRev);
        }
        var hotkeys = CompactWebUiHost.BuildHotkeysSnapshot();
        _lastSentHotkeys = hotkeys;
        Send(new
        {
            type = "stateSync",
            offlineMode = snapshot.OfflineMode,
            styles = snapshot.Styles,
            activeStyleId = snapshot.ActiveStyleId,
            styleSupport = snapshot.StyleSupport,
            engines = snapshot.Engines,
            activeEngineKey = snapshot.ActiveEngineKey,
            comparisonRoutes = snapshot.ComparisonRoutes,
            glossary = snapshot.Glossary,
            wbRoutes = snapshot.WbRoutes,
            maxComparisonEngines = ComparisonSettings.MaxEngines,
            engineSeq,
            engineError,
            hotkeys = SerializeHotkeysSnapshot(hotkeys),
            retranslate,
        }, _lifetime.Token);
    }

    private static object SerializeHotkeysSnapshot(WebUiHotkeysSnapshot h) => new
    {
        translate = new { modifiers = h.Translate.Modifiers, virtualKey = h.Translate.VirtualKey },
        speak = new { modifiers = h.Speak.Modifiers, virtualKey = h.Speak.VirtualKey },
        model = new { modifiers = h.Model.Modifiers, virtualKey = h.Model.VirtualKey },
        style = new { modifiers = h.Style.Modifiers, virtualKey = h.Style.VirtualKey },
        swap = new { modifiers = h.Swap.Modifiers, virtualKey = h.Swap.VirtualKey },
        settings = new { modifiers = h.Settings.Modifiers, virtualKey = h.Settings.VirtualKey },
        workbench = new { modifiers = h.Workbench.Modifiers, virtualKey = h.Workbench.VirtualKey },
        library = new { modifiers = h.Library.Modifiers, virtualKey = h.Library.VirtualKey },
        engines = new { modifiers = h.Engines.Modifiers, virtualKey = h.Engines.VirtualKey },
        copyResult = new { modifiers = h.CopyResult.Modifiers, virtualKey = h.CopyResult.VirtualKey },
        retry = new { modifiers = h.Retry.Modifiers, virtualKey = h.Retry.VirtualKey },
        star = new { modifiers = h.Star.Modifiers, virtualKey = h.Star.VirtualKey },
        clear = new { modifiers = h.Clear.Modifiers, virtualKey = h.Clear.VirtualKey },
        theme = new { modifiers = h.Theme.Modifiers, virtualKey = h.Theme.VirtualKey },
    };

    private (int ProfileRev, int CustomRev, int GlossaryRev, int ShellRev, int StyleRev, bool Offline) CaptureStateSyncStamp()
    {
        var offline = false;
        try
        {
            var settings = _coordinator.GetCurrentSettings();
            offline = settings.SafeDevMode || !settings.NetworkEnabled;
        }
        catch
        {
        }
        return (
            ProfileManager.Revision,
            CustomTranslationApi.Revision,
            GlossaryStore.Revision,
            Volatile.Read(ref _shellSettingsVersion),
            Volatile.Read(ref _styleVersion),
            offline);
    }

    private StateSnapshot BuildStateSnapshot(bool includeGlossary = true)
    {
        var settings = _coordinator.GetCurrentSettings();
        var offlineMode = settings.SafeDevMode || !settings.NetworkEnabled;

        object[] styles = [];
        var activeStyleId = TranslationStyleMenu.FaithfulTemplateId;
        try
        {
            styles = CoreBridge.ListPromptTemplates()
                .Where(t => t.Enabled)
                .Select(t => (object)new
                {
                    id = t.Id,
                    label = TranslationStyleMenu.ShortLabel(t),
                    description = t.Description ?? string.Empty,
                })
                .ToArray();
            activeStyleId = CoreBridge.GetActivePromptTemplate().Id;
        }
        catch
        {
        }

        var styleSupport = TranslationStyleMenu.ProbeNextTextRoute().ToString();

        var engines = new List<object>();
        var activeEngineKey = string.Empty;
        try
        {
            var config = ProfileManager.Load();
            var shell = ShellSettingsStore.Current;
            var customApis = CustomTranslationApi.LoadAll();

            foreach (var profile in config.Profiles.Where(p => p.SupportsText && p.IsEnabled))
            {
                var shortName = TextRouteMenu.ShortName(profile);
                var model = string.IsNullOrWhiteSpace(TextRouteMenu.ModelName(profile))
                    ? "默认模型"
                    : TextRouteMenu.CompactModelName(TextRouteMenu.ModelName(profile));
                var label = $"{shortName} · {model}";
                var key = $"Profile:{profile.Id}";
                var supportsSummary = _coordinator.EvaluateSummaryCapability(profile.Id).State == RouteCapabilityState.Available;
                engines.Add(new
                {
                    key,
                    kind = "Profile",
                    id = profile.Id,
                    shortName,
                    modelTag = model,
                    label,
                    brandKey = ResolveBrandKeyForProfile(profile),
                    supportsSummary,
                    selectableInComparison = true,
                });
            }

            foreach (var custom in customApis.Where(c => c.IsEnabled && !string.IsNullOrWhiteSpace(c.Endpoint)))
            {
                var name = string.IsNullOrWhiteSpace(custom.Name) ? "自定义 API" : custom.Name.Trim();
                engines.Add(new
                {
                    key = $"CustomApi:{custom.Id}",
                    kind = "CustomApi",
                    id = custom.Id,
                    shortName = name,
                    modelTag = "自定义 API",
                    label = $"{name} · 自定义 API",
                    brandKey = ResolveBrandKeyForCustom(name, custom.Endpoint),
                    supportsSummary = false,
                    selectableInComparison = true,
                });
            }

            if (shell.FreeEngineConsent != FreeEngineConsent.Denied)
            {
                foreach (var fp in new[]
                         {
                             FreeEngineProvider.Auto,
                             FreeEngineProvider.Google,
                             FreeEngineProvider.Bing,

                             FreeEngineProvider.MyMemory,
                             FreeEngineProvider.Yandex,
                             FreeEngineProvider.Tencent,
                             FreeEngineProvider.Volcengine,
                         })
                {
                    if (shell.IsFreeRouteDisabled(fp))
                    {
                        continue;
                    }
                    var shortName = EngineWording.NameFor(fp);
                    engines.Add(new
                    {
                        key = $"FreeProvider:{fp}",
                        kind = "FreeProvider",
                        id = fp.ToString(),
                        shortName,
                        modelTag = "公共翻译",
                        label = $"{shortName} · 公共翻译",
                        brandKey = ResolveBrandKeyForFree(fp),
                        supportsSummary = false,
                        selectableInComparison = ComparisonEngineRef.IsSupportedFreeProvider(fp),
                    });
                }
            }

            if (!config.PreferFreeEngine && config.TryGetActiveProfile() is { } active)
            {
                activeEngineKey = $"Profile:{active.Id}";
            }
            else if (shell.FreeEngineProvider == FreeEngineProvider.Custom)
            {
                activeEngineKey = $"CustomApi:{shell.ActiveCustomTranslationApiId}";
            }
            else
            {
                activeEngineKey = $"FreeProvider:{shell.FreeEngineProvider}";
            }
        }
        catch
        {
        }

        object[] comparisonRoutes = [];
        try
        {
            comparisonRoutes = ResolveWorkbenchComparisonRoutes()
                .Select(r => (object)new
                {
                    canonicalKey = ToWorkbenchEngineKey(r.Reference),
                    displayName = r.DisplayName,
                    shortDetail = r.ShortDetail,
                    brandKey = ResolveBrandKeyForRoute(r),
                    standby = !r.Reference.AutoExpand && r.BlockError is null,
                    supportsSummary = r.SupportsSummary,
                    profileId = r.Profile?.Id,
                })
                .ToArray();
        }
        catch
        {
        }

        object[]? glossary = null;
        if (includeGlossary)
        {
            glossary = [];
            try
            {
                glossary = GlossaryStore.Load()
                    .Select(g => (object)new
                    {
                        sourceTerm = g.SourceTerm,
                        targetTerm = g.TargetTerm,
                        keepOriginal = g.KeepOriginal,
                        enabled = g.Enabled,
                    })
                    .ToArray();
            }
            catch
            {
            }
        }

        var wbRoutes = 1;
        try
        {
            var shell = ShellSettingsStore.Current;
            var comparison = ComparisonSettings.NormalizeOrEmpty(shell.TranslationComparison);
            if (comparison.IsComparisonActive)
            {
                wbRoutes = Math.Clamp(comparison.Engines?.Count ?? ComparisonSettings.MinActiveEngines, ComparisonSettings.MinActiveEngines, ComparisonSettings.MaxEngines);
            }
        }
        catch
        {
        }

        return new StateSnapshot(offlineMode, styles, activeStyleId, styleSupport, engines.ToArray(), activeEngineKey, comparisonRoutes, glossary, wbRoutes);
    }

    private bool TryUpdateSlotSession(
        long expectedEpoch,
        int lane,
        string expectedCanonicalKey,
        TranslationSession resultSession,
        out ComparisonBatchResult updatedBatch)
    {
        if (_lastBatch is not { } current ||
            current.Epoch != expectedEpoch ||
            lane < 0 ||
            lane >= current.Routes.Count ||
            lane >= current.SlotSessions.Count ||
            !string.Equals(current.Routes[lane].Reference.CanonicalKey, expectedCanonicalKey, StringComparison.Ordinal))
        {
            updatedBatch = default!;
            return false;
        }

        var sessions = current.SlotSessions.ToArray();
        sessions[lane] = resultSession;
        updatedBatch = current with
        {
            SlotSessions = sessions,
            HistoryCommitted = current.HistoryCommitted || resultSession.HistoryCommitted,
        };
        _lastBatch = updatedBatch;
        return true;
    }

    private void ReplyBatch(ComparisonBatchResult batch, long requestId, CancellationToken token) =>
        Reply(batch.Routes.Select((route, index) =>
        {
            var session = index < batch.SlotSessions.Count ? batch.SlotSessions[index] : null;
            var standby = !route.Reference.AutoExpand &&
                (session is null ? route.BlockError is null : session.Stage == TranslationSessionStage.Created);
            return ToComparisonResult(route, session, session?.TranslatedText ?? string.Empty, standby);
        }).ToArray(), requestId, token);

    private static UiResult ToComparisonResult(
        ComparisonRouteSnapshot route,
        TranslationSession? session,
        string textOverride,
        bool standby)
    {
        var label = route.FreeProvider == FreeEngineProvider.Auto &&
                    !string.IsNullOrWhiteSpace(session?.PipelineLabel)
            ? session.PipelineLabel
            : route.DisplayName;
        var detail = route.FreeProvider == FreeEngineProvider.Auto &&
                     !string.Equals(label, route.DisplayName, StringComparison.Ordinal)
            ? string.Empty
            : route.ShortDetail;
        return ToResult(label, session) with
        {
            Text = string.IsNullOrEmpty(textOverride) ? (session?.TranslatedText ?? string.Empty) : textOverride,
            Detail = detail,
            Standby = standby,
            BrandKey = ResolveBrandKeyForRoute(route),
            SupportsSummary = route.SupportsSummary,
            ProfileId = route.Profile?.Id,
        };
    }

    private static UiResult ToResult(string label, TranslationSession? session)
    {
        var errorOrHint = session?.Error?.Message;
        if (string.IsNullOrWhiteSpace(errorOrHint))
        {
            if (session?.Stage == TranslationSessionStage.Cancelled)
            {
                errorOrHint = "已取消";
            }
            else if (session?.Stage == TranslationSessionStage.Partial)
            {
                var hasText = !string.IsNullOrWhiteSpace(session.TranslatedText);
                var status = TranslationStatusText.Resolve(session.Stage, hasText, null, session.Warnings);
                errorOrHint = TranslationStatusText.FailureReason(session.Warnings)
                    ?? status.BannerText
                    ?? (session.Warnings.Count > 0 ? string.Join(" ", session.Warnings) : "输出截断，内容不完整");
            }
        }

        return new(
            label,
            session?.TranslatedText ?? string.Empty,
            errorOrHint,
            ElapsedMs: (long)(session?.Timing.TotalElapsedMs ?? 0),
            IsPartial: session?.Stage == TranslationSessionStage.Partial,
            IsCancelled: session?.Stage == TranslationSessionStage.Cancelled,
            IsMarkdown: session?.Stage == TranslationSessionStage.Completed && !string.IsNullOrWhiteSpace(session.TranslatedText));
    }

    private static string ResolveCurrentSingleBrandKey(ProviderProfile? profile)
    {
        if (profile is not null)
        {
            return ResolveBrandKeyForProfile(profile);
        }
        var shell = ShellSettingsStore.Current;
        if (shell.FreeEngineProvider == FreeEngineProvider.Custom)
        {
            var custom = CustomTranslationApi.LoadActive(shell.ActiveCustomTranslationApiId);
            return ResolveBrandKeyForCustom(custom.Name, custom.Endpoint);
        }
        return ResolveBrandKeyForFree(shell.FreeEngineProvider);
    }

    private static string ResolveBrandKeyForTransferItem(ComparisonSlotTransferItem item)
    {
        switch (item.Reference.Kind)
        {
            case ComparisonEngineKind.FreeProvider when Enum.TryParse<FreeEngineProvider>(item.Reference.Id, true, out var fp):
                return ResolveBrandKeyForFree(fp);
            case ComparisonEngineKind.CustomApi:
                try
                {
                    var saved = CustomTranslationApi.LoadAll()
                        .FirstOrDefault(c => string.Equals(c.Id, item.Reference.Id, StringComparison.Ordinal));
                    if (saved is not null)
                    {
                        return ResolveBrandKeyForCustom(saved.Name, saved.Endpoint);
                    }
                }
                catch
                {
                }
                return ResolveBrandKeyForCustom(item.EngineName, item.ShortDetail);
            case ComparisonEngineKind.Profile:
                try
                {
                    var profile = ProfileManager.Load().Profiles
                        .FirstOrDefault(p => string.Equals(p.Id, item.Reference.Id, StringComparison.Ordinal));
                    if (profile is not null)
                    {
                        return ResolveBrandKeyForProfile(profile, item.ShortDetail);
                    }
                }
                catch
                {
                }
                return CompactWebUiHost.ResolveBrandKeyFromText($"{item.EngineName} {item.ShortDetail}");
            default:
                return CompactWebUiHost.ResolveBrandKeyFromText($"{item.EngineName} {item.ShortDetail}");
        }
    }

    private static string ToWorkbenchEngineKey(ComparisonEngineRef reference) =>
        reference.Kind switch
        {
            ComparisonEngineKind.Profile => $"Profile:{reference.Id}",
            ComparisonEngineKind.CustomApi => $"CustomApi:{reference.Id}",
            ComparisonEngineKind.FreeProvider when Enum.TryParse<FreeEngineProvider>(reference.Id, true, out var fp) => $"FreeProvider:{fp}",
            _ => reference.CanonicalKey,
        };

    private static string ResolveBrandKeyForRoute(ComparisonRouteSnapshot route)
    {
        if (route.Profile is not null) return ResolveBrandKeyForProfile(route.Profile, route.ShortDetail);
        if (route.FreeProvider is { } fp) return ResolveBrandKeyForFree(fp);
        if (route.CustomApi is not null) return ResolveBrandKeyForCustom(route.CustomApi.Name, route.CustomApi.Endpoint);
        return "custom";
    }

    private static string ResolveBrandKeyForFree(FreeEngineProvider provider) =>
        CompactWebUiHost.ResolveBrandKeyForFree(provider);

    private static string ResolveBrandKeyForCustom(string? name, string? endpoint) =>
        CompactWebUiHost.ResolveBrandKeyForCustom(name, endpoint);

    private static string ResolveBrandKeyForProfile(ProviderProfile profile, string? detail = null) =>
        CompactWebUiHost.ResolveBrandKeyForProfile(profile, detail);

    private void Reply(UiResult[] results, long requestId, CancellationToken token) =>
        Send(new { type = "translationResult", requestId, results }, token);

    private void Send<T>(T payload, CancellationToken token)
    {
        if (!token.IsCancellationRequested)
            PostWebMessage(JsonSerializer.Serialize(payload), token);
    }

    private void PostWebMessage(string json, CancellationToken token, bool allowResume = false)
    {
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(() => PostWebMessage(json, token, allowResume));
            return;
        }

        if (token.IsCancellationRequested || _initializationFailedRaised || _viewDisposed || _view.CoreWebView2 is not { } core)
            return;

        try
        {
            if (core.IsSuspended)
            {
                if (!allowResume && !IsVisible)
                    return;
                core.Resume();
            }
            core.PostWebMessageAsJson(json);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            // The renderer can exit between the lifecycle check and the post.
        }
    }

    private void DispatchOnUiThread(Action action)
    {
        if (_lifetime.IsCancellationRequested) return;
        if (Dispatcher.CheckAccess())
        {
            action();
            return;
        }
        _ = Dispatcher.BeginInvoke(action);
    }

    private static void EnqueueComparisonSlotUpdate(
        IncrementalStreamCoalescer laneCoalescer,
        ComparisonRouteSnapshot route,
        int laneIndex,
        ComparisonSlotUpdate update,
        long clientRequestId)
    {
        var running = update.Stage is ComparisonSlotStage.Waiting or ComparisonSlotStage.Streaming;
        if (update.Stage == ComparisonSlotStage.Streaming && update.StreamUpdate is { } streamUpdate)
        {
            if (streamUpdate.Kind == TranslationStreamUpdateKind.Reset)
            {
                laneCoalescer.FlushImmediateSnapshot(
                    string.Empty,
                    running,
                    (isRunning, seq, fullText, _) => new
                    {
                        Lane = laneIndex,
                        Result = ToComparisonResult(route, update.TerminalSession, fullText, false),
                        Running = isRunning,
                        RequestId = clientRequestId,
                        IsSnapshot = true,
                        Seq = seq,
                    });
                return;
            }

            if (streamUpdate.Kind == TranslationStreamUpdateKind.Delta)
            {
                var laneMeta = ToComparisonResult(route, update.TerminalSession, string.Empty, false);
                laneCoalescer.EnqueueDelta(
                    streamUpdate.Delta,
                    streamUpdate.DeltaStartOffset,
                    () => streamUpdate.AccumulatedText,
                    (chunk, offset, totalLen, seq, includeMeta) => new
                    {
                        Lane = laneIndex,
                        Delta = chunk,
                        Offset = offset,
                        TotalLength = totalLen,
                        Seq = seq,
                        Running = true,
                        RequestId = clientRequestId,
                        Meta = includeMeta ? laneMeta : null,
                    },
                    (isRunning, seq, fullText, _) => new
                    {
                        Lane = laneIndex,
                        Result = ToComparisonResult(route, update.TerminalSession, fullText, false),
                        Running = isRunning,
                        RequestId = clientRequestId,
                        IsSnapshot = true,
                        Seq = seq,
                    });
                return;
            }
        }

        var snapshotResult = ToComparisonResult(
            route,
            update.TerminalSession,
            update.TerminalSession?.TranslatedText ?? string.Empty,
            update.Stage == ComparisonSlotStage.Standby);
        laneCoalescer.FlushImmediateSnapshot(
            snapshotResult.Text,
            running,
            (isRunning, seq, fullText, _) => new
            {
                Lane = laneIndex,
                Result = snapshotResult with { Text = fullText },
                Running = isRunning,
                RequestId = clientRequestId,
                IsSnapshot = true,
                Seq = seq,
            });
    }

    private sealed record StateSnapshot(
        bool OfflineMode,
        object[] Styles,
        string ActiveStyleId,
        string StyleSupport,
        object[] Engines,
        string ActiveEngineKey,
        object[] ComparisonRoutes,
        object[]? Glossary,
        int WbRoutes);

    private sealed record SentencePair(string Source, string Target);

    private sealed record UiResult(
        string Label,
        string Text,
        string? Error,
        string? Detail = null,
        bool Standby = false,
        SentencePair[]? Pairs = null,
        string BrandKey = "custom",
        long ElapsedMs = 0,
        bool SupportsSummary = false,
        string? ProfileId = null,
        bool IsPartial = false,
        bool IsCancelled = false,
        bool IsMarkdown = false);
}
