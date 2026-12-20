using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using PopGlot.Windows.Services;

namespace PopGlot.Windows.CliTests;

internal static class CompactPopoverUiTests
{
    private static void Assert(bool value, string message) => Program.Assert(value, message);

    private static void Pump(int ticks = 4)
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        for (var i = 0; i < ticks; i++)
        {
            dispatcher.Invoke(() => { }, DispatcherPriority.Background);
        }
    }

    private static void PumpUntil(Func<bool> predicate, string message, int maxMs = 15_000)
    {
        var sw = Stopwatch.StartNew();
        while (!predicate() && sw.ElapsedMilliseconds < maxMs)
        {
            Pump(2);
            Thread.Sleep(20);
        }
        Pump(2);
        Assert(predicate(), message);
    }

    private static string Eval(CoreWebView2 core, string script)
    {
        var task = core.ExecuteScriptAsync(script);
        var sw = Stopwatch.StartNew();
        while (!task.IsCompleted && sw.ElapsedMilliseconds < 10_000)
        {
            Pump(2);
            Thread.Sleep(15);
        }
        Assert(task.IsCompleted, $"WebView2 script timed out: {script}");
        return task.GetAwaiter().GetResult();
    }

    private static void WaitDom(CoreWebView2 core, string jsBooleanExpr, string message, int maxMs = 8_000)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < maxMs)
        {
            if (Eval(core, $"Boolean({jsBooleanExpr})") == "true")
            {
                return;
            }
            Pump(2);
            Thread.Sleep(25);
        }
        Assert(false, message);
    }

    public static void Run(string root)
    {
        if (SynchronizationContext.Current is not DispatcherSynchronizationContext)
        {
            SynchronizationContext.SetSynchronizationContext(
                new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        }
        if (Application.Current is null)
        {
            App.SuppressStartupForTests = true;
            var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.InitializeComponent();
            ThemeService.Apply(ThemePreference.Dark);
        }

        var prevForceWebView = Environment.GetEnvironmentVariable("POPGLOT_ENABLE_WEBVIEW2");
        var originalShell = ShellSettingsStore.Load();
        var originalConfig = ProfileManager.Load();
        var originalStyleId = CoreBridge.GetActivePromptTemplate().Id;

        Environment.SetEnvironmentVariable("POPGLOT_ENABLE_WEBVIEW2", "1");
        try
        {
            const string profileId = "popover-ai-test";
            const string credTarget = "PopGlot/provider/popover-ai-test";
            CredentialStore.SaveApiKey("sk-popover-test", credTarget);

            var testProfile = new ProviderProfile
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

            ProfileManager.Save(new CoreProductConfig
            {
                ActiveProfileId = profileId,
                PreferFreeEngine = false,
                Profiles = [testProfile],
            });

            var comparison = new ComparisonSettings(
                Enabled: false,
                Engines:
                [
                    ComparisonEngineRef.ForProfile(profileId),
                    ComparisonEngineRef.ForFreeProvider(FreeEngineProvider.Google),
                ]);

            ShellSettingsStore.Save(originalShell with
            {
                FreeEngineConsent = FreeEngineConsent.Allowed,
                FreeEngineProvider = FreeEngineProvider.Google,
                TranslationComparison = comparison,
            });
            CoreBridge.SetActivePromptTemplateAsync(TranslationStyleMenu.FaithfulTemplateId).GetAwaiter().GetResult();

            VerifyFloatingPanelPopovers(root, profileId);
            VerifyQuickSearchPopovers(root, profileId);
        }
        finally
        {
            Environment.SetEnvironmentVariable("POPGLOT_ENABLE_WEBVIEW2", prevForceWebView);
            ProfileManager.Save(originalConfig);
            ShellSettingsStore.Save(originalShell);
            try
            {
                CoreBridge.SetActivePromptTemplateAsync(originalStyleId).GetAwaiter().GetResult();
            }
            catch
            {
            }
        }
    }

    private static void CheckWarmReveal(Window window, Action warm, Action show,
        Func<bool> ready, Func<CoreWebView2?> getCore)
    {
        Pump(); // Drain Application.Startup while startup suppression is still set.
        var suppressed = App.SuppressStartupForTests;
        try
        {
            App.SuppressStartupForTests = false;
            warm();
            PumpUntil(() => ready() && !window.IsVisible, "Prewarm must hide the ready surface");
            Assert(!window.IsActive && !window.ShowInTaskbar, "Prewarm must not activate or add a taskbar tab");
            var core = getCore()!;
            long acknowledged = 0;
            core.WebMessageReceived += (_, args) =>
            {
                using var json = System.Text.Json.JsonDocument.Parse(args.WebMessageAsJson);
                var message = json.RootElement;
                if (message.TryGetProperty("type", out var type) && type.GetString() == "revealReady" &&
                    message.GetProperty("height").GetDouble() > 0)
                {
                    acknowledged = message.GetProperty("seq").GetInt64();
                }
            };
            Eval(core, """
                window.chrome.webview.addEventListener('message', ({data}) => {
                    if (data.type === 'snapshot' && data.revealSeq) {
                        window.lastReveal = data.revealSeq;
                        window.resentChrome = ['routeMenu', 'styleMenu', 'languageMenu', 'hotkeys']
                            .some(key => key in data);
                    }
                })
                """);
            show();
            WaitDom(core, "window.lastReveal > 0", "Warm summon must send a reveal sequence");
            Assert(Eval(core, "window.resentChrome") == "false", "Warm session must reuse static chrome");
            Eval(core, "window.previousReveal = window.lastReveal");
            window.Hide();
            show();
            WaitDom(core, "window.lastReveal > window.previousReveal", "Re-show must advance the reveal sequence");
            var sequence = long.Parse(Eval(core, "window.lastReveal"), System.Globalization.CultureInfo.InvariantCulture);
            PumpUntil(() => acknowledged == sequence, "Renderer must acknowledge the current measured frame");
            Assert(ReferenceEquals(core, getCore()), "Re-show must keep the same renderer");
        }
        finally
        {
            App.SuppressStartupForTests = suppressed;
        }
    }

    private static void VerifyFloatingPanelPopovers(string root, string profileId)
    {
        var dir = Path.Combine(root, $"fp-pop-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var history = new HistoryStore(Path.Combine(dir, "history.json"));
        var vocab = new VocabularyStore(Path.Combine(dir, "vocab.json"));
        var panel = new TranslationPanelWindow(
            new Rect(40, 40, 100, 100),
            history,
            () => ShellSettingsStore.Load(),
            openSettings: _ => { },
            vocabulary: vocab)
        {
            ShowInTaskbar = false,
            ShowActivated = false,
        };

        try
        {
            CheckWarmReveal(panel, panel.BeginBackgroundPrewarm, panel.Show,
                () => panel.IsWebUiActive, () => panel.WebViewForTest?.CoreWebView2);
            var core = panel.WebViewForTest!.CoreWebView2!;

            // 1. Click route button -> opens unified WebUI route popover (not legacy WPF menu)
            var baseHeight = panel.Height;
            Eval(core, "document.getElementById('fpRouteBtn').click()");
            WaitDom(core, "document.querySelector('.pg-pop-menu[data-pop-kind=\"route\"]')",
                "Clicking #fpRouteBtn must open unified WebUI route popover");
            WaitDom(core,
                "document.querySelectorAll('.pg-pop-menu .b-badge').length >= 3 && " +
                "document.querySelector('.pg-pop-menu [data-route-key=\"Profile:" + profileId + "\"].selected') && " +
                "document.querySelector('.pg-pop-menu [data-pop-action=\"toggleComparison\"]')?.textContent.includes('2/6')",
                "Route popover must render brand badges, active AI model highlight, and 2/6 comparison toggle");
            PumpUntil(() => panel.Height >= baseHeight + 40,
                "Opening route popover on short floating panel must temporarily expand window height to prevent clipping");

            // 2. Escape closes popover without hiding the floating panel, and restores height
            Eval(core, "document.querySelector('.pg-pop-menu').dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }))");
            WaitDom(core, "!document.querySelector('.pg-pop-menu')",
                "Pressing Escape must close the open WebUI popover");
            Assert(panel.IsVisible, "Escape closing popover must not hide the floating panel");

            // 3. Switch to free route Google via popover -> style button hides (matching Workbench)
            Eval(core, "document.getElementById('fpRouteBtn').click()");
            WaitDom(core, "document.querySelector('.pg-pop-menu [data-route-key=\"FreeProvider:Google\"]')",
                "Route popover must list Google free route");
            Eval(core, "document.querySelector('.pg-pop-menu [data-route-key=\"FreeProvider:Google\"]').click()");
            WaitDom(core, "document.getElementById('fpStyleBtn').hidden === true",
                "Switching floating panel to single-route free engine must hide #fpStyleBtn");

            // 4. Enable mixed comparison (AI + Google) via popover -> route button switches to compare icon & style button reappears!
            Eval(core, "document.getElementById('fpRouteBtn').click()");
            WaitDom(core, "document.querySelector('.pg-pop-menu [data-pop-action=\"toggleComparison\"]')",
                "Route popover must expose comparison toggle");
            Eval(core, "document.querySelector('.pg-pop-menu [data-pop-action=\"toggleComparison\"]').click()");
            WaitDom(core,
                "document.getElementById('fpRouteBtn').classList.contains('active') && " +
                "document.getElementById('fpRouteBtn').dataset.brandKey === '__compare__' && " +
                "document.getElementById('fpStyleBtn').hidden === false && " +
                "document.getElementById('fpStyleBtn').disabled === false",
                "Mixed comparison mode must show compare active state on #fpRouteBtn and keep #fpStyleBtn visible & enabled");

            // 5. Open style popover -> select 'natural' -> persists and updates active style
            Eval(core, "document.getElementById('fpStyleBtn').click()");
            WaitDom(core, "document.querySelector('.pg-pop-menu[data-pop-kind=\"style\"] [data-style-id=\"natural\"]')",
                "Clicking #fpStyleBtn must open unified WebUI style popover");
            Eval(core, "document.querySelector('.pg-pop-menu [data-style-id=\"natural\"]').click()");
            PumpUntil(() => CoreBridge.GetActivePromptTemplate().Id == TranslationStyleMenu.NaturalTemplateId,
                "Selecting natural style from floating popover must persist active template");

            // 6. Open source language popover -> select 'en'
            Eval(core, "document.getElementById('fpSrcLangBtn').click()");
            WaitDom(core, "document.querySelector('.pg-pop-menu[data-pop-kind=\"sourceLang\"] [data-lang-tag=\"en\"]')",
                "Clicking #fpSrcLangBtn must open unified WebUI language popover");
            Eval(core, "document.querySelector('.pg-pop-menu [data-lang-tag=\"en\"]').click()");
            WaitDom(core, "document.getElementById('fpSrcLangBtn').textContent === '英语'",
                "Selecting source language from popover must update #fpSrcLangBtn");
        }
        finally
        {
            panel.Close();
            Pump(4);
        }
    }

    private static void VerifyQuickSearchPopovers(string root, string profileId)
    {
        var dir = Path.Combine(root, $"qs-pop-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var history = new HistoryStore(Path.Combine(dir, "history.json"));
        var vocab = new VocabularyStore(Path.Combine(dir, "vocab.json"));

        // Switch back to AI profile & disable comparison so QuickSearch starts cleanly on AI profile
        var shell = ShellSettingsStore.Load();
        ShellSettingsStore.Save(shell with
        {
            TranslationComparison = ComparisonSettings.Empty,
        });
        ProfileManager.TrySwitchActiveProfile(profileId, out _);

        var qs = new QuickSearchWindow(history, vocab, openSettings: _ => { })
        {
            ShowInTaskbar = false,
            ShowActivated = false,
        };

        try
        {
            CheckWarmReveal(qs, qs.BeginBackgroundPrewarm, qs.Show,
                () => qs.IsWebUiActive, () => qs.WebViewForTest?.CoreWebView2);
            var core = qs.WebViewForTest!.CoreWebView2!;

            // 1. Compact mode route popover opens and expands height cleanly
            Eval(core, "document.getElementById('qsEngineBtn').click()");
            WaitDom(core, "document.querySelector('.pg-pop-menu[data-pop-kind=\"route\"] [data-route-key=\"Profile:" + profileId + "\"].selected')",
                "Clicking #qsEngineBtn must open unified WebUI route popover with active AI profile");
            Eval(core, "document.querySelector('.pg-pop-menu').dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }))");
            WaitDom(core, "!document.querySelector('.pg-pop-menu')",
                "Escape must close QuickSearch route popover");
            Assert(qs.IsVisible, "Escape closing QuickSearch popover must not hide the window");

            // 2. Switch to expanded mode -> style popover works and selects 'formal'
            Eval(core, "document.getElementById('qsModeBtn').click()");
            WaitDom(core, "document.documentElement.getAttribute('data-mode') === 'expanded' && document.getElementById('qsStyleBtn').hidden === false",
                "Expanded QuickSearch on AI profile must expose #qsStyleBtn");
            Eval(core, "document.getElementById('qsStyleBtn').click()");
            WaitDom(core, "document.querySelector('.pg-pop-menu[data-pop-kind=\"style\"] [data-style-id=\"formal\"]')",
                "Clicking #qsStyleBtn must open unified WebUI style popover");
            Eval(core, "document.querySelector('.pg-pop-menu [data-style-id=\"formal\"]').click()");
            PumpUntil(() => CoreBridge.GetActivePromptTemplate().Id == TranslationStyleMenu.FormalTemplateId,
                "Selecting formal style from QuickSearch popover must persist active template");
        }
        finally
        {
            qs.Close();
            Pump(4);
        }
    }
}
