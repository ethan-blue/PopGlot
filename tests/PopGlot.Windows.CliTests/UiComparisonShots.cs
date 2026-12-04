using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using PopGlot.Windows.Services;

namespace PopGlot.Windows.CliTests;

/// <summary>
/// Renders the floating panel's engine (route) and style pickers twice — once
/// through the unified WebView2 popovers and once through the legacy WPF
/// context menus that the 0.2.0 installer still shows — and writes PNGs so the
/// two can be compared side by side. Opt-in only: <c>--ui-shots &lt;dir&gt;</c>.
/// </summary>
internal static class UiComparisonShots
{
    private static void PumpUntil(Func<bool> predicate, string message, int maxMs = 15_000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!predicate() && sw.ElapsedMilliseconds < maxMs)
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
            Thread.Sleep(10);
        }
        Program.Assert(predicate(), message);
    }

    private static void Pump(int ms)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < ms)
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
            Thread.Sleep(10);
        }
    }

    private static string Eval(CoreWebView2 core, string script)
    {
        var task = core.ExecuteScriptAsync(script);
        PumpUntil(() => task.IsCompleted, "ExecuteScriptAsync timed out");
        return task.GetAwaiter().GetResult();
    }

    private static void WaitDom(CoreWebView2 core, string jsBooleanExpr, string message, int maxMs = 8_000) =>
        PumpUntil(() => Eval(core, $"Boolean({jsBooleanExpr})") == "true", message, maxMs);

    private static void CaptureWeb(CoreWebView2 core, string path)
    {
        using var output = File.Create(path);
        var capture = core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, output);
        PumpUntil(() => capture.IsCompleted, $"CapturePreviewAsync timed out for {Path.GetFileName(path)}");
        capture.GetAwaiter().GetResult();
        Console.WriteLine($"SHOT {path}");
    }

    public static void Run(string root, string outputDir)
    {
        if (SynchronizationContext.Current is not DispatcherSynchronizationContext)
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        }
        if (Application.Current is null)
        {
            App.SuppressStartupForTests = true;
            var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.InitializeComponent();
            ThemeService.Apply(ThemePreference.Dark);
        }

        Directory.CreateDirectory(outputDir);
        var prevForce = Environment.GetEnvironmentVariable("POPGLOT_ENABLE_WEBVIEW2");
        var prevDisable = Environment.GetEnvironmentVariable("POPGLOT_DISABLE_WEBVIEW2");
        var originalShell = ShellSettingsStore.Load();
        var originalConfig = ProfileManager.Load();
        var originalStyleId = CoreBridge.GetActivePromptTemplate().Id;
        try
        {
            const string profileId = "uishot-ai";
            const string credTarget = "PopGlot/provider/uishot-ai";
            CredentialStore.SaveApiKey("sk-uishot-test", credTarget);
            var profile = new ProviderProfile
            {
                Id = profileId,
                Name = "OpenAI (官方)",
                ProviderType = ProviderType.OpenAiCompatible,
                ApiBaseUrl = "https://example.invalid/v1",
                TextEndpoint = "/chat/completions",
                TextModel = "gpt-5-mini",
                CredentialTarget = credTarget,
                SupportsText = true,
                IsEnabled = true,
            };
            ProfileManager.Save(new CoreProductConfig { ActiveProfileId = profileId, PreferFreeEngine = false, Profiles = [profile] });
            ShellSettingsStore.Save(originalShell with
            {
                FreeEngineConsent = FreeEngineConsent.Allowed,
                FreeEngineProvider = FreeEngineProvider.Google,
                TranslationComparison = new ComparisonSettings(
                    Enabled: false,
                    Engines: [ComparisonEngineRef.ForProfile(profileId), ComparisonEngineRef.ForFreeProvider(FreeEngineProvider.Google)]),
            });
            CoreBridge.SetActivePromptTemplateAsync(TranslationStyleMenu.FaithfulTemplateId).GetAwaiter().GetResult();

            // ---------- NEW: unified WebView2 popovers (working tree only) ----------
            Environment.SetEnvironmentVariable("POPGLOT_DISABLE_WEBVIEW2", null);
            Environment.SetEnvironmentVariable("POPGLOT_ENABLE_WEBVIEW2", "1");
            var webDir = Path.Combine(root, $"uishot-web-{Guid.NewGuid():N}");
            Directory.CreateDirectory(webDir);
            var webPanel = new TranslationPanelWindow(
                new Rect(40, 40, 100, 100),
                new HistoryStore(Path.Combine(webDir, "history.json")),
                () => ShellSettingsStore.Load(),
                openSettings: _ => { },
                vocabulary: new VocabularyStore(Path.Combine(webDir, "vocab.json")))
            {
                ShowInTaskbar = false,
                ShowActivated = false,
            };
            try
            {
                webPanel.Show();
                PumpUntil(() => webPanel.IsWebUiActive && webPanel.WebViewForTest?.CoreWebView2 is not null,
                    "floating panel WebView2 surface did not become ready");
                var core = webPanel.WebViewForTest!.CoreWebView2!;
                Pump(600);

                Eval(core, "document.getElementById('fpRouteBtn').click()");
                WaitDom(core, "document.querySelector('.pg-pop-menu[data-pop-kind=\"route\"]')", "route popover did not open");
                Pump(400);
                CaptureWeb(core, Path.Combine(outputDir, "new-route-popover.png"));
                Eval(core, "document.querySelector('.pg-pop-menu')?.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }))");
                WaitDom(core, "!document.querySelector('.pg-pop-menu')", "route popover did not close");
                Pump(300);

                Eval(core, "document.getElementById('fpStyleBtn').click()");
                WaitDom(core, "document.querySelector('.pg-pop-menu[data-pop-kind=\"style\"]')", "style popover did not open");
                Pump(400);
                CaptureWeb(core, Path.Combine(outputDir, "new-style-popover.png"));
            }
            finally
            {
                webPanel.ForceClose = true;
                webPanel.Close();
            }

            // ---------- OLD: WPF context menus over the floating panel (what 0.2.0 shows) ----------
            Environment.SetEnvironmentVariable("POPGLOT_ENABLE_WEBVIEW2", null);
            Environment.SetEnvironmentVariable("POPGLOT_DISABLE_WEBVIEW2", "1");
            var wpfDir = Path.Combine(root, $"uishot-wpf-{Guid.NewGuid():N}");
            Directory.CreateDirectory(wpfDir);
            var wpfPanel = new TranslationPanelWindow(
                new Rect(40, 40, 100, 100),
                new HistoryStore(Path.Combine(wpfDir, "history.json")),
                () => ShellSettingsStore.Load(),
                openSettings: _ => { },
                vocabulary: new VocabularyStore(Path.Combine(wpfDir, "vocab.json")))
            {
                ShowInTaskbar = false,
                ShowActivated = false,
                Topmost = true,
            };
            try
            {
                wpfPanel.Show();
                PumpUntil(() => !wpfPanel.IsWebUiActive, "POPGLOT_DISABLE_WEBVIEW2=1 must yield the legacy WPF floating panel");
                Pump(600);

                var routeMenu = wpfPanel.BuildTextRouteMenu();
                TranslationStyleMenu.Show(wpfPanel.RouteSelectorButton, routeMenu);
                Pump(800);
                CaptureScreen(Path.Combine(outputDir, "old-route-menu.png"), wpfPanel);
                routeMenu.IsOpen = false;
                Pump(300);

                wpfPanel.StyleSelectorButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(800);
                CaptureScreen(Path.Combine(outputDir, "old-style-menu.png"), wpfPanel);
            }
            finally
            {
                wpfPanel.ForceClose = true;
                wpfPanel.Close();
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("POPGLOT_ENABLE_WEBVIEW2", prevForce);
            Environment.SetEnvironmentVariable("POPGLOT_DISABLE_WEBVIEW2", prevDisable);
            ProfileManager.Save(originalConfig);
            ShellSettingsStore.Save(originalShell);
            try { CoreBridge.SetActivePromptTemplateAsync(originalStyleId).GetAwaiter().GetResult(); } catch { }
        }
    }

    // ---- compose the panel and its popup menus from PrintWindow, so the result does not
    // depend on z-order, topmost, or whatever else happens to be on the user's desktop ----
    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int width, int height);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder text, int max);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    private static BitmapSource? PrintWindowToBitmap(IntPtr hwnd, int width, int height)
    {
        var screenDc = GetDC(IntPtr.Zero);
        var memDc = CreateCompatibleDC(screenDc);
        var bmp = CreateCompatibleBitmap(screenDc, Math.Max(1, width), Math.Max(1, height));
        var old = SelectObject(memDc, bmp);
        try
        {
            // PW_RENDERFULLCONTENT (0x2): DWM-composited content, which is what WPF renders through.
            if (!PrintWindow(hwnd, memDc, 0x2)) return null;
            var source = Imaging.CreateBitmapSourceFromHBitmap(bmp, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        finally
        {
            SelectObject(memDc, old);
            DeleteObject(bmp);
            DeleteDC(memDc);
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private static void CaptureScreen(string path, Window anchor)
    {
        var processId = (uint)Environment.ProcessId;
        var anchorHwnd = new WindowInteropHelper(anchor).Handle;
        var bounds = Rect.Empty;
        var layers = new List<(Rect Box, BitmapSource? Bitmap, bool IsAnchor)>();
        var popupTexts = new List<string>();
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out var owner);
            if (owner != processId || !IsWindowVisible(hwnd)) return true;
            if (!GetWindowRect(hwnd, out var rect)) return true;
            var r = new Rect(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
            if (r.Width <= 0 || r.Height <= 0) return true;
            var cls = new StringBuilder(128);
            GetClassName(hwnd, cls, cls.Capacity);
            var isAnchor = hwnd == anchorHwnd;
            // Popups are the small HwndWrapper windows of this process that sit next to the panel.
            var isPopup = !isAnchor && cls.ToString().StartsWith("HwndWrapper", StringComparison.Ordinal) &&
                          r.Width < 700 && r.Height < 900 && r.Left >= anchor.PointToScreen(new Point(0, 0)).X - 40;
            if (!isAnchor && !isPopup) return true;
            bounds.Union(r);
            layers.Add((r, null, isAnchor));
            if (!isAnchor) popupTexts.Add($"{cls}:{r.Width:0}x{r.Height:0}@{r.Left},{r.Top}");
            return true;
        }, IntPtr.Zero);
        Program.Assert(!bounds.IsEmpty && bounds.Width > 200, $"could not locate the floating panel window on screen (bounds={bounds})");

        // The panel itself is a hardware-rendered WPF window (PrintWindow comes back black for it),
        // so it is rendered from its visual tree; the menus are separate HWNDs and print fine.
        var anchorWidth = (int)Math.Ceiling(anchor.ActualWidth);
        var anchorHeight = (int)Math.Ceiling(anchor.ActualHeight);
        Program.Assert(anchorWidth > 100 && anchorHeight > 100, $"floating panel has no usable size ({anchorWidth}x{anchorHeight})");
        var panelBitmap = new RenderTargetBitmap(anchorWidth, anchorHeight, 96, 96, PixelFormats.Pbgra32);
        panelBitmap.Render(anchor);
        panelBitmap.Freeze();
        GetWindowRect(anchorHwnd, out var anchorRect);
        var physicalToDip = anchorRect.Right - anchorRect.Left > 0 ? anchor.ActualWidth / (anchorRect.Right - anchorRect.Left) : 1.0;

        for (var i = 0; i < layers.Count; i++)
        {
            var (box, _, isAnchor) = layers[i];
            if (isAnchor) continue;
            var hwnd = FindPopupHwnd(processId, anchorHwnd, box);
            layers[i] = (box, hwnd == IntPtr.Zero ? null : PrintWindowToBitmap(hwnd, (int)box.Width, (int)box.Height), isAnchor);
        }

        var canvasWidth = (double)anchorWidth;
        var canvasHeight = (double)anchorHeight;
        var popupPlacements = new List<(Rect Dip, BitmapSource Bitmap)>();
        foreach (var (box, bitmap, isAnchor) in layers.Where(l => !l.IsAnchor && l.Bitmap is not null))
        {
            var dip = new Rect((box.Left - anchorRect.Left) * physicalToDip, (box.Top - anchorRect.Top) * physicalToDip,
                box.Width * physicalToDip, box.Height * physicalToDip);
            popupPlacements.Add((dip, bitmap!));
            canvasWidth = Math.Max(canvasWidth, dip.Right);
            canvasHeight = Math.Max(canvasHeight, dip.Bottom);
        }
        canvasWidth = Math.Ceiling(canvasWidth);
        canvasHeight = Math.Ceiling(canvasHeight);

        var canvas = new DrawingVisual();
        using (var dc = canvas.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x1E)), null, new Rect(0, 0, canvasWidth, canvasHeight));
            dc.DrawImage(panelBitmap, new Rect(0, 0, anchorWidth, anchorHeight));
            foreach (var (dip, bitmap) in popupPlacements)
            {
                dc.DrawImage(bitmap, dip);
            }
        }
        var target = new RenderTargetBitmap((int)canvasWidth, (int)canvasHeight, 96, 96, PixelFormats.Pbgra32);
        target.Render(canvas);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(target));
        using var output = File.Create(path);
        encoder.Save(output);
        Console.WriteLine($"SHOT {path} (panel {anchorWidth}x{anchorHeight} DIP; popups: {string.Join(", ", popupTexts)}; rendered {layers.Count(l => l.Bitmap is not null)}/{layers.Count - 1} popups)");
    }

    private static IntPtr FindPopupHwnd(uint processId, IntPtr anchorHwnd, Rect box)
    {
        var found = IntPtr.Zero;
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out var owner);
            if (owner != processId || hwnd == anchorHwnd || !IsWindowVisible(hwnd)) return true;
            if (GetWindowRect(hwnd, out var rect) &&
                Math.Abs(rect.Left - box.Left) <= 1 && Math.Abs(rect.Top - box.Top) <= 1 &&
                Math.Abs((rect.Right - rect.Left) - box.Width) <= 1)
            {
                found = hwnd;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }
}
