using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using PopGlot.Windows.Services;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;

namespace PopGlot.Windows;

internal sealed record WebUiGlossaryHit(string Source, string Target, bool KeepOriginal);

internal sealed record WebUiHotkeySpec(uint Modifiers, uint VirtualKey);

internal sealed record WebUiHotkeysSnapshot(
    WebUiHotkeySpec Translate,
    WebUiHotkeySpec Speak,
    WebUiHotkeySpec Model,
    WebUiHotkeySpec Style,
    WebUiHotkeySpec Swap,
    WebUiHotkeySpec Settings,
    WebUiHotkeySpec Workbench,
    WebUiHotkeySpec Library,
    WebUiHotkeySpec Engines,
    WebUiHotkeySpec CopyResult,
    WebUiHotkeySpec Retry,
    WebUiHotkeySpec Star,
    WebUiHotkeySpec Clear,
    WebUiHotkeySpec Theme);

/// <summary>
/// Shared WebView2 host, virtual-host, origin-checked bridge, and environment warmup
/// helper for the compact Floating Translation and QuickSearch windows.
/// </summary>
internal static partial class CompactWebUiHost
{
    // Use a reserved domain to avoid WebView2 navigation delays with .local.
    internal const string VirtualHostName = "popglot-ui.example";
    internal const string FloatingOrigin = $"https://{VirtualHostName}/floating.html";
    internal const string QuickSearchOrigin = $"https://{VirtualHostName}/quicksearch.html";

    private static readonly object EnvGate = new();
    private static readonly Dictionary<(int ThreadId, string UserDataFolder), Task<CoreWebView2Environment>> EnvironmentTasks = new();

    private static readonly JsonSerializerOptions BridgeJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    internal static bool IsDisabledByEnvironment() =>
        string.Equals(Environment.GetEnvironmentVariable("POPGLOT_DISABLE_WEBVIEW2"), "1", StringComparison.Ordinal);

    internal static bool IsForcedByEnvironment() =>
        string.Equals(Environment.GetEnvironmentVariable("POPGLOT_ENABLE_WEBVIEW2"), "1", StringComparison.Ordinal);

    internal static bool ShouldAutoEnableByDefault() =>
        !IsDisabledByEnvironment() &&
        (IsForcedByEnvironment() || (Application.Current is App && !App.SuppressStartupForTests));

    internal static string WebUiDirectoryPath => Path.Combine(AppContext.BaseDirectory, "WebUi");

    internal static bool HasSurfaceAssets(string fileName) =>
        File.Exists(Path.Combine(WebUiDirectoryPath, fileName));

    internal static void ShowSurfaceStatus(Border host, string message)
    {
        var status = new TextBlock
        {
            Text = message,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(18),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        status.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        host.Child = new Grid { Children = { status } };
        host.Visibility = Visibility.Visible;
    }

    internal static Task<CoreWebView2Environment> GetEnvironmentAsync()
    {
        var userDataFolder = Path.Combine(StoragePaths.CoreConfigDirectory, "WebUi");
        var key = (Environment.CurrentManagedThreadId, userDataFolder);
        lock (EnvGate)
        {
            if (!EnvironmentTasks.TryGetValue(key, out var task) || task.IsFaulted || task.IsCanceled)
            {
                task = CreateEnvironmentCoreAsync(key, userDataFolder);
                EnvironmentTasks[key] = task;
            }
            return task;
        }
    }

    internal static void EvictCurrentEnvironment(CoreWebView2Environment? expected = null)
    {
        var userDataFolder = Path.Combine(StoragePaths.CoreConfigDirectory, "WebUi");
        EvictEnvironment((Environment.CurrentManagedThreadId, userDataFolder), expected);
    }

    private static void EvictEnvironment((int ThreadId, string UserDataFolder) key, CoreWebView2Environment? expected)
    {
        lock (EnvGate)
        {
            if (!EnvironmentTasks.TryGetValue(key, out var existing))
            {
                return;
            }
            if (expected is null ||
                existing.IsFaulted ||
                existing.IsCanceled ||
                (existing.IsCompletedSuccessfully && ReferenceEquals(existing.Result, expected)))
            {
                EnvironmentTasks.Remove(key);
            }
        }
    }

    internal static bool IsSurfaceProcessFailure(CoreWebView2ProcessFailedKind kind) =>
        kind is CoreWebView2ProcessFailedKind.BrowserProcessExited
            or CoreWebView2ProcessFailedKind.RenderProcessExited
            or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive
            or CoreWebView2ProcessFailedKind.FrameRenderProcessExited
            or CoreWebView2ProcessFailedKind.GpuProcessExited
            or CoreWebView2ProcessFailedKind.UnknownProcessExited;

    /// <summary>
    /// Pre-warms the shared WebView2 environment in the background without creating any
    /// windows or triggering any translation requests. Safe to call multiple times.
    /// </summary>
    internal static async Task WarmupEnvironmentAsync()
    {
        if (IsDisabledByEnvironment() || App.SuppressStartupForTests)
        {
            return;
        }
        try
        {
            if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
            {
                if (Application.Current?.Dispatcher is { } dispatcher)
                {
                    await dispatcher.InvokeAsync(() => _ = WarmupEnvironmentAsync());
                }
                return;
            }
            _ = await GetEnvironmentAsync().ConfigureAwait(false);
        }
        catch
        {
            // Missing or unavailable WebView2 Runtime falls back cleanly to WPF.
        }
    }

    private static async Task<CoreWebView2Environment> CreateEnvironmentCoreAsync(
        (int ThreadId, string UserDataFolder) key,
        string userDataFolder)
    {
        Directory.CreateDirectory(userDataFolder);
        var browserArgs = "--process-per-site --num-raster-threads=1 --disable-background-networking --disable-component-update --disable-domain-reliability --disable-sync --metrics-recording-only --no-pings";
        if (string.Equals(Environment.GetEnvironmentVariable("POPGLOT_WEBVIEW_DISABLE_GPU"), "1", StringComparison.Ordinal))
        {
            browserArgs += " --disable-gpu";
        }

        var options = new CoreWebView2EnvironmentOptions
        {
            AdditionalBrowserArguments = browserArgs,
        };
        try { options.AllowSingleSignOnUsingOSPrimaryAccount = false; } catch { }
        try { options.AreBrowserExtensionsEnabled = false; } catch { }
        try { options.EnableTrackingPrevention = false; } catch { }

        var environment = await CoreWebView2Environment.CreateAsync(
            browserExecutableFolder: null,
            userDataFolder: userDataFolder,
            options: options).ConfigureAwait(true);

        try
        {
            environment.BrowserProcessExited += (_, _) => EvictEnvironment(key, environment);
        }
        catch
        {
            // Older runtimes may not expose BrowserProcessExited.
        }
        return environment;
    }

    internal static WebView2 CreateConfiguredWebView(bool focusable)
    {
        var view = new WebView2
        {
            Focusable = focusable,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        SyncDefaultBackground(view);
        return view;
    }

    internal static void SyncDefaultBackground(WebView2 view)
    {
        var color = ThemeService.IsDark
            ? System.Drawing.Color.FromArgb(255, 0x24, 0x24, 0x24)
            : System.Drawing.Color.FromArgb(255, 0xFF, 0xFF, 0xFF);
        try
        {
            view.DefaultBackgroundColor = color;
        }
        catch
        {
            // Ignore if WebView2 controller is already disposed.
        }
    }

    internal static void SyncPreferredColorScheme(WebView2 view)
    {
        SyncDefaultBackground(view);
        try
        {
            if (view.CoreWebView2 is { Profile: { } profile })
            {
                profile.PreferredColorScheme = ThemeService.IsDark
                    ? CoreWebView2PreferredColorScheme.Dark
                    : CoreWebView2PreferredColorScheme.Light;
            }
        }
        catch
        {
            // Ignore on older runtimes or during teardown.
        }
    }

    internal static async Task<bool> InitializeSurfaceAsync(
        WebView2 view,
        string expectedOrigin,
        Action<string, JsonElement> onMessage,
        Action onNavigationCompleted,
        Action onSurfaceFailed,
        CancellationToken cancellationToken)
    {
        try
        {
            var environment = await GetEnvironmentAsync();
            if (cancellationToken.IsCancellationRequested)
            {
                return false;
            }

            try
            {
                await view.EnsureCoreWebView2Async(environment);
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException && !cancellationToken.IsCancellationRequested)
            {
                EvictCurrentEnvironment(environment);
                environment = await GetEnvironmentAsync();
                if (cancellationToken.IsCancellationRequested)
                {
                    return false;
                }
                await view.EnsureCoreWebView2Async(environment);
            }
            if (cancellationToken.IsCancellationRequested)
            {
                return false;
            }

            var core = view.CoreWebView2;
            if (core is null)
            {
                return false;
            }

            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.AreDefaultScriptDialogsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsBuiltInErrorPageEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.Settings.IsScriptEnabled = true;
            core.Settings.IsWebMessageEnabled = true;
            try
            {
                core.Settings.IsNonClientRegionSupportEnabled = true;
            }
            catch
            {
                // Older WebView2 runtimes fall back to pointer-threshold dragWindow message.
            }

            SyncPreferredColorScheme(view);

            core.NavigationStarting += (_, args) =>
            {
                if (!string.Equals(args.Uri, expectedOrigin, StringComparison.Ordinal))
                {
                    args.Cancel = true;
                }
            };
            core.NewWindowRequested += (_, args) => args.Handled = true;
            core.PermissionRequested += (_, args) => args.State = CoreWebView2PermissionState.Deny;

            core.SetVirtualHostNameToFolderMapping(
                VirtualHostName,
                WebUiDirectoryPath,
                CoreWebView2HostResourceAccessKind.DenyCors);

            core.WebMessageReceived += (_, args) =>
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return;
                }
                if (!string.Equals(args.Source, expectedOrigin, StringComparison.Ordinal))
                {
                    return;
                }
                try
                {
                    using var doc = JsonDocument.Parse(args.WebMessageAsJson);
                    var root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object)
                    {
                        return;
                    }
                    if (!root.TryGetProperty("type", out var typeEl) || typeEl.ValueKind != JsonValueKind.String)
                    {
                        return;
                    }
                    var type = typeEl.GetString();
                    if (string.IsNullOrWhiteSpace(type))
                    {
                        return;
                    }
                    var clonedRoot = root.Clone();
                    onMessage(type, clonedRoot);
                }
                catch
                {
                    // Ignore malformed bridge messages cleanly.
                }
            };

            core.NavigationCompleted += (_, args) =>
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return;
                }
                if (args.IsSuccess)
                    onNavigationCompleted();
                else if (args.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
                    ReportFailure();
            };

            core.ProcessFailed += (_, args) =>
            {
                if (args.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited)
                {
                    EvictCurrentEnvironment(environment);
                }
                if (IsSurfaceProcessFailure(args.ProcessFailedKind))
                    ReportFailure();
            };

            void ReportFailure() => _ = view.Dispatcher.BeginInvoke(() =>
            {
                if (!cancellationToken.IsCancellationRequested)
                    onSurfaceFailed();
            });

            core.Navigate(expectedOrigin);
            return true;
        }
        catch
        {
            return false;
        }
    }

    internal static bool PostSnapshot<T>(WebView2? view, T snapshot, bool allowResume = false)
    {
        if (view?.CoreWebView2 is not { } core)
        {
            return false;
        }
        try
        {
            if (core.IsSuspended)
            {
                if (!allowResume)
                {
                    return false;
                }
                core.Resume();
            }
            var json = JsonSerializer.Serialize(snapshot, BridgeJsonOptions);
            core.PostWebMessageAsJson(json);
            return true;
        }
        catch
        {
            // Ignore transient disposal races on window teardown.
            return false;
        }
    }

    internal static void SetMemoryUsageTargetLevel(WebView2? view, CoreWebView2MemoryUsageTargetLevel level)
    {
        try
        {
            if (view?.CoreWebView2 is { } core && core.MemoryUsageTargetLevel != level)
            {
                core.MemoryUsageTargetLevel = level;
            }
        }
        catch
        {
            // Ignore on older runtimes or during disposal.
        }
    }

    internal static void ResumeFromIdle(WebView2? view, bool makeVisible = true)
    {
        if (view is null)
        {
            return;
        }
        try
        {
            if (makeVisible && view.Visibility != Visibility.Visible)
            {
                view.Visibility = Visibility.Visible;
            }
            if (view.CoreWebView2 is { } core)
            {
                if (core.MemoryUsageTargetLevel != CoreWebView2MemoryUsageTargetLevel.Normal)
                {
                    core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal;
                }
                if (core.IsSuspended)
                {
                    core.Resume();
                }
            }
        }
        catch
        {
            // Ignore transient disposal races.
        }
    }

    internal static async Task<bool> TrySuspendViewForIdleAsync(
        Window owner,
        WebView2? view,
        Func<bool>? isReadyToSuspend = null)
    {
        if (view is null)
        {
            return false;
        }
        if (!owner.Dispatcher.CheckAccess())
        {
            var task = await owner.Dispatcher.InvokeAsync(() => TrySuspendViewForIdleAsync(owner, view, isReadyToSuspend));
            return await task;
        }

        if (owner.IsVisible || (isReadyToSuspend is not null && !isReadyToSuspend()))
        {
            return false;
        }

        CoreWebView2? core;
        try
        {
            core = view.CoreWebView2;
        }
        catch
        {
            return false;
        }
        if (core is null)
        {
            return false;
        }

        try
        {
            if (core.MemoryUsageTargetLevel != CoreWebView2MemoryUsageTargetLevel.Low)
            {
                core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
            }
            if (view.Visibility != Visibility.Hidden)
            {
                view.Visibility = Visibility.Hidden;
            }
            if (core.IsSuspended)
            {
                return true;
            }
            var suspended = await core.TrySuspendAsync();
            if (owner.IsVisible)
            {
                ResumeFromIdle(view, makeVisible: true);
                return false;
            }
            return suspended;
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException)
        {
            return false;
        }
    }

    // Owned by one compact window. A hidden window may still receive a queued
    // acknowledgement from its previous lifetime, so never recycle sequence IDs.
    internal sealed class CompactReveal
    {
        private readonly System.Windows.Threading.DispatcherTimer _timer =
            new(System.Windows.Threading.DispatcherPriority.Render);
        private Window? _owner;
        private Action<double>? _place;
        private Action? _onRevealed;
        private long _sequence;
        private bool _showActivated;

        internal CompactReveal() => _timer.Tick += (_, _) => Complete(0);

        internal bool Prewarming { get; private set; }
        internal bool Pending => _place is not null;
        internal long? Sequence => Pending ? _sequence : null;

        internal void Prewarm(Window owner)
        {
            _showActivated = owner.ShowActivated;
            owner.ShowActivated = false;
            owner.ShowInTaskbar = false;
            new WindowInteropHelper(owner).EnsureHandle();
            if (!SetWindowCloaked(owner, true))
            {
                owner.ShowActivated = _showActivated;
                return; // Never risk showing a background window on an unsupported desktop.
            }
            Prewarming = true;
            _owner = owner;
            _timer.Interval = TimeSpan.FromSeconds(10);
            _timer.Start();
            owner.Show();
        }

        internal void FinishPrewarm()
        {
            if (!Prewarming || _owner is not { } owner) return;
            _timer.Stop();
            owner.Hide(); // Keep the HWND cloaked until a real summon.
            owner.ShowActivated = _showActivated;
            Prewarming = false;
            _owner = null;
        }

        internal void Begin(Window owner, Action<double> place, Action? onRevealed = null)
        {
            FinishPrewarm();
            Cancel();
            new WindowInteropHelper(owner).EnsureHandle();
            SetWindowCloaked(owner, true);
            _owner = owner;
            _place = place;
            _onRevealed = onRevealed;
            ++_sequence;
            _timer.Interval = TimeSpan.FromMilliseconds(60);
            _timer.Start();
        }

        internal void Acknowledge(JsonElement message)
        {
            if (Pending && message.TryGetProperty("seq", out var token) &&
                token.TryGetInt64(out var seq) && seq == _sequence &&
                message.TryGetProperty("height", out var value) &&
                value.TryGetDouble(out var height) && double.IsFinite(height) && height > 0)
            {
                Complete(height);
            }
        }

        private void Complete(double height)
        {
            if (Prewarming)
            {
                FinishPrewarm();
                return;
            }
            if (_owner is not { } owner || _place is null) return;
            var onRevealed = _onRevealed;
            try
            {
                if (owner.IsVisible) _place(height);
            }
            finally
            {
                Cancel();
                SetWindowCloaked(owner, false);
            }
            if (owner.IsVisible && owner.IsActive) onRevealed?.Invoke();
        }

        internal void Cancel()
        {
            _timer.Stop();
            _place = null;
            _onRevealed = null;
            _owner = null;
            Prewarming = false;
        }
    }

    internal sealed class ChromeCache
    {
        private static int _shellRevision;
        private readonly record struct Stamp(int Profiles, int Glossary, int Shell, int Custom,
            string? Style, string Comparison, bool Dark, bool HighContrast);
        private Stamp? _sent;

        static ChromeCache() => ShellSettingsStore.Changed += () => Interlocked.Increment(ref _shellRevision);

        internal string BrandKey { get; private set; } = "";
        internal string RouteLabel { get; private set; } = "";
        internal string ModelTag { get; private set; } = "";
        internal bool HasAiComparisonRoute { get; private set; }

        internal void Invalidate() => _sent = null;

        internal bool Refresh(ComparisonSettings? comparison, bool highContrast)
        {
            var key = comparison?.Engines is { } engines
                ? string.Join("\u001f", engines.Select(e => e.CanonicalKey)) : "";
            var stamp = new Stamp(ProfileManager.Revision, GlossaryStore.Revision,
                Volatile.Read(ref _shellRevision), CustomTranslationApi.Revision,
                TranslationStyleMenu.ActiveIdentity(), key, ThemeService.IsDark, highContrast);
            if (_sent == stamp) return false;

            HasAiComparisonRoute = HasAnyAiComparisonRoute(comparison);
            BrandKey = MapCompactBrandKey(TranslationPanelWindow.ResolveCurrentSingleBrandKey());
            var route = TextRouteMenu.ReadCurrent();
            RouteLabel = route.Label;
            var model = route.Profile is { } p ? TextRouteMenu.CompactModelName(TextRouteMenu.ModelName(p)) : "";
            ModelTag = string.Equals(model, route.Label, StringComparison.OrdinalIgnoreCase) ? "" : model;
            _sent = stamp;
            return true;
        }
    }

    internal static void EnableRoundedWindowCorners(Window window)
    {
        void Apply()
        {
            try
            {
                var hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd == 0) return;
                var preference = NativeMethods.DwmwcpRound;
                _ = NativeMethods.DwmSetWindowAttribute(
                    hwnd,
                    NativeMethods.DwmwaWindowCornerPreference,
                    ref preference,
                    sizeof(int));
            }
            catch
            {
                // Older Windows 10 builds without DWM corner attributes ignore cleanly.
            }
        }

        if (new WindowInteropHelper(window).Handle != 0)
        {
            Apply();
        }
        else
        {
            window.SourceInitialized += (_, _) => Apply();
        }
    }

    private sealed class MoveHookState
    {
        public Action? OnUserMoveStarted;
        public Action? OnCaptionDoubleClick;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Window, MoveHookState> MoveHookedWindows = new();

    internal static void AttachNonClientMoveTracking(
        Window window,
        Action onUserMoveStarted,
        Action? onCaptionDoubleClick = null)
    {
        if (MoveHookedWindows.TryGetValue(window, out var existing))
        {
            existing.OnUserMoveStarted = onUserMoveStarted;
            existing.OnCaptionDoubleClick = onCaptionDoubleClick;
            return;
        }
        var state = new MoveHookState
        {
            OnUserMoveStarted = onUserMoveStarted,
            OnCaptionDoubleClick = onCaptionDoubleClick,
        };
        MoveHookedWindows.AddOrUpdate(window, state);

        void Attach()
        {
            try
            {
                var hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd == 0) return;
                if (HwndSource.FromHwnd(hwnd) is { } source)
                {
                    source.AddHook((nint _, int msg, nint wParam, nint _, ref bool handled) =>
                    {
                        if (msg == NativeMethods.WmEnterSizeMove)
                        {
                            state.OnUserMoveStarted?.Invoke();
                        }
                        else if (msg == NativeMethods.WmNcLButtonDblClk &&
                                 wParam == NativeMethods.HtCaption &&
                                 state.OnCaptionDoubleClick is { } onDblClk)
                        {
                            handled = true;
                            onDblClk();
                        }
                        return 0;
                    });
                }
            }
            catch
            {
            }
        }

        if (new WindowInteropHelper(window).Handle != 0)
        {
            Attach();
        }
        else
        {
            window.SourceInitialized += (_, _) => Attach();
        }
    }

    internal static void BeginDragWindow(Window window, JsonElement payload = default) =>
        BeginNonClientPointerAction(window, NativeMethods.HtCaption, requireResizable: false, payload);

    internal static void BeginResizeWindow(Window window, JsonElement payload)
    {
        var edge = payload.ValueKind == JsonValueKind.Object &&
                   payload.TryGetProperty("edge", out var edgeEl) &&
                   edgeEl.ValueKind == JsonValueKind.String
            ? edgeEl.GetString()
            : null;
        var hitTest = edge switch
        {
            "l" => NativeMethods.HtLeft,
            "r" => NativeMethods.HtRight,
            "t" => NativeMethods.HtTop,
            "tl" => NativeMethods.HtTopLeft,
            "tr" => NativeMethods.HtTopRight,
            "b" => NativeMethods.HtBottom,
            "bl" => NativeMethods.HtBottomLeft,
            "br" => NativeMethods.HtBottomRight,
            _ => 0,
        };
        if (hitTest == 0)
        {
            return;
        }
        BeginNonClientPointerAction(window, hitTest, requireResizable: true, payload);
    }

    private static void BeginNonClientPointerAction(Window window, int hitTest, bool requireResizable, JsonElement payload)
    {
        int? fallbackX = null;
        int? fallbackY = null;
        if (payload.ValueKind == JsonValueKind.Object)
        {
            if (payload.TryGetProperty("screenX", out var sx) && sx.TryGetDouble(out var sxVal) && double.IsFinite(sxVal))
                fallbackX = (int)Math.Round(sxVal);
            if (payload.TryGetProperty("screenY", out var sy) && sy.TryGetDouble(out var syVal) && double.IsFinite(syVal))
                fallbackY = (int)Math.Round(syVal);
        }

        _ = window.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () =>
        {
            try
            {
                if (requireResizable &&
                    (window.WindowState != WindowState.Normal ||
                     window.ResizeMode is not (ResizeMode.CanResize or ResizeMode.CanResizeWithGrip)))
                {
                    return;
                }
                var handle = new WindowInteropHelper(window).Handle;
                if (handle == 0)
                {
                    return;
                }
                var primaryButtonVk = NativeMethods.GetSystemMetrics(NativeMethods.SmSwapButton) != 0
                    ? NativeMethods.VkRButton
                    : NativeMethods.VkLButton;
                if ((NativeMethods.GetAsyncKeyState(primaryButtonVk) & unchecked((short)0x8000)) == 0)
                {
                    return;
                }
                nint packedCursor = 0;
                if (NativeMethods.GetCursorPos(out var cursor))
                {
                    packedCursor = ((nint)(ushort)cursor.Y << 16) | (ushort)cursor.X;
                }
                else if (fallbackX is { } fx && fallbackY is { } fy)
                {
                    packedCursor = ((nint)(ushort)fy << 16) | (ushort)fx;
                }

                _ = NativeMethods.ReleaseCapture();
                var guiInfo = new NativeMethods.NativeGuiThreadInfo
                {
                    Size = (uint)Marshal.SizeOf<NativeMethods.NativeGuiThreadInfo>(),
                };
                if (NativeMethods.GetGUIThreadInfo(0, ref guiInfo) &&
                    guiInfo.CaptureWindow != 0 &&
                    guiInfo.CaptureWindow != handle)
                {
                    _ = NativeMethods.SendMessageTimeoutW(
                        guiInfo.CaptureWindow,
                        NativeMethods.WmCancelMode,
                        0,
                        0,
                        NativeMethods.SmtoAbortIfHung,
                        50,
                        out _);
                }
                _ = NativeMethods.PostMessageW(handle, NativeMethods.WmNcLButtonDown, hitTest, packedCursor);
            }
            catch
            {
                // Never allow drag/resize handoff to fault the UI dispatcher.
            }
        });
    }

    internal static bool IsOwnOrWebViewProcessWindow(nint hwnd, WebView2? webView, nint excludeHandle = 0)
    {
        if (hwnd == 0 || (excludeHandle != 0 && hwnd == excludeHandle))
        {
            return false;
        }
        _ = NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == (uint)Environment.ProcessId)
        {
            return true;
        }
        var root = NativeMethods.GetAncestor(hwnd, NativeMethods.GaRoot);
        if (root != 0 && root != excludeHandle)
        {
            _ = NativeMethods.GetWindowThreadProcessId(root, out var rootPid);
            if (rootPid == (uint)Environment.ProcessId)
            {
                return true;
            }
        }
        try
        {
            if (webView?.CoreWebView2?.BrowserProcessId is uint browserPid &&
                browserPid != 0 &&
                pid == browserPid)
            {
                return true;
            }
        }
        catch
        {
        }
        return false;
    }

    internal static void ShowContextMenuAtWebRect(
        Window owner,
        FrameworkElement anchorHost,
        ContextMenu menu,
        JsonElement root)
    {
        var dipX = 0d;
        var dipY = 0d;
        var dipW = 0d;
        var dipH = 0d;
        if (root.TryGetProperty("rect", out var rect) && rect.ValueKind == JsonValueKind.Object)
        {
            if (rect.TryGetProperty("left", out var l) && l.TryGetDouble(out var lv) && double.IsFinite(lv)) dipX = lv;
            if (rect.TryGetProperty("top", out var t) && t.TryGetDouble(out var tv) && double.IsFinite(tv)) dipY = tv;
            if (rect.TryGetProperty("width", out var w) && w.TryGetDouble(out var wv) && double.IsFinite(wv)) dipW = wv;
            if (rect.TryGetProperty("height", out var h) && h.TryGetDouble(out var hv) && double.IsFinite(hv)) dipH = hv;
        }

        menu.PlacementTarget = anchorHost;
        menu.Placement = PlacementMode.Relative;
        menu.PlacementRectangle = new Rect(dipX, dipY + dipH + 2, Math.Max(1, dipW), 1);
        menu.HorizontalOffset = 0;
        menu.VerticalOffset = 0;
        menu.IsOpen = true;
    }

    internal static ContextMenu BuildLanguageContextMenu(
        IEnumerable<LanguageOption> options,
        string selectedTag,
        Action<LanguageOption> onSelect)
    {
        var normalized = LanguageCatalog.Normalize(selectedTag);
        var menu = new ContextMenu
        {
            MinWidth = 136,
            MaxHeight = 320,
        };
        foreach (var option in options)
        {
            var isSelected = string.Equals(LanguageCatalog.Normalize(option.Tag), normalized, StringComparison.OrdinalIgnoreCase);
            var item = new MenuItem
            {
                Header = isSelected ? $"✓  {option.DisplayName}" : $"     {option.DisplayName}",
                FontWeight = isSelected ? FontWeights.SemiBold : FontWeights.Normal,
            };
            var captured = option;
            item.Click += (_, _) => onSelect(captured);
            menu.Items.Add(item);
        }
        return menu;
    }

    internal static string ShortLanguageLabel(string language) => LanguageCatalog.Normalize(language) switch
    {
        "auto" => "自动",
        "zh-CN" => "简中",
        "zh-TW" => "繁中",
        var tag => LanguageCatalog.DisplayName(tag),
    };

    private static readonly FreeEngineProvider[] BuiltInWebFreeRoutes =
    [
        FreeEngineProvider.Auto,
        FreeEngineProvider.Google,
        FreeEngineProvider.Bing,
        FreeEngineProvider.MyMemory,
        FreeEngineProvider.Yandex,
        FreeEngineProvider.Tencent,
        FreeEngineProvider.Volcengine,
    ];

    internal static bool HasAnyAiComparisonRoute(ComparisonSettings? comparison)
    {
        if (comparison is not { IsComparisonActive: true, Engines.Count: > 0 })
        {
            return false;
        }
        try
        {
            var config = ProfileManager.Load();
            foreach (var entry in comparison.Engines)
            {
                if (entry.Kind != ComparisonEngineKind.Profile)
                {
                    continue;
                }
                var profile = config.Profiles.FirstOrDefault(p =>
                    string.Equals(p.Id, entry.Id, StringComparison.Ordinal));
                if (profile is { IsEnabled: true, SupportsText: true })
                {
                    return true;
                }
            }
        }
        catch
        {
            // Fall back conservatively when config cannot be read.
        }
        return false;
    }

    internal static object BuildRouteMenuSnapshot(
        bool includeComparison,
        ComparisonSettings? effectiveComparison = null)
    {
        var profiles = new List<object>();
        var freeRoutes = new List<object>();
        var customApis = new List<object>();
        var activeKey = string.Empty;
        var isComparisonActive = false;
        var comparisonCount = 0;
        var comparisonKeys = Array.Empty<string>();

        try
        {
            var config = ProfileManager.Load();
            var shell = ShellSettingsStore.Current;
            var current = TextRouteMenu.ReadCurrent();
            var persistedComparison = ComparisonSettings.NormalizeOrEmpty(shell.TranslationComparison);
            var activeComparison = effectiveComparison ?? persistedComparison;
            isComparisonActive = includeComparison && activeComparison.IsComparisonActive;
            comparisonCount = persistedComparison.Engines?.Count ?? 0;
            comparisonKeys = isComparisonActive && activeComparison.Engines is { Count: > 0 }
                ? activeComparison.Engines.Select(e => e.CanonicalKey).ToArray()
                : [];
            var comparisonKeySet = new HashSet<string>(comparisonKeys, StringComparer.OrdinalIgnoreCase);

            var activeProfileId = current.Profile?.Id;
            var freeSelected = current.IsFree;

            if (!isComparisonActive)
            {
                if (!string.IsNullOrWhiteSpace(activeProfileId))
                {
                    activeKey = $"Profile:{activeProfileId}";
                }
                else if (freeSelected)
                {
                    if (shell.FreeEngineProvider == FreeEngineProvider.Custom)
                    {
                        var activeCustom = CustomTranslationApi.LoadActive(shell.ActiveCustomTranslationApiId);
                        activeKey = !string.IsNullOrWhiteSpace(activeCustom.Id)
                            ? $"CustomApi:{activeCustom.Id}"
                            : "FreeProvider:Custom";
                    }
                    else
                    {
                        activeKey = $"FreeProvider:{shell.FreeEngineProvider}";
                    }
                }
            }

            foreach (var profile in config.Profiles.Where(p => p.SupportsText && p.IsEnabled))
            {
                var shortName = TextRouteMenu.ShortName(profile);
                var rawModel = TextRouteMenu.ModelName(profile);
                var compactModel = TextRouteMenu.CompactModelName(rawModel);
                var modelTag = !string.IsNullOrWhiteSpace(compactModel) &&
                    !string.Equals(compactModel, shortName, StringComparison.OrdinalIgnoreCase)
                    ? compactModel
                    : string.Empty;
                var key = $"Profile:{profile.Id}";
                var isActive = !isComparisonActive && string.Equals(profile.Id, activeProfileId, StringComparison.Ordinal);
                profiles.Add(new
                {
                    key,
                    kind = "Profile",
                    id = profile.Id,
                    shortName,
                    modelTag,
                    brandKey = MapCompactBrandKey(ResolveBrandKeyForProfile(profile, rawModel)),
                    detail = string.IsNullOrWhiteSpace(modelTag) ? shortName : $"{shortName} · {modelTag}",
                    active = isActive,
                    inComparison = isComparisonActive && comparisonKeySet.Contains(key),
                });
            }

            foreach (var provider in BuiltInWebFreeRoutes)
            {
                var isCurrentFree = freeSelected && shell.FreeEngineProvider == provider;
                if (shell.IsFreeRouteDisabled(provider) && !isCurrentFree)
                {
                    continue;
                }
                var key = $"FreeProvider:{provider}";
                var isActive = !isComparisonActive && isCurrentFree;
                freeRoutes.Add(new
                {
                    key,
                    kind = "FreeProvider",
                    id = provider.ToString(),
                    shortName = TextRouteMenu.FreeName(provider),
                    hint = TextRouteMenu.MenuHintFor(provider) ?? string.Empty,
                    brandKey = MapCompactBrandKey(ResolveBrandKeyForFree(provider)),
                    detail = TextRouteMenu.DetailFor(provider),
                    active = isActive,
                    inComparison = isComparisonActive && comparisonKeySet.Contains(key),
                });
            }

            var customEntries = CustomTranslationApi.LoadAll();
            if (customEntries.Count > 0)
            {
                var activeCustomId = CustomTranslationApi.LoadActive(shell.ActiveCustomTranslationApiId).Id;
                foreach (var entry in customEntries.Where(x =>
                    x.IsEnabled || (freeSelected && shell.FreeEngineProvider == FreeEngineProvider.Custom && x.Id == activeCustomId)))
                {
                    var key = $"CustomApi:{entry.Id}";
                    var isActive = !isComparisonActive &&
                        freeSelected &&
                        shell.FreeEngineProvider == FreeEngineProvider.Custom &&
                        string.Equals(entry.Id, activeCustomId, StringComparison.Ordinal);
                    var host = Uri.TryCreate(entry.Endpoint, UriKind.Absolute, out var uri) ? uri.Host : "JSON POST";
                    var name = string.IsNullOrWhiteSpace(entry.Name) ? TextRouteMenu.FreeName(FreeEngineProvider.Custom) : entry.Name.Trim();
                    customApis.Add(new
                    {
                        key,
                        kind = "CustomApi",
                        id = entry.Id,
                        shortName = name,
                        hint = host,
                        brandKey = MapCompactBrandKey(ResolveBrandKeyForCustom(name, entry.Endpoint)),
                        detail = $"{name}\n{entry.Endpoint}",
                        active = isActive,
                        inComparison = isComparisonActive && comparisonKeySet.Contains(key),
                    });
                }
            }
            else if (!shell.IsFreeRouteDisabled(FreeEngineProvider.Custom) ||
                     (freeSelected && shell.FreeEngineProvider == FreeEngineProvider.Custom))
            {
                var isActive = !isComparisonActive && freeSelected && shell.FreeEngineProvider == FreeEngineProvider.Custom;
                customApis.Add(new
                {
                    key = "FreeProvider:Custom",
                    kind = "FreeProvider",
                    id = nameof(FreeEngineProvider.Custom),
                    shortName = TextRouteMenu.FreeName(FreeEngineProvider.Custom),
                    hint = TextRouteMenu.MenuHintFor(FreeEngineProvider.Custom) ?? "JSON POST",
                    brandKey = "custom",
                    detail = TextRouteMenu.DetailFor(FreeEngineProvider.Custom),
                    active = isActive,
                    inComparison = false,
                });
            }
        }
        catch
        {
            // Keep empty resilient snapshot if local config cannot be read.
        }

        return new
        {
            activeKey,
            includeComparison,
            isComparisonActive,
            comparisonCount,
            comparisonActiveCount = comparisonKeys.Length,
            comparisonKeys,
            minComparisonEngines = ComparisonSettings.MinActiveEngines,
            maxComparisonEngines = ComparisonSettings.MaxEngines,
            canEnableComparison = comparisonCount >= ComparisonSettings.MinActiveEngines,
            profiles,
            freeRoutes,
            customApis,
        };
    }

    internal static object BuildStyleMenuSnapshot(bool hasAiComparisonRoute = false)
    {
        var probe = TranslationStyleMenu.ProbeNextTextRoute();
        if (probe == TranslationStyleSupport.FreeEngine && hasAiComparisonRoute)
        {
            probe = TranslationStyleSupport.Supported;
        }

        var builtIn = new List<object>();
        var custom = new List<object>();
        var activeId = TranslationStyleMenu.FaithfulTemplateId;
        var activeLabel = "准确";
        string? activeDesc = null;

        try
        {
            var templates = CoreBridge.ListPromptTemplates();
            var active = CoreBridge.GetActivePromptTemplate();
            activeId = active.Id;
            activeLabel = TranslationStyleMenu.ShortLabel(active);
            activeDesc = active.Description;

            foreach (var template in templates.Where(t => t.Enabled && t.IsBuiltIn))
            {
                builtIn.Add(new
                {
                    id = template.Id,
                    label = TranslationStyleMenu.ShortLabel(template),
                    description = template.Description ?? string.Empty,
                    active = string.Equals(template.Id, activeId, StringComparison.Ordinal),
                });
            }

            foreach (var template in templates.Where(t => t.Enabled && !t.IsBuiltIn))
            {
                custom.Add(new
                {
                    id = template.Id,
                    label = TranslationStyleMenu.ShortLabel(template),
                    description = template.Description ?? string.Empty,
                    active = string.Equals(template.Id, activeId, StringComparison.Ordinal),
                });
            }
        }
        catch
        {
            // Degrade quietly when prompt store is temporarily unreadable.
        }

        var enabled = probe != TranslationStyleSupport.FreeEngine;
        var visible = enabled;
        string tooltip;
        if (!enabled)
        {
            tooltip = $"当前选定：{activeLabel}（公共直译下未应用；切换专属引擎后生效）";
        }
        else if (probe == TranslationStyleSupport.Unknown)
        {
            tooltip = TranslationStyleMenu.UnknownToolTip;
        }
        else
        {
            var descPart = string.IsNullOrWhiteSpace(activeDesc) ? string.Empty : $" · {activeDesc}";
            tooltip = $"当前风格：{activeLabel}{descPart}\n点击选择风格 ({InterfaceKeys.StyleHotkey.DisplayName})";
        }

        return new
        {
            activeId,
            activeLabel,
            support = probe.ToString(),
            visible,
            enabled,
            tooltip,
            builtIn,
            custom,
        };
    }

    internal static object BuildLanguageMenuSnapshot() => new
    {
        sources = LanguageCatalog.Sources.Select(o => new
        {
            tag = o.Tag,
            name = o.DisplayName,
            @short = ShortLanguageLabel(o.Tag),
        }).ToArray(),
        targets = LanguageCatalog.Targets.Select(o => new
        {
            tag = o.Tag,
            name = o.DisplayName,
            @short = ShortLanguageLabel(o.Tag),
        }).ToArray(),
    };

    internal static string MapCompactBrandKey(string? key) => (key ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        "openai" => "openai",
        "codex" => "codex",
        "claude" => "claude",
        "deepseek" => "deepseek",
        "gemini" => "gemini",
        "qwen" => "qwen",
        "kimi" => "kimi",
        "doubao" => "doubao",
        "route:deepl" or "deepl" => "deepl",
        "route:bing" or "bing" => "bing",
        "ollama" => "ollama",
        "lm-studio" or "lmstudio" => "lm-studio",
        "litellm" => "litellm",
        "mistral" => "mistral",
        "grok" => "grok",
        "route:caiyun" or "caiyun" => "caiyun",
        "route:google" or "google" => "google",
        "route:youdao" or "youdao" => "youdao",
        "route:mymemory" or "mymemory" => "mymemory",
        "route:yandex" or "yandex" => "yandex",
        "route:tencent" or "tencent" => "tencent",
        "route:volcengine" or "volcengine" => "volcengine",
        "route:auto" or "auto" => "auto",
        "zhipu" => "zhipu",
        "siliconflow" => "siliconflow",
        "groq" => "groq",
        "openrouter" => "openrouter",
        "omp" => "omp",
        _ => "custom",
    };

    internal static string ResolveBrandKeyForFree(FreeEngineProvider provider) => provider switch
    {
        FreeEngineProvider.Google => "google",
        FreeEngineProvider.Bing => "bing",
        FreeEngineProvider.Youdao => "youdao",
        FreeEngineProvider.MyMemory => "mymemory",
        FreeEngineProvider.Yandex => "yandex",
        FreeEngineProvider.Tencent => "tencent",
        FreeEngineProvider.Volcengine => "volcengine",
        FreeEngineProvider.Auto => "auto",
        _ => "custom",
    };

    internal static string ResolveBrandKeyForCustom(string? name, string? endpoint)
    {
        var text = $"{name} {endpoint}";
        if (text.Contains("deepl", StringComparison.OrdinalIgnoreCase)) return "deepl";
        if (text.Contains("caiyun", StringComparison.OrdinalIgnoreCase) || text.Contains("彩云", StringComparison.Ordinal)) return "caiyun";
        return "custom";
    }

    internal static string ResolveBrandKeyFromUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return "custom";
        if (url.Contains("openrouter.ai", StringComparison.OrdinalIgnoreCase)) return "openrouter";
        if (url.Contains("siliconflow", StringComparison.OrdinalIgnoreCase)) return "siliconflow";
        if (url.Contains("api.groq.com", StringComparison.OrdinalIgnoreCase)) return "groq";
        if (url.Contains("bigmodel.cn", StringComparison.OrdinalIgnoreCase)) return "zhipu";
        if (url.Contains(":11434", StringComparison.OrdinalIgnoreCase)) return "ollama";
        if (url.Contains(":1234", StringComparison.OrdinalIgnoreCase)) return "lm-studio";
        if (url.Contains(":4000", StringComparison.OrdinalIgnoreCase)) return "litellm";
        if (url.Contains("deepseek", StringComparison.OrdinalIgnoreCase)) return "deepseek";
        if (url.Contains("openai.com", StringComparison.OrdinalIgnoreCase)) return "openai";
        if (url.Contains("anthropic.com", StringComparison.OrdinalIgnoreCase)) return "claude";
        if (url.Contains("generativelanguage.googleapis.com", StringComparison.OrdinalIgnoreCase)) return "gemini";
        if (url.Contains("dashscope.aliyuncs.com", StringComparison.OrdinalIgnoreCase)) return "qwen";
        if (url.Contains("api.moonshot.cn", StringComparison.OrdinalIgnoreCase)) return "kimi";
        if (url.Contains("volces.com", StringComparison.OrdinalIgnoreCase)) return "doubao";
        if (url.Contains("translate.volcengine.com", StringComparison.OrdinalIgnoreCase)) return "volcengine";
        if (url.Contains("transmart.qq.com", StringComparison.OrdinalIgnoreCase)) return "tencent";
        if (url.Contains("api.mistral.ai", StringComparison.OrdinalIgnoreCase)) return "mistral";
        if (url.Contains("api.x.ai", StringComparison.OrdinalIgnoreCase)) return "grok";
        if (url.Contains("deepl", StringComparison.OrdinalIgnoreCase)) return "deepl";
        if (url.Contains("caiyun", StringComparison.OrdinalIgnoreCase)) return "caiyun";
        return "custom";
    }

    internal static string ResolveBrandKeyFromText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "custom";
        if (text.Contains("openrouter", StringComparison.OrdinalIgnoreCase)) return "openrouter";
        if (text.Contains("siliconflow", StringComparison.OrdinalIgnoreCase) || text.Contains("硅基", StringComparison.Ordinal)) return "siliconflow";
        if (text.Contains("groq", StringComparison.OrdinalIgnoreCase)) return "groq";
        if (text.Contains("litellm", StringComparison.OrdinalIgnoreCase) || text.Contains(":4000", StringComparison.OrdinalIgnoreCase)) return "litellm";
        if (text.Contains("lm-studio", StringComparison.OrdinalIgnoreCase) || text.Contains("lmstudio", StringComparison.OrdinalIgnoreCase) || text.Contains("lm studio", StringComparison.OrdinalIgnoreCase) || text.Contains(":1234", StringComparison.OrdinalIgnoreCase)) return "lm-studio";
        if (text.Contains("ollama", StringComparison.OrdinalIgnoreCase) || text.Contains(":11434", StringComparison.OrdinalIgnoreCase)) return "ollama";
        if (text.Contains("zhipu", StringComparison.OrdinalIgnoreCase) || text.Contains("智谱", StringComparison.Ordinal) || text.Contains("bigmodel.cn", StringComparison.OrdinalIgnoreCase) || text.Contains("glm", StringComparison.OrdinalIgnoreCase)) return "zhipu";
        if (text.Contains("deepseek", StringComparison.OrdinalIgnoreCase)) return "deepseek";
        if (text.Contains("anthropic", StringComparison.OrdinalIgnoreCase) || text.Contains("claude", StringComparison.OrdinalIgnoreCase)) return "claude";
        if (text.Contains("generativelanguage.googleapis.com", StringComparison.OrdinalIgnoreCase) || text.Contains("gemini", StringComparison.OrdinalIgnoreCase)) return "gemini";
        if (text.Contains("dashscope", StringComparison.OrdinalIgnoreCase) || text.Contains("qwen", StringComparison.OrdinalIgnoreCase) || text.Contains("通义", StringComparison.Ordinal)) return "qwen";
        if (text.Contains("moonshot", StringComparison.OrdinalIgnoreCase) || text.Contains("kimi", StringComparison.OrdinalIgnoreCase)) return "kimi";
        if (text.Contains("volces.com", StringComparison.OrdinalIgnoreCase) || text.Contains("doubao", StringComparison.OrdinalIgnoreCase) || text.Contains("豆包", StringComparison.Ordinal)) return "doubao";
        if (text.Contains("mistral", StringComparison.OrdinalIgnoreCase)) return "mistral";
        if (text.Contains("x.ai", StringComparison.OrdinalIgnoreCase) || text.Contains("grok", StringComparison.OrdinalIgnoreCase)) return "grok";
        if (text.Contains("codex", StringComparison.OrdinalIgnoreCase)) return "codex";
        if (text.Contains("openai.com", StringComparison.OrdinalIgnoreCase) || text.Contains("openai", StringComparison.OrdinalIgnoreCase) || text.Contains("chatgpt", StringComparison.OrdinalIgnoreCase) || text.Contains("gpt-", StringComparison.OrdinalIgnoreCase)) return "openai";
        if (text.Contains("deepl", StringComparison.OrdinalIgnoreCase)) return "deepl";
        if (text.Contains("caiyun", StringComparison.OrdinalIgnoreCase) || text.Contains("彩云", StringComparison.Ordinal)) return "caiyun";
        if (text.Contains("youdao", StringComparison.OrdinalIgnoreCase) || text.Contains("有道", StringComparison.Ordinal)) return "youdao";
        if (text.Contains("mymemory", StringComparison.OrdinalIgnoreCase)) return "mymemory";
        if (text.Contains("yandex", StringComparison.OrdinalIgnoreCase)) return "yandex";
        if (text.Contains("transmart", StringComparison.OrdinalIgnoreCase) || text.Contains("tencent", StringComparison.OrdinalIgnoreCase) || text.Contains("腾讯翻译", StringComparison.Ordinal)) return "tencent";
        if (text.Contains("volcengine", StringComparison.OrdinalIgnoreCase) || text.Contains("火山翻译", StringComparison.Ordinal)) return "volcengine";
        if (text.Contains("bing", StringComparison.OrdinalIgnoreCase)) return "bing";
        if (text.Contains("google", StringComparison.OrdinalIgnoreCase)) return "google";
        if (text.Contains("自动优选", StringComparison.Ordinal) || string.Equals(text.Trim(), "auto", StringComparison.OrdinalIgnoreCase)) return "auto";
        return "custom";
    }

    internal static string ResolveBrandKeyForProfile(ProviderProfile profile, string? extraDetail = null)
    {
        var fromUrl = ResolveBrandKeyFromUrl(profile.ApiBaseUrl);
        if (fromUrl != "custom") return fromUrl;

        var fromText = ResolveBrandKeyFromText($"{profile.Name} {profile.TextModel} {extraDetail}");
        if (fromText != "custom") return fromText;

        return profile.ProviderType switch
        {
            ProviderType.AnthropicMessages => "claude",
            ProviderType.GeminiGenerateContent => "gemini",
            ProviderType.OpenAiResponses => "openai",
            _ => "custom",
        };
    }

    internal static WebUiGlossaryHit[] ResolveGlossaryHits(string? sourceText)
    {
        if (string.IsNullOrWhiteSpace(sourceText))
        {
            return [];
        }
        try
        {
            var entries = GlossaryStore.Load();
            if (entries.Count == 0)
            {
                return [];
            }
            var hits = new List<WebUiGlossaryHit>();
            foreach (var entry in entries)
            {
                if (!entry.Enabled || string.IsNullOrWhiteSpace(entry.SourceTerm))
                {
                    continue;
                }
                if (!entry.KeepOriginal && string.IsNullOrWhiteSpace(entry.TargetTerm))
                {
                    continue;
                }
                if (ContainsGlossaryTerm(sourceText, entry.SourceTerm))
                {
                    hits.Add(new WebUiGlossaryHit(entry.SourceTerm, entry.TargetTerm, entry.KeepOriginal));
                }
            }
            return hits.ToArray();
        }
        catch
        {
            return [];
        }
    }

    private static bool ContainsGlossaryTerm(string sourceText, string term)
    {
        var checkLeading = IsAsciiWordChar(term[0]);
        var checkTrailing = IsAsciiWordChar(term[^1]);
        var startIndex = 0;
        while (startIndex <= sourceText.Length - term.Length)
        {
            var found = sourceText.IndexOf(term, startIndex, StringComparison.OrdinalIgnoreCase);
            if (found < 0)
            {
                return false;
            }
            var leadingOk = !checkLeading || found == 0 || !IsAsciiWordChar(sourceText[found - 1]);
            var end = found + term.Length;
            var trailingOk = !checkTrailing || end >= sourceText.Length || !IsAsciiWordChar(sourceText[end]);
            if (leadingOk && trailingOk)
            {
                return true;
            }
            startIndex = found + 1;
        }
        return false;
    }

    private static bool IsAsciiWordChar(char ch) =>
        ch is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '_';

    internal static WebUiHotkeysSnapshot BuildHotkeysSnapshot() => new(
        ToSpec(InterfaceKeys.TranslateHotkey),
        ToSpec(InterfaceKeys.SpeakHotkey),
        ToSpec(InterfaceKeys.ModelHotkey),
        ToSpec(InterfaceKeys.StyleHotkey),
        ToSpec(InterfaceKeys.SwapHotkey),
        ToSpec(InterfaceKeys.SettingsHotkey),
        ToSpec(InterfaceKeys.WorkbenchHotkey),
        ToSpec(InterfaceKeys.LibraryHotkey),
        ToSpec(InterfaceKeys.EnginesHotkey),
        ToSpec(InterfaceKeys.CopyResultHotkey),
        ToSpec(InterfaceKeys.RetryHotkey),
        ToSpec(InterfaceKeys.StarHotkey),
        ToSpec(InterfaceKeys.ClearHotkey),
        ToSpec(InterfaceKeys.ThemeHotkey));

    private static WebUiHotkeySpec ToSpec(HotkeyBinding binding) =>
        binding.IsValid ? new(binding.Modifiers, binding.VirtualKey) : new(0, 0);

    internal static bool SetWindowCloaked(Window window, bool cloaked)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == nint.Zero) return false;
            var value = cloaked ? 1 : 0;
            return NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DwmwaCloak, ref value, sizeof(int)) >= 0;
        }
        catch
        {
            return false;
        }
    }

    internal static void SetTaskbarTabVisible(Window window, bool visible)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == nint.Zero) return;
            var taskbar = (NativeMethods.ITaskbarList)new NativeMethods.TaskbarListComObject();
            try
            {
                if (taskbar.HrInit() == 0)
                {
                    if (visible)
                        _ = taskbar.AddTab(hwnd);
                    else
                        _ = taskbar.DeleteTab(hwnd);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(taskbar);
            }
        }
        catch
        {
        }
    }

    private static partial class NativeMethods
    {
        internal const int WmCancelMode = 0x001F;
        internal const int WmNcLButtonDown = 0x00A1;
        internal const int WmNcLButtonDblClk = 0x00A3;
        internal const int WmEnterSizeMove = 0x0231;
        internal const int HtCaption = 2;
        internal const int HtLeft = 10;
        internal const int HtRight = 11;
        internal const int HtTop = 12;
        internal const int HtTopLeft = 13;
        internal const int HtTopRight = 14;
        internal const int HtBottom = 15;
        internal const int HtBottomLeft = 16;
        internal const int HtBottomRight = 17;
        internal const int VkLButton = 0x01;
        internal const int VkRButton = 0x02;
        internal const int SmSwapButton = 23;
        internal const uint GaRoot = 2;
        internal const uint SmtoAbortIfHung = 0x0002;
        internal const int DwmwaCloak = 13;
        internal const int DwmwaWindowCornerPreference = 33;
        internal const int DwmwcpRound = 2;

        [ComImport]
        [Guid("56FDF342-FD6D-11D0-958A-006097C9A090")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface ITaskbarList
        {
            [PreserveSig] int HrInit();
            [PreserveSig] int AddTab(nint hwnd);
            [PreserveSig] int DeleteTab(nint hwnd);
            [PreserveSig] int ActivateTab(nint hwnd);
            [PreserveSig] int SetActiveAlt(nint hwnd);
        }

        [ComImport]
        [Guid("56FDF344-FD6D-11D0-958A-006097C9A090")]
        internal class TaskbarListComObject
        {
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct NativePoint
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct NativeRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct NativeGuiThreadInfo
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

        [LibraryImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool GetCursorPos(out NativePoint lpPoint);

        [LibraryImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool ReleaseCapture();

        [LibraryImport("user32.dll", EntryPoint = "SendMessageW")]
        internal static partial nint SendMessageW(nint hWnd, int msg, nint wParam, nint lParam);

        [LibraryImport("user32.dll", EntryPoint = "SendMessageTimeoutW")]
        internal static partial nint SendMessageTimeoutW(
            nint hWnd,
            int msg,
            nint wParam,
            nint lParam,
            uint fuFlags,
            uint uTimeout,
            out nint lpdwResult);

        [LibraryImport("user32.dll", EntryPoint = "PostMessageW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool PostMessageW(nint hWnd, int msg, nint wParam, nint lParam);

        [LibraryImport("user32.dll")]
        internal static partial short GetAsyncKeyState(int vKey);

        [LibraryImport("user32.dll")]
        internal static partial int GetSystemMetrics(int nIndex);

        [LibraryImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool GetGUIThreadInfo(uint idThread, ref NativeGuiThreadInfo lpgui);

        [LibraryImport("user32.dll")]
        internal static partial uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);

        [LibraryImport("user32.dll")]
        internal static partial nint GetAncestor(nint hwnd, uint gaFlags);

        [LibraryImport("dwmapi.dll")]
        internal static partial int DwmSetWindowAttribute(nint hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);
    }
}
