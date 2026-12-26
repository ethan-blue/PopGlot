using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using PopGlot.Windows.Services;

namespace PopGlot.Windows;

public partial class App : Application
{
    // The isolated resource-only WPF harness must not claim production
    // single-instance state, register hotkeys, or perform startup network work.
    // Internal and false in every normal application/measurement process.
    internal static bool SuppressStartupForTests { get; set; }

    private const string InstanceMutexName = @"Local\PopGlot.SingleInstance";
    private const string ShowWindowSignalName = @"Local\PopGlot.ShowWindow";
    // The data root is selected in OnStartup, after Application construction.
    // Loading here would read/quarantine user files before smoke isolation.
    private readonly Lazy<HistoryStore> _history = new(static () => new HistoryStore());
    private readonly Lazy<VocabularyStore> _vocabulary = new(static () => new VocabularyStore());
    private readonly ClipboardSelectionService _selectionService =
        new(new WindowsSelectionClipboardAdapter());

    private Mutex? _instanceMutex;
    private EventWaitHandle? _showSignal;
    private RegisteredWaitHandle? _showSignalRegistration;
    private Forms.NotifyIcon? _trayIcon;
    private Forms.ContextMenuStrip? _trayMenu;
    private Drawing.Icon? _trayIconImage;
    private HotkeyService? _hotkeys;
    /// <summary>
    /// Dedup state for hotkey-failure surfacing: one failure cycle (first
    /// failure until recovery) balloons at most once, a changed detail only
    /// refreshes the status surfaces, and recovery re-arms notification.
    /// </summary>
    private readonly HotkeyFailureCoordinator _hotkeyFailure = new();

    /// <summary>
    /// Set by the RegistrationFailed handler for the duration of the CURRENT
    /// registration attempt, so <see cref="TryApplyShellSettings"/> can tell
    /// a service-reported failure (the event already carried the honest
    /// combined detail) from one only the App can report. UI-thread only:
    /// two attempts can never interleave.
    /// </summary>
    private bool _hotkeyFailureReportedThisAttempt;
    private WebWorkbenchWindow? _webWorkbench;
    private FirstRunWindow? _onboardingWindow;
    private bool _webWorkbenchUnavailable;
    private TranslationPanelWindow? _activePanel;
    private CaptureOverlayWindow? _activeOverlay;
    private RegionHighlightWindow? _activeHighlight;
    private QuickSearchWindow? _activeQuickSearch;
    private FloatingTriggerWindow? _activeFloatingTrigger;
    private nint _lastSelectionSourceWindow;
    private bool _fixedRegionCaptureInFlight;
    private bool _desktopSnapshotInFlight;

    private enum IdleReclaimStage
    {
        None,
        InitialBackgroundTrim,
        SoftPending,
        DeepPending,
        DeepCompleted,
    }

    private System.Windows.Threading.DispatcherTimer? _idleReclaimTimer;
    private IdleReclaimStage _idleReclaimStage = IdleReclaimStage.None;
    private bool _idleReclaimRunning;
    private (string Source, string From, string To, string Surface)? _savedWorkbenchDraft;
    private int? _softIdleOverrideSeconds;
    private int? _deepIdleOverrideSeconds;
    private bool _displaySettingsSubscribed;
    private static bool _softwareRenderModeApplied;

    private static void EnsureSoftwareRenderMode()
    {
        if (_softwareRenderModeApplied)
        {
            return;
        }
        _softwareRenderModeApplied = true;
        // Invoke before ThemeService.Apply / HotkeyService (HwndSource) and
        // any WPF Window creation in normal, --measure-wake, and
        // --measure-resident runs — while skipping --smoke-startup — so the
        // ~160 MiB D3D9 GPU driver stack never loads into PopGlot.exe without
        // penalizing the --smoke-startup P50 boot gate.
        if (!string.Equals(
            Environment.GetEnvironmentVariable("POPGLOT_WPF_HARDWARE_RENDER"),
            "1",
            StringComparison.Ordinal))
        {
            System.Windows.Media.RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        }
    }
    internal static SessionStore SharedSessionStore { get; } = new();
    /// <summary>
    /// N01: a session-store rejection that no visible surface can report
    /// (the window is already closing or hidden) is recorded in the bounded
    /// diagnostics log. C03 keeps entries structured — the reason travels
    /// only as the exception message/context, never as free-form log text.
    /// </summary>
    internal static void LogSessionStoreRejection(string? rejectionReason) =>
        DiagnosticsLog.Log(
            new InvalidOperationException(
                $"SessionStore.TryStore rejected snapshot: {rejectionReason ?? "unspecified"}"),
            DiagnosticsLog.DiagnosticsStage.Translation);

    private ShellSettings _shellSettings = ShellSettings.Default;

    internal static string DomesticBypassNoProxy => ProxyHttpClientFactory.DomesticNoProxyList;

    /// <summary>
    /// Validates a custom proxy URL against the Rust core's contract
    /// (http/https/socks5/socks5h with explicit scheme, host, no path/query/fragment).
    /// </summary>
    internal static bool TryValidateCustomProxyUrl(string? raw, out string? normalizedUrl)
    {
        normalizedUrl = null;
        if (!ProxyHttpClientFactory.TryParseProxyUri(raw, out _))
        {
            return false;
        }

        normalizedUrl = raw!.Trim().TrimEnd('/');
        return true;
    }

    private static bool IsActiveRouteBuiltInFree()
    {
        try
        {
            var coreSettings = OutboundPolicy.TryResolveLiveSettings();
            if (coreSettings is null)
            {
                return false;
            }
            var (textRoute, _) = ProfileManager.ResolveRoutes();
            var textApiKey = textRoute is null
                ? null
                : (CredentialStore.HasApiKey(textRoute.CredentialTarget) ? TextRouteMenu.KeyPresent : null);
            var textRuntimeSettings = textRoute?.Profile.ToProviderSettings(coreSettings);
            var capability = TranslationCoordinator.ResolveTextRouteCapability(
                textRuntimeSettings, textApiKey, coreSettings, textRoute?.Profile);
            return !capability.HasConfiguredProvider && !capability.ConfiguredButUnsupported;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Synchronizes ShellSettings proxy preferences into the Rust core immediately
    /// without requiring an app restart. Invalid custom URLs fall back safely to System.
    /// </summary>
    internal static void SyncNetworkProxyToCore(ShellSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var noProxy = settings.ProxyBypassDomesticRoutes ? DomesticBypassNoProxy : null;
        string mode;
        string? proxyUrl = null;
        switch (settings.NetworkProxyMode)
        {
            case NetworkProxyMode.Direct:
                mode = "Direct";
                break;
            case NetworkProxyMode.Custom:
                if (TryValidateCustomProxyUrl(settings.CustomProxyUrl, out var validUrl))
                {
                    mode = "Custom";
                    proxyUrl = validUrl;
                }
                else
                {
                    mode = "System";
                }
                break;
            case NetworkProxyMode.System:
            default:
                mode = "System";
                break;
        }

        try
        {
            CoreBridge.ConfigureNetworkProxy(mode, proxyUrl, settings.ProxyBypassLocal, noProxy);
        }
        catch (Exception)
        {
            // Standalone UI test hosts or transient FFI unavailability must not break UI flows.
        }
    }

    private static (string markerPath, string dataDir)? ReadSmokeMarkerPath(string[] args)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (!args[i].Equals("--smoke-startup", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            var markerPath = args[i + 1];
            var dataDir = i + 2 < args.Length && !args[i + 2].StartsWith("--", StringComparison.Ordinal)
                ? args[i + 2]
                : Path.Combine(Path.GetTempPath(), $"popglot-smoke-{Guid.NewGuid():N}");
            return (markerPath, dataDir);
        }
        return null;
    }

    /// <summary>
    /// Executes the real startup sequence against an isolated data directory
    /// and records when the tray became usable. Deliberately runs the same
    /// steps as a normal launch — this is a measurement mode, not a shortcut.
    /// </summary>
    private void RunStartupSmoke(string markerPath, string dataDir)
    {
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        string? failure = null;
        var hotkeysRegistered = false;
        try
        {
            // C09: the smoke run is a measurement instance — the data root
            // override alone is not isolation, so credentials also stay in
            // memory and the registry self-heal never runs here.
            StoragePaths.RootOverride = dataDir;
            CredentialStore.OverrideVault = new Services.MemoryCredentialVault();
            _shellSettings = ShellSettingsStore.Load();
            InterfaceKeys.Apply(_shellSettings);
            ThemeService.Apply(_shellSettings.Theme);
            CoreBridge.Initialize();
            SyncNetworkProxyToCore(_shellSettings);
            _hotkeys = new HotkeyService();
            _hotkeys.Pressed += (_, action) => HandleHotkey(action);
            // C09: production readiness includes the hotkeys ACTUALLY being
            // registered — creating the service object is not enough. The
            // marker records the real registration outcome.
            hotkeysRegistered = _hotkeys.TryRegisterSafeDefaults(_shellSettings, out _shellSettings, out var hotkeyConflict, out _);
            CreateTrayIcon();
            if (!hotkeysRegistered)
            {
                failure = $"hotkey registration failed: {hotkeyConflict ?? "unknown conflict"}";
            }
        }
        catch (Exception exception)
        {
            failure = $"{exception.GetType().Name}: {exception.Message}";
        }
        stopwatch.Stop();

        try
        {
            var payload = System.Text.Json.JsonSerializer.Serialize(new
            {
                trayAvailableMs = stopwatch.ElapsedMilliseconds,
                hotkeysRegistered,
                failure,
                startedUtc = DateTimeOffset.UtcNow,
                version = typeof(App).Assembly.GetName().Version?.ToString(),
            });
            File.WriteAllText(markerPath, payload);
        }
        catch
        {
            // A marker write failure must not keep the process alive.
        }
        Shutdown(failure is null ? 0 : 1);
    }

    // ================= Wake measurement (P02) =================

    internal sealed record WakeMeasureArgs(
        string MarkerPath, string DataDir, string Scenario, int DelaySeconds, int Samples);

    private sealed record WakeProcessMemoryEntry(
        int Pid,
        string Kind,
        string Name,
        long WorkingSetBytes,
        long PrivateBytes);

    private sealed record WakeProcessTreeMemorySnapshot(
        int AppPid,
        long? AppWorkingSetBytes,
        long? AppPrivateBytes,
        uint? BrowserPid,
        string IdentificationMethod,
        int WebView2ProcessCount,
        long? WebView2BrowserWorkingSetBytes,
        long? WebView2BrowserPrivateBytes,
        long? WebView2RendererWorkingSetBytes,
        long? WebView2RendererPrivateBytes,
        long? WebView2OtherWorkingSetBytes,
        long? WebView2OtherPrivateBytes,
        long? WebView2TotalWorkingSetBytes,
        long? WebView2TotalPrivateBytes,
        long? TotalTreeWorkingSetBytes,
        long? TotalTreePrivateBytes,
        IReadOnlyList<WakeProcessMemoryEntry> WebView2Processes);

    private sealed record WakeInputProbeResult(
        bool Ok,
        bool BridgeReady,
        bool InputEditable,
        string InputElementId,
        long? ReadyTicks,
        double? ProbeDurationMs,
        bool RafObserved,
        long? FirstFrameTicks,
        string? FailureReason);

    internal static WakeMeasureArgs? ReadWakeMeasureArgs(string[] args)
    {
        var markerPath = (string?)null;
        var dataDir = (string?)null;
        var scenario = "warm-wake";
        var delaySeconds = 1;
        var samples = 30;
        for (var i = 0; i < args.Length; i++)
        {
            if (!args[i].Equals("--measure-wake", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (i + 1 >= args.Length)
            {
                return null;
            }
            markerPath = args[i + 1];
            if (i + 2 < args.Length && !args[i + 2].StartsWith("--", StringComparison.Ordinal))
            {
                dataDir = args[i + 2];
            }
            for (var j = i + 2; j < args.Length; j++)
            {
                if (args[j].Equals("--scenario", StringComparison.OrdinalIgnoreCase) && j + 1 < args.Length)
                {
                    scenario = args[j + 1];
                }
                else if (args[j].Equals("--delay", StringComparison.OrdinalIgnoreCase) && j + 1 < args.Length &&
                         int.TryParse(args[j + 1], out var parsedDelay))
                {
                    delaySeconds = Math.Clamp(parsedDelay, 0, 3600);
                }
                else if (args[j].Equals("--samples", StringComparison.OrdinalIgnoreCase) && j + 1 < args.Length &&
                         int.TryParse(args[j + 1], out var parsedSamples))
                {
                    samples = Math.Clamp(parsedSamples, 1, 200);
                }
            }
            break;
        }
        if (markerPath is null)
        {
            return null;
        }
        if (scenario is not ("first-open" or "warm-wake"))
        {
            return null;
        }
        return new WakeMeasureArgs(
            markerPath,
            dataDir ?? Path.Combine(Path.GetTempPath(), $"popglot-wake-{Guid.NewGuid():N}"),
            scenario,
            delaySeconds,
            samples);
    }

    /// <summary>
    /// Drives the REAL wake chain against an isolated data root: the same
    /// ShowWebWorkbench and
    /// Close-to-tray paths the tray and hotkeys use, timed by the same
    /// InteractionTrace the production entries emit plus live editable-input /
    /// WebView2 bridge readiness and process-tree memory sampling.
    /// </summary>
    private async Task RunWakeMeasurementAsync(WakeMeasureArgs args)
    {
        var startedUtc = DateTimeOffset.UtcNow;
        var runOriginTicks = Stopwatch.GetTimestamp();
        var failures = new List<string>();
        var samples = new List<Dictionary<string, object?>>();
        Dictionary<string, object?>? warmupSample = null;
        var hotkeysRegistered = false;
        double? startupToTrayMs = null;
        var startupStageEndsMs = new Dictionary<string, double>();
        void MarkStartupStage(string stage) =>
            startupStageEndsMs.Add(stage, Math.Round(Stopwatch.GetElapsedTime(runOriginTicks).TotalMilliseconds, 2));
        var webView2DisabledByEnv = CompactWebUiHost.IsDisabledByEnvironment();
        var previousSenderOverride = FreeTranslateService.HttpSenderOverride;
        var previousLiveSettingsLoader = OutboundPolicy.LiveSettingsLoader;

        try
        {
            StoragePaths.RootOverride = args.DataDir;
            CredentialStore.OverrideVault = new Services.MemoryCredentialVault();
            ShellSettingsStore.InvalidateCache();
            FreeTranslateService.HttpSenderOverride = (request, _) =>
                throw new InvalidOperationException(
                    $"Wake measurement isolation blocked outbound free-engine request to {request.RequestUri?.Host ?? "unknown"}.");
            _shellSettings = ShellSettingsStore.Load();
            InterfaceKeys.Apply(_shellSettings);
            // The wake loop closes the main window between samples; only the
            // close-to-tray variant is a wake (the other variant exits).
            if (!_shellSettings.CloseMainWindowToTray)
            {
                _shellSettings = _shellSettings with { CloseMainWindowToTray = true };
                ShellSettingsStore.Save(_shellSettings);
            }
            MarkStartupStage("shellSettings");
            EnsureSoftwareRenderMode();
            ThemeService.Apply(_shellSettings.Theme);
            MarkStartupStage("theme");
            CoreBridge.Initialize();
            MarkStartupStage("coreInitialization");
            SyncNetworkProxyToCore(_shellSettings);
            MarkStartupStage("proxySync");
            OutboundPolicy.LiveSettingsLoader = CoreBridge.GetSettings;
            TtsService.CleanupStaleTempFiles();
            MarkStartupStage("ttsCleanup");
            _hotkeys = new HotkeyService();
            _hotkeys.Pressed += (_, action) => HandleHotkey(action);
            hotkeysRegistered = _hotkeys.TryRegisterSafeDefaults(_shellSettings, out _shellSettings, out _, out _);
            MarkStartupStage("hotkeys");
            CreateTrayIcon();
            MarkStartupStage("trayIcon");
            startupToTrayMs = Math.Round(Stopwatch.GetElapsedTime(runOriginTicks).TotalMilliseconds, 2);

            try
            {
                Directory.CreateDirectory(StoragePaths.Logs);
                InteractionTraceCollector.Enable(
                    Path.Combine(StoragePaths.Logs, "interaction-trace.jsonl"));
            }
            catch (Exception enableException) when (enableException is IOException or UnauthorizedAccessException)
            {
                failures.Add("trace-sink-disabled");
            }

            if (args.Scenario == "first-open")
            {
                // One first-use sample per process: exercises the default
                // WebView2 product shell (ShowWebWorkbench).
                var trace = new InteractionTrace("measure-first-open");
                trace.Mark(TracePoint.DispatcherEntered);
                var sample = await ExecuteAndMeasureShellWakeAsync(
                    trace,
                    runOriginTicks,
                    startupTrayMs: startupToTrayMs,
                    readyBudget: TimeSpan.FromSeconds(25),
                    memoryAfterHide: null,
                    sampleLabel: "first-open");
                samples.Add(sample.Payload);
                if (sample.Failure is { } fail)
                {
                    failures.Add(fail);
                }
            }
            else
            {
                // Warm the default product shell once, recording its startup/
                // warmup metrics separately, then alternate REAL close-to-tray
                // hide with REAL ShowWebWorkbench wake cycles.
                var warmupTrace = new InteractionTrace("measure-warm-init");
                warmupTrace.Mark(TracePoint.DispatcherEntered);
                var warmupResult = await ExecuteAndMeasureShellWakeAsync(
                    warmupTrace,
                    runOriginTicks,
                    startupTrayMs: startupToTrayMs,
                    readyBudget: TimeSpan.FromSeconds(25),
                    memoryAfterHide: null,
                    sampleLabel: "warmup");
                warmupSample = warmupResult.Payload;
                if (warmupResult.Failure is { } warmupFail)
                {
                    failures.Add($"warmup: {warmupFail}");
                }

                await Task.Delay(TimeSpan.FromSeconds(0.5));
                for (var index = 0; index < args.Samples; index++)
                {
                    CloseActiveShellForWakeMeasurement();
                    await Task.Delay(TimeSpan.FromMilliseconds(200));
                    if (args.DelaySeconds > 0)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(args.DelaySeconds));
                    }

                    var (shellModeBeforeWake, _) = ResolveActiveWakeShellState();
                    var memAfterHide = CaptureProcessTreeMemorySnapshot(
                        FindActiveWebView2(shellModeBeforeWake),
                        shellModeBeforeWake);

                    var trace = new InteractionTrace("measure-warm-wake");
                    trace.Mark(TracePoint.DispatcherEntered);
                    var sample = await ExecuteAndMeasureShellWakeAsync(
                        trace,
                        runOriginTicks: null,
                        startupTrayMs: null,
                        readyBudget: TimeSpan.FromSeconds(15),
                        memoryAfterHide: memAfterHide,
                        sampleLabel: $"sample {index}");
                    samples.Add(sample.Payload);
                    if (sample.Failure is { } fail)
                    {
                        failures.Add($"sample {index}: {fail}");
                    }
                }
            }
        }
        catch (Exception exception)
        {
            failures.Add($"{exception.GetType().Name}: {exception.Message}");
        }
        var (finalShellMode, finalFallbackReason) = ResolveActiveWakeShellState();
        var reportedShellMode = samples.LastOrDefault()?.GetValueOrDefault("shellMode") as string ?? finalShellMode;
        var reportedFallbackReason = samples.LastOrDefault()?.GetValueOrDefault("fallbackReason") as string ?? finalFallbackReason;

        try
        {
            var payload = System.Text.Json.JsonSerializer.Serialize(new
            {
                scenario = args.Scenario,
                shellMode = reportedShellMode,
                webView2DisabledByEnv,
                fallbackReason = reportedFallbackReason,
                startupToTrayMs,
                startupStageEndsMs,
                delaySeconds = args.DelaySeconds,
                sampleCount = samples.Count,
                requestedSamples = args.Samples,
                hotkeysRegistered,
                trimOnHide = TrimOnHideEnabled,
                warmup = warmupSample,
                failures,
                samples,
                startedUtc,
                version = typeof(App).Assembly.GetName().Version?.ToString(),
            });
            File.WriteAllText(args.MarkerPath, payload);
        }
        catch (Exception exception)
        {
            failures.Add($"marker-write: {exception.GetType().Name}");
        }
        finally
        {
            try
            {
                ForceCloseWakeShellWindows();
            }
            finally
            {
                FreeTranslateService.HttpSenderOverride = previousSenderOverride;
                OutboundPolicy.LiveSettingsLoader = previousLiveSettingsLoader;
            }
        }
        InteractionTraceCollector.Flush(TimeSpan.FromSeconds(2));
        Shutdown(failures.Count == 0 ? 0 : 1);
        return;

        async Task<(Dictionary<string, object?> Payload, string? Failure)> ExecuteAndMeasureShellWakeAsync(
            InteractionTrace trace,
            long? runOriginTicks,
            double? startupTrayMs,
            TimeSpan readyBudget,
            WakeProcessTreeMemorySnapshot? memoryAfterHide,
            string sampleLabel)
        {
            ShowWebWorkbench(trace: trace);
            var (traceOk, traceFailure) = await WaitForShellTraceReadyAsync(trace, readyBudget);
            var (shellMode, fallbackReason) = ResolveActiveWakeShellState();
            var webView = FindActiveWebView2(shellMode);
            var probe = await ProbeEditableInputAndBridgeAsync(
                shellMode,
                webView,
                TimeSpan.FromSeconds(5));
            var memAfterWake = CaptureProcessTreeMemorySnapshot(webView, shellMode);

            string? combinedFailure = null;
            if (!traceOk)
            {
                combinedFailure = traceFailure;
            }
            else if (!probe.Ok)
            {
                combinedFailure = $"input/bridge probe failed ({probe.FailureReason ?? "unknown"})";
            }

            var constructionMs = TraceSpanMs(trace, TracePoint.WindowConstructionStarted, TracePoint.WindowConstructionEnded);
            var showToInteractiveMs = TraceSpanMs(trace, TracePoint.ShowRequested, TracePoint.InteractiveReady);
            var showToRenderCallbackMs = TraceSpanMs(trace, TracePoint.ShowRequested, TracePoint.FirstRenderCallback);
            var showToInputReadyMs = TraceSpanToTickMs(trace, TracePoint.ShowRequested, probe.ReadyTicks);
            var interactiveToInputReadyMs = TraceSpanToTickMs(trace, TracePoint.InteractiveReady, probe.ReadyTicks);
            var showToFirstFrameMs = TraceSpanToTickMs(trace, TracePoint.ShowRequested, probe.FirstFrameTicks);
            double? startupToInteractiveMs = runOriginTicks is { } origin && trace.Milliseconds(TracePoint.InteractiveReady) is { } readyOffsetMs
                ? Math.Round(Stopwatch.GetElapsedTime(origin, trace.OriginTimestamp).TotalMilliseconds + readyOffsetMs, 2)
                : null;
            double? startupToInputReadyMs = runOriginTicks is { } origin2 && probe.ReadyTicks is { } readyTicks
                ? Math.Round(Stopwatch.GetElapsedTime(origin2, readyTicks).TotalMilliseconds, 2)
                : null;

            var payload = new Dictionary<string, object?>
            {
                ["label"] = sampleLabel,
                ["shellMode"] = shellMode,
                ["webView2DisabledByEnv"] = webView2DisabledByEnv,
                ["fallbackReason"] = fallbackReason,
                ["bridgeReady"] = probe.BridgeReady,
                ["inputEditable"] = probe.InputEditable,
                ["inputElementId"] = probe.InputElementId,
                ["rafObserved"] = probe.RafObserved,
                ["showToInteractiveMs"] = showToInteractiveMs,
                ["showToRenderCallbackMs"] = showToRenderCallbackMs,
                ["showToInputReadyMs"] = showToInputReadyMs,
                ["interactiveToInputReadyMs"] = interactiveToInputReadyMs,
                ["inputProbeMs"] = probe.ProbeDurationMs,
                ["showToFirstFrameMs"] = showToFirstFrameMs,
                ["constructionMs"] = constructionMs,
                ["webViewEnvironmentMs"] = TraceSpanMs(trace, TracePoint.WebViewEnvironmentStarted, TracePoint.WebViewEnvironmentReady),
                ["webViewControllerMs"] = TraceSpanMs(trace, TracePoint.WebViewEnvironmentReady, TracePoint.WebViewControllerReady),
                ["workbenchNavigationMs"] = TraceSpanMs(trace, TracePoint.WorkbenchNavigationStarted, TracePoint.WorkbenchPageReady),
                ["workbenchInitPayloadMs"] = TraceSpanMs(trace, TracePoint.WorkbenchPageReady, TracePoint.WorkbenchInitSent),
                ["workbenchInitRenderMs"] = TraceSpanMs(trace, TracePoint.WorkbenchInitSent, TracePoint.WorkbenchInitialized),
                ["startupToTrayMs"] = startupTrayMs,
                ["startupToInteractiveMs"] = startupToInteractiveMs,
                ["startupToInputReadyMs"] = startupToInputReadyMs,
                ["memoryAfterHideBytes"] = memoryAfterHide?.AppWorkingSetBytes,
                ["workingSetAfterWakeBytes"] = memAfterWake.AppWorkingSetBytes,
                ["privateBytesAfterWakeBytes"] = memAfterWake.AppPrivateBytes,
                ["processTreeAfterHide"] = ToMemoryPayload(memoryAfterHide),
                ["processTreeAfterWake"] = ToMemoryPayload(memAfterWake),
            };
            return (payload, combinedFailure);
        }

        async Task<(bool Ok, string Failure)> WaitForShellTraceReadyAsync(
            InteractionTrace trace, TimeSpan budget)
        {
            var deadline = Environment.TickCount64 + (long)budget.TotalMilliseconds;
            while (!trace.IsMarked(TracePoint.InteractiveReady))
            {
                if (_webWorkbenchUnavailable)
                    return (false, "WebView2 workbench initialization failed");
                if (Environment.TickCount64 > deadline)
                {
                    return (false, $"timeout waiting for {TracePoint.InteractiveReady}");
                }
                await Task.Delay(10);
            }
            return (true, string.Empty);
        }

        (string ShellMode, string? FallbackReason) ResolveActiveWakeShellState()
        {
            if (_webWorkbench is not null && !_webWorkbenchUnavailable)
            {
                return ("webview2", null);
            }
            return ("unavailable", webView2DisabledByEnv ? "disabled-by-env" : "webview2-init-failed");
        }

        void CloseActiveShellForWakeMeasurement()
        {
            if (_webWorkbench is not null && !_webWorkbenchUnavailable)
            {
                _webWorkbench.Close();
            }
        }

        void ForceCloseWakeShellWindows()
        {
            try
            {
                if (_webWorkbench is not null)
                {
                    _webWorkbench.ForceClose = true;
                    _webWorkbench.Close();
                }
            }
            catch
            {
            }
        }

        Microsoft.Web.WebView2.Wpf.WebView2? FindActiveWebView2(string shellMode)
        {
            if (shellMode != "webview2" || _webWorkbench is null)
            {
                return null;
            }
            return FindVisualChild<Microsoft.Web.WebView2.Wpf.WebView2>(_webWorkbench);
        }

        static T? FindVisualChild<T>(DependencyObject root) where T : DependencyObject
        {
            if (root is T match)
            {
                return match;
            }
            var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
            for (var i = 0; i < count; i++)
            {
                if (FindVisualChild<T>(System.Windows.Media.VisualTreeHelper.GetChild(root, i)) is { } found)
                {
                    return found;
                }
            }
            return null;
        }

        async Task<WakeInputProbeResult> ProbeEditableInputAndBridgeAsync(
            string shellMode,
            Microsoft.Web.WebView2.Wpf.WebView2? webView,
            TimeSpan budget)
        {
            var probeSw = Stopwatch.StartNew();
            if (webView?.CoreWebView2 is not { } core)
            {
                return new WakeInputProbeResult(
                    Ok: false,
                    BridgeReady: false,
                    InputEditable: false,
                    InputElementId: "wbSrcInput",
                    ReadyTicks: null,
                    ProbeDurationMs: Math.Round(probeSw.Elapsed.TotalMilliseconds, 2),
                    RafObserved: false,
                    FirstFrameTicks: null,
                    FailureReason: "core-webview2-missing");
            }

            const string inputProbeScript = """
                (() => {
                  const bridge = Boolean(window.chrome && window.chrome.webview);
                  const pane = document.getElementById('pane-workbench');
                  const paneActive = Boolean(pane && pane.classList.contains('active'));
                  const input = document.getElementById('wbSrcInput');
                  if (!bridge || !paneActive || !input) {
                    return { ok: false, bridge, paneActive, hasInput: Boolean(input) };
                  }
                  const cs = getComputedStyle(input);
                  const rect = input.getBoundingClientRect();
                  const editable = input.tagName === 'TEXTAREA' &&
                    !input.disabled &&
                    !input.readOnly &&
                    cs.display !== 'none' &&
                    cs.visibility !== 'hidden' &&
                    cs.pointerEvents !== 'none' &&
                    rect.width > 0 &&
                    rect.height > 0 &&
                    typeof input.setSelectionRange === 'function';
                  return {
                    ok: editable,
                    bridge,
                    paneActive,
                    editable,
                    readyState: document.readyState,
                    width: Math.round(rect.width),
                    height: Math.round(rect.height)
                  };
                })()
                """;

            var webDeadline = Environment.TickCount64 + (long)budget.TotalMilliseconds;
            string lastFailure = "webview2-input-timeout";
            long? inputReadyTicks = null;
            var bridgeReady = false;
            var inputEditable = false;

            while (Environment.TickCount64 <= webDeadline)
            {
                try
                {
                    if (core.IsSuspended)
                    {
                        core.Resume();
                    }
                    var json = await core.ExecuteScriptAsync(inputProbeScript);
                    using var doc = System.Text.Json.JsonDocument.Parse(json);
                    if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object)
                    {
                        var root = doc.RootElement;
                        bridgeReady = root.TryGetProperty("bridge", out var br) && br.ValueKind == System.Text.Json.JsonValueKind.True;
                        inputEditable = root.TryGetProperty("editable", out var ed) && ed.ValueKind == System.Text.Json.JsonValueKind.True;
                        if (root.TryGetProperty("ok", out var okProp) && okProp.ValueKind == System.Text.Json.JsonValueKind.True)
                        {
                            inputReadyTicks = Stopwatch.GetTimestamp();
                            break;
                        }
                        lastFailure = !bridgeReady
                            ? "bridge-missing"
                            : !(root.TryGetProperty("paneActive", out var pa) && pa.ValueKind == System.Text.Json.JsonValueKind.True)
                                ? "workbench-pane-inactive"
                                : "wbSrcInput-not-editable";
                    }
                }
                catch (Exception ex)
                {
                    lastFailure = $"{ex.GetType().Name}: {ex.Message}";
                }
                await Task.Delay(10);
            }

            if (inputReadyTicks is null)
            {
                return new WakeInputProbeResult(
                    Ok: false,
                    BridgeReady: bridgeReady,
                    InputEditable: inputEditable,
                    InputElementId: "wbSrcInput",
                    ReadyTicks: null,
                    ProbeDurationMs: Math.Round(probeSw.Elapsed.TotalMilliseconds, 2),
                    RafObserved: false,
                    FirstFrameTicks: null,
                    FailureReason: lastFailure);
            }

            var rafObserved = false;
            long? firstFrameTicks = null;
            try
            {
                _ = await core.ExecuteScriptAsync(
                    "(() => { window.__popglotWakeRaf = 0; requestAnimationFrame(() => { window.__popglotWakeRaf = 1; }); return true; })()");
                var rafDeadline = Environment.TickCount64 + 300;
                while (Environment.TickCount64 <= rafDeadline)
                {
                    var rafVal = await core.ExecuteScriptAsync("window.__popglotWakeRaf === 1");
                    if (string.Equals(rafVal, "true", StringComparison.Ordinal))
                    {
                        rafObserved = true;
                        firstFrameTicks = Stopwatch.GetTimestamp();
                        break;
                    }
                    await Task.Delay(8);
                }
            }
            catch
            {
                // Bounded rAF check is best-effort (locked/occluded sessions may throttle rAF).
            }

            return new WakeInputProbeResult(
                Ok: true,
                BridgeReady: bridgeReady,
                InputEditable: inputEditable,
                InputElementId: "wbSrcInput",
                ReadyTicks: inputReadyTicks,
                ProbeDurationMs: Math.Round(probeSw.Elapsed.TotalMilliseconds, 2),
                RafObserved: rafObserved,
                FirstFrameTicks: firstFrameTicks,
                FailureReason: null);
        }

        static WakeProcessTreeMemorySnapshot CaptureProcessTreeMemorySnapshot(
            Microsoft.Web.WebView2.Wpf.WebView2? webView,
            string shellMode)
        {
            var appPid = Environment.ProcessId;
            long? appWs = null;
            long? appPriv = null;
            try
            {
                using var self = Process.GetCurrentProcess();
                self.Refresh();
                appWs = self.WorkingSet64;
                appPriv = self.PrivateMemorySize64;
            }
            catch
            {
            }

            if (shellMode != "webview2")
            {
                return new WakeProcessTreeMemorySnapshot(
                    AppPid: appPid,
                    AppWorkingSetBytes: appWs,
                    AppPrivateBytes: appPriv,
                    BrowserPid: null,
                    IdentificationMethod: "webview2-not-available",
                    WebView2ProcessCount: 0,
                    WebView2BrowserWorkingSetBytes: 0,
                    WebView2BrowserPrivateBytes: 0,
                    WebView2RendererWorkingSetBytes: 0,
                    WebView2RendererPrivateBytes: 0,
                    WebView2OtherWorkingSetBytes: 0,
                    WebView2OtherPrivateBytes: 0,
                    WebView2TotalWorkingSetBytes: 0,
                    WebView2TotalPrivateBytes: 0,
                    TotalTreeWorkingSetBytes: appWs,
                    TotalTreePrivateBytes: appPriv,
                    WebView2Processes: []);
            }

            var core = webView?.CoreWebView2;
            if (core is null)
            {
                return new WakeProcessTreeMemorySnapshot(
                    AppPid: appPid,
                    AppWorkingSetBytes: appWs,
                    AppPrivateBytes: appPriv,
                    BrowserPid: null,
                    IdentificationMethod: "unidentifiable-no-core-webview2",
                    WebView2ProcessCount: 0,
                    WebView2BrowserWorkingSetBytes: null,
                    WebView2BrowserPrivateBytes: null,
                    WebView2RendererWorkingSetBytes: null,
                    WebView2RendererPrivateBytes: null,
                    WebView2OtherWorkingSetBytes: null,
                    WebView2OtherPrivateBytes: null,
                    WebView2TotalWorkingSetBytes: null,
                    WebView2TotalPrivateBytes: null,
                    TotalTreeWorkingSetBytes: appWs,
                    TotalTreePrivateBytes: appPriv,
                    WebView2Processes: []);
            }

            uint? browserPid = null;
            try
            {
                var bp = core.BrowserProcessId;
                if (bp != 0)
                {
                    browserPid = bp;
                }
            }
            catch
            {
            }

            var roleByPid = new Dictionary<int, string>();
            var usedSdkInfos = false;
            try
            {
                var infos = core.Environment.GetProcessInfos();
                if (infos is { Count: > 0 })
                {
                    usedSdkInfos = true;
                    foreach (var info in infos)
                    {
                        roleByPid[info.ProcessId] = info.Kind switch
                        {
                            Microsoft.Web.WebView2.Core.CoreWebView2ProcessKind.Browser => "Browser",
                            Microsoft.Web.WebView2.Core.CoreWebView2ProcessKind.Renderer => "Renderer",
                            Microsoft.Web.WebView2.Core.CoreWebView2ProcessKind.Gpu => "Gpu",
                            Microsoft.Web.WebView2.Core.CoreWebView2ProcessKind.Utility => "Utility",
                            Microsoft.Web.WebView2.Core.CoreWebView2ProcessKind.SandboxHelper => "SandboxHelper",
                            Microsoft.Web.WebView2.Core.CoreWebView2ProcessKind.PpapiPlugin => "PpapiPlugin",
                            Microsoft.Web.WebView2.Core.CoreWebView2ProcessKind.PpapiBroker => "PpapiBroker",
                            _ => info.Kind.ToString(),
                        };
                    }
                }
            }
            catch
            {
            }

            var treeWalked = false;
            if (browserPid is { } bpId)
            {
                roleByPid.TryAdd((int)bpId, "Browser");
                try
                {
                    foreach (var (pid, exeName) in WakeProcessTreeNative.FindDescendantWebView2Pids([appPid, (int)bpId]))
                    {
                        treeWalked = true;
                        roleByPid.TryAdd(pid, pid == (int)bpId ? "Browser" : $"Other({exeName})");
                    }
                }
                catch
                {
                }
            }

            if (roleByPid.Count == 0)
            {
                return new WakeProcessTreeMemorySnapshot(
                    AppPid: appPid,
                    AppWorkingSetBytes: appWs,
                    AppPrivateBytes: appPriv,
                    BrowserPid: browserPid,
                    IdentificationMethod: "unidentifiable",
                    WebView2ProcessCount: 0,
                    WebView2BrowserWorkingSetBytes: null,
                    WebView2BrowserPrivateBytes: null,
                    WebView2RendererWorkingSetBytes: null,
                    WebView2RendererPrivateBytes: null,
                    WebView2OtherWorkingSetBytes: null,
                    WebView2OtherPrivateBytes: null,
                    WebView2TotalWorkingSetBytes: null,
                    WebView2TotalPrivateBytes: null,
                    TotalTreeWorkingSetBytes: appWs,
                    TotalTreePrivateBytes: appPriv,
                    WebView2Processes: []);
            }

            var entries = new List<WakeProcessMemoryEntry>(roleByPid.Count);
            long browserWs = 0, browserPriv = 0;
            long rendererWs = 0, rendererPriv = 0;
            long otherWs = 0, otherPriv = 0;
            var hasRendererMetric = usedSdkInfos;

            foreach (var (pid, kind) in roleByPid.OrderBy(kv => kv.Key))
            {
                if (pid == appPid)
                {
                    continue;
                }
                try
                {
                    using var p = Process.GetProcessById(pid);
                    p.Refresh();
                    var ws = p.WorkingSet64;
                    var priv = p.PrivateMemorySize64;
                    var name = p.ProcessName;
                    entries.Add(new WakeProcessMemoryEntry(pid, kind, name, ws, priv));

                    if (string.Equals(kind, "Browser", StringComparison.Ordinal))
                    {
                        browserWs += ws;
                        browserPriv += priv;
                    }
                    else if (string.Equals(kind, "Renderer", StringComparison.Ordinal))
                    {
                        rendererWs += ws;
                        rendererPriv += priv;
                    }
                    else
                    {
                        otherWs += ws;
                        otherPriv += priv;
                    }
                }
                catch
                {
                    // Process exited concurrently; skip cleanly.
                }
            }

            var wvTotalWs = browserWs + rendererWs + otherWs;
            var wvTotalPriv = browserPriv + rendererPriv + otherPriv;
            var method = (usedSdkInfos, treeWalked) switch
            {
                (true, true) => "core-webview2-process-infos+parent-tree",
                (true, false) => "core-webview2-process-infos",
                (false, true) => "parent-tree-only",
                _ => "browser-pid-only",
            };

            return new WakeProcessTreeMemorySnapshot(
                AppPid: appPid,
                AppWorkingSetBytes: appWs,
                AppPrivateBytes: appPriv,
                BrowserPid: browserPid,
                IdentificationMethod: method,
                WebView2ProcessCount: entries.Count,
                WebView2BrowserWorkingSetBytes: browserWs,
                WebView2BrowserPrivateBytes: browserPriv,
                WebView2RendererWorkingSetBytes: hasRendererMetric ? rendererWs : null,
                WebView2RendererPrivateBytes: hasRendererMetric ? rendererPriv : null,
                WebView2OtherWorkingSetBytes: otherWs,
                WebView2OtherPrivateBytes: otherPriv,
                WebView2TotalWorkingSetBytes: wvTotalWs,
                WebView2TotalPrivateBytes: wvTotalPriv,
                TotalTreeWorkingSetBytes: appWs is { } aWs ? aWs + wvTotalWs : wvTotalWs,
                TotalTreePrivateBytes: appPriv is { } aPriv ? aPriv + wvTotalPriv : wvTotalPriv,
                WebView2Processes: entries);
        }

        static Dictionary<string, object?>? ToMemoryPayload(WakeProcessTreeMemorySnapshot? snap) => snap is null
            ? null
            : new Dictionary<string, object?>
            {
                ["appPid"] = snap.AppPid,
                ["appWorkingSetBytes"] = snap.AppWorkingSetBytes,
                ["appPrivateBytes"] = snap.AppPrivateBytes,
                ["browserPid"] = snap.BrowserPid,
                ["identificationMethod"] = snap.IdentificationMethod,
                ["webView2ProcessCount"] = snap.WebView2ProcessCount,
                ["webView2BrowserWorkingSetBytes"] = snap.WebView2BrowserWorkingSetBytes,
                ["webView2BrowserPrivateBytes"] = snap.WebView2BrowserPrivateBytes,
                ["webView2RendererWorkingSetBytes"] = snap.WebView2RendererWorkingSetBytes,
                ["webView2RendererPrivateBytes"] = snap.WebView2RendererPrivateBytes,
                ["webView2OtherWorkingSetBytes"] = snap.WebView2OtherWorkingSetBytes,
                ["webView2OtherPrivateBytes"] = snap.WebView2OtherPrivateBytes,
                ["webView2TotalWorkingSetBytes"] = snap.WebView2TotalWorkingSetBytes,
                ["webView2TotalPrivateBytes"] = snap.WebView2TotalPrivateBytes,
                ["totalTreeWorkingSetBytes"] = snap.TotalTreeWorkingSetBytes,
                ["totalTreePrivateBytes"] = snap.TotalTreePrivateBytes,
                ["webView2Processes"] = snap.WebView2Processes.Select(p => new Dictionary<string, object?>
                {
                    ["pid"] = p.Pid,
                    ["kind"] = p.Kind,
                    ["name"] = p.Name,
                    ["workingSetBytes"] = p.WorkingSetBytes,
                    ["privateBytes"] = p.PrivateBytes,
                }).ToArray(),
            };

        static double? TraceSpanMs(InteractionTrace trace, TracePoint from, TracePoint to) =>
            trace.Milliseconds(from) is { } begin && trace.Milliseconds(to) is { } end
                ? Math.Max(0, Math.Round(end - begin, 2))
                : null;

        static double? TraceSpanToTickMs(InteractionTrace trace, TracePoint from, long? endTicks)
        {
            if (endTicks is not { } end || trace.Milliseconds(from) is not { } fromOffsetMs)
            {
                return null;
            }
            var endOffsetMs = Stopwatch.GetElapsedTime(trace.OriginTimestamp, end).TotalMilliseconds;
            return Math.Max(0, Math.Round(endOffsetMs - fromOffsetMs, 2));
        }
    }

    private static class WakeProcessTreeNative
    {
        private const uint Th32csSnapProcess = 0x00000002;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct ProcessEntry32W
        {
            public uint dwSize;
            public uint cntUsage;
            public uint th32ProcessID;
            public nuint th32DefaultHeapID;
            public uint th32ModuleID;
            public uint cntThreads;
            public uint th32ParentProcessID;
            public int pcPriClassBase;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szExeFile;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern nint CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

        [DllImport("kernel32.dll", EntryPoint = "Process32FirstW", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool Process32FirstW(nint hSnapshot, ref ProcessEntry32W lppe);

        [DllImport("kernel32.dll", EntryPoint = "Process32NextW", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool Process32NextW(nint hSnapshot, ref ProcessEntry32W lppe);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(nint hObject);

        internal static List<(int Pid, string ExeName)> FindDescendantWebView2Pids(IEnumerable<int> rootPids)
        {
            var result = new List<(int Pid, string ExeName)>();
            var snap = CreateToolhelp32Snapshot(Th32csSnapProcess, 0);
            if (snap == 0 || snap == -1)
            {
                return result;
            }
            try
            {
                var childrenByParent = new Dictionary<int, List<(int Pid, string ExeName)>>();
                var entry = new ProcessEntry32W { dwSize = (uint)Marshal.SizeOf<ProcessEntry32W>() };
                if (Process32FirstW(snap, ref entry))
                {
                    do
                    {
                        var pid = unchecked((int)entry.th32ProcessID);
                        var ppid = unchecked((int)entry.th32ParentProcessID);
                        if (!childrenByParent.TryGetValue(ppid, out var list))
                        {
                            list = [];
                            childrenByParent[ppid] = list;
                        }
                        list.Add((pid, entry.szExeFile ?? string.Empty));
                    }
                    while (Process32NextW(snap, ref entry));
                }

                var visited = new HashSet<int>();
                var queue = new Queue<int>();
                foreach (var root in rootPids)
                {
                    if (visited.Add(root))
                    {
                        queue.Enqueue(root);
                    }
                }
                while (queue.Count > 0)
                {
                    var current = queue.Dequeue();
                    if (!childrenByParent.TryGetValue(current, out var children))
                    {
                        continue;
                    }
                    foreach (var (childPid, exeName) in children)
                    {
                        if (!visited.Add(childPid))
                        {
                            continue;
                        }
                        queue.Enqueue(childPid);
                        if (exeName.Contains("msedgewebview2", StringComparison.OrdinalIgnoreCase))
                        {
                            result.Add((childPid, exeName));
                        }
                    }
                }
            }
            finally
            {
                _ = CloseHandle(snap);
            }
            return result;
        }
    }

    // ================= Resident idle/reclaim measurement =================

    internal sealed record ResidentMeasureArgs(
        string MarkerPath,
        string DataDir,
        int SoftIdleSeconds,
        int DeepIdleSeconds,
        int SettleSeconds);

    internal static ResidentMeasureArgs? ReadResidentMeasureArgs(string[] args)
    {
        string? markerPath = null;
        string? dataDir = null;
        var softSeconds = 5;
        var deepSeconds = 12;
        var settleSeconds = 5;
        for (var i = 0; i < args.Length; i++)
        {
            if (!args[i].Equals("--measure-resident", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (i + 1 >= args.Length)
            {
                return null;
            }
            markerPath = args[i + 1];
            if (i + 2 < args.Length && !args[i + 2].StartsWith("--", StringComparison.Ordinal))
            {
                dataDir = args[i + 2];
            }
            for (var j = i + 2; j < args.Length; j++)
            {
                if (args[j].Equals("--soft-sec", StringComparison.OrdinalIgnoreCase) && j + 1 < args.Length &&
                    int.TryParse(args[j + 1], out var parsedSoft))
                {
                    softSeconds = Math.Clamp(parsedSoft, 1, 600);
                }
                else if (args[j].Equals("--deep-sec", StringComparison.OrdinalIgnoreCase) && j + 1 < args.Length &&
                         int.TryParse(args[j + 1], out var parsedDeep))
                {
                    deepSeconds = Math.Clamp(parsedDeep, 2, 1200);
                }
                else if (args[j].Equals("--settle-sec", StringComparison.OrdinalIgnoreCase) && j + 1 < args.Length &&
                         int.TryParse(args[j + 1], out var parsedSettle))
                {
                    settleSeconds = Math.Clamp(parsedSettle, 1, 120);
                }
            }
            break;
        }
        if (markerPath is null)
        {
            return null;
        }
        if (deepSeconds <= softSeconds)
        {
            deepSeconds = softSeconds + 3;
        }
        return new ResidentMeasureArgs(
            markerPath,
            dataDir ?? Path.Combine(Path.GetTempPath(), $"popglot-resident-{Guid.NewGuid():N}"),
            softSeconds,
            deepSeconds,
            settleSeconds);
    }

    private static T? FindVisualDescendant<T>(DependencyObject? root) where T : DependencyObject
    {
        if (root is null)
        {
            return null;
        }
        if (root is T match)
        {
            return match;
        }
        var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            if (FindVisualDescendant<T>(System.Windows.Media.VisualTreeHelper.GetChild(root, i)) is { } found)
            {
                return found;
            }
        }
        return null;
    }

    private Dictionary<string, object?> CaptureResidentTreeSnapshot(string phase)
    {
        var appPid = Environment.ProcessId;
        long hostWs = 0, hostPriv = 0;
        int hostThreads = 0, hostHandles = 0;
        try
        {
            using var self = Process.GetCurrentProcess();
            self.Refresh();
            hostWs = self.WorkingSet64;
            hostPriv = self.PrivateMemorySize64;
            hostThreads = self.Threads.Count;
            hostHandles = self.HandleCount;
        }
        catch
        {
        }

        var roleByPid = new Dictionary<int, string>();
        var rootPids = new HashSet<int> { appPid };
        Window?[] windows = [_webWorkbench, _activePanel, _activeQuickSearch];
        foreach (var win in windows)
        {
            if (win is null)
            {
                continue;
            }
            try
            {
                var core = FindVisualDescendant<Microsoft.Web.WebView2.Wpf.WebView2>(win)?.CoreWebView2;
                if (core is null)
                {
                    continue;
                }
                if (core.BrowserProcessId != 0)
                {
                    var bp = unchecked((int)core.BrowserProcessId);
                    rootPids.Add(bp);
                    roleByPid.TryAdd(bp, "Browser");
                }
                var infos = core.Environment.GetProcessInfos();
                if (infos is { Count: > 0 })
                {
                    foreach (var info in infos)
                    {
                        roleByPid[info.ProcessId] = info.Kind.ToString();
                    }
                }
            }
            catch
            {
            }
        }

        try
        {
            foreach (var (pid, exeName) in WakeProcessTreeNative.FindDescendantWebView2Pids(rootPids))
            {
                roleByPid.TryAdd(pid, $"Other({exeName})");
            }
        }
        catch
        {
        }

        var wvEntries = new List<Dictionary<string, object?>>();
        long wvWs = 0, wvPriv = 0;
        foreach (var (pid, kind) in roleByPid.OrderBy(kv => kv.Key))
        {
            if (pid == appPid)
            {
                continue;
            }
            try
            {
                using var p = Process.GetProcessById(pid);
                p.Refresh();
                var ws = p.WorkingSet64;
                var priv = p.PrivateMemorySize64;
                wvWs += ws;
                wvPriv += priv;
                wvEntries.Add(new Dictionary<string, object?>
                {
                    ["pid"] = pid,
                    ["kind"] = kind,
                    ["name"] = p.ProcessName,
                    ["workingSetBytes"] = ws,
                    ["privateBytes"] = priv,
                });
            }
            catch
            {
            }
        }

        return new Dictionary<string, object?>
        {
            ["phase"] = phase,
            ["utc"] = DateTimeOffset.UtcNow,
            ["idleStage"] = _idleReclaimStage.ToString(),
            ["hostPid"] = appPid,
            ["hostWorkingSetBytes"] = hostWs,
            ["hostPrivateBytes"] = hostPriv,
            ["hostThreads"] = hostThreads,
            ["hostHandles"] = hostHandles,
            ["webView2ProcessCount"] = wvEntries.Count,
            ["webView2WorkingSetBytes"] = wvWs,
            ["webView2PrivateBytes"] = wvPriv,
            ["totalTreeWorkingSetBytes"] = hostWs + wvWs,
            ["totalTreePrivateBytes"] = hostPriv + wvPriv,
            ["webView2Processes"] = wvEntries,
        };
    }

    /// <summary>
    /// Isolated end-to-end resident memory and two-stage idle reclaim
    /// measurement harness. Never claims single-instance state or touches user
    /// profile data, so it can safely run beside a live PopGlot tray process.
    /// </summary>
    private async Task RunResidentMeasurementAsync(ResidentMeasureArgs args)
    {
        var startedUtc = DateTimeOffset.UtcNow;
        var failures = new List<string>();
        var phases = new List<Dictionary<string, object?>>();
        var rewakeMetrics = new Dictionary<string, object?>();
        var previousSenderOverride = FreeTranslateService.HttpSenderOverride;
        var previousLiveSettingsLoader = OutboundPolicy.LiveSettingsLoader;

        try
        {
            StoragePaths.RootOverride = args.DataDir;
            CredentialStore.OverrideVault = new Services.MemoryCredentialVault();
            ShellSettingsStore.InvalidateCache();
            _softIdleOverrideSeconds = args.SoftIdleSeconds;
            _deepIdleOverrideSeconds = args.DeepIdleSeconds;
            FreeTranslateService.HttpSenderOverride = (request, _) =>
                throw new InvalidOperationException(
                    $"Resident measurement blocked outbound request to {request.RequestUri?.Host ?? "unknown"}.");

            _shellSettings = ShellSettingsStore.Load();
            if (!_shellSettings.CloseMainWindowToTray)
            {
                _shellSettings = _shellSettings with { CloseMainWindowToTray = true };
                ShellSettingsStore.Save(_shellSettings);
            }
            InterfaceKeys.Apply(_shellSettings);
            EnsureSoftwareRenderMode();
            ThemeService.Apply(_shellSettings.Theme);
            CoreBridge.Initialize();
            SyncNetworkProxyToCore(_shellSettings);
            OutboundPolicy.LiveSettingsLoader = CoreBridge.GetSettings;
            _hotkeys = new HotkeyService();
            _hotkeys.Pressed += (_, action) => HandleHotkey(action);
            _ = _hotkeys.TryRegisterSafeDefaults(_shellSettings, out _shellSettings, out _, out _);
            CreateTrayIcon();
            ScheduleInitialBackgroundIdleTrim(TimeSpan.FromSeconds(Math.Min(2, args.SettleSeconds)));

            await Task.Delay(TimeSpan.FromSeconds(args.SettleSeconds));
            phases.Add(CaptureResidentTreeSnapshot("bootIdle"));

            // Open all 3 surfaces and wait for WebView2 controllers.
            ShowWebWorkbench();
            var panel = CreatePanel(CursorAnchorPixels());
            panel.Show();
            ShowQuickSearch();

            var openDeadline = Environment.TickCount64 + 15_000;
            while (Environment.TickCount64 < openDeadline)
            {
                var wbReady = _webWorkbench is { IsUiReady: true };
                var panelWv = FindVisualDescendant<Microsoft.Web.WebView2.Wpf.WebView2>(_activePanel)?.CoreWebView2 is not null;
                var qsWv = FindVisualDescendant<Microsoft.Web.WebView2.Wpf.WebView2>(_activeQuickSearch)?.CoreWebView2 is not null;
                if (wbReady && panelWv && qsWv)
                {
                    break;
                }
                await Task.Delay(100);
            }
            await Task.Delay(500);
            phases.Add(CaptureResidentTreeSnapshot("allThreeOpen"));

            // Hide all 3 surfaces through real hide-to-tray paths.
            _webWorkbench?.Close();
            CloseActivePanel();
            _activeQuickSearch?.Hide();
            await Task.Delay(TimeSpan.FromSeconds(1));
            phases.Add(CaptureResidentTreeSnapshot("afterHide"));

            // Wait for Stage 1 Soft Idle.
            var stage1Deadline = Environment.TickCount64 + ((args.SoftIdleSeconds + 8) * 1000L);
            while (_idleReclaimStage != IdleReclaimStage.DeepPending &&
                   _idleReclaimStage != IdleReclaimStage.DeepCompleted &&
                   Environment.TickCount64 < stage1Deadline)
            {
                await Task.Delay(200);
            }
            await Task.Delay(500);
            phases.Add(CaptureResidentTreeSnapshot("stage1SoftIdle"));

            // Wait for Stage 2 Deep Idle + Chromium browser process exit.
            var stage2Deadline = Environment.TickCount64 + ((args.DeepIdleSeconds - args.SoftIdleSeconds + 12) * 1000L);
            while (_idleReclaimStage != IdleReclaimStage.DeepCompleted &&
                   Environment.TickCount64 < stage2Deadline)
            {
                await Task.Delay(250);
            }
            // Give Chromium helper processes up to 5 seconds to terminate after controller disposal.
            var wvExitDeadline = Environment.TickCount64 + 5_000;
            while (Environment.TickCount64 < wvExitDeadline)
            {
                if (WakeProcessTreeNative.FindDescendantWebView2Pids([Environment.ProcessId]).Count == 0)
                {
                    break;
                }
                await Task.Delay(250);
            }
            phases.Add(CaptureResidentTreeSnapshot("stage2DeepIdle"));

            // Re-wake all 3 surfaces post-reclaim and measure latency.
            var wbSw = Stopwatch.StartNew();
            ShowWebWorkbench();
            var wbRewakeOk = await WaitConditionAsync(() => _webWorkbench is { IsUiReady: true }, 15_000);
            wbSw.Stop();

            var panelSw = Stopwatch.StartNew();
            var rewokenPanel = CreatePanel(CursorAnchorPixels());
            rewokenPanel.Show();
            var panelRewakeOk = await WaitConditionAsync(
                () => FindVisualDescendant<Microsoft.Web.WebView2.Wpf.WebView2>(_activePanel)?.CoreWebView2 is not null,
                15_000);
            panelSw.Stop();

            var qsSw = Stopwatch.StartNew();
            ShowQuickSearch();
            var qsRewakeOk = await WaitConditionAsync(
                () => FindVisualDescendant<Microsoft.Web.WebView2.Wpf.WebView2>(_activeQuickSearch)?.CoreWebView2 is not null,
                15_000);
            qsSw.Stop();

            rewakeMetrics["workbenchRewakeMs"] = Math.Round(wbSw.Elapsed.TotalMilliseconds, 1);
            rewakeMetrics["workbenchRewakeOk"] = wbRewakeOk;
            rewakeMetrics["panelRewakeMs"] = Math.Round(panelSw.Elapsed.TotalMilliseconds, 1);
            rewakeMetrics["panelRewakeOk"] = panelRewakeOk;
            rewakeMetrics["quickSearchRewakeMs"] = Math.Round(qsSw.Elapsed.TotalMilliseconds, 1);
            rewakeMetrics["quickSearchRewakeOk"] = qsRewakeOk;

            if (!wbRewakeOk) failures.Add("post-reclaim workbench rewake timeout");
            if (!panelRewakeOk) failures.Add("post-reclaim panel rewake timeout");
            if (!qsRewakeOk) failures.Add("post-reclaim quicksearch rewake timeout");

            phases.Add(CaptureResidentTreeSnapshot("postReclaimRewake"));
        }
        catch (Exception ex)
        {
            failures.Add($"{ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            StopIdleReclaimTimer();
            try
            {
                DestroyActivePanel();
                if (_webWorkbench is { } wb)
                {
                    wb.ForceClose = true;
                    wb.Close();
                    _webWorkbench = null;
                }
                if (_activeQuickSearch is { } qs)
                {
                    qs.ForceClose = true;
                    qs.Close();
                    _activeQuickSearch = null;
                }
            }
            catch
            {
            }
            FreeTranslateService.HttpSenderOverride = previousSenderOverride;
            OutboundPolicy.LiveSettingsLoader = previousLiveSettingsLoader;
        }

        try
        {
            var payload = System.Text.Json.JsonSerializer.Serialize(new
            {
                startedUtc,
                softIdleSeconds = args.SoftIdleSeconds,
                deepIdleSeconds = args.DeepIdleSeconds,
                settleSeconds = args.SettleSeconds,
                trimOnHide = TrimOnHideEnabled,
                renderMode = System.Windows.Media.RenderOptions.ProcessRenderMode.ToString(),
                phases,
                rewake = rewakeMetrics,
                failures,
                version = typeof(App).Assembly.GetName().Version?.ToString(),
            });
            File.WriteAllText(args.MarkerPath, payload);
        }
        catch (Exception ex)
        {
            failures.Add($"marker-write: {ex.GetType().Name}");
        }

        Shutdown(failures.Count == 0 ? 0 : 1);
        return;

        static async Task<bool> WaitConditionAsync(Func<bool> predicate, int timeoutMs)
        {
            var deadline = Environment.TickCount64 + timeoutMs;
            while (Environment.TickCount64 < deadline)
            {
                if (predicate())
                {
                    return true;
                }
                await Task.Delay(50);
            }
            return predicate();
        }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (SuppressStartupForTests) return;

        // ---- Performance smoke mode (T15): `--smoke-startup <marker> [dataDir]` ----
        // Runs the REAL startup steps — settings, native core, hotkeys, tray —
        // against an explicitly given data directory, records the elapsed
        // milliseconds to the marker file, and exits. It never touches the
        // user's real configuration; normal launches never see this path.
        var smoke = ReadSmokeMarkerPath(e.Args);
        if (smoke is not null)
        {
            RunStartupSmoke(smoke.Value.markerPath, smoke.Value.dataDir);
            return;
        }

        // ---- Wake measurement mode (P02): `--measure-wake <marker> [dataDir]
        //      [--scenario first-open|warm-wake] [--delay <sec>] [--samples <n>]` ----
        // Drives the REAL first-use / wake paths in-instance (the default
        // ShowWebWorkbench product shell and
        // Close-to-tray chain, the same InteractionTrace the production entries
        // use), against an isolated data directory, and records every sample
        // (including editable input/bridge readiness and process-tree memory)
        // to the marker file. No synthetic hotkeys, no clipboard, no user
        // processes, no network model calls.
        var wake = ReadWakeMeasureArgs(e.Args);
        if (wake is not null)
        {
            _ = RunWakeMeasurementAsync(wake);
            return;
        }

        // ---- Resident idle/reclaim measurement mode:
        //      `--measure-resident <marker> [dataDir] [--soft-sec N] [--deep-sec N] [--settle-sec N]` ----
        var resident = ReadResidentMeasureArgs(e.Args);
        if (resident is not null)
        {
            _ = RunResidentMeasurementAsync(resident);
            return;
        }

        // C07: a sign-in auto-start passes --background. It behaves like a
        // normal launch (tray + hotkeys, no main window) but never steals
        // focus with dialogs — failures land in diagnostics for the next
        // launch to surface.
        var backgroundStart = e.Args.Contains("--background", StringComparer.OrdinalIgnoreCase);

        // C09 measurement fixture: a harness can pin the entire data root so
        // memory/CPU sampling never touches the real user profile. A data
        // root alone is NOT full isolation: credentials stay in memory and
        // the registry self-heal is skipped under the override. Normal
        // launches never set POPGLOT_DATA_ROOT and are unaffected.
        var dataRootOverride = Environment.GetEnvironmentVariable("POPGLOT_DATA_ROOT");
        var measurementIsolation = !string.IsNullOrEmpty(dataRootOverride);
        if (measurementIsolation)
        {
            StoragePaths.RootOverride = dataRootOverride;
            CredentialStore.OverrideVault = new Services.MemoryCredentialVault();
        }

        // P02: durable interaction-trace recording is an explicit opt-in
        // (measurement harness / debugging), never a default. The JSONL holds
        // only point names, millisecond offsets, channels and outcomes —
        // never text, addresses, headers or account data — and is written by
        // a background worker, never on the hotkey/UI critical path.
        if (Environment.GetEnvironmentVariable("POPGLOT_TRACE") == "1")
        {
            try
            {
                Directory.CreateDirectory(StoragePaths.Logs);
                InteractionTraceCollector.Enable(
                    Path.Combine(StoragePaths.Logs, "interaction-trace.jsonl"));
            }
            catch (Exception traceEnableException) when (traceEnableException is IOException or UnauthorizedAccessException)
            {
                // A disabled sink is a silent degradation: the in-memory ring
                // still serves diagnostics.
            }
        }

        // C06 crash barriers: classified, recoverable exceptions are logged
        // and throttled so a transient Win32/IO failure cannot take the tray
        // app down. Unknown exceptions or an exception storm trip a fuse:
        // hotkeys stop, new work is cancelled and the user gets an explicit
        // restart/exit choice instead of a silently broken app.
        DispatcherUnhandledException += (_, args) =>
        {
            var eventId = DiagnosticsLog.Log(args.Exception);
            GitHubIssueReporter.TryUploadCrashReportOnce(args.Exception, eventId);
            try
            {
                CoreBridge.CancelActiveRequest();
            }
            catch
            {
            }
            args.Handled = true;
            if (_degraded || !IsRecoverableException(args.Exception) ||
                RecordHandledExceptionAndCheckStorm())
            {
                EnterDegradedMode(eventId);
                return;
            }
            TryNotifyCrash(eventId);
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            args.SetObserved();
            DiagnosticsLog.Log(args.Exception);
        };

        var allowParallelForMeasurement = measurementIsolation &&
            string.Equals(
                Environment.GetEnvironmentVariable("POPGLOT_ALLOW_PARALLEL_INSTANCE"),
                "1",
                StringComparison.Ordinal);
        if (!allowParallelForMeasurement && !ClaimSingleInstance())
        {
            // Another copy owns the hotkeys; hand the request over and leave
            // quietly instead of failing to register and looking broken.
            SignalExistingInstance();
            Shutdown();
            return;
        }

        if (!_displaySettingsSubscribed)
        {
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
            _displaySettingsSubscribed = true;
        }

        try
        {
            _shellSettings = ShellSettingsStore.Load();
            if (!File.Exists(StoragePaths.ShellSettings) && !_shellSettings.HasCompletedOnboarding)
            {
                _shellSettings = _shellSettings with { FreeEngineProvider = FreeEngineProvider.Auto };
            }
            InterfaceKeys.Apply(_shellSettings);
            EnsureSoftwareRenderMode();
            ThemeService.Apply(_shellSettings.Theme);
            CoreBridge.Initialize();
            SyncNetworkProxyToCore(_shellSettings);
            // C01: the send boundary re-reads the live core settings before
            // every real HTTP send, so a revoked consent or a flipped
            // offline/safe-mode switch stops even in-flight fallback sends.
            OutboundPolicy.LiveSettingsLoader = CoreBridge.GetSettings;

            // C07 self-heal: when auto-start is enabled, repair a stale Run
            // path or a missing entry. An OS-level (Task Manager) disable is
            // never overridden here — settings surfaces it to the user.
            if (_shellSettings.StartWithWindows && !measurementIsolation)
            {
                // C09: a measurement instance never touches the real Run
                // entry — the registry boundary is verified per resource.
                StartupRegistration.EnsureRegistered();
            }

            // Initialize hotkeys BEFORE FirstRunWindow so any shortcut conflicts
            // are truthfully detected and surfaced during first-run onboarding.
            _hotkeys = new HotkeyService();
            _hotkeys.Pressed += (_, action) => HandleHotkey(action);
            _hotkeys.RegistrationFailed += (_, conflict) =>
            {
                // Mark the attempt BEFORE surfacing: TryApplyShellSettings
                // continues synchronously below this event on the same
                // thread and must not re-report what the event already
                // carried (a shorter re-report would only downgrade the
                // combined detail on the status surfaces).
                _hotkeyFailureReportedThisAttempt = true;
                OnHotkeyFailure(conflict ?? "未知快捷键");
            };
            _hotkeys.RegistrationRestored += (_, _) => OnHotkeyRestored();

            CreateTrayIcon();
            // A02: startup notices & failure markers are consumed only after the
            // tray exists, so the balloon can actually be shown before the marker
            // or one-shot notice is gone.
            AnnounceBackgroundStartupFailureIfAny();
            AnnounceStartupNotice();
            StartShowWindowListener();

            // Defer non-critical disk housekeeping and profile hydration off the
            // synchronous startup critical path so the tray becomes live first.
            _ = Task.Run(() =>
            {
                try { TtsService.CleanupStaleTempFiles(); } catch { }
                try { DiagnosticsLog.CleanupIfStale(StoragePaths.Logs, force: true); } catch { }
                try { _ = ProfileManager.Load(); } catch { }
            });

            var eagerPrewarm = string.Equals(
                Environment.GetEnvironmentVariable("POPGLOT_PREWARM_WEBUI"),
                "1",
                StringComparison.Ordinal);
            if (eagerPrewarm && !measurementIsolation && !SuppressStartupForTests)
                _ = CompactWebUiHost.WarmupEnvironmentAsync();

            var shellOutcome = TryApplyShellSettings(_shellSettings);
            if (!shellOutcome.Applied && shellOutcome.Failure == ShellApplyFailureKind.InvalidHotkeys)
            {
                OnHotkeyFailure(shellOutcome.ConflictDetail ?? "快捷键配置无效");
            }

            // V05: the restart parent waits on THIS attempt's unique event;
            // it is signalled only after the hotkeys actually registered and
            // the tray/listener are live — the real production boundary.
            var readyEventName = Environment.GetEnvironmentVariable("POPGLOT_READY_EVENT");
            if (shellOutcome.Applied && !string.IsNullOrEmpty(readyEventName))
            {
                try
                {
                    // V05: the PARENT pre-created and holds this event; the
                    // child only OPENS it and sets the signal. Signalling
                    // here happens after the hotkeys registered and the
                    // tray/listener are live - the production-ready boundary.
                    using var readyEvent = EventWaitHandle.OpenExisting(readyEventName);
                    readyEvent.Set();
                }
                catch
                {
                }
            }

            if (!measurementIsolation && !SuppressStartupForTests)
            {
                InstallSelectionTriggers();
            }

            // 首次配置向导在热键自检之后弹出，如实展示当前热键冲突与 OCR 语言包检查；
            // 后台自启与测量/测试隔离下绝不弹窗。
            if (!measurementIsolation && !backgroundStart && !_shellSettings.HasCompletedOnboarding)
            {
                OpenOnboarding(owner: null, startupConflict: !shellOutcome.Applied ? shellOutcome.ConflictDetail : null);
            }

            if (!measurementIsolation && !SuppressStartupForTests && !backgroundStart && _webWorkbench is not { IsVisible: true } &&
                !e.Args.Contains("--settings", StringComparer.OrdinalIgnoreCase))
            {
                ShowWebWorkbench();
            }

            if (e.Args.Contains("--settings", StringComparer.OrdinalIgnoreCase))
            {
                ShowSettings();
            }
            if (e.Args.Contains("--v3-ui", StringComparer.OrdinalIgnoreCase))
            {
                ShowWebWorkbench();
            }

            if (!measurementIsolation && !SuppressStartupForTests)
            {
                // Skip speculative network warmup during silent tray auto-start
                // (--background) so idle boot stays completely quiet on CPU/RAM/network.
                if (!backgroundStart)
                {
                    var warmupSnapshot = _shellSettings;
                    _ = Task.Run(() =>
                    {
                        if (IsActiveRouteBuiltInFree())
                        {
                            return FreeTranslateService.WarmupFreeRoutesAsync(warmupSnapshot);
                        }
                        return Task.CompletedTask;
                    });
                }

                // Eager WebView2 prewarms are disabled by default to avoid spawning
                // ~220-280 MiB of Chromium processes while idle in the tray. Opt in
                // explicitly via POPGLOT_PREWARM_WEBUI=1 if desired.
                if (eagerPrewarm && !CompactWebUiHost.IsDisabledByEnvironment())
                {
                    ScheduleCompactPrewarm(450, () =>
                    {
                        if (_activePanel is null)
                            CreatePanelWindow(CursorAnchorPixels(), 0).BeginBackgroundPrewarm();
                    });
                    ScheduleCompactPrewarm(800, () =>
                    {
                        if (_activeQuickSearch is null)
                            CreateQuickSearchWindow().BeginBackgroundPrewarm();
                    });

                    if (!e.Args.Contains("--settings", StringComparer.OrdinalIgnoreCase) &&
                        !e.Args.Contains("--v3-ui", StringComparer.OrdinalIgnoreCase))
                    {
                        _ = Task.Delay(120).ContinueWith(_delayTask =>
                        {
                            _ = Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () =>
                            {
                                if (_exitInProgress || _webWorkbench is not null || _webWorkbenchUnavailable)
                                {
                                    return;
                                }
                                var window = CreateWebWorkbenchWindow();
                                _webWorkbench = window;
                                WindowPositioner.ConvergeFirstShow(window);
                                window.BeginBackgroundPrewarm();
                            });
                        }, TaskScheduler.Default);
                    }
                }
            }

            // If we launched directly into the tray (e.g. --background or isolated
            // measurement with no visible surface), run a one-shot GC + trim after
            // 10s to settle startup allocations, then keep zero timers running.
            if (!AnyMainSurfaceVisible())
            {
                ScheduleInitialBackgroundIdleTrim();
            }

            // 0.1.35：启动后静默查一次更新。只提示，不下载、不安装、不触碰
            // 用户数据；测量/测试隔离及离线/禁用联网模式下绝不联网。
            if (_shellSettings.CheckUpdatesEnabled &&
                !measurementIsolation &&
                !SuppressStartupForTests &&
                OutboundPolicy.TryResolveLiveSettings() is { SafeDevMode: false, NetworkEnabled: true })
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await Task.Delay(TimeSpan.FromSeconds(20)).ConfigureAwait(false);
                        var update = await Services.UpdateService.CheckAsync().ConfigureAwait(false);
                        if (!update.Ok || update.UpToDate)
                        {
                            return;
                        }
                        await Dispatcher.InvokeAsync(() => Notify(
                            $"PopGlot 有新版本 v{update.LatestVersion}",
                            $"当前 v{update.CurrentVersion}，新版有多项改进，建议更新。可在「设置 → 通用 → 检查更新」打开下载页，运行安装包原地覆盖即可保留配置。",
                            Forms.ToolTipIcon.Info));
                    }
                    catch (Exception)
                    {
                        // 更新检查是增值功能：任何失败都不该出现在用户面前。
                    }
                });
            }

        }
        catch (Exception exception)
        {
            if (backgroundStart)
            {
                // C07: a login auto-start must not block the session with a
                // modal dialog. Write the failure where the next launch
                // surfaces it, and keep a structured crash entry.
                DiagnosticsLog.Log(exception, DiagnosticsLog.DiagnosticsStage.Startup);
                try
                {
                    Directory.CreateDirectory(StoragePaths.Logs);
                    File.WriteAllText(
                        Path.Combine(StoragePaths.Logs, "startup-failure.txt"),
                        $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] 后台启动失败：{exception.GetType().Name}（详见 crash 日志）");
                }
                catch
                {
                }
                Shutdown(1);
                return;
            }
            MessageBox.Show(
                $"PopGlot 启动失败：{exception.Message}",
                "PopGlot",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    /// <summary>
    /// C07: a failed --background start leaves a marker; the first successful
    /// launch announces it as a balloon and clears it.
    /// </summary>
    private void AnnounceBackgroundStartupFailureIfAny()
    {
        try
        {
            var marker = Path.Combine(StoragePaths.Logs, "startup-failure.txt");
            if (!File.Exists(marker))
            {
                return;
            }
            File.Delete(marker);
            Notify(
                "上次后台启动失败",
                "登录自启上次未完成，诊断已写入日志目录；本次启动正常。",
                Forms.ToolTipIcon.Warning);
        }
        catch
        {
        }
    }

    /// <summary>
    /// C06 classification: only these expected, recoverable failure shapes
    /// may be swallowed by the global barrier. Anything else (null refs,
    /// access violations, unknown custom throws) means the app state cannot
    /// be trusted and must degrade to the restart/exit path.
    /// </summary>
    internal static bool IsRecoverableException(Exception exception) => exception switch
    {
        IOException or UnauthorizedAccessException or System.Security.SecurityException => true,
        TimeoutException => true,
        System.ComponentModel.Win32Exception => true,
        System.Text.Json.JsonException => true,
        OperationCanceledException or TaskCanceledException => true,
        // A10: a generic InvalidOperationException is NOT classified — our
        // fail-closed errors are converted to results at their own boundaries;
        // one reaching the dispatcher means an unknown state and fuses.
        _ => false,
    };

    // Crash-notify throttling: an exception storm (e.g. a layout bug firing on
    // every dispatcher frame) must not turn the tray into a balloon machine that
    // livelocks the UI. Log everything to disk; balloon at most once per window,
    // and trip the degraded-mode fuse after five exceptions in one window.
    private DateTime _crashNotifyWindowUtc = DateTime.UtcNow;
    private int _crashNotificationsInWindow;
    private int _crashSuppressedCount;
    private bool _crashNotificationShown;
    private DateTime _exceptionWindowUtc = DateTime.UtcNow;
    private int _handledExceptionCount;
    private bool _degraded;
    private bool _exitInProgress;
    private bool _storesFlushedForExit;

    private bool RecordHandledExceptionAndCheckStorm()
    {
        var nowUtc = DateTime.UtcNow;
        if (nowUtc - _exceptionWindowUtc > TimeSpan.FromSeconds(15))
        {
            _exceptionWindowUtc = nowUtc;
            _handledExceptionCount = 0;
        }
        _handledExceptionCount++;
        return _handledExceptionCount >= 5;
    }

    /// <summary>
    /// C06 degraded mode: the unknown/storm fuse. Global hotkeys stop, the
    /// active request is cancelled, and the user chooses between an
    /// immediate restart and a clean exit — the app never silently keeps
    /// running in a state it cannot trust.
    /// </summary>
    private void EnterDegradedMode(string eventId)
    {
        if (_degraded)
        {
            return;
        }
        _degraded = true;
        // A10: every request entry point refuses new work from now on.
        RuntimeGate.NewWorkAllowed = false;
        try
        {
            _hotkeys?.SetSuspended(true);
        }
        catch
        {
        }
        try
        {
            CoreBridge.CancelActiveRequest();
        }
        catch
        {
        }
        try
        {
            CloseActiveOverlay();
            DismissActiveHighlight();
            DismissFloatingTrigger(immediate: true);
            if (_activePanel is not null) _activePanel.Topmost = false;
            if (_activeQuickSearch is not null) _activeQuickSearch.Topmost = false;
        }
        catch
        {
        }
        MessageBoxResult choice;
        try
        {
            choice = MessageBox.Show(
                $"PopGlot 遇到无法自动恢复的问题，已暂停快捷键与新任务。（事件 {eventId}）\n\n要立即重启 PopGlot 吗？选择「否」将直接退出。",
                "PopGlot",
                MessageBoxButton.YesNo,
                MessageBoxImage.Error);
        }
        catch
        {
            choice = MessageBoxResult.No;
        }
        try
        {
            if (choice == MessageBoxResult.Yes)
            {
                RestartApplication();
            }
            else
            {
                ExitApplication();
            }
        }
        catch
        {
            Shutdown(1);
        }
    }

    /// <summary>
    /// V05 restart entry: an observable, bounded, duplicate-guarded handover.
    /// A failed launch is reported to the user with a retry decision and a
    /// safe exit — the old app never silently disappears after swallowing a
    /// failed spawn.
    /// PERF-IO-06: executes handover in background task to prevent UI freeze and "Not Responding" dialogs.
    /// </summary>
    private async void RestartApplication()
    {
        if (!RestartHandover.TryBegin())
        {
            // A handover is already in flight; a duplicate request must not
            // spawn a second new process or double-close the old instance.
            return;
        }
        try
        {
            var result = await Task.Run(() => RestartHandover.Run(
                maxAttempts: 3,
                cleanupOldInstance: () =>
                {
                    var cleaned = false;
                    Dispatcher.Invoke(() => cleaned = CleanupForHandover());
                    return cleaned;
                },
                releaseMutex: () =>
                {
                    try
                    {
                        _instanceMutex?.Dispose();
                        _instanceMutex = null;
                        return true;
                    }
                    catch
                    {
                        return false;
                    }
                },
                launchNew: () => LaunchReplacementWithReadiness(),
                askRetryAfterFailure: attempt =>
                {
                    var retry = false;
                    Dispatcher.Invoke(() =>
                    {
                        retry = MessageBox.Show(
                            $"第 {attempt} 次重启失败：新进程未能启动（5 秒内无确认）。要再试一次吗？\n\n选择「否」将安全退出 PopGlot；故障保护保持，新任务已暂停。",
                            "PopGlot 重启",
                            MessageBoxButton.YesNo,
                            MessageBoxImage.Error) == MessageBoxResult.Yes;
                    });
                    return retry;
                }));
            if (!result.Launched)
            {
                // Observable failure: re-claim the mutex so the exiting old
                // instance keeps single-instance protection, tell the user
                // the real outcome, then take the safe exit path.
                try
                {
                    _instanceMutex = new Mutex(initiallyOwned: true, InstanceMutexName, out _);
                }
                catch
                {
                }
                Dispatcher.Invoke(() =>
                {
                    try
                    {
                        MessageBox.Show(
                            $"重启未完成（{result.LastErrorZh}，共尝试 {result.AttemptsUsed} 次）。PopGlot 将安全退出；故障保护下新任务已暂停。",
                            "PopGlot 重启",
                            MessageBoxButton.OK,
                            MessageBoxImage.Warning);
                    }
                    catch
                    {
                    }
                });
            }
        }
        finally
        {
            RestartHandover.End();
        }
        ExitApplication();
    }

    private bool CleanupForHandover()
    {
        var ok = true;
        try
        {
            UninstallSelectionTriggers();
            _hotkeys?.Dispose();
            _hotkeys = null;
        }
        catch
        {
            ok = false;
        }
        try
        {
            // V05: the readiness probe watches the show-window signal name;
            // the old instance must release it first or the probe would
            // confirm against OUR own handle.
            StopIdleReclaimTimer();
            StopShowWindowListener();
        }
        catch
        {
            ok = false;
        }
        try
        {
            DestroyActivePanel();
            if (_webWorkbench is { } workbench)
            {
                workbench.ForceClose = true;
                workbench.Close();
                _webWorkbench = null;
            }
            CloseActiveOverlay();
            DismissActiveHighlight();
            if (_activeQuickSearch is { } quickSearch)
            {
                quickSearch.ForceClose = true;
                quickSearch.Close();
                _activeQuickSearch = null;
            }
        }
        catch
        {
            ok = false;
        }
        try
        {
            TtsService.Stop();
        }
        catch
        {
            ok = false;
        }
        return ok;
    }

    /// <summary>
    /// V05: one restart attempt through the adapter-driven readiness
    /// launcher. Each attempt gets a UNIQUE readiness event name passed to
    /// the child via POPGLOT_READY_EVENT; the child signals it at the
    /// production-ready boundary (hotkeys registered + tray + listener).
    /// </summary>
    private Services.LaunchOutcome LaunchReplacementWithReadiness()
    {
        var readyEventName = Services.RestartHandover.NewReadyEventName();
        // V05: the parent PRE-CREATES and holds the attempt's event, so a
        // child that signals immediately can never be missed and the signal
        // STATE (not object existence) is what confirms readiness. The
        // handle is released when this attempt's scope ends.
        using var readyEvent = new EventWaitHandle(false, EventResetMode.ManualReset, readyEventName);
        return Services.RestartHandover.LaunchAndWaitReady(
            readyEventName,
            spawnTimeoutMs: 5000,
            readyTimeoutMs: 10000,
            spawn: () =>
            {
                var exe = Environment.ProcessPath;
                if (string.IsNullOrEmpty(exe))
                {
                    return null;
                }
                var startInfo = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = exe,
                    UseShellExecute = false,
                    WorkingDirectory = AppContext.BaseDirectory,
                };
                startInfo.EnvironmentVariables["POPGLOT_READY_EVENT"] = readyEventName;
                return System.Diagnostics.Process.Start(startInfo);
            },
            hasExited: process => ((System.Diagnostics.Process)process).HasExited,
            exitCodeOf: process => ((System.Diagnostics.Process)process).ExitCode,
            terminateAndConfirm: process =>
            {
                var proc = (System.Diagnostics.Process)process;
                try
                {
                    if (!proc.HasExited)
                    {
                        proc.Kill();
                    }
                }
                catch (Exception exception)
                {
                    return $"Kill 失败：{exception.GetType().Name}";
                }
                if (!proc.WaitForExit(5000))
                {
                    return "退出确认超时（5 秒）";
                }
                return null;
            },
            waitReadySignal: timeoutMs => readyEvent.WaitOne(timeoutMs));
    }

    private void TryNotifyCrash(string eventId)
    {
        try
        {
            // The exception is already durable in diagnostics. Repeating a
            // balloon for a dispatcher loop makes the UI problem worse, so
            // show one sanitized notice per process and keep later events quiet.
            if (_crashNotificationShown)
            {
                _crashSuppressedCount++;
                return;
            }
            var nowUtc = DateTime.UtcNow;
            if (nowUtc - _crashNotifyWindowUtc > TimeSpan.FromSeconds(15))
            {
                _crashNotifyWindowUtc = nowUtc;
                _crashNotificationsInWindow = 0;
            }
            if (++_crashNotificationsInWindow > 1)
            {
                _crashSuppressedCount++;
                return;
            }
            var suffix = _crashSuppressedCount > 0
                ? $"（已拦截并记录，另静默拦截 {_crashSuppressedCount} 次）"
                : "（已拦截并记录，程序继续运行）";
            _crashSuppressedCount = 0;
            _crashNotificationShown = true;
            // Controlled copy only: the balloon never carries exception text,
            // which can contain headers, keys, URL queries or user content.
            Notify("PopGlot 遇到问题", $"{DiagnosticsLog.CrashSummary(eventId)}{suffix}", Forms.ToolTipIcon.Error);
        }
        catch (Exception)
        {
            // Nothing left to report through — never crash from the crash handler.
        }
    }

    internal static string ResolveCustomApiEnginesView(
        CustomTranslationApiOptions customApi,
        IReadOnlyList<CustomTranslationApiOptions>? savedApis = null)
    {
        ArgumentNullException.ThrowIfNull(customApi);
        var saved = savedApis ?? CustomTranslationApi.LoadAll();
        var id = (customApi.Id ?? string.Empty).Trim();
        var endpoint = (customApi.Endpoint ?? string.Empty).Trim();
        var name = (customApi.Name ?? string.Empty).Trim();

        if (!string.IsNullOrEmpty(id))
        {
            var idMatch = saved.FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.Ordinal));
            if (idMatch is not null)
            {
                var isDefaultId = string.Equals(id, "default", StringComparison.OrdinalIgnoreCase);
                if (!isDefaultId ||
                    (!string.IsNullOrEmpty(endpoint) && string.Equals((idMatch.Endpoint ?? string.Empty).Trim(), endpoint, StringComparison.OrdinalIgnoreCase)) ||
                    (string.IsNullOrEmpty(endpoint) && !string.IsNullOrEmpty(name) && string.Equals((idMatch.Name ?? string.Empty).Trim(), name, StringComparison.OrdinalIgnoreCase)))
                {
                    return $"custom:{idMatch.Id}";
                }
            }
        }

        if (!string.IsNullOrEmpty(endpoint))
        {
            var endpointMatch = saved.FirstOrDefault(c =>
                string.Equals((c.Endpoint ?? string.Empty).Trim(), endpoint, StringComparison.OrdinalIgnoreCase));
            if (endpointMatch is not null)
            {
                return $"custom:{endpointMatch.Id}";
            }
        }

        var combined = $"{name} {endpoint}";
        var presetId =
            endpoint.Contains("deepl.com", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("deepl api", StringComparison.OrdinalIgnoreCase) ||
            (customApi.ApiKeyPrefix ?? string.Empty).Contains("DeepL-Auth-Key", StringComparison.OrdinalIgnoreCase)
                ? "deepl-api"
                : combined.Contains("deeplx", StringComparison.OrdinalIgnoreCase) ||
                  combined.Contains("deepl", StringComparison.OrdinalIgnoreCase)
                    ? "deeplx"
                    : combined.Contains("caiyun", StringComparison.OrdinalIgnoreCase) ||
                      combined.Contains("彩云", StringComparison.Ordinal)
                        ? "caiyun"
                        : combined.Contains("libre", StringComparison.OrdinalIgnoreCase)
                            ? "libre"
                            : "custom-api";
        return $"new-custom:{presetId}";
    }

    private void OpenOnboarding(Window? owner, string? startupConflict = null)
    {
        if (_exitInProgress) return;
        if (_onboardingWindow is { } openWizard)
        {
            openWizard.Activate();
            return;
        }

        EnsureSoftwareRenderMode();
        var wizard = new FirstRunWindow(_hotkeyFailure.ActiveDetail ?? _hotkeyFailure.ActiveDegradationDetail ?? startupConflict);
        if (owner is { IsVisible: true }) wizard.Owner = owner;
        _onboardingWindow = wizard;
        try
        {
            wizard.ShowDialog();
        }
        finally
        {
            _onboardingWindow = null;
        }

        _shellSettings = ShellSettingsStore.Load();
        UpdateMouseTriggerHook(_shellSettings.FloatingTriggerEnabled);
        RefreshAllRouteSurfaces();
        _webWorkbench?.RefreshSettingsState();
        if (wizard.OpenServicesRequested) ShowSettings(startAddEngineFlow: true);
    }

    internal void ShowSettings(bool startAddEngineFlow = false, string? page = null, CustomTranslationApiOptions? customApi = null)
    {
        // Dismiss transient surfaces before navigating to settings.
        CloseActivePanel();
        CloseActiveOverlay();
        DismissActiveHighlight();

        if (startAddEngineFlow || customApi is not null ||
            string.Equals(page, "Provider", StringComparison.OrdinalIgnoreCase))
        {
            var view = customApi is not null
                ? ResolveCustomApiEnginesView(customApi)
                : startAddEngineFlow ? "gallery" : null;
            ShowWebWorkbench("engines", enginesView: view, customApiDraft: customApi);
            return;
        }

        var tab = (page ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "shortcuts" or "hotkey" or "hotkeys" => "shortcuts",
            "prompt" or "prompts" => "prompts",
            "privacy" or "data" => "privacy",
            "help" or "guide" => "help",
            _ => "general",
        };
        ShowWebWorkbench("settings", enginesView: tab);
    }

    internal void NavigateFromShortcut(InterfaceAction action)
    {
        if (action == InterfaceAction.Theme)
        {
            ToggleThemeFromShortcut();
            return;
        }
        if (action == InterfaceAction.Settings)
        {
            ShowSettings();
            return;
        }
        if (action is InterfaceAction.Workbench or InterfaceAction.Library or InterfaceAction.Engines)
        {
            ShowWebWorkbench(action switch
            {
                InterfaceAction.Library => "library",
                InterfaceAction.Engines => "engines",
                _ => "workbench",
            });
        }
    }

    private void ToggleThemeFromShortcut()
    {
        var next = ThemeService.IsDark ? ThemePreference.Light : ThemePreference.Dark;
        _shellSettings = ShellSettingsStore.Update(s => s with { Theme = next });
        ThemeService.Apply(next);
        _webWorkbench?.RefreshSettingsState();
    }

    // ================= Single instance =================

    private bool ClaimSingleInstance()
    {
        try
        {
            _instanceMutex = new Mutex(initiallyOwned: true, InstanceMutexName, out var createdNew);
            if (createdNew)
            {
                return true;
            }
            _instanceMutex.Dispose();
            _instanceMutex = null;
            return false;
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
        {
            // If the mutex cannot be inspected, running is still better than
            // refusing to start.
            return true;
        }
    }

    private static void SignalExistingInstance()
    {
        try
        {
            if (EventWaitHandle.TryOpenExisting(ShowWindowSignalName, out var handle))
            {
                using (handle)
                {
                    handle.Set();
                }
            }
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or WaitHandleCannotBeOpenedException)
        {
            // The first instance may be running as a different user; nothing
            // useful to do beyond exiting.
        }
    }

    /// <summary>
    /// P02: a tray-originated interaction. The origin is the tray action
    /// itself, on the same monotonic clock the rest of the timeline uses.
    /// </summary>
    private static InteractionTrace TrayActionTrace(string channel)
    {
        var trace = new InteractionTrace(channel);
        trace.Mark(TracePoint.TrayActionReceived);
        return trace;
    }

    /// <summary>Brings the window up when a second launch asks for it.</summary>
    private void StartShowWindowListener()
    {
        try
        {
            _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, ShowWindowSignalName);
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
        {
            return;
        }

        // Register on the ThreadPool wait subsystem instead of pinning a
        // dedicated OS thread in WaitHandle.WaitAny while idle in the tray.
        _showSignalRegistration = ThreadPool.RegisterWaitForSingleObject(
            _showSignal,
            (_, timedOut) =>
            {
                if (timedOut || _exitInProgress)
                {
                    return;
                }
                // P02: the second-instance signal is a wake entry too; the
                // dispatcher entry point below is where UI work begins.
                var trace = new InteractionTrace("wake-main");
                trace.Mark(TracePoint.DispatcherEntered);
                _ = Dispatcher.BeginInvoke(() => ShowWebWorkbench(trace: trace));
            },
            state: null,
            millisecondsTimeOutInterval: Timeout.Infinite,
            executeOnlyOnce: false);
    }

    private void StopShowWindowListener()
    {
        var registration = Interlocked.Exchange(ref _showSignalRegistration, null);
        if (registration is not null)
        {
            try { _ = registration.Unregister(null); } catch { }
        }
        var signal = Interlocked.Exchange(ref _showSignal, null);
        if (signal is not null)
        {
            try { signal.Dispose(); } catch { }
        }
    }

    // ================= Hotkeys =================

    private void HandleHotkey(HotkeyAction action)
    {
        if (!RuntimeGate.NewWorkAllowed)
        {
            return;
        }
        // P02: the timeline origin is the user's input reaching the app —
        // the hotkey callback — never the moment a request is sent.
        var trace = new InteractionTrace(action switch
        {
            HotkeyAction.TranslateSelection => "selection",
            HotkeyAction.CaptureScreen => "screenshot",
            HotkeyAction.CaptureFixedRegion => "fixed-region",
            HotkeyAction.ShowWindow => "wake-main",
            HotkeyAction.QuickSearch => "quicksearch",
            _ => "hotkey",
        });
        trace.Mark(TracePoint.HotkeyReceived);
        switch (action)
        {
            case HotkeyAction.TranslateSelection:
                _ = BeginSelectionTranslationAsync(trace);
                break;
            case HotkeyAction.CaptureScreen:
                BeginCapture(trace: trace);
                break;
            case HotkeyAction.CaptureFixedRegion:
                _ = BeginFixedRegionCaptureAsync(trace);
                break;
            case HotkeyAction.ClosePanel:
                // A05: the close hotkey is a user intent — cancel the
                // request and hide, identical to X/Alt+F4.
                _activePanel?.CloseAsUserIntent();
                CloseActiveOverlay();
                DismissActiveHighlight();
                DismissFloatingTrigger(immediate: true);
                break;
            case HotkeyAction.ShowWindow:
                ShowWebWorkbench(trace: trace);
                break;
            case HotkeyAction.QuickSearch:
                ShowQuickSearch(trace);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(action));
        }
    }

    /// <summary>
    /// Bounded budget for the hotkey selection pre-read. ClipboardSelectionService
    /// already self-bounds the copy observation and every clipboard STA call at
    /// 1s, so this outer net adds NO wait on any healthy path (the worst normal
    /// case, modifier release + capture + observation, stays under ~1.6s). It
    /// only stops a pathological COM-retry storm from leaving the hotkey
    /// silently dead, while still letting the service's own 1s "no selection"
    /// verdict win so an empty selection degrades quietly as before.
    /// </summary>
    internal static readonly TimeSpan SelectionPrereadTimeout = TimeSpan.FromSeconds(2);

    /// <summary>
    /// The honest notice shown when the pre-read budget expires: the user gets
    /// the recoverable 极速查词 surface with an explanation instead of a
    /// hotkey that appears to do nothing.
    /// </summary>
    internal const string SelectionPrereadTimeoutNotice =
        "未能及时读取选区（目标应用或剪贴板未响应）；已切换到极速查词，可直接粘贴或输入后按 Enter 翻译。";

    /// <summary>Outcome of the bounded hotkey pre-read.</summary>
    internal sealed record SelectionPrereadResult(string? Text, Exception? Failure, bool TimedOut)
    {
        public bool Succeeded => !TimedOut && Failure is null && !string.IsNullOrWhiteSpace(Text);
    }

    /// <summary>
    /// Races the selection read against a bounded budget. The token also rides
    /// INTO the read, so a timed-out attempt aborts at its next checkpoint —
    /// before the synthetic Ctrl+C when the capture is still pending — while
    /// its own finally still restores the clipboard. The attempt is never
    /// retried here, so the target application never receives a second
    /// synthetic copy keystroke.
    /// </summary>
    internal static async Task<SelectionPrereadResult> ReadSelectionPrereadAsync(
        ClipboardSelectionService selectionService,
        nint targetWindow,
        TimeSpan? timeoutOverride = null,
        InteractionTrace? trace = null)
    {
        trace?.Mark(TracePoint.SelectionStarted);
        using var bounded = new CancellationTokenSource(timeoutOverride ?? SelectionPrereadTimeout);
        var readTask = selectionService.ReadSelectionAsync(bounded.Token, targetWindow);
        var completed = await Task.WhenAny(readTask, Task.Delay(Timeout.InfiniteTimeSpan, bounded.Token));
        if (completed != readTask)
        {
            // Budget exhausted: take the recoverable path immediately. The
            // abandoned attempt concludes on its own internal bounds; observe
            // it so no late failure can escape as unobserved.
            _ = readTask.ContinueWith(
                static finished => _ = finished.Exception,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            trace?.Mark(TracePoint.SelectionEnded);
            return new SelectionPrereadResult(null, null, TimedOut: true);
        }
        try
        {
            var result = new SelectionPrereadResult(await readTask, null, TimedOut: false);
            trace?.Mark(TracePoint.SelectionEnded);
            return result;
        }
        catch (Exception exception)
        {
            trace?.Mark(TracePoint.SelectionEnded);
            return new SelectionPrereadResult(null, exception, TimedOut: false);
        }
    }

    private async Task BeginSelectionTranslationAsync(InteractionTrace? trace = null, nint targetWindowOverride = 0)
    {
        DismissFloatingTrigger(immediate: true);
        var targetWindow = targetWindowOverride != 0 ? targetWindowOverride : NativeMethods.GetForegroundWindow();
        if (targetWindow != 0 && !IsOwnProcessWindow(targetWindow))
        {
            _lastSelectionSourceWindow = targetWindow;
        }
        var outcome = await ReadSelectionPrereadAsync(_selectionService, targetWindow, trace: trace);
        if (outcome.TimedOut)
        {
            // Bounded pre-read: recoverable — land in quick search with an
            // understandable notice instead of a silently dead hotkey. The
            // notice is STATE-DRIVEN (QuickSearchState.PendingNotice): the
            // first-show's queued Loaded sync re-applies it, and the next
            // real query clears it — a raw footer write here would lose the
            // race against Loaded on a freshly created window.
            ShowQuickSearch(trace);
            _activeQuickSearch?.PostPendingNotice(SelectionPrereadTimeoutNotice);
            return;
        }
        if (outcome.Failure is InvalidOperationException noSelection && IsNoSelectionException(noSelection))
        {
            // 空选区：静默降级极速查词，不加打扰。
            ShowQuickSearch(trace);
            return;
        }
        if (outcome.Failure is OperationCanceledException)
        {
            return;
        }
        if (outcome.Failure is not null)
        {
            var errorPanel = CreatePanel(CursorAnchorPixels(), trace);
            trace?.Mark(TracePoint.ShowRequested);
            errorPanel.Show();
            errorPanel.ShowImmediateFailure(outcome.Failure.Message);
            if (trace is not null)
            {
                trace.SetOutcome("failed");
                InteractionTraceWindow.MarkNextRenderCallback(trace);
                InteractionTraceWindow.MarkInteractiveReadyAfterShow(
                    trace, errorPanel, onReady: static t => InteractionTraceCollector.Publish(t));
            }
            return;
        }
        if (string.IsNullOrWhiteSpace(outcome.Text))
        {
            ShowQuickSearch(trace);
            return;
        }

        var panel = CreatePanel(CursorAnchorPixels(), trace);
        trace?.Mark(TracePoint.ShowRequested);
        panel.Show();
        await panel.StartSelectionAsync(
            new ClipboardSelectionService(new PreloadedSelectionClipboardAdapter(outcome.Text)),
            targetWindow,
            trace);
    }

    internal static bool IsNoSelectionException(InvalidOperationException? ex) =>
        ex?.Message is { } msg &&
        (msg.Contains("未检测到可复制的选中文本", StringComparison.Ordinal) ||
         msg.Contains("选区没有可用文本", StringComparison.Ordinal));

    private sealed class PreloadedSelectionClipboardAdapter : ISelectionClipboardAdapter
    {
        private readonly string _text;
        private uint _seq = 1;
        public PreloadedSelectionClipboardAdapter(string text) => _text = text;
        public uint SequenceNumber => _seq;
        public Task<IClipboardSnapshot> CaptureAsync() =>
            Task.FromResult<IClipboardSnapshot>(new NoopSnapshot());

        public Task SendCopyAsync(CancellationToken cancellationToken)
        {
            _seq++;
            return Task.CompletedTask;
        }

        public Task<string?> ReadTextAsync(uint expectedSequence)
        {
            if (_seq != expectedSequence)
            {
                throw new OperationCanceledException("剪贴板内容在读取前已发生变化，已取消本次划词翻译。");
            }
            return Task.FromResult<string?>(_text);
        }

        public Task RestoreAsync(IClipboardSnapshot snapshot, uint expectedSequence) => Task.CompletedTask;

        private sealed class NoopSnapshot : IClipboardSnapshot
        {
            public void Dispose() { }
        }
    }

    private void BeginCapture(bool ocrOnly = false, InteractionTrace? trace = null)
    {
        _ = Dispatcher.Invoke(async () =>
        {
            if (_desktopSnapshotInFlight || _fixedRegionCaptureInFlight || _exitInProgress) return;
            _lastSelectionSourceWindow = 0;
            var hadFloatingTrigger = _activeFloatingTrigger is { IsVisible: true };
            DismissFloatingTrigger(immediate: true);
            var hadOwnVisibleWindow = hadFloatingTrigger ||
                (_activePanel is { IsVisible: true, IsPrewarming: false }) ||
                (_activeOverlay is not null && _activeOverlay.IsVisible) ||
                (_activeHighlight is not null) ||
                (_activeQuickSearch is { IsVisible: true, IsPrewarming: false });
            CloseActivePanel();
            CloseActiveOverlay();
            DismissActiveHighlight();
            if (_activeQuickSearch is { IsVisible: true, IsPrewarming: false } quickSearch)
            {
                quickSearch.Hide();
            }
            var frozen = await CaptureDesktopSnapshotAsync(hadOwnVisibleWindow, trace);
            if (_exitInProgress)
            {
                frozen?.Dispose();
                return;
            }
            EnsureSoftwareRenderMode();
            var overlay = new CaptureOverlayWindow(frozen);
            if (ocrOnly)
            {
                overlay.SetOcrOnlyMode(true);
            }
            _activeOverlay = overlay;
            overlay.Closed += (_, _) =>
            {
                if (ReferenceEquals(_activeOverlay, overlay))
                {
                    _activeOverlay = null;
                }
            };
            overlay.Captured += async (_, capture) =>
            {
                FixedCaptureRegion? savedFixedRegion = null;
                if (capture.SaveAsFixedRegion)
                {
                    try
                    {
                        savedFixedRegion = SaveFixedRegionSelection(capture.PixelBounds, createNewPreset: false);
                    }
                    catch (Exception ex)
                    {
                        DiagnosticsLog.Log(ex, DiagnosticsLog.DiagnosticsStage.Settings);
                    }
                }

                var bitmapTransferred = false;
                try
                {
                    var panel = CreatePanel(capture.PixelBounds, trace);
                    panel.Show();
                    trace?.Mark(TracePoint.ShowRequested);
                    if (capture.IsOcrOnly)
                    {
                        if (capture.Bitmap is { } directBitmap)
                        {
                            bitmapTransferred = true;
                            await panel.StartScreenshotOcrBitmapAsync(directBitmap, trace);
                        }
                        else
                        {
                            await panel.StartScreenshotOcrAsync(capture.Png, trace);
                        }
                    }
                    else if (savedFixedRegion is not null)
                    {
                        await panel.StartFixedRegionScreenshotAsync(
                            capture.Png,
                            savedFixedRegion,
                            wasClamped: false,
                            stealFocus: true,
                            trace: trace);
                    }
                    else
                    {
                        await panel.StartScreenshotAsync(capture.Png, trace);
                    }
                }
                catch (Exception ex)
                {
                    DiagnosticsLog.Log(ex, DiagnosticsLog.DiagnosticsStage.Capture);
                    Notify("截图翻译失败", "处理截图时出现异常，请重试。", Forms.ToolTipIcon.Warning);
                }
                finally
                {
                    if (!bitmapTransferred)
                    {
                        capture.Bitmap?.Dispose();
                    }
                }
            };
            overlay.Failed += (_, message) =>
            {
                var panel = CreatePanel(ScreenGeometry.WorkAreaForPixel(ScreenGeometry.CursorPixels()), trace);
                panel.Show();
                trace?.Mark(TracePoint.ShowRequested);
                panel.ShowImmediateFailure(message);
            };
            overlay.Show();
            overlay.Activate();
            if (trace is not null)
            {
                InteractionTraceWindow.MarkAtNextRenderCallback(trace, TracePoint.CaptureOverlayRenderCallback);
            }
        });
    }

    private async Task<FrozenDesktopSnapshot?> CaptureDesktopSnapshotAsync(bool flushComposition, InteractionTrace? trace)
    {
        _desktopSnapshotInFlight = true;
        try
        {
            if (flushComposition)
            {
                // Commit PopGlot's hidden windows before the worker samples the desktop.
                await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
            }
            trace?.Mark(TracePoint.CaptureSnapshotStarted);
            return await Task.Run(() =>
            {
                if (flushComposition) FlushCompositionFrameForCapture();
                return ScreenCaptureService.TryCaptureVirtualDesktop();
            });
        }
        finally
        {
            trace?.Mark(TracePoint.CaptureSnapshotEnded);
            _desktopSnapshotInFlight = false;
        }
    }

    private FixedCaptureRegion SaveFixedRegionSelection(Rect pixelBounds, bool createNewPreset)
    {
        var virtualBounds = ScreenGeometry.VirtualScreenPixels();
        var center = new Point(
            pixelBounds.X + (pixelBounds.Width / 2),
            pixelBounds.Y + (pixelBounds.Height / 2));
        var (deviceName, _, dpiScale) = ScreenGeometry.DescribeMonitorAtPixel(center);

        var updated = ShellSettingsStore.Update(current =>
        {
            string? id = null;
            string? name = null;
            if (!createNewPreset && current.ActiveFixedRegion is { } active)
            {
                id = active.Id;
                name = active.Name;
            }
            else
            {
                name = FixedRegionResolver.GenerateNextPresetName(current.FixedCaptureRegions);
            }

            var region = FixedRegionResolver.CreateFromSelection(
                pixelBounds,
                virtualBounds,
                id: id,
                name: name,
                monitorDeviceName: deviceName,
                monitorDpiScale: dpiScale);
            var (regions, activeId) = FixedRegionResolver.Upsert(current.FixedCaptureRegions, region);
            return current with
            {
                FixedCaptureRegions = regions,
                ActiveFixedRegionId = activeId,
            };
        });

        _shellSettings = updated;
        _webWorkbench?.RefreshSettingsState();
        return updated.ActiveFixedRegion!;
    }

    private async Task BeginFixedRegionCaptureAsync(InteractionTrace? trace = null)
    {
        if (!RuntimeGate.NewWorkAllowed || _fixedRegionCaptureInFlight || _desktopSnapshotInFlight)
        {
            return;
        }
        _lastSelectionSourceWindow = 0;
        DismissFloatingTrigger(immediate: true);
        _fixedRegionCaptureInFlight = true;
        try
        {
            _shellSettings = ShellSettingsStore.Load();
            if (_shellSettings.ActiveFixedRegion is not { } region)
            {
                BeginFixedRegionSelection(
                    translateAfterSave: true,
                    createNewPreset: false,
                    customHint: "首次使用：框选固定翻译区域",
                    trace: trace);
                return;
            }

            var resolved = FixedRegionResolver.Resolve(region, ScreenGeometry.VirtualScreenPixels());
            if (!resolved.CanCapture)
            {
                BeginFixedRegionSelection(
                    translateAfterSave: true,
                    createNewPreset: false,
                    customHint: resolved.StatusHint ?? FixedRegionResolver.OutOfBoundsStatusHint,
                    trace: trace);
                return;
            }

            var hadTransientOverlay = (_activeHighlight is not null) || (_activeOverlay is { IsVisible: true });
            DismissActiveHighlight();
            CloseActiveOverlay();

            var hidOverlappingPanel = false;
            var hidOverlappingQuickSearch = false;
            if (_activePanel is { IsVisible: true, IsPrewarming: false } openPanel &&
                ScreenGeometry.TryGetWindowRectPixels(openPanel, out var panelRect) &&
                FixedRegionResolver.OverlapsWindow(resolved.PixelRect, panelRect))
            {
                openPanel.Hide();
                hidOverlappingPanel = true;
            }
            if (_activeQuickSearch is { IsVisible: true, IsPrewarming: false } openQuickSearch &&
                ScreenGeometry.TryGetWindowRectPixels(openQuickSearch, out var quickSearchRect) &&
                FixedRegionResolver.OverlapsWindow(resolved.PixelRect, quickSearchRect))
            {
                openQuickSearch.Hide();
                hidOverlappingQuickSearch = true;
            }

            byte[] png;
            try
            {
                var flushComposition = hadTransientOverlay || hidOverlappingPanel || hidOverlappingQuickSearch;
                if (flushComposition)
                {
                    await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
                }
                trace?.Mark(TracePoint.CaptureSnapshotStarted);
                png = await Task.Run(() =>
                {
                    if (flushComposition) FlushCompositionFrameForCapture();
                    return ScreenCaptureService.CapturePng(resolved.PixelRect);
                });
            }
            catch (Exception exception)
            {
                var errorPanel = CreatePanel(resolved.PixelRect, trace);
                errorPanel.Show();
                trace?.Mark(TracePoint.ShowRequested);
                errorPanel.ShowImmediateFailure(exception.Message);
                return;
            }
            finally
            {
                trace?.Mark(TracePoint.CaptureSnapshotEnded);
            }

            if (_exitInProgress) return;
            ShowFixedRegionHighlight(resolved.PixelRect, previewLabel: null);

            TranslationPanelWindow panel;
            if (_activePanel is { IsLoaded: true, IsFixedRegionSession: true } reusablePanel)
            {
                panel = reusablePanel;
                _panelLastUsedUtc = DateTime.UtcNow;
                if (!panel.IsVisible)
                {
                    panel.Show();
                }
            }
            else
            {
                panel = CreatePanel(resolved.PixelRect, trace);
                panel.Show();
            }

            trace?.Mark(TracePoint.ShowRequested);
            await panel.StartFixedRegionScreenshotAsync(
                png,
                region,
                wasClamped: resolved.WasClamped,
                stealFocus: false,
                trace: trace);
        }
        finally
        {
            _fixedRegionCaptureInFlight = false;
        }
    }

    internal void BeginFixedRegionSelection(
        bool translateAfterSave,
        bool createNewPreset = false,
        string? customHint = null,
        bool restoreSettingsAfter = false,
        InteractionTrace? trace = null)
    {
        _ = Dispatcher.Invoke(async () =>
        {
            if (_desktopSnapshotInFlight || _exitInProgress) return;
            _shellSettings = ShellSettingsStore.Load();
            if (createNewPreset && _shellSettings.FixedCaptureRegions.Count >= FixedCaptureRegion.MaxPresetCount)
            {
                Notify("固定区域预设已达上限", $"最多可保存 {FixedCaptureRegion.MaxPresetCount} 个预设。", Forms.ToolTipIcon.Warning);
                return;
            }

            var restoreWorkbench = restoreSettingsAfter && _webWorkbench is { IsVisible: true };
            var hadOwnVisibleWindow =
                restoreWorkbench ||
                (_activePanel is { IsVisible: true, IsPrewarming: false }) ||
                (_activeOverlay is not null && _activeOverlay.IsVisible) ||
                (_activeHighlight is not null) ||
                (_activeQuickSearch is { IsVisible: true, IsPrewarming: false });

            CloseActivePanel();
            CloseActiveOverlay();
            DismissActiveHighlight();
            if (_activeQuickSearch is { IsVisible: true, IsPrewarming: false } quickSearch)
            {
                quickSearch.Hide();
            }
            if (restoreWorkbench)
            {
                _webWorkbench!.Hide();
            }
            var frozenSnapshot = await CaptureDesktopSnapshotAsync(hadOwnVisibleWindow, trace);
            if (_exitInProgress)
            {
                frozenSnapshot?.Dispose();
                return;
            }
            EnsureSoftwareRenderMode();
            var overlay = new CaptureOverlayWindow(frozenSnapshot);
            var previousOutline = !createNewPreset ? _shellSettings.ActiveFixedRegion?.PixelRect : null;
            overlay.ConfigureMode(
                CaptureOverlayMode.SelectFixedRegion,
                previousFixedRegionPixels: previousOutline,
                customHint: customHint,
                skipPngEncoding: !translateAfterSave);

            var capturedSelection = false;
            _activeOverlay = overlay;
            overlay.Closed += (_, _) =>
            {
                if (ReferenceEquals(_activeOverlay, overlay))
                {
                    _activeOverlay = null;
                }
                if (!translateAfterSave || !capturedSelection)
                {
                    if (restoreWorkbench && _webWorkbench is not null)
                    {
                        _webWorkbench.Show();
                    }
                }
            };
            overlay.Captured += async (_, capture) =>
            {
                capturedSelection = true;
                try
                {
                    FixedCaptureRegion saved;
                    try
                    {
                        saved = SaveFixedRegionSelection(capture.PixelBounds, createNewPreset);
                    }
                    catch (Exception exception)
                    {
                        if (translateAfterSave)
                        {
                            var errorPanel = CreatePanel(ScreenGeometry.WorkAreaForPixel(ScreenGeometry.CursorPixels()), trace);
                            errorPanel.Show();
                            trace?.Mark(TracePoint.ShowRequested);
                            errorPanel.ShowImmediateFailure(exception.Message);
                        }
                        else
                        {
                            Notify("固定区域保存失败", exception.Message, Forms.ToolTipIcon.Error);
                        }
                        return;
                    }

                    if (translateAfterSave)
                    {
                        ShowFixedRegionHighlight(saved.PixelRect, previewLabel: null);
                        var panel = CreatePanel(saved.PixelRect, trace);
                        panel.Show();
                        trace?.Mark(TracePoint.ShowRequested);
                        await panel.StartFixedRegionScreenshotAsync(
                            capture.Png,
                            saved,
                            wasClamped: false,
                            stealFocus: true,
                            trace: trace);
                    }
                    else
                    {
                        ShowFixedRegionHighlight(saved.PixelRect, $"{saved.Name} · {saved.Width}×{saved.Height} px");
                    }
                }
                catch (Exception ex)
                {
                    DiagnosticsLog.Log(ex, DiagnosticsLog.DiagnosticsStage.Capture);
                    Notify("固定区域截图失败", "处理固定区域截图时出现异常，请重试。", Forms.ToolTipIcon.Warning);
                }
                finally
                {
                    capture.Bitmap?.Dispose();
                }
            };
            overlay.Failed += (_, message) =>
            {
                if (translateAfterSave)
                {
                    var panel = CreatePanel(ScreenGeometry.WorkAreaForPixel(ScreenGeometry.CursorPixels()), trace);
                    panel.Show();
                    trace?.Mark(TracePoint.ShowRequested);
                    panel.ShowImmediateFailure(message);
                }
                else
                {
                    Notify("框选固定区域失败", message, Forms.ToolTipIcon.Error);
                }
            };
            overlay.Show();
            overlay.Activate();
        });
    }

    internal void PreviewActiveFixedRegion()
    {
        _shellSettings = ShellSettingsStore.Load();
        if (_shellSettings.ActiveFixedRegion is not { } region)
        {
            return;
        }
        var resolved = FixedRegionResolver.Resolve(region, ScreenGeometry.VirtualScreenPixels());
        if (!resolved.CanCapture)
        {
            return;
        }
        var label = resolved.WasClamped
            ? $"{region.Name} · { (int)resolved.PixelRect.Width }×{ (int)resolved.PixelRect.Height } px（已适配）"
            : $"{region.Name} · {region.Width}×{region.Height} px";
        ShowFixedRegionHighlight(resolved.PixelRect, label);
    }

    internal void ClearActiveFixedRegion()
    {
        _shellSettings = ShellSettingsStore.Load();
        if (_shellSettings.ActiveFixedRegion is not { } active)
        {
            return;
        }
        DismissActiveHighlight();
        _shellSettings = ShellSettingsStore.Update(current =>
        {
            var (regions, nextActiveId) = FixedRegionResolver.Remove(
                current.FixedCaptureRegions,
                active.Id,
                current.ActiveFixedRegionId);
            return current with
            {
                FixedCaptureRegions = regions,
                ActiveFixedRegionId = nextActiveId,
            };
        });
        _webWorkbench?.RefreshSettingsState();
    }

    internal void SwitchActiveFixedRegion(string regionId)
    {
        if (string.IsNullOrWhiteSpace(regionId))
        {
            return;
        }
        _shellSettings = ShellSettingsStore.Update(current =>
        {
            var nextActiveId = FixedRegionResolver.Select(current.FixedCaptureRegions, regionId);
            return current with
            {
                ActiveFixedRegionId = nextActiveId,
            };
        });
        _webWorkbench?.RefreshSettingsState();
    }

    private void ShowFixedRegionHighlight(Rect pixelRect, string? previewLabel)
    {
        EnsureSoftwareRenderMode();
        DismissActiveHighlight();
        var highlight = new RegionHighlightWindow();
        _activeHighlight = highlight;
        highlight.Closed += (_, _) =>
        {
            if (ReferenceEquals(_activeHighlight, highlight))
            {
                _activeHighlight = null;
            }
        };
        if (string.IsNullOrWhiteSpace(previewLabel))
        {
            highlight.ShowFlash(pixelRect);
        }
        else
        {
            highlight.ShowPreview(pixelRect, previewLabel);
        }
    }

    private void DismissActiveHighlight()
    {
        var highlight = _activeHighlight;
        _activeHighlight = null;
        highlight?.DismissImmediately();
    }

    private void RefreshAllRouteSurfaces()
    {
        _webWorkbench?.RefreshRouteState();
        _activeQuickSearch?.RefreshRouteSelection();
        _activePanel?.RefreshRouteSelection();
    }

    private void ScheduleCompactPrewarm(int delayMs, Action warm)
    {
        var timer = new System.Windows.Threading.DispatcherTimer(
            System.Windows.Threading.DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(delayMs),
        };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (_exitInProgress || SuppressStartupForTests || CompactWebUiHost.IsDisabledByEnvironment()) return;
            try { warm(); }
            catch (Exception ex) { DiagnosticsLog.Log(ex, DiagnosticsLog.DiagnosticsStage.Startup); }
        };
        timer.Start();
    }

    private TranslationPanelWindow CreatePanel(Rect anchorPixels, InteractionTrace? trace = null)
    {
        CancelIdleReclaim();
        DismissFloatingTrigger(immediate: true);
        _panelLastUsedUtc = DateTime.UtcNow;
        var sourceWindowForPanel = _lastSelectionSourceWindow;

        if (_activePanel is { IsLoaded: true, IsClosing: false, ForceClose: false } existing &&
            !SuppressStartupForTests)
        {
            var previousSession = existing.CreateSessionSnapshot();
            if (previousSession is not null && !SharedSessionStore.TryStore(previousSession, out var rejection))
            {
                LogSessionStoreRejection(rejection);
            }
            trace?.Mark(TracePoint.WindowConstructionStarted);
            existing.PrepareForReuse(
                anchorPixels,
                text => ReplaceInSourceWindowAsync(sourceWindowForPanel, text));
            trace?.Mark(TracePoint.WindowConstructionEnded);
            return existing;
        }

        DestroyActivePanel();
        trace?.Mark(TracePoint.WindowConstructionStarted);
        var panel = CreatePanelWindow(anchorPixels, sourceWindowForPanel);
        trace?.Mark(TracePoint.WindowConstructionEnded);
        return panel;
    }

    private TranslationPanelWindow CreatePanelWindow(Rect anchorPixels, nint sourceWindowForPanel)
    {
        EnsureSoftwareRenderMode();
        var panel = new TranslationPanelWindow(
            anchorPixels,
            _history.Value,
            () => ShellSettingsStore.Current,
            page => ShowSettings(page: page),
            OpenInMainWindow,
            _vocabulary.Value)
        {
            RouteChanged = RefreshAllRouteSurfaces,
            RecaptureFixedRegionRequested = () => _ = BeginFixedRegionCaptureAsync(new InteractionTrace("fixed-region")),
            ReselectFixedRegionRequested = () => BeginFixedRegionSelection(translateAfterSave: true, createNewPreset: false),
            OpenComparisonInMainRequested = OpenComparisonInMainWindow,
            ReplaceInSourceWindowRequested = text => ReplaceInSourceWindowAsync(sourceWindowForPanel, text),
        };
        _activePanel = panel;
        panel.IsVisibleChanged += OnSurfaceVisibilityChanged;
        panel.Closed += (_, _) =>
        {
            if (ReferenceEquals(_activePanel, panel))
            {
                _activePanel = null;
            }
            EvaluateIdleReclaimSchedule();
        };
        return panel;
    }

    /// <summary>
    /// "Expand in main window" carries the finished session instead of
    /// re-translating: source, language pair, the existing translation and
    /// the session's REAL state — an unfinished result must never be
    /// upgraded to Completed by the expansion.
    /// </summary>
    internal void OpenInMainWindow(
        string source, string? targetLang, string? sourceLang, string? translation,
        TranslationSessionState sessionState)
    {
        ShowWebWorkbench("workbench");
        var hasFinished = sessionState == TranslationSessionState.Completed &&
                          !string.IsNullOrWhiteSpace(translation);
        _webWorkbench?.OpenWithText(
            source,
            from: sourceLang,
            to: targetLang,
            translate: !hasFinished && !string.IsNullOrWhiteSpace(source),
            routes: 1,
            carriedTranslation: hasFinished ? translation : null);
    }

    internal void OpenComparisonInMainWindow(
        string source,
        string? targetLang,
        string? sourceLang,
        IReadOnlyList<ComparisonSlotTransferItem> items)
    {
        ShowWebWorkbench("workbench");
        var carried = items is { Count: >= ComparisonSettings.MinActiveEngines } ? items : null;
        var hasCarriedState = carried is not null && carried.Any(item =>
            item.Stage == ComparisonSlotStage.Standby ||
            (item.Stage == ComparisonSlotStage.Completed && !string.IsNullOrWhiteSpace(item.Text)) ||
            item.Stage is ComparisonSlotStage.Partial or ComparisonSlotStage.Failed or ComparisonSlotStage.Blocked or ComparisonSlotStage.Cancelled);
        var routeCount = Math.Clamp(carried?.Count ?? ComparisonSettings.MinActiveEngines, ComparisonSettings.MinActiveEngines, ComparisonSettings.MaxEngines);
        _webWorkbench?.OpenWithText(
            source,
            from: sourceLang,
            to: targetLang,
            translate: !hasCarriedState && !string.IsNullOrWhiteSpace(source),
            routes: routeCount,
            carriedComparisonItems: hasCarriedState ? carried : null);
    }

    private static Task<bool> ReplaceInSourceWindowAsync(nint targetWindow, string? text)
    {
        if (targetWindow == 0 || string.IsNullOrEmpty(text))
        {
            return Task.FromResult(false);
        }
        return ClipboardSelectionService.WriteTextBackToWindowAsync(targetWindow, text);
    }

    private QuickSearchWindow CreateQuickSearchWindow()
    {
        EnsureSoftwareRenderMode();
        var window = new QuickSearchWindow(_history.Value, _vocabulary.Value, page => ShowSettings(page: page))
        {
            RouteChanged = RefreshAllRouteSurfaces,
        };
        _activeQuickSearch = window;
        window.IsVisibleChanged += OnSurfaceVisibilityChanged;
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_activeQuickSearch, window)) _activeQuickSearch = null;
            EvaluateIdleReclaimSchedule();
        };
        return window;
    }

    private void ShowQuickSearch(InteractionTrace? trace = null)
    {
        Dispatcher.Invoke(() =>
        {
            CancelIdleReclaim();
            var created = _activeQuickSearch is null;
            if (created)
            {
                trace?.Mark(TracePoint.WindowConstructionStarted);
                _ = CreateQuickSearchWindow();
                trace?.Mark(TracePoint.WindowConstructionEnded);
            }
            if (_activeQuickSearch is null)
            {
                return;
            }
            _quickSearchLastUsedUtc = DateTime.UtcNow;
            trace?.Mark(TracePoint.ShowRequested);
            _activeQuickSearch.Show();
            if (!created)
            {
                ClampWindowToActiveMonitorWorkArea(_activeQuickSearch);
            }
            _activeQuickSearch.Activate();
            _activeQuickSearch.Focus();
            if (trace is not null)
            {
                if (created) InteractionTraceWindow.ObserveFirstLoad(trace, _activeQuickSearch);
                InteractionTraceWindow.MarkNextRenderCallback(trace);
                InteractionTraceWindow.MarkInteractiveReadyAfterShow(
                    trace, _activeQuickSearch, onReady: static t => InteractionTraceCollector.Publish(t));
            }
        });
    }

    private void CloseActivePanel()
    {
        if (_activePanel is { IsVisible: true, IsPrewarming: false } panel)
        {
            var session = panel.CreateSessionSnapshot();
            if (session is not null && !SharedSessionStore.TryStore(session, out var rejection))
            {
                // The panel hides right after; nothing can show the reason.
                LogSessionStoreRejection(rejection);
            }
            panel.Hide();
        }
    }

    /// <summary>
    /// C05: real destruction for session replacement — a new translation
    /// supersedes the old one, so its surface finally closes.
    /// N01: captures a snapshot into the session store before closing.
    /// </summary>
    private void DestroyActivePanel()
    {
        if (_activePanel is { } panel)
        {
            var session = panel.CreateSessionSnapshot();
            if (session is not null && !SharedSessionStore.TryStore(session, out var rejection))
            {
                // The panel is force-closed right after; the rejection can
                // only be recorded.
                LogSessionStoreRejection(rejection);
            }
            panel.ForceClose = true;
            panel.Close();
        }
        _activePanel = null;
    }

    private DateTime _panelLastUsedUtc = DateTime.MinValue;
    private DateTime _quickSearchLastUsedUtc = DateTime.MinValue;

    /// <summary>
    /// C05/A06/N01: bring back the most recently USED hidden surface without
    /// resending anything — the window instance kept its session, or the in-memory
    /// session store restores the snapshot. ZERO RESEND GUARANTEE.
    /// </summary>
    private void RestoreRecentSurface()
    {
        var panelUsable = _panelLastUsedUtc != DateTime.MinValue && _activePanel is { IsLoaded: true };
        var quickUsable = _quickSearchLastUsedUtc != DateTime.MinValue && _activeQuickSearch is { IsLoaded: true };
        if (panelUsable || quickUsable)
        {
            var restorePanel = panelUsable &&
                (!quickUsable || _panelLastUsedUtc >= _quickSearchLastUsedUtc);
            if (restorePanel)
            {
                CancelIdleReclaim();
                _activePanel!.Show();
                ClampWindowToActiveMonitorWorkArea(_activePanel);
                _activePanel.Activate();
                _panelLastUsedUtc = DateTime.UtcNow;
            }
            else
            {
                CancelIdleReclaim();
                _activeQuickSearch!.Show();
                ClampWindowToActiveMonitorWorkArea(_activeQuickSearch);
                _activeQuickSearch.Activate();
                _quickSearchLastUsedUtc = DateTime.UtcNow;
            }
            return;
        }

        // N01: neither window is active in memory -> restore from session store
        var stored = SharedSessionStore.PopRecent();
        if (stored is not null)
        {
            RestoreStoredSession(stored);
            return;
        }

        Notify(
            "暂无可恢复的翻译",
            "会话已结束；按划词/截图快捷键开始新翻译。",
            Forms.ToolTipIcon.Info);
    }

    private void RestoreStoredSession(StoredSession session)
    {
        var panel = CreatePanel(CursorAnchorPixels());
        panel.RestoreSession(session);
        panel.Show();
        panel.Activate();
        _panelLastUsedUtc = DateTime.UtcNow;
    }

    private void CloseActiveOverlay()
    {
        _activeOverlay?.Close();
        _activeOverlay = null;
    }

    /// <summary>Surfaces one-shot startup notices as tray balloons.</summary>
    private void AnnounceStartupNotice()
    {
        var notice = CoreBridge.TakeStartupNotice();
        if (!string.IsNullOrWhiteSpace(notice))
        {
            Notify("配置已重置", notice, Forms.ToolTipIcon.Warning);
        }
    }

    /// <summary>Where the popup should appear, in physical pixels.</summary>
    /// <remarks>
    /// The text caret is a better anchor than the mouse when the user selected
    /// with the keyboard, so it is preferred when the foreground app exposes it.
    /// A line-height vertical clearance around the caret/cursor prevents Below/Above
    /// placement from clipping into the selected text line.
    /// </remarks>
    private static Rect CursorAnchorPixels()
    {
        if (TryGetCaretRectPixels() is { } caretRect)
        {
            return caretRect;
        }
        var point = ScreenGeometry.CursorPixels();
        return new Rect(point.X - 4, point.Y - 14, 8, 28);
    }

    private static Rect? TryGetCaretRectPixels()
    {
        var foreground = NativeMethods.GetForegroundWindow();
        if (foreground == 0)
        {
            return null;
        }
        var thread = NativeMethods.GetWindowThreadProcessId(foreground, out _);
        var info = new NativeGuiThreadInfo
        {
            Size = (uint)Marshal.SizeOf<NativeGuiThreadInfo>(),
        };
        if (!NativeMethods.GetGUIThreadInfo(thread, ref info) || info.CaretWindow == 0)
        {
            return null;
        }
        var topLeft = new NativePoint(info.CaretRect.Left, info.CaretRect.Top);
        var bottomRight = new NativePoint(info.CaretRect.Right, info.CaretRect.Bottom);
        if (!NativeMethods.ClientToScreen(info.CaretWindow, ref topLeft) ||
            !NativeMethods.ClientToScreen(info.CaretWindow, ref bottomRight))
        {
            return null;
        }
        var height = Math.Max(24, bottomRight.Y - topLeft.Y);
        var width = Math.Max(8, bottomRight.X - topLeft.X);
        return new Rect(topLeft.X - 2, topLeft.Y - 4, width + 4, height + 8);
    }

    /// <summary>
    /// Applies a settings snapshot: registers the hotkey set atomically and,
    /// on success, adopts theme/tray/engine surfaces. Returns a typed
    /// outcome so callers (settings save, startup) can tell a settings
    /// PROBE failure (candidate lost, previous set live again) apart from a
    /// real global failure — by evidence, not by guessing.
    /// </summary>
    private ShellApplyOutcome TryApplyShellSettings(ShellSettings settings, bool allowDisableOccupiedDefaults = true)
    {
        var candidateSettings = allowDisableOccupiedDefaults
            ? settings.DisableFactoryDefaultsConflictingWithCustom()
            : settings;
        var validationError = candidateSettings.ValidateHotkeys();
        if (validationError is not null)
        {
            return ShellApplyOutcome.Failed(ShellApplyFailureKind.InvalidHotkeys, validationError);
        }
        if (_hotkeys is null)
        {
            return ShellApplyOutcome.Failed(ShellApplyFailureKind.HotkeyUnavailable, "快捷键服务未就绪");
        }

        _hotkeyFailureReportedThisAttempt = false;
        if (!_hotkeys.TryRegisterSafeDefaults(
                settings,
                out var activeSettings,
                out var conflict,
                out var disabledDefaults,
                out var persistenceError,
                disableOccupiedDefaults: allowDisableOccupiedDefaults))
        {
            // Route by evidence, never by cycle state: a probe failure with
            // a healthy previous set stays settings-inline only, and a
            // global failure is reported exactly ONCE per attempt — by the
            // service event when the restore failed too, otherwise here.
            // Even inside an ALREADY OPEN failure cycle the App must report:
            // the coordinator keeps the single balloon per cycle, collapses
            // an identical detail to a silent no-op, and turns a CHANGED
            // detail into a status-only refresh — without this report the
            // second conflict would leave the stale first detail on the
            // workbench footer and in the tray for the whole cycle.
            var route = ShellApplyFailureRouting.Classify(
                _hotkeys.IsFullyAvailable, _hotkeyFailureReportedThisAttempt);
            if (route == ShellApplyFailureRoute.ProbeInlineOnly)
            {
                // Probe failure: the candidate lost, but the previous set is
                // fully live again. The settings window reports this inline;
                // NO global unavailable state, NO balloon and NO workbench
                // transient may be raised for it.
                return ShellApplyOutcome.Failed(
                    ShellApplyFailureKind.HotkeyConflictRestored, conflict);
            }
            if (route == ShellApplyFailureRoute.AppMustReport)
            {
                // Real global failure nobody reported yet. The service event
                // could not have fired — e.g. the previous set is empty, so
                // its restore trivially "succeeded" (startup, or a set that
                // was already fully dead).
                OnHotkeyFailure(conflict ?? "未知快捷键");
            }
            return ShellApplyOutcome.Failed(ShellApplyFailureKind.HotkeyUnavailable, conflict);
        }

        _shellSettings = activeSettings;
        UpdateMouseTriggerHook(activeSettings.FloatingTriggerEnabled);
        SyncNetworkProxyToCore(activeSettings);
        InterfaceKeys.Apply(activeSettings);
        ThemeService.Apply(activeSettings.Theme);
        // Full success closes any active failure cycle: surfaces clear and a
        // future failure may notify again. Idempotent when nothing failed.
        OnHotkeyRestored();
        UpdateTrayTooltip();

        if (disabledDefaults.Count > 0)
        {
            var notice = HotkeyService.DescribeDisabledDefaultsFeedback(disabledDefaults, persistenceError);
            if (_hotkeyFailure.ReportDegradation(notice))
            {
                var title = persistenceError is null ? "默认快捷键已停用" : "快捷键停用未能保存";
                Notify(title, notice, Forms.ToolTipIcon.Warning);
            }
        }
        else
        {
            _hotkeyFailure.ClearDegradation();
        }

        return ShellApplyOutcome.Ok();
    }

    /// <summary>
    /// A global hotkey failure was observed (service event, a startup
    /// registration that left zero live hotkeys, or a settings save that
    /// failed with nobody else reporting — open cycle or not). Balloons once
    /// per failure cycle, keeps the workbench footer's resident Hotkey
    /// channel current and stops the tray from claiming shortcuts that are
    /// dead; repeats of the same detail are collapsed by the coordinator.
    /// </summary>
    private void OnHotkeyFailure(string detail)
    {
        var decision = _hotkeyFailure.ReportFailure(detail);
        if (decision == HotkeyFailureDecision.None)
        {
            return;
        }
        // Keep this inside the app. A tray notification is too loud for a
        // setting the user can fix in context, and exposes implementation
        // language away from the relevant controls.
        _webWorkbench?.SetShortcutConflict(detail);
        UpdateTrayTooltip();
    }

    /// <summary>
    /// The hotkey set is fully live again. Closes the failure cycle exactly
    /// once, clears the resident footer channel (falling back to
    /// EngineConfig/Ready) and restores the tray's shortcut claims.
    /// </summary>
    private void OnHotkeyRestored()
    {
        if (!_hotkeyFailure.ReportRecovery())
        {
            return;
        }
        _webWorkbench?.SetShortcutConflict(null);
        UpdateTrayTooltip();
    }

    // ================= Tray =================
    private WebWorkbenchWindow CreateWebWorkbenchWindow()
    {
        EnsureSoftwareRenderMode();
        var coordinator = new TranslationCoordinator(_history.Value, _vocabulary.Value);
        var window = new WebWorkbenchWindow(coordinator, destination =>
        {
            switch (destination)
            {
                case "quicksearch": ShowQuickSearch(); break;
                case "selection": OpenFloatingPanelFromWorkbench(null); break;
                case "screenshot": BeginCapture(); break;
                case "library": ShowWebWorkbench("library"); break;
                case "engines": ShowWebWorkbench("engines"); break;
                case "settings": ShowWebWorkbench("settings"); break;
                case "reopenOnboarding": OpenOnboarding(_webWorkbench); break;
                case "openOfflineHelp": ShowSettings(page: "help"); break;
                case "exit": ExitApplication(); break;
            }
        })
        {
            OpenFloatingRequested = OpenFloatingPanelFromWorkbench,
            ApplyShellSettingsCallback = s => TryApplyShellSettings(s, allowDisableOccupiedDefaults: false),
            SetHotkeysSuspendedCallback = suspended => _hotkeys?.SetSuspended(suspended),
            OwnedHotkeysCallback = () => _hotkeys?.CurrentHotkeys.Values.ToArray() ?? [],
            SelectFixedRegionCallback = createNew => BeginFixedRegionSelection(
                translateAfterSave: false,
                createNewPreset: createNew,
                restoreSettingsAfter: true),
            PreviewFixedRegionCallback = PreviewActiveFixedRegion,
            ClearFixedRegionCallback = ClearActiveFixedRegion,
            SwitchFixedRegionCallback = SwitchActiveFixedRegion,
            SettingsHistoryStore = _history.Value,
            SettingsVocabularyStore = _vocabulary.Value,
        };
        window.RouteChanged += RefreshAllRouteSurfaces;
        window.SetShortcutConflict(_hotkeyFailure.ActiveDetail);
        window.IsVisibleChanged += OnSurfaceVisibilityChanged;
        window.InitializationFailed += (_, _) =>
        {
            _webWorkbenchUnavailable = true;
            if (ReferenceEquals(_webWorkbench, window))
            {
                _webWorkbench = null;
            }
            try
            {
                window.ForceClose = true;
                if (!window.IsVisible)
                {
                    window.Close();
                }
            }
            catch
            {
            }
        };
        window.Closing += (_, args) =>
        {
            if (_exitInProgress || window.ForceClose || _webWorkbenchUnavailable) return;
            args.Cancel = true;
            if (_shellSettings.CloseMainWindowToTray)
                window.Hide();
            else
                _ = Dispatcher.BeginInvoke(ExitApplication);
        };
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_webWorkbench, window))
            {
                _webWorkbench = null;
            }
            EvaluateIdleReclaimSchedule();
        };
        return window;
    }

    private void ShowWebWorkbench(
        string? surface = null,
        InteractionTrace? trace = null,
        string? enginesView = null,
        CustomTranslationApiOptions? customApiDraft = null)
    {
        if (_exitInProgress) return;
        CancelIdleReclaim();

        var createdFresh = false;
        (string Source, string From, string To, string Surface)? restoredDraft = null;
        if (_webWorkbench is null)
        {
            _webWorkbenchUnavailable = false;
            createdFresh = true;
            trace?.Mark(TracePoint.WindowConstructionStarted);
            var window = CreateWebWorkbenchWindow();
            window.StartupTrace = trace;
            _webWorkbench = window;
            trace?.Mark(TracePoint.WindowConstructionEnded);
            WindowPositioner.ConvergeFirstShow(window);
            restoredDraft = _savedWorkbenchDraft;
            _savedWorkbenchDraft = null;
        }
        var workbench = _webWorkbench;
        if (restoredDraft is { } draft)
        {
            workbench.RestoreIdleDraft(draft.Source, draft.From, draft.To, surface ?? draft.Surface);
        }
        if (surface is not null && (restoredDraft is null || enginesView is not null || customApiDraft is not null))
        {
            workbench.ShowSurface(surface, enginesView, customApiDraft);
        }
        if (trace is not null)
        {
            trace.Mark(TracePoint.ShowRequested);
            if (!workbench.IsLoaded)
                InteractionTraceWindow.ObserveFirstLoad(trace, workbench);
        }
        workbench.EnsureRevealedForUser();
        workbench.Show();
        if (workbench.WindowState == WindowState.Minimized) workbench.WindowState = WindowState.Normal;
        if (!createdFresh)
        {
            ClampWindowToActiveMonitorWorkArea(workbench);
        }
        workbench.Activate();
        if (trace is not null)
        {
            InteractionTraceWindow.MarkNextRenderCallback(trace);
            if (workbench.IsUiReady)
                PublishWhenInteractive();
            else
                workbench.UiReady += OnReady;

            void OnReady(object? sender, EventArgs args)
            {
                workbench.UiReady -= OnReady;
                PublishWhenInteractive();
            }

            void PublishWhenInteractive() =>
                InteractionTraceWindow.MarkInteractiveReadyAfterShow(
                    trace, workbench, onReady: static t => InteractionTraceCollector.Publish(t));
        }
    }

    private void OpenFloatingPanelFromWorkbench(string? sourceText)
    {
        if (_exitInProgress) return;
        CancelIdleReclaim();
        var trimmed = sourceText?.Trim();
        if (!string.IsNullOrWhiteSpace(trimmed))
        {
            var panel = CreatePanel(CursorAnchorPixels());
            panel.Show();
            panel.Activate();
            _ = panel.StartTextAsync(trimmed);
            return;
        }
        if (_panelLastUsedUtc != DateTime.MinValue && _activePanel is { IsLoaded: true } existing)
        {
            existing.RefreshRouteSelection();
            existing.Show();
            ClampWindowToActiveMonitorWorkArea(existing);
            existing.Activate();
            _panelLastUsedUtc = DateTime.UtcNow;
            return;
        }
        var fresh = CreatePanel(CursorAnchorPixels());
        fresh.SetSourceExpanded(true, focusEditor: true);
        fresh.Show();
        fresh.Activate();
    }

    // ================= Two-stage tray idle memory reclaim & monitor clamping =================

    private int SoftIdleSeconds
    {
        get
        {
            if (_softIdleOverrideSeconds is { } overridden)
            {
                return overridden;
            }
            if (int.TryParse(Environment.GetEnvironmentVariable("POPGLOT_SOFT_IDLE_SECONDS"), out var parsed))
            {
                return Math.Clamp(parsed, 1, 3600);
            }
            return 25;
        }
    }

    private int DeepIdleSeconds
    {
        get
        {
            if (_deepIdleOverrideSeconds is { } overridden)
            {
                return overridden;
            }
            if (int.TryParse(Environment.GetEnvironmentVariable("POPGLOT_DEEP_IDLE_SECONDS"), out var parsed))
            {
                return Math.Clamp(parsed, 2, 7200);
            }
            var lowMemoryMachine = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes <= 8L * 1024 * 1024 * 1024;
            return lowMemoryMachine ? 60 : 120;
        }
    }

    private bool AnyMainSurfaceVisible() =>
        (_webWorkbench is { IsVisible: true }) ||
        (_activePanel is { IsVisible: true, IsPrewarming: false }) ||
        (_activeQuickSearch is { IsVisible: true, IsPrewarming: false }) ||
        (_activeOverlay is { IsVisible: true }) ||
        (_onboardingWindow is { IsVisible: true });

    private void OnSurfaceVisibilityChanged(object? sender, DependencyPropertyChangedEventArgs e)
    {
        if (_exitInProgress)
        {
            return;
        }

        var isVisible = e.NewValue is true;
        if (isVisible)
        {
            if ((sender is TranslationPanelWindow panel && panel.IsPrewarming) ||
                (sender is QuickSearchWindow qs && qs.IsPrewarming))
            {
                return;
            }
            CancelIdleReclaim();
            return;
        }

        try
        {
            switch (sender)
            {
                case WebWorkbenchWindow wb when !wb.ForceClose && !_webWorkbenchUnavailable:
                    wb.OnHiddenToTray();
                    break;
                case TranslationPanelWindow panel when !panel.IsPrewarming && !panel.ForceClose && !panel.IsClosing:
                    panel.OnHiddenToTray();
                    break;
                case QuickSearchWindow qs when !qs.IsPrewarming && !qs.ForceClose:
                    qs.OnHiddenToTray();
                    break;
            }
        }
        catch (Exception ex)
        {
            DiagnosticsLog.Log(ex, DiagnosticsLog.DiagnosticsStage.Tray);
        }

        EvaluateIdleReclaimSchedule();
    }

    private void CancelIdleReclaim()
    {
        _idleReclaimTimer?.Stop();
        _idleReclaimStage = IdleReclaimStage.None;
    }

    private void StopIdleReclaimTimer()
    {
        if (_idleReclaimTimer is not null)
        {
            _idleReclaimTimer.Stop();
            _idleReclaimTimer.Tick -= OnIdleReclaimTimerTick;
            _idleReclaimTimer = null;
        }
        _idleReclaimStage = IdleReclaimStage.None;
    }

    private void ScheduleInitialBackgroundIdleTrim(TimeSpan? delay = null)
    {
        if (_exitInProgress || SuppressStartupForTests || AnyMainSurfaceVisible())
        {
            return;
        }
        var wait = delay ?? TimeSpan.FromSeconds(Math.Min(10, SoftIdleSeconds));
        _idleReclaimStage = IdleReclaimStage.InitialBackgroundTrim;
        ArmIdleReclaimTimer(wait);
    }

    private void EvaluateIdleReclaimSchedule()
    {
        if (_exitInProgress || SuppressStartupForTests || _idleReclaimRunning)
        {
            return;
        }
        if (AnyMainSurfaceVisible())
        {
            CancelIdleReclaim();
            return;
        }
        if (_idleReclaimStage is IdleReclaimStage.SoftPending
            or IdleReclaimStage.DeepPending
            or IdleReclaimStage.DeepCompleted)
        {
            return;
        }

        _idleReclaimStage = IdleReclaimStage.SoftPending;
        ArmIdleReclaimTimer(TimeSpan.FromSeconds(SoftIdleSeconds));
    }

    private void ArmIdleReclaimTimer(TimeSpan interval)
    {
        if (_idleReclaimTimer is null)
        {
            _idleReclaimTimer = new System.Windows.Threading.DispatcherTimer(
                System.Windows.Threading.DispatcherPriority.Background,
                Dispatcher);
            _idleReclaimTimer.Tick += OnIdleReclaimTimerTick;
        }
        _idleReclaimTimer.Stop();
        _idleReclaimTimer.Interval = interval < TimeSpan.FromMilliseconds(250)
            ? TimeSpan.FromMilliseconds(250)
            : interval;
        _idleReclaimTimer.Start();
    }

    private void OnIdleReclaimTimerTick(object? sender, EventArgs e)
    {
        _idleReclaimTimer?.Stop();
        if (_exitInProgress || _idleReclaimRunning || AnyMainSurfaceVisible())
        {
            if (AnyMainSurfaceVisible())
            {
                _idleReclaimStage = IdleReclaimStage.None;
            }
            return;
        }

        var stage = _idleReclaimStage;
        switch (stage)
        {
            case IdleReclaimStage.InitialBackgroundTrim:
                _ = ExecuteInitialBackgroundTrimAsync();
                break;
            case IdleReclaimStage.SoftPending:
                _ = ExecuteSoftIdleReclaimAsync();
                break;
            case IdleReclaimStage.DeepPending:
                _ = ExecuteDeepIdleReclaimAsync();
                break;
        }
    }

    private async Task ExecuteInitialBackgroundTrimAsync()
    {
        if (_idleReclaimRunning || _exitInProgress || AnyMainSurfaceVisible())
        {
            return;
        }
        _idleReclaimRunning = true;
        try
        {
            FreeTranslateService.TrimIdleCache();
            CoreBridge.TrimIdleResources();
            await Task.Run(CompactAndTrimMemory);
            if (!_exitInProgress && !AnyMainSurfaceVisible())
            {
                _idleReclaimStage = IdleReclaimStage.DeepCompleted;
            }
        }
        catch (Exception ex)
        {
            DiagnosticsLog.Log(ex, DiagnosticsLog.DiagnosticsStage.Tray);
        }
        finally
        {
            _idleReclaimRunning = false;
        }
    }

    private async Task ExecuteSoftIdleReclaimAsync()
    {
        if (_idleReclaimRunning || _exitInProgress || AnyMainSurfaceVisible())
        {
            return;
        }
        _idleReclaimRunning = true;
        try
        {
            if (_webWorkbench is { IsVisible: false } wb && !_webWorkbenchUnavailable)
            {
                try { await wb.SuspendForIdleAsync(); }
                catch (Exception ex) { DiagnosticsLog.Log(ex, DiagnosticsLog.DiagnosticsStage.Tray); }
            }
            if (_activePanel is { IsVisible: false, IsPrewarming: false } panel)
            {
                try
                {
                    panel.ReleaseIdleScreenshotResources();
                    await panel.SuspendForIdleAsync();
                }
                catch (Exception ex) { DiagnosticsLog.Log(ex, DiagnosticsLog.DiagnosticsStage.Tray); }
            }
            if (_activeQuickSearch is { IsVisible: false, IsPrewarming: false } qs)
            {
                try { await qs.SuspendForIdleAsync(); }
                catch (Exception ex) { DiagnosticsLog.Log(ex, DiagnosticsLog.DiagnosticsStage.Tray); }
            }

            if (_exitInProgress || AnyMainSurfaceVisible())
            {
                _idleReclaimStage = IdleReclaimStage.None;
                return;
            }

            FreeTranslateService.TrimIdleCache();
            CoreBridge.TrimIdleResources();
            await Task.Run(CompactAndTrimMemory);

            if (_exitInProgress || AnyMainSurfaceVisible())
            {
                _idleReclaimStage = IdleReclaimStage.None;
                return;
            }

            var remainingSec = Math.Max(1, DeepIdleSeconds - SoftIdleSeconds);
            _idleReclaimStage = IdleReclaimStage.DeepPending;
            ArmIdleReclaimTimer(TimeSpan.FromSeconds(remainingSec));
        }
        catch (Exception ex)
        {
            DiagnosticsLog.Log(ex, DiagnosticsLog.DiagnosticsStage.Tray);
            _idleReclaimStage = IdleReclaimStage.None;
        }
        finally
        {
            _idleReclaimRunning = false;
        }
    }

    private async Task ExecuteDeepIdleReclaimAsync()
    {
        if (_idleReclaimRunning || _exitInProgress || AnyMainSurfaceVisible())
        {
            return;
        }
        _idleReclaimRunning = true;
        try
        {
            if (_webWorkbench is { IsVisible: false } wb)
            {
                try
                {
                    _savedWorkbenchDraft = wb.CaptureIdleDraft();
                }
                catch (Exception ex)
                {
                    DiagnosticsLog.Log(ex, DiagnosticsLog.DiagnosticsStage.Tray);
                }
                try
                {
                    wb.ForceClose = true;
                    wb.Close();
                    if (ReferenceEquals(_webWorkbench, wb))
                    {
                        _webWorkbench = null;
                    }
                }
                catch (Exception ex)
                {
                    DiagnosticsLog.Log(ex, DiagnosticsLog.DiagnosticsStage.Tray);
                }
            }

            if (_activePanel is { IsVisible: false, IsPrewarming: false } panel)
            {
                try
                {
                    var snapshot = panel.CreateSessionSnapshot();
                    if (snapshot is not null && !SharedSessionStore.TryStore(snapshot, out var rejection))
                    {
                        LogSessionStoreRejection(rejection);
                    }
                    panel.ReleaseIdleScreenshotResources();
                    panel.TeardownWebUiForDeepIdle();
                }
                catch (Exception ex)
                {
                    DiagnosticsLog.Log(ex, DiagnosticsLog.DiagnosticsStage.Tray);
                }
            }

            if (_activeQuickSearch is { IsVisible: false, IsPrewarming: false } qs)
            {
                try
                {
                    qs.TeardownWebUiForDeepIdle();
                }
                catch (Exception ex)
                {
                    DiagnosticsLog.Log(ex, DiagnosticsLog.DiagnosticsStage.Tray);
                }
            }

            if (_exitInProgress || AnyMainSurfaceVisible())
            {
                _idleReclaimStage = IdleReclaimStage.None;
                return;
            }

            var ocrThreshold = TimeSpan.FromSeconds(DeepIdleSeconds);
            await Task.Run(() =>
            {
                LocalPaddleOcrService.UnloadIfIdle(ocrThreshold);
                FreeTranslateService.TrimIdleCache();
                CoreBridge.TrimIdleResources();
                CompactAndTrimMemory();
            });

            if (!_exitInProgress && !AnyMainSurfaceVisible())
            {
                _idleReclaimStage = IdleReclaimStage.DeepCompleted;
                _idleReclaimTimer?.Stop();
            }
        }
        catch (Exception ex)
        {
            DiagnosticsLog.Log(ex, DiagnosticsLog.DiagnosticsStage.Tray);
            _idleReclaimStage = IdleReclaimStage.None;
        }
        finally
        {
            _idleReclaimRunning = false;
        }
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (_exitInProgress)
        {
            return;
        }
        _ = Dispatcher.BeginInvoke(() =>
        {
            if (_exitInProgress)
            {
                return;
            }
            if (_webWorkbench is { IsVisible: true })
            {
                ClampWindowToActiveMonitorWorkArea(_webWorkbench);
            }
            if (_activePanel is { IsVisible: true, IsPrewarming: false })
            {
                ClampWindowToActiveMonitorWorkArea(_activePanel);
            }
            if (_activeQuickSearch is { IsVisible: true, IsPrewarming: false })
            {
                ClampWindowToActiveMonitorWorkArea(_activeQuickSearch);
            }
        });
    }

    private static void ClampWindowToActiveMonitorWorkArea(Window? window)
    {
        if (window is null || !window.IsLoaded || window.WindowState == WindowState.Maximized)
        {
            return;
        }
        try
        {
            var handle = new WindowInteropHelper(window).Handle;
            if (handle == 0 || !NativeMethods.GetWindowRect(handle, out var rect))
            {
                return;
            }
            var width = rect.Right - rect.Left;
            var height = rect.Bottom - rect.Top;
            if (width <= 0 || height <= 0)
            {
                return;
            }
            var center = new Point(rect.Left + (width / 2.0), rect.Top + (height / 2.0));
            var workPixels = ScreenGeometry.WorkAreaForPixel(center);
            var scale = ScreenGeometry.ScaleOfMonitorAtPixel(center);
            var minPixels = new Size(
                ScreenGeometry.DipToPixel(double.IsFinite(window.MinWidth) ? window.MinWidth : 0, scale.X),
                ScreenGeometry.DipToPixel(double.IsFinite(window.MinHeight) ? window.MinHeight : 0, scale.Y));
            var currentPixels = new Rect(rect.Left, rect.Top, width, height);
            var clampedPixels = WindowPositioner.ClampToWorkArea(currentPixels, workPixels, minPixels);
            if (Math.Abs(clampedPixels.Left - currentPixels.Left) > 1.0 ||
                Math.Abs(clampedPixels.Top - currentPixels.Top) > 1.0 ||
                Math.Abs(clampedPixels.Width - currentPixels.Width) > 1.0 ||
                Math.Abs(clampedPixels.Height - currentPixels.Height) > 1.0)
            {
                ScreenGeometry.ResizeToPixels(window, clampedPixels);
            }
        }
        catch
        {
            // Best-effort clamp must never prevent showing a window.
        }
    }

    private void CreateTrayIcon()
    {
        _trayMenu = new Forms.ContextMenuStrip
        {
            ShowImageMargin = false,
            ShowItemToolTips = true,
        };
        _trayMenu.Items.Add(new Forms.ToolStripLabel("PopGlot"));
        _trayMenu.Items.Add(new Forms.ToolStripSeparator());
        var selectionItem = _trayMenu.Items.Add("划词翻译", null, (_, _) => _ = BeginSelectionTranslationAsync(TrayActionTrace("selection")));
        var captureItem = _trayMenu.Items.Add("截图翻译", null, (_, _) => BeginCapture(ocrOnly: false, trace: TrayActionTrace("screenshot")));
        var quickSearchItem = _trayMenu.Items.Add("极速查词", null, (_, _) => ShowQuickSearch(TrayActionTrace("quicksearch")));
        _trayMenu.Items.Add(new Forms.ToolStripSeparator());
        var ocrItem = _trayMenu.Items.Add("截图取字", null, (_, _) => BeginCapture(ocrOnly: true, trace: TrayActionTrace("screenshot-ocr")));
        var fixedRegionItem = _trayMenu.Items.Add("固定区域翻译", null, (_, _) => _ = BeginFixedRegionCaptureAsync(TrayActionTrace("fixed-region")));
        var fixedRegionSubMenu = new Forms.ToolStripMenuItem("固定区域设置");
        _trayMenu.Items.Add(fixedRegionSubMenu);
        _trayMenu.Items.Add("最近翻译", null, (_, _) => RestoreRecentSurface());
        var sessionsSubMenu = new Forms.ToolStripMenuItem("暂存");
        _trayMenu.Items.Add(sessionsSubMenu);
        _trayMenu.Items.Add(new Forms.ToolStripSeparator());
        _trayMenu.Items.Add("切换翻译引擎…", null, (_, _) =>
            ShowWebWorkbench("engines", TrayActionTrace("wake-main")));
        _trayMenu.Items.Add(new Forms.ToolStripSeparator());
        _trayMenu.Items.Add("打开主工作台", null, (_, _) =>
        {
            ShowWebWorkbench("workbench", TrayActionTrace("wake-main"));
        });
        _trayMenu.Items.Add("设置", null, (_, _) => ShowSettings());
        _trayMenu.Items.Add("怎么用", null, (_, _) => ShowWebWorkbench("help"));
        _trayMenu.Items.Add("退出", null, (_, _) => ExitApplication());

        _trayMenu.Opening += (_, _) =>
        {
            _trayMenu.Renderer = ThemeService.IsHighContrast
                ? new Forms.ToolStripSystemRenderer()
                : new TrayMenuRenderer(this);

            // A live hotkey failure must stop the menu from advertising
            // shortcuts that will not fire; the actions themselves stay
            // usable (they run from the click, not the hotkey).
            var hotkeysUnavailable = _hotkeyFailure.FailureActive;

            ApplyTrayActionPresentation(
                quickSearchItem, "极速查词", _shellSettings.QuickSearchHotkey, hotkeysUnavailable);
            ApplyTrayActionPresentation(
                selectionItem, "划词翻译", _shellSettings.SelectionHotkey, hotkeysUnavailable);
            ApplyTrayActionPresentation(
                captureItem, "截图翻译", _shellSettings.ScreenshotHotkey, hotkeysUnavailable);
            ocrItem.Text = "截图取字";
            ocrItem.ToolTipText = "按住 Shift 使用截图取字";
            ApplyTrayActionPresentation(
                fixedRegionItem, "固定区域翻译", _shellSettings.FixedRegionHotkey, hotkeysUnavailable);
            var activeFixedRegion = _shellSettings.ActiveFixedRegion;
            if (activeFixedRegion is not null && !hotkeysUnavailable)
            {
                fixedRegionItem.ToolTipText =
                    $"快捷键：{_shellSettings.FixedRegionHotkey.DisplayName} · {activeFixedRegion.Name} ({activeFixedRegion.FormatCompactDimensions()})";
            }

            fixedRegionSubMenu.DropDownItems.Clear();
            var selectRegionItem = new Forms.ToolStripMenuItem(
                activeFixedRegion is null ? "框选固定区域…" : "重新框选固定区域…");
            selectRegionItem.Click += (_, _) => BeginFixedRegionSelection(translateAfterSave: false, createNewPreset: false);
            fixedRegionSubMenu.DropDownItems.Add(selectRegionItem);

            var previewRegionItem = new Forms.ToolStripMenuItem("预览当前区域")
            {
                Enabled = activeFixedRegion is not null,
            };
            previewRegionItem.Click += (_, _) => PreviewActiveFixedRegion();
            fixedRegionSubMenu.DropDownItems.Add(previewRegionItem);

            var clearRegionItem = new Forms.ToolStripMenuItem("清除当前区域")
            {
                Enabled = activeFixedRegion is not null,
            };
            clearRegionItem.Click += (_, _) => ClearActiveFixedRegion();
            fixedRegionSubMenu.DropDownItems.Add(clearRegionItem);

            if (_shellSettings.FixedCaptureRegions.Count > 1)
            {
                fixedRegionSubMenu.DropDownItems.Add(new Forms.ToolStripSeparator());
                foreach (var preset in _shellSettings.FixedCaptureRegions)
                {
                    var presetItem = new Forms.ToolStripMenuItem($"{preset.Name} ({preset.FormatCompactDimensions()})")
                    {
                        Checked = string.Equals(preset.Id, activeFixedRegion?.Id, StringComparison.OrdinalIgnoreCase),
                    };
                    var presetId = preset.Id;
                    presetItem.Click += (_, _) => SwitchActiveFixedRegion(presetId);
                    fixedRegionSubMenu.DropDownItems.Add(presetItem);
                }
            }

            if (_shellSettings.FixedCaptureRegions.Count >= 1 &&
                _shellSettings.FixedCaptureRegions.Count < FixedCaptureRegion.MaxPresetCount)
            {
                fixedRegionSubMenu.DropDownItems.Add(new Forms.ToolStripSeparator());
                var addPresetItem = new Forms.ToolStripMenuItem("新增固定区域预设…");
                addPresetItem.Click += (_, _) => BeginFixedRegionSelection(translateAfterSave: false, createNewPreset: true);
                fixedRegionSubMenu.DropDownItems.Add(addPresetItem);
            }

            sessionsSubMenu.DropDownItems.Clear();
            var sessions = SharedSessionStore.GetAll();
            sessionsSubMenu.Text = sessions.Count == 0 ? "暂存" : $"暂存 ({sessions.Count})";
            sessionsSubMenu.ToolTipText = "恢复尚未关闭的翻译";
            if (sessions.Count == 0)
            {
                var emptyItem = new Forms.ToolStripMenuItem("暂无暂存") { Enabled = false };
                sessionsSubMenu.DropDownItems.Add(emptyItem);
            }
            else
            {
                foreach (var s in sessions)
                {
                    var item = new Forms.ToolStripMenuItem(s.Summary())
                    {
                        Tag = s
                    };
                    item.Click += (_, _) => RestoreStoredSession(s);
                    sessionsSubMenu.DropDownItems.Add(item);
                }
                sessionsSubMenu.DropDownItems.Add(new Forms.ToolStripSeparator());
                var clearItem = new Forms.ToolStripMenuItem("清空暂存");
                clearItem.Click += (_, _) =>
                {
                    SharedSessionStore.Clear();
                    Notify("暂存的翻译已清空", "所有内存暂存会话已清除。", Forms.ToolTipIcon.Info);
                };
                sessionsSubMenu.DropDownItems.Add(clearItem);
            }
        };

        _trayIconImage = LoadAppIconFromResource();
        _trayIcon = new Forms.NotifyIcon
        {
            Text = "PopGlot",
            Icon = _trayIconImage,
            ContextMenuStrip = _trayMenu,
            Visible = true,
        };
        _trayIcon.MouseClick += (_, args) =>
        {
            if (args.Button == Forms.MouseButtons.Left &&
                _webWorkbench is not { IsVisible: true, IsActive: true, WindowState: not WindowState.Minimized })
            {
                ShowWebWorkbench(trace: TrayActionTrace("wake-main"));
            }
        };
        UpdateTrayTooltip();
    }

    /// <summary>
    /// Presents the shortcut separately from the action label. Clicking the
    /// menu item remains available when global registration failed.
    /// </summary>
    internal static void ApplyTrayActionPresentation(
        Forms.ToolStripItem item,
        string label,
        HotkeyBinding shortcut,
        bool hotkeysUnavailable)
    {
        item.Text = label;
        if (item is Forms.ToolStripMenuItem menuItem)
        {
            menuItem.ShortcutKeyDisplayString = hotkeysUnavailable ? string.Empty : shortcut.DisplayName;
        }
        item.ToolTipText = hotkeysUnavailable
            ? "快捷键不可用；仍可点击此项。请在设置 → 快捷键中更换组合。"
            : $"快捷键：{shortcut.DisplayName}";
    }

    /// <summary>
    /// Loads the shipped multi-size icon from the embedded resources instead
    /// of drawing a placeholder at runtime.
    /// </summary>
    private static Drawing.Icon LoadAppIconFromResource()
    {
        try
        {
            // GetResourceStream THROWS when the resource is missing (it does
            // not return null): a partial or mixed-file install must degrade
            // to the system icon, not fail the whole startup over an icon.
            var resource = Application.GetResourceStream(
                new Uri("pack://application:,,,/Assets/PopGlot-v5.ico"));
            if (resource is not null)
            {
                using var stream = resource.Stream;
                return new Drawing.Icon(stream);
            }
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or UriFormatException)
        {
        }
        return System.Drawing.SystemIcons.Application;
    }

    private void UpdateTrayTooltip()
    {
        if (_trayIcon is null)
        {
            return;
        }
        // NotifyIcon.Text is capped at 63 characters; longer text throws.
        // While a hotkey failure is active the tooltip must NOT claim
        // shortcuts that are dead; the menu text below follows the same rule.
        var text = _hotkeyFailure.FailureActive
            ? "PopGlot · 快捷键不可用"
            : "PopGlot · 右键打开菜单";
        _trayIcon.Text = text.Length > 63 ? text[..63] : text;
    }

    private void Notify(string title, string message, Forms.ToolTipIcon icon)
    {
        if (_trayIcon is null)
        {
            return;
        }
        _trayIcon.BalloonTipTitle = title;
        _trayIcon.BalloonTipText = message;
        _trayIcon.BalloonTipIcon = icon;
        _trayIcon.ShowBalloonTip(5000);
    }


    private async void ExitApplication()
    {
        if (_exitInProgress)
        {
            return;
        }
        _exitInProgress = true;
        RuntimeGate.NewWorkAllowed = false;

        // Stop producers first. The durable queues are drained only after no
        // window can enqueue another history/vocabulary mutation.
        StopIdleReclaimTimer();
        UninstallSelectionTriggers();
        DestroyActivePanel();
        _webWorkbench?.Close();
        CloseActiveOverlay();
        DismissActiveHighlight();
        if (_activeQuickSearch is { } quickSearch)
        {
            // A06: without ForceClose the quick search would CANCEL this
            // shutdown (its OnClosing hides instead of closing) and the
            // process would hang.
            quickSearch.ForceClose = true;
            quickSearch.Close();
            _activeQuickSearch = null;
        }
        _hotkeys?.Dispose();
        _hotkeys = null;
        if (_trayIcon is not null)
        {
            _trayIcon.Visible = false;
        }
        SharedSessionStore.Clear();

        try
        {
            // Disk stalls must not freeze the dispatcher or trigger Windows'
            // "not responding" UI. Each queue remains bounded, but the wait
            // happens off the UI thread and only once for a normal exit.
            await Task.Run(() =>
            {
                if (_vocabulary.IsValueCreated) _vocabulary.Value.Flush();
                if (_history.IsValueCreated) _history.Value.Flush();
                DiagnosticsLog.Flush();
                InteractionTraceCollector.Flush(TimeSpan.FromSeconds(2));
            });
            _storesFlushedForExit = true;
        }
        finally
        {
            Shutdown();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // Startup failure / OS shutdown can bypass ExitApplication. Keep one
        // synchronous fallback for those paths, but never double-flush a normal
        // user exit that already drained the stores in the background.
        if (!_storesFlushedForExit)
        {
            if (_vocabulary.IsValueCreated) _vocabulary.Value.Flush();
            if (_history.IsValueCreated) _history.Value.Flush();
            DiagnosticsLog.Flush();
            InteractionTraceCollector.Flush(TimeSpan.FromSeconds(1));
        }
        StopIdleReclaimTimer();
        StopShowWindowListener();
        if (_displaySettingsSubscribed)
        {
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            _displaySettingsSubscribed = false;
        }
        UninstallSelectionTriggers();
        _hotkeys?.Dispose();
        TtsService.Stop();
        SharedSessionStore.Clear();
        if (_trayIcon is not null)
        {
            // Hide first: a disposed NotifyIcon can otherwise leave a ghost icon
            // in the tray until the user hovers over it.
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
        }
        _trayIconImage?.Dispose();
        _trayMenu?.Dispose();
        _instanceMutex?.Dispose();
        base.OnExit(e);
    }

    // ================= Floating trigger & Ctrl+C+C selection listeners =================

    private const int WmLButtonDown = 0x0201;
    private const int WmLButtonUp = 0x0202;
    private const int WmClipboardUpdate = 0x031D;
    private const int SmCxDoubleClk = 36;
    private const int SmCyDoubleClk = 37;
    private const uint GaRoot = 2;
    private const uint MonitorDefaultToNearest = 2;
    private const int GwlStyle = -16;
    private const long WsCaption = 0x00C00000;
    private const int DragSelectionThresholdPx = 14;
    private const int DoubleCopyMinIntervalMs = 60;
    private const int DoubleCopyMaxIntervalMs = 550;

    private static readonly HashSet<string> ExcludedTriggerProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "WindowsTerminal",
        "cmd",
        "pwsh",
        "powershell",
        "conhost",
        "OpenConsole",
    };

    private static readonly HashSet<string> ExcludedTriggerWindowClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
    };

    private Services.LowLevelHookHost? _hookHost;
    private HwndSource? _clipboardListenerSource;
    private nint _clipboardListenerHwnd;
    private Point _mouseDownPoint;
    private bool _isLeftMouseDown;
    private bool _mouseDownInFloatingTrigger;
    private Point _lastLeftUpPoint;
    private long _lastLeftUpTick;
    private long _lastExternalClipboardUpdateTick;
    private nint _lastExternalClipboardForegroundHwnd;
    private uint _lastExternalClipboardOwnerPid;
    private Task<string?>? _lastExternalClipboardHashTask;
    private bool _doubleCopyInFlight;

    private Services.LowLevelHookHost EnsureHookHost()
    {
        if (_hookHost is not null)
        {
            return _hookHost;
        }
        var host = new Services.LowLevelHookHost
        {
            OnMouseButton = (msg, x, y) =>
                _ = Dispatcher.BeginInvoke(new Action(() => HandleLowLevelMouseButton(msg, x, y))),
            OnDismissInput = () =>
                _ = Dispatcher.BeginInvoke(new Action(() => DismissFloatingTrigger(immediate: true))),
        };
        _hookHost = host;
        return host;
    }

    private void InstallSelectionTriggers()
    {
        UpdateMouseTriggerHook(_shellSettings.FloatingTriggerEnabled);

        if (_hotkeys is not null && _clipboardListenerSource is null)
        {
            try
            {
                var source = _hotkeys.MessageSource;
                var hwnd = source.Handle;
                if (hwnd != 0)
                {
                    if (NativeMethods.AddClipboardFormatListener(hwnd))
                    {
                        _clipboardListenerHwnd = hwnd;
                        _clipboardListenerSource = source;
                        _clipboardListenerSource.AddHook(ClipboardListenerHook);
                    }
                }
            }
            catch (Exception ex)
            {
                DiagnosticsLog.Log(ex, DiagnosticsLog.DiagnosticsStage.Clipboard);
            }
        }
    }

    private void UpdateMouseTriggerHook(bool enabled)
    {
        if (SuppressStartupForTests)
        {
            return;
        }

        if (!enabled)
        {
            _isLeftMouseDown = false;
            _mouseDownInFloatingTrigger = false;
            _lastLeftUpTick = 0;
            DismissFloatingTrigger(immediate: true);
            try { _hookHost?.SetMouseHookEnabled(false); }
            catch (ObjectDisposedException) { }
            return;
        }

        try
        {
            _ = EnsureHookHost().SetMouseHookEnabled(true);
        }
        catch (Exception ex)
        {
            DiagnosticsLog.Log(ex, DiagnosticsLog.DiagnosticsStage.Selection);
        }
    }

    private void UninstallSelectionTriggers()
    {
        DismissFloatingTrigger(immediate: true);

        if (_hookHost is { } host)
        {
            _hookHost = null;
            try { host.Dispose(); }
            catch { }
        }

        if (_clipboardListenerSource is not null)
        {
            try { _clipboardListenerSource.RemoveHook(ClipboardListenerHook); }
            catch { }
            _clipboardListenerSource = null;
        }
        if (_clipboardListenerHwnd != 0)
        {
            try { _ = NativeMethods.RemoveClipboardFormatListener(_clipboardListenerHwnd); }
            catch { }
            _clipboardListenerHwnd = 0;
        }
    }

    private void EnsureKeyboardDismissHook()
    {
        if (SuppressStartupForTests)
        {
            return;
        }
        try
        {
            var host = EnsureHookHost();
            host.SetTriggerArmed(true);
            _ = host.SetKeyboardDismissHookEnabled(true);
        }
        catch
        {
        }
    }

    private void UnhookKeyboardDismissHook()
    {
        try
        {
            if (_hookHost is { } host)
            {
                host.SetTriggerArmed(false);
                _ = host.SetKeyboardDismissHookEnabled(false);
            }
        }
        catch
        {
        }
    }

    private void HandleLowLevelMouseButton(int msg, int x, int y)
    {
        var screenPt = new Point(x, y);
        if (msg == WmLButtonDown)
        {
            if (IsPointOverActiveFloatingTrigger(screenPt))
            {
                _mouseDownInFloatingTrigger = true;
                return;
            }
            _mouseDownInFloatingTrigger = false;
            DismissFloatingTrigger(immediate: true);
            _mouseDownPoint = screenPt;
            _isLeftMouseDown = true;
            return;
        }

        if (msg == WmLButtonUp)
        {
            if (_mouseDownInFloatingTrigger)
            {
                _mouseDownInFloatingTrigger = false;
                return;
            }
            if (!_isLeftMouseDown)
            {
                return;
            }
            _isLeftMouseDown = false;

            var dx = x - _mouseDownPoint.X;
            var dy = y - _mouseDownPoint.Y;
            var distSq = (dx * dx) + (dy * dy);
            var nowTick = Environment.TickCount64;

            var isDrag = distSq > (DragSelectionThresholdPx * DragSelectionThresholdPx);
            var isDoubleClick = false;
            if (!isDrag)
            {
                var maxClickDeltaX = Math.Max(4, NativeMethods.GetSystemMetrics(SmCxDoubleClk));
                var maxClickDeltaY = Math.Max(4, NativeMethods.GetSystemMetrics(SmCyDoubleClk));
                var doubleClickMs = Math.Max(200u, NativeMethods.GetDoubleClickTime());
                if (_lastLeftUpTick > 0 &&
                    (nowTick - _lastLeftUpTick) <= doubleClickMs &&
                    Math.Abs(x - _lastLeftUpPoint.X) <= maxClickDeltaX &&
                    Math.Abs(y - _lastLeftUpPoint.Y) <= maxClickDeltaY)
                {
                    isDoubleClick = true;
                    _lastLeftUpTick = 0;
                }
                else
                {
                    _lastLeftUpTick = nowTick;
                    _lastLeftUpPoint = screenPt;
                    return;
                }
            }
            else
            {
                _lastLeftUpTick = 0;
            }

            if (isDrag || isDoubleClick)
            {
                TryShowFloatingTriggerAt(screenPt);
            }
        }
    }

    private bool IsPointOverActiveFloatingTrigger(Point screenPt)
    {
        if (_activeFloatingTrigger is not { IsVisible: true } trigger)
        {
            return false;
        }
        if (trigger.ContainsScreenPixel(screenPt))
        {
            return true;
        }
        var ptHwnd = NativeMethods.WindowFromPoint(new NativePoint((int)Math.Round(screenPt.X), (int)Math.Round(screenPt.Y)));
        if (ptHwnd == 0)
        {
            return false;
        }
        var root = NativeMethods.GetAncestor(ptHwnd, GaRoot);
        return trigger.Handle != 0 && (ptHwnd == trigger.Handle || root == trigger.Handle);
    }

    private void TryShowFloatingTriggerAt(Point cursorPixels)
    {
        if (!_shellSettings.FloatingTriggerEnabled || !RuntimeGate.NewWorkAllowed ||
            _desktopSnapshotInFlight || _activeOverlay is { IsVisible: true })
        {
            return;
        }

        var fg = NativeMethods.GetForegroundWindow();
        if (IsExcludedTriggerTarget(fg, cursorPixels))
        {
            return;
        }

        // Never read or write the clipboard on mouse-up; only show the floating
        // trigger icon and wait for an explicit user click.
        ShowFloatingTrigger(cursorPixels, fg);
    }

    private void ShowFloatingTrigger(Point cursorPixels, nint sourceWindow)
    {
        EnsureSoftwareRenderMode();
        DismissFloatingTrigger(immediate: true);
        _lastSelectionSourceWindow = sourceWindow;
        var trigger = new FloatingTriggerWindow(cursorPixels, () =>
        {
            var trace = new InteractionTrace("selection-trigger");
            trace.Mark(TracePoint.DispatcherEntered);
            _ = BeginSelectionTranslationAsync(trace, sourceWindow);
        });
        _activeFloatingTrigger = trigger;
        trigger.Closed += (_, _) =>
        {
            if (ReferenceEquals(_activeFloatingTrigger, trigger))
            {
                _activeFloatingTrigger = null;
                UnhookKeyboardDismissHook();
            }
        };
        EnsureKeyboardDismissHook();
        trigger.Show();
    }

    private void DismissFloatingTrigger(bool immediate)
    {
        var trigger = _activeFloatingTrigger;
        if (trigger is null)
        {
            UnhookKeyboardDismissHook();
            return;
        }
        _activeFloatingTrigger = null;
        UnhookKeyboardDismissHook();
        if (immediate)
        {
            trigger.DismissImmediately();
        }
        else
        {
            trigger.FadeOutAndClose();
        }
    }

    private static bool IsOwnProcessWindow(nint hwnd)
    {
        if (hwnd == 0)
        {
            return false;
        }
        _ = NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
        return pid != 0 && pid == (uint)Environment.ProcessId;
    }

    private static bool IsExcludedTriggerTarget(nint fg, Point screenPt)
    {
        if (fg == 0 || !NativeMethods.IsWindow(fg) || !NativeMethods.IsWindowVisible(fg) || IsOwnProcessWindow(fg))
        {
            return true;
        }

        var ptHwnd = NativeMethods.WindowFromPoint(new NativePoint((int)Math.Round(screenPt.X), (int)Math.Round(screenPt.Y)));
        if (ptHwnd != 0 && (IsOwnProcessWindow(ptHwnd) || IsOwnProcessWindow(NativeMethods.GetAncestor(ptHwnd, GaRoot))))
        {
            return true;
        }

        var className = ReadWindowClassName(fg);
        if (!string.IsNullOrEmpty(className) && ExcludedTriggerWindowClasses.Contains(className))
        {
            return true;
        }

        if (IsFullscreenWindow(fg))
        {
            return true;
        }

        if (IsExcludedTerminalProcess(fg) || (ptHwnd != 0 && IsExcludedTerminalProcess(ptHwnd)))
        {
            return true;
        }

        return false;
    }

    private static string ReadWindowClassName(nint hwnd)
    {
        var sb = new StringBuilder(64);
        var len = NativeMethods.GetClassNameW(hwnd, sb, sb.Capacity);
        return len > 0 ? sb.ToString() : string.Empty;
    }

    private static bool IsFullscreenWindow(nint hwnd)
    {
        if (!NativeMethods.GetWindowRect(hwnd, out var winRect))
        {
            return false;
        }
        var monitor = NativeMethods.MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        if (monitor == 0)
        {
            return false;
        }
        var info = new NativeMonitorInfo
        {
            Size = (uint)Marshal.SizeOf<NativeMonitorInfo>(),
        };
        if (!NativeMethods.GetMonitorInfoW(monitor, ref info))
        {
            return false;
        }
        var mon = info.Monitor;
        var coversMonitor =
            winRect.Left <= mon.Left &&
            winRect.Top <= mon.Top &&
            winRect.Right >= mon.Right &&
            winRect.Bottom >= mon.Bottom;
        if (!coversMonitor)
        {
            return false;
        }

        var work = info.Work;
        var hasTaskbar = mon.Left != work.Left || mon.Top != work.Top ||
                         mon.Right != work.Right || mon.Bottom != work.Bottom;
        if (hasTaskbar)
        {
            return true;
        }

        var style = (long)NativeMethods.GetWindowLongPtr(hwnd, GwlStyle);
        return (style & WsCaption) != WsCaption;
    }

    private static readonly Lock ProcessNameCacheGate = new();
    private static readonly Dictionary<uint, (bool Excluded, long ExpiresAtTick)> ExcludedProcessCache = new();
    private const int MaxProcessNameCacheEntries = 32;
    private const long ProcessNameCacheTtlMs = 10_000;

    private static bool IsExcludedTerminalProcess(nint hwnd)
    {
        _ = NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0)
        {
            return false;
        }

        var now = Environment.TickCount64;
        lock (ProcessNameCacheGate)
        {
            if (ExcludedProcessCache.TryGetValue(pid, out var cached) && now < cached.ExpiresAtTick)
            {
                return cached.Excluded;
            }
        }

        var excluded = false;
        var handle = NativeMethods.OpenProcess(NativeMethods.ProcessQueryLimitedInformation, false, pid);
        if (handle != 0)
        {
            try
            {
                unsafe
                {
                    char* buffer = stackalloc char[512];
                    uint length = 512;
                    if (NativeMethods.QueryFullProcessImageNameW(handle, 0, buffer, ref length) && length > 0)
                    {
                        var fullPath = new ReadOnlySpan<char>(buffer, (int)length);
                        var fileName = Path.GetFileNameWithoutExtension(fullPath);
                        excluded = ExcludedTriggerProcesses
                            .GetAlternateLookup<ReadOnlySpan<char>>()
                            .Contains(fileName);
                    }
                }
            }
            catch
            {
                excluded = false;
            }
            finally
            {
                _ = NativeMethods.CloseHandle(handle);
            }
        }

        lock (ProcessNameCacheGate)
        {
            if (ExcludedProcessCache.Count >= MaxProcessNameCacheEntries)
            {
                ExcludedProcessCache.Clear();
            }
            ExcludedProcessCache[pid] = (excluded, now + ProcessNameCacheTtlMs);
        }
        return excluded;
    }

    private static async Task<string?> ComputeClipboardTextHashAsync()
    {
        var text = await WindowsSelectionClipboardAdapter.TryReadTextAsync().ConfigureAwait(false);
        return string.IsNullOrWhiteSpace(text) ? null : HashClipboardText(text);
    }

    private static string HashClipboardText(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
    }

    private nint ClipboardListenerHook(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg != WmClipboardUpdate)
        {
            return 0;
        }
        ClipboardSelectionService.NotifyClipboardChanged();
        if (!RuntimeGate.NewWorkAllowed || WindowsSelectionClipboardAdapter.ShouldSuppressClipboardListener())
        {
            return 0;
        }
        try
        {
            if (!ShellSettingsStore.Current.DoubleCopyTranslateEnabled)
            {
                return 0;
            }
        }
        catch
        {
            return 0;
        }

        var fg = NativeMethods.GetForegroundWindow();
        var clipOwner = NativeMethods.GetClipboardOwner();
        if (fg == 0 || IsOwnProcessWindow(fg) || (clipOwner != 0 && IsOwnProcessWindow(clipOwner)))
        {
            return 0;
        }
        uint clipOwnerPid = 0;
        if (clipOwner != 0)
        {
            _ = NativeMethods.GetWindowThreadProcessId(clipOwner, out clipOwnerPid);
        }

        var now = Environment.TickCount64;
        var elapsed = now - _lastExternalClipboardUpdateTick;
        if (_lastExternalClipboardUpdateTick > 0 && elapsed < DoubleCopyMinIntervalMs)
        {
            // Ignore duplicate clipboard format notifications from a single copy.
            return 0;
        }
        var sameForeground = fg == _lastExternalClipboardForegroundHwnd;
        var ownerCompatible = _lastExternalClipboardOwnerPid == 0 ||
                              clipOwnerPid == 0 ||
                              clipOwnerPid == _lastExternalClipboardOwnerPid;
        if (_lastExternalClipboardUpdateTick > 0 &&
            elapsed <= DoubleCopyMaxIntervalMs &&
            sameForeground &&
            ownerCompatible)
        {
            var firstHashTask = _lastExternalClipboardHashTask;
            _lastExternalClipboardUpdateTick = 0;
            _lastExternalClipboardForegroundHwnd = 0;
            _lastExternalClipboardOwnerPid = 0;
            _lastExternalClipboardHashTask = null;
            _lastSelectionSourceWindow = fg;
            _ = BeginDoubleCopyTranslationAsync(fg, firstHashTask);
            return 0;
        }
        _lastExternalClipboardUpdateTick = now;
        _lastExternalClipboardForegroundHwnd = fg;
        _lastExternalClipboardOwnerPid = clipOwnerPid;
        _lastExternalClipboardHashTask = ComputeClipboardTextHashAsync();
        return 0;
    }

    private async Task BeginDoubleCopyTranslationAsync(nint targetWindow, Task<string?>? firstHashTask)
    {
        if (_doubleCopyInFlight || !RuntimeGate.NewWorkAllowed)
        {
            return;
        }
        _doubleCopyInFlight = true;
        Task? translationTask = null;
        try
        {
            string? firstHash = null;
            if (firstHashTask is not null)
            {
                try
                {
                    firstHash = await firstHashTask;
                }
                catch
                {
                    firstHash = null;
                }
            }
            var text = await WindowsSelectionClipboardAdapter.TryReadTextAsync();
            if (string.IsNullOrWhiteSpace(text) ||
                Encoding.UTF8.GetByteCount(text) > ClipboardSelectionService.MaxSelectedCharacters ||
                text.Contains('\0'))
            {
                return;
            }
            // Require identical non-empty text across both updates so a
            // clipboard manager or rapid cross-app copy does not false-trigger.
            if (firstHash is null || !string.Equals(HashClipboardText(text), firstHash, StringComparison.Ordinal))
            {
                return;
            }
            var trace = new InteractionTrace("double-copy");
            trace.Mark(TracePoint.DispatcherEntered);
            var panel = CreatePanel(CursorAnchorPixels(), trace);
            trace.Mark(TracePoint.ShowRequested);
            panel.Show();
            translationTask = panel.StartSelectionAsync(
                new ClipboardSelectionService(new PreloadedSelectionClipboardAdapter(text)),
                targetWindow,
                trace);
        }
        catch (Exception ex)
        {
            DiagnosticsLog.Log(ex, DiagnosticsLog.DiagnosticsStage.Selection);
        }
        finally
        {
            // Release gate immediately after panel handoff so another Ctrl+C+C
            // can trigger while a network translation is still streaming.
            _doubleCopyInFlight = false;
        }

        if (translationTask is not null)
        {
            try
            {
                await translationTask;
            }
            catch (Exception ex)
            {
                DiagnosticsLog.Log(ex, DiagnosticsLog.DiagnosticsStage.Selection);
            }
        }
    }

    private static partial class NativeMethods
    {
        [DllImport("user32.dll", EntryPoint = "GetClassNameW", CharSet = CharSet.Unicode)]
        internal static extern int GetClassNameW(nint hWnd, StringBuilder lpClassName, int nMaxCount);

        [LibraryImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool AddClipboardFormatListener(nint hwnd);

        [LibraryImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool RemoveClipboardFormatListener(nint hwnd);

        [LibraryImport("user32.dll")]
        internal static partial nint GetClipboardOwner();

        [LibraryImport("user32.dll")]
        internal static partial uint GetDoubleClickTime();

        [LibraryImport("user32.dll")]
        internal static partial int GetSystemMetrics(int nIndex);

        [LibraryImport("user32.dll")]
        internal static partial nint WindowFromPoint(NativePoint point);

        [LibraryImport("user32.dll")]
        internal static partial nint GetAncestor(nint hwnd, uint gaFlags);

        [LibraryImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool IsWindow(nint hwnd);

        [LibraryImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool IsWindowVisible(nint hwnd);

        [LibraryImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool GetWindowRect(nint hwnd, out NativeRect lpRect);

        [LibraryImport("user32.dll")]
        internal static partial nint MonitorFromWindow(nint hwnd, uint dwFlags);

        [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool GetMonitorInfoW(nint hMonitor, ref NativeMonitorInfo lpmi);

        [LibraryImport("user32.dll", EntryPoint = "GetWindowLongW")]
        private static partial int GetWindowLong32(nint hWnd, int nIndex);

        [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        private static partial nint GetWindowLongPtr64(nint hWnd, int nIndex);

        internal static nint GetWindowLongPtr(nint hWnd, int nIndex) =>
            IntPtr.Size == 8 ? GetWindowLongPtr64(hWnd, nIndex) : GetWindowLong32(hWnd, nIndex);

        [LibraryImport("user32.dll")]
        internal static partial nint GetForegroundWindow();

        [LibraryImport("user32.dll")]
        internal static partial uint GetWindowThreadProcessId(nint window, out uint processId);

        [LibraryImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool GetGUIThreadInfo(uint threadId, ref NativeGuiThreadInfo info);

        [LibraryImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool ClientToScreen(nint window, ref NativePoint point);

        internal const uint ProcessQueryLimitedInformation = 0x1000;

        [LibraryImport("kernel32.dll", SetLastError = true)]
        internal static partial nint OpenProcess(
            uint dwDesiredAccess,
            [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle,
            uint dwProcessId);

        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool CloseHandle(nint hObject);

        [LibraryImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static unsafe partial bool QueryFullProcessImageNameW(
            nint hProcess,
            uint dwFlags,
            char* lpExeName,
            ref uint lpdwSize);

        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool SetProcessWorkingSetSize(nint process, nint minimum, nint maximum);

        [LibraryImport("kernel32.dll")]
        internal static partial nint GetCurrentProcess();

        [LibraryImport("dwmapi.dll")]
        internal static partial int DwmFlush();
    }

    internal static bool FlushCompositionFrameForCapture(Func<int>? dwmFlush = null)
    {
        try
        {
            if ((dwmFlush ?? NativeMethods.DwmFlush)() == 0)
            {
                return true;
            }
        }
        catch
        {
            // Best effort only; fall back to a brief frame wait below.
        }
        Thread.Sleep(16);
        return false;
    }

    internal static bool TrimOnHideEnabled =>
        !string.Equals(
            Environment.GetEnvironmentVariable("POPGLOT_TRIM_ON_HIDE"),
            "0",
            StringComparison.Ordinal);

    internal static void CompactAndTrimMemory()
    {
        try
        {
            System.Runtime.GCSettings.LargeObjectHeapCompactionMode =
                System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(
                GC.MaxGeneration,
                GCCollectionMode.Aggressive,
                blocking: true,
                compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(
                GC.MaxGeneration,
                GCCollectionMode.Aggressive,
                blocking: true,
                compacting: true);
        }
        catch (Exception)
        {
            // Best effort only; GC compaction failure must never affect UX.
        }
        if (TrimOnHideEnabled)
        {
            TrimWorkingSet();
        }
    }

    internal static void TrimWorkingSet()
    {
        try
        {
            _ = NativeMethods.SetProcessWorkingSetSize(
                NativeMethods.GetCurrentProcess(), (nint)(-1), (nint)(-1));
        }
        catch (Exception)
        {
            // Best effort only; failure to trim must never affect UX.
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeGuiThreadInfo
    {
        public uint Size;
        public uint Flags;
        public nint ActiveWindow;
        public nint FocusWindow;
        public nint CaptureWindow;
        public nint MenuOwnerWindow;
        public nint MoveSizeWindow;
        public nint CaretWindow;
        public NativeRect CaretRect;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint(int x, int y)
    {
        public int X = x;
        public int Y = y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMonitorInfo
    {
        public uint Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
    }
}
