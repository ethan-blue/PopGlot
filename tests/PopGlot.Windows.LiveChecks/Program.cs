using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using PopGlot.Windows;
using PopGlot.Windows.Sections;
using PopGlot.Windows.Services;
using Drawing = System.Drawing;

internal static class Program
{
    private static App? _wpfApp;

    [STAThread]
    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (!args.Any(a => a is "--public" or "--configured-ai" or "--configured-vision" or "--screenshots" or "--review-shots" or "--ocr-probe" or "--route-probe"))
        { Console.WriteLine("Explicit opt-in required: --public / --configured-ai / --configured-vision / --screenshots / --review-shots. Only fixed synthetic text is sent."); return 2; }
        var originalRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PopGlot");
        var shell = ShellSettingsStore.Load();
        if (args.Contains("--direct")) shell = shell with { NetworkProxyMode = NetworkProxyMode.Direct };
        Console.WriteLine($"Network mode: {shell.NetworkProxyMode}");
        var probeUri = new Uri("https://translate.googleapis.com/");
        var systemProxy = System.Net.Http.HttpClient.DefaultProxy;
        Console.WriteLine($"System proxy: bypass={systemProxy.IsBypassed(probeUri)}, returnsDestination={systemProxy.GetProxy(probeUri) == probeUri}");
        ProviderProfile? profile = null;
        string key = "";
        if (args.Contains("--configured-ai") || args.Contains("--configured-vision"))
        {
            var path = Path.Combine(originalRoot, "product-config.json");
            if (File.Exists(path))
            {
                var config = JsonSerializer.Deserialize<CoreProductConfig>(File.ReadAllText(path));
                var candidates = config?.Profiles.Where(p => p.SupportsText && !p.ExecutionFacts.IsManagedExecution).ToArray() ?? [];
                profile = candidates.FirstOrDefault(p => p.Id == config?.ActiveProfileId) ?? candidates.FirstOrDefault();
                if (profile is not null)
                {
                    var target = string.IsNullOrEmpty(profile.CredentialTarget) ? $"PopGlot/provider/{profile.Id}" : profile.CredentialTarget;
                    key = CredentialStore.LoadApiKey(target) ?? "";
                    if (key.Length == 0 && profile.Id == config?.ActiveProfileId)
                        key = CredentialStore.LoadApiKey(CredentialStore.DefaultTargetName) ?? "";
                    SecretRedactor.Register(key);
                }
            }
        }
        var buildVersion = typeof(CoreBridge).Assembly.GetName().Version!.ToString(3);
        var evidence = Path.GetFullPath("artifacts/review-" + buildVersion); Directory.CreateDirectory(evidence);
        var root = Path.Combine(evidence, "live-data-" + Guid.NewGuid().ToString("N"));
        StoragePaths.RootOverride = root;
        Directory.CreateDirectory(root);
        var results = new List<object>();
        var failures = 0;
        try
        {
            CoreBridge.Initialize(root);
            var settings = CoreBridge.GetSettings() with { NetworkEnabled = true, SafeDevMode = false };
            CoreBridge.SaveSettings(settings);
            ShellSettingsStore.Save(shell with { FreeEngineConsent = FreeEngineConsent.Allowed, LiveTranslateEnabled = false });
            OutboundPolicy.LiveSettingsLoader = () => settings;
            var transport = FreeTranslateService.GetActiveHttpClient();
            var wireSends = 0;
            var postSends = 0;
            FreeTranslateService.HttpSenderOverride = (request, ct) =>
            {
                Interlocked.Increment(ref wireSends);
                if (request.Method == System.Net.Http.HttpMethod.Post) Interlocked.Increment(ref postSends);
                return transport.SendAsync(request, System.Net.Http.HttpCompletionOption.ResponseHeadersRead, ct);
            };
            if (args.Contains("--public"))
            {
                var providers = new[] { FreeEngineProvider.Google, FreeEngineProvider.Bing, FreeEngineProvider.Youdao, FreeEngineProvider.MyMemory, FreeEngineProvider.Yandex };
                var providerIndex = Array.IndexOf(args, "--providers");
                if (providerIndex >= 0 && providerIndex + 1 < args.Length)
                {
                    var requested = args[providerIndex + 1].Split(',');
                    providers = providers.Where(p => requested.Contains(p.ToString(), StringComparer.OrdinalIgnoreCase)).ToArray();
                    if (providers.Length == 0) throw new ArgumentException("No matching explicitly requested public providers.");
                }
                foreach (var provider in providers)
                {
                    for (var i = 0; i < (provider == FreeEngineProvider.Google ? 3 : 2); i++)
                    {
                        var text = provider == FreeEngineProvider.Youdao ? (i == 0 ? "compiler" : "dependency")
                            : (i == 0 ? "Please restart the computer after installing the update." : "The build failed because a required dependency is missing.");
                        if (provider == FreeEngineProvider.Google && i == 2)
                            text = string.Concat(Enumerable.Repeat("The build failed because a dependency is missing. ", 50));
                        var sendsBefore = wireSends;
                        var postsBefore = postSends;
                        var watch = Stopwatch.StartNew();
                        try
                        {
                            using var ct = new CancellationTokenSource(TimeSpan.FromSeconds(32));
                            var response = FreeTranslateService.TranslateAsync(text, "en", "zh-CN", new FreeEngineAuthorization(settings), ct.Token, provider).GetAwaiter().GetResult();
                            var translated = response.Result.TranslatedText;
                            if (!translated.Any(c => c is >= '\u4e00' and <= '\u9fff') || translated == text)
                                throw new InvalidOperationException("No valid Chinese translation returned");
                            var row = new { route = provider.ToString(), sample = i + 1, ok = true, ms = watch.ElapsedMilliseconds,
                                sourceChars = text.Trim().Length, requests = wireSends - sendsBefore, posts = postSends - postsBefore,
                                translatedChars = translated.Length, translation = translated[..Math.Min(translated.Length, 120)] };
                            results.Add(row); Console.WriteLine(JsonSerializer.Serialize(row));
                        }
                        catch (Exception ex)
                        {
                            failures++;
                            var row = new { route = provider.ToString(), sample = i + 1, ok = false, ms = watch.ElapsedMilliseconds, error = SecretRedactor.Redact(ex.Message) };
                            results.Add(row); Console.WriteLine(JsonSerializer.Serialize(row)); break;
                        }
                    }
                }
            }
            if (args.Contains("--configured-ai"))
            {
                if (profile is null) { failures++; Console.WriteLine("AI: NOT VERIFIED — no configured HTTP AI profile"); }
                else
                {
                    try
                    {
                        var draft = profile.ToProviderSettings(settings) with { IncludeExplanation = false };
                        var baseIndex = Array.IndexOf(args, "--ai-base-url");
                        if (baseIndex >= 0 && baseIndex + 1 < args.Length)
                            draft = draft with { ApiBaseUrl = args[baseIndex + 1] };
                        Console.WriteLine($"AI check host: {new Uri(draft.ApiBaseUrl).Host}; credential: {(key.Length > 0 ? "configured" : "absent")}; model: {draft.TextModel}");
                        var proxy = ProxyConfig.FromShellSettings(shell);
                        CoreBridge.ConfigureNetworkProxy(proxy.Mode.ToString().ToLowerInvariant(), proxy.CustomProxyUrl, proxy.BypassLocal);
                        using var ct = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                        var started = Stopwatch.GetTimestamp();
                        var stream = CoreBridge.TranslateTextDraftStreamAsync(draft, key,
                            "The build failed because a required dependency is missing.", "en", "zh-CN", cancellationToken: ct.Token);
                        var response = stream.Completion.GetAwaiter().GetResult();
                        if (string.IsNullOrWhiteSpace(response.Result.TranslatedText) || response.Result.IsPartial)
                            throw new InvalidOperationException("AI returned empty or incomplete translation");
                        var row = new { route = "configured-ai", host = new Uri(profile.ApiBaseUrl).Host, ok = true,
                            firstTextMs = stream.Buffer.GetTtftMilliseconds(started), totalMs = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds,
                            translation = response.Result.TranslatedText, warnings = response.Result.Warnings.Count };
                        results.Add(row); Console.WriteLine(JsonSerializer.Serialize(row)); stream.Buffer.Dispose();
                    }
                    catch (Exception ex)
                    {
                        failures++;
                        var row = new { route = "configured-ai", ok = false, error = SecretRedactor.Redact(ex.Message) };
                        results.Add(row); Console.WriteLine(JsonSerializer.Serialize(row));
                    }
                }
            }
            if (args.Contains("--configured-vision") && profile is not null && !string.IsNullOrEmpty(profile.VisionModel))
            {
                try
                {
                    var draft = profile.ToProviderSettings(settings) with
                    {
                        Mode = TranslationMode.VisionDirect, AllowImageUploadInAuto = true, VisionProvider = null, IncludeExplanation = false,
                    };
                    Console.WriteLine($"Vision check host: {new Uri(draft.ApiBaseUrl).Host}; model: {draft.VisionModel}");
                    CoreBridge.ConfigureNetworkProxy(ProxyConfig.FromShellSettings(shell).Mode.ToString().ToLowerInvariant(), null, true);
                    using var bitmap = new Drawing.Bitmap(720, 120);
                    using (var g = Drawing.Graphics.FromImage(bitmap))
                    {
                        g.Clear(Drawing.Color.White);
                        using var font = new Drawing.Font("Segoe UI", 30f, Drawing.FontStyle.Regular, Drawing.GraphicsUnit.Pixel);
                        g.DrawString("The build failed because a dependency is missing.", font, Drawing.Brushes.Black, new Drawing.PointF(12, 36));
                    }
                    byte[] png;
                    using (var ms = new MemoryStream()) { bitmap.Save(ms, Drawing.Imaging.ImageFormat.Png); png = ms.ToArray(); }
                    using var ct = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                    var started = Stopwatch.GetTimestamp();
                    var stream = CoreBridge.TranslateVisionDraftStreamAsync(draft, key, key, png, "en", "zh-CN", cancellationToken: ct.Token);
                    var response = stream.Completion.GetAwaiter().GetResult();
                    if (string.IsNullOrWhiteSpace(response.Result.TranslatedText) || response.Result.IsPartial)
                        throw new InvalidOperationException("Vision returned empty or incomplete translation: " + string.Join(" | ", response.Result.Warnings));
                    var row = new { route = "configured-vision", host = new Uri(profile.ApiBaseUrl).Host, ok = true,
                        firstTextMs = stream.Buffer.GetTtftMilliseconds(started), totalMs = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds,
                        transcription = response.Result.Transcription, translation = response.Result.TranslatedText, warnings = response.Result.Warnings.Count };
                    results.Add(row); Console.WriteLine(JsonSerializer.Serialize(row)); stream.Buffer.Dispose();
                }
                catch (Exception ex)
                {
                    failures++;
                    var row = new { route = "configured-vision", ok = false, error = SecretRedactor.Redact(ex.Message) };
                    results.Add(row); Console.WriteLine(JsonSerializer.Serialize(row));
                }
            }
            if (args.Contains("--ocr-probe"))
            {
                foreach (var (tag, fontSize, text) in new[] {
                    ("28px heading", 28f, "The build failed because a required dependency is missing."),
                    ("14px body", 14f, "The build failed because a required dependency is missing. Please check the log."),
                    ("12px small", 12f, "var result = await engine.RecognizeAsync(softwareBitmap).AsTask(ct);") })
                {
                    using var bitmap = new Drawing.Bitmap(900, 90);
                    using (var g = Drawing.Graphics.FromImage(bitmap))
                    {
                        g.Clear(Drawing.Color.White);
                        g.TextRenderingHint = Drawing.Text.TextRenderingHint.ClearTypeGridFit;
                        using var font = new Drawing.Font("Segoe UI", fontSize, Drawing.FontStyle.Regular, Drawing.GraphicsUnit.Pixel);
                        g.DrawString(text, font, Drawing.Brushes.Black, new Drawing.PointF(10, 20));
                    }
                    byte[] png; using (var ms = new MemoryStream()) { bitmap.Save(ms, Drawing.Imaging.ImageFormat.Png); png = ms.ToArray(); }
                    for (var i = 0; i < 3; i++)
                    {
                        var sw = Stopwatch.StartNew();
                        var (recognized, trace) = WindowsOcrService.RecognizeTracedAsync(png, "en").GetAwaiter().GetResult();
                        Console.WriteLine($"OCR {tag} run{i}: {sw.ElapsedMilliseconds} ms | attempts={trace.Attempts} scale={trace.ScaleFactor} lineH={trace.EstimatedLineHeightPx:F1}px lines={trace.RecognizedLines} | '{recognized.ReplaceLineEndings(" ").Trim()}'");
                        if (i == 0)
                        {
                            var engine = WindowsOcrService.EngineForProbe(WindowsOcrService.AvailableLanguageTags[0])!;
                            foreach (var factor in new[] { 1, 2, 3 })
                            {
                                var bytes = factor == 1 ? png : WindowsOcrService.UpscaleForProbe(png, factor);
                                var sw1 = Stopwatch.StartNew();
                                var one = WindowsOcrService.RecognizeCoreForProbe(engine, bytes).GetAwaiter().GetResult();
                                Console.WriteLine($"    pass x{factor}: {sw1.ElapsedMilliseconds} ms score={WindowsOcrService.Score(one)} words={one.Split(' ').Length} | '{one.ReplaceLineEndings(" ").Trim()}'");
                            }
                        }
                    }
                }
            }
            if (args.Contains("--route-probe"))
            {
                // Read-only: the user's real engine list + real core settings; nothing is written, no network.
                var realConfig = Path.Combine(originalRoot, "product-config.json");
                var realCore = Path.Combine(originalRoot, "provider-settings.json");
                ProfileManager.ConfigPathOverride = realConfig;
                var routeSettings = CoreBridge.GetSettings();
                if (File.Exists(realCore))
                {
                    var raw = JsonDocument.Parse(File.ReadAllText(realCore)).RootElement;
                    if (raw.TryGetProperty("mode", out var modeEl) && Enum.TryParse<TranslationMode>(modeEl.GetString(), true, out var realMode))
                        routeSettings = routeSettings with { Mode = realMode };
                    if (raw.TryGetProperty("network_enabled", out var netEl)) routeSettings = routeSettings with { NetworkEnabled = netEl.GetBoolean() };
                    if (raw.TryGetProperty("safe_dev_mode", out var safeEl)) routeSettings = routeSettings with { SafeDevMode = safeEl.GetBoolean() };
                    if (raw.TryGetProperty("allow_image_upload_in_auto", out var upEl)) routeSettings = routeSettings with { AllowImageUploadInAuto = upEl.GetBoolean() };
                }
                var config = ProfileManager.Load();
                Console.WriteLine($"Config: active={config.ActiveProfileId} preferFree={config.PreferFreeEngine} visionProfileId={config.VisionProfileId ?? "<none>"} engines={config.Profiles.Count} mode={routeSettings.Mode} ocrPacks={WindowsOcrService.AvailableLanguageTags.Count}");
                foreach (var engine in config.Profiles)
                    Console.WriteLine($"  engine {engine.Id}: {engine.Name} text={engine.ExecutionFacts.TextCapable} vision={engine.ExecutionFacts.VisionCapable} enabled={engine.IsEnabled}");
                var (text, vision) = ProfileManager.ResolveRoutes();
                Console.WriteLine($"Routes: text={(text is null ? "<free engine / none>" : text.Profile.Name)} vision={(vision is null ? "<none>" : vision.Profile.Name)}");
                foreach (var mode in new[] { TranslationMode.VisionDirect, TranslationMode.Auto, TranslationMode.LocalOcr })
                {
                    var route = ProfileManager.ResolveRoute(routeSettings with { Mode = mode }, WindowsOcrService.IsSupported);
                    Console.WriteLine($"  mode={mode,-13} pipeline={route.ScreenshotPipeline,-13} upload={route.MayUploadImage} | {route.ExplanationZh}");
                }
                ProfileManager.ConfigPathOverride = null;
            }
            if (args.Contains("--screenshots")) Screenshots(evidence);
            if (args.Contains("--review-shots"))
            {
                var shotIdx = Array.IndexOf(args, "--review-shots");
                var shotDir = shotIdx >= 0 && shotIdx + 1 < args.Length && !args[shotIdx + 1].StartsWith("--", StringComparison.Ordinal)
                    ? Path.GetFullPath(args[shotIdx + 1])
                    : evidence;
                Directory.CreateDirectory(shotDir);
                ReviewShots(shotDir, root);
            }
            var label = (args.Contains("--public") ? "public" : "") + (args.Contains("--configured-ai") ? "-ai" : "") + (args.Contains("--direct") ? "-direct" : "-system");
            if (args.Contains("--providers")) label += "-selected";
            if (results.Count > 0)
                File.WriteAllText(Path.Combine(evidence, "live-results-" + label + ".json"), JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine($"Live checks: {failures} failures. Evidence: {evidence}. No user config was modified.");
            _wpfApp?.Shutdown(failures == 0 ? 0 : 1);
            return failures == 0 ? 0 : 1;
        }
        finally
        {
            key = "";
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }

    private static App EnsureWpfApp()
    {
        SynchronizationContext.SetSynchronizationContext(
            new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        if (Application.Current is App existing)
        {
            return existing;
        }
        if (_wpfApp is not null)
        {
            return _wpfApp;
        }
        App.SuppressStartupForTests = true;
        _wpfApp = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        _wpfApp.InitializeComponent();
        return _wpfApp;
    }

    private static void PumpUi(int ticks = 4)
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        for (var i = 0; i < ticks; i++)
        {
            var frame = new DispatcherFrame();
            dispatcher.BeginInvoke(
                DispatcherPriority.ContextIdle,
                new DispatcherOperationCallback(_ =>
                {
                    frame.Continue = false;
                    return null;
                }),
                null);
            Dispatcher.PushFrame(frame);
        }
    }

    private static void PumpUntil(Func<bool> predicate, string message, int maxMs = 5000)
    {
        var sw = Stopwatch.StartNew();
        while (!predicate() && sw.ElapsedMilliseconds < maxMs)
        {
            PumpUi(1);
            Thread.Sleep(15);
        }
        PumpUi(3);
        if (!predicate())
        {
            throw new InvalidOperationException(message);
        }
    }

    private static void SaveElementPng(FrameworkElement view, string outputPath)
    {
        PumpUi(4);
        view.UpdateLayout();
        PumpUi(2);
        var width = Math.Max(1, (int)Math.Ceiling(view.ActualWidth));
        var height = Math.Max(1, (int)Math.Ceiling(view.ActualHeight));
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(view);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = File.Create(outputPath);
        png.Save(output);
        Console.WriteLine($"Saved review shot: {outputPath} ({width}x{height})");
    }

    private static void Screenshots(string evidence)
    {
        CoreBridge.SaveSettings(CoreBridge.GetSettings() with { NetworkEnabled = false, SafeDevMode = true });
        CredentialStore.OverrideVault = new MemoryCredentialVault();
        EnsureWpfApp();
        ThemeService.Apply(ThemePreference.Light);
        var section = new ServicesSection();
        // Capture the real painted host, not a transparent UserControl against black alpha.
        var canvas = new Border { Child = section, Padding = new Thickness(16) };
        canvas.SetResourceReference(Border.BackgroundProperty, "CanvasBrush");
        var window = new Window { Width = 960, Height = 680, Content = canvas, ShowInTaskbar = false, WindowStyle = WindowStyle.ToolWindow };
        window.Show();
        void Save(FrameworkElement view, string name) => SaveElementPng(view, Path.Combine(evidence, name + ".png"));
        Save(canvas, "PublicServicesTab");
        typeof(ServicesSection).GetMethod("ShowCustomApiInspector", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(section, null);
        Save(canvas, "CustomApiTab");
        window.Width = 680;
        Save(canvas, "CustomApiTab-narrow");
        window.Width = 960;
        section.LoadProfileIntoForm(new ProviderProfile
        {
            Id = "review-demo", Name = "自定义兼容 AI（演示配置）", ProviderType = ProviderType.OpenAiCompatible,
            ApiBaseUrl = "https://example.invalid/v1", TextEndpoint = "/chat/completions", TextModel = "your-text-model", SupportsText = true,
        });
        typeof(ServicesSection).GetMethod("ShowEditorForm", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(section, [false]);
        Save(canvas, "AI-editor");
        window.Close();
        var quick = new QuickSearchWindow(new HistoryStore(), new VocabularyStore());
        quick.Show(); Save(quick, "QuickSearch-compact"); quick.ForceClose = true; quick.Close();
    }

    private static void ReviewShots(string outputDir, string isolatedRoot)
    {
        var originalConfigOverride = ProfileManager.ConfigPathOverride;
        var originalVault = CredentialStore.OverrideVault;
        var originalHttpOverride = FreeTranslateService.HttpSenderOverride;
        var originalStartupOverride = StartupRegistration.TrySetOverride;
        var previousCore = CoreBridge.GetSettings();

        ProfileManager.ConfigPathOverride = Path.Combine(isolatedRoot, "product-config.json");
        CredentialStore.OverrideVault = new MemoryCredentialVault();
        StartupRegistration.TrySetOverride = _ => true;
        FreeTranslateService.HttpSenderOverride = (_, _) =>
            throw new InvalidOperationException("review-shots must never perform real network I/O");

        try
        {
            EnsureWpfApp();

            static ProviderProfile MakeReviewProfile(
                string id,
                string name,
                ProviderType type,
                string baseUrl,
                string model,
                string key)
            {
                var target = $"PopGlot/review/{id}";
                CredentialStore.SaveApiKey(key, target);
                return new ProviderProfile
                {
                    Id = id,
                    Name = name,
                    ProviderType = type,
                    ApiBaseUrl = baseUrl,
                    TextEndpoint = type == ProviderType.AnthropicMessages ? "/v1/messages" : "/chat/completions",
                    TextModel = model,
                    CredentialTarget = target,
                    SupportsText = true,
                    IsEnabled = true,
                };
            }

            var pOpenAi = MakeReviewProfile("rev-openai", "OpenAI", ProviderType.OpenAiCompatible, "https://api.openai.com/v1", "gpt-4o-mini", "sk-review-openai");
            var pClaude = MakeReviewProfile("rev-claude", "Claude", ProviderType.AnthropicMessages, "https://api.anthropic.com/v1", "claude-sonnet-4", "sk-review-claude");
            var pDeepSeek = MakeReviewProfile("rev-deepseek", "DeepSeek", ProviderType.OpenAiCompatible, "https://api.deepseek.com/v1", "deepseek-chat", "sk-review-deepseek");
            var pGemini = MakeReviewProfile("rev-gemini", "Gemini", ProviderType.GeminiGenerateContent, "https://generativelanguage.googleapis.com/v1beta", "gemini-2.5-flash", "sk-review-gemini");

            ProfileManager.ResetForTests();
            var productConfig = new CoreProductConfig
            {
                ActiveProfileId = pOpenAi.Id,
                PreferFreeEngine = false,
                Profiles = [pOpenAi, pClaude, pDeepSeek, pGemini],
            };
            ProfileManager.Save(productConfig);
            ProfileManager.ApplyActiveToCore(productConfig);

            CoreBridge.SaveSettings(previousCore with
            {
                NetworkEnabled = true,
                SafeDevMode = false,
                SourceLanguage = "en",
                TargetLanguage = "zh-CN",
                IncludeExplanation = true,
            });

            var panelComparison = new ComparisonSettings(
                Enabled: true,
                Engines:
                [
                    ComparisonEngineRef.ForProfile(pOpenAi.Id, autoExpand: true),
                    ComparisonEngineRef.ForProfile(pClaude.Id, autoExpand: true),
                    ComparisonEngineRef.ForProfile(pDeepSeek.Id, autoExpand: false),
                    ComparisonEngineRef.ForFreeProvider(FreeEngineProvider.Bing, autoExpand: true),
                ]);

            var reviewShell = ShellSettings.Default with
            {
                CopyTranslationAutomatically = false,
                FreeEngineConsent = FreeEngineConsent.Allowed,
                FreeEngineProvider = FreeEngineProvider.Bing,
                LiveTranslateEnabled = false,
                QuickSearchWindowMode = QuickSearchWindowMode.Compact,
                TranslationComparison = panelComparison,
            };
            ShellSettingsStore.Save(reviewShell);

            var history = new HistoryStore(Path.Combine(isolatedRoot, "review-history.json"));
            var vocab = new VocabularyStore(Path.Combine(isolatedRoot, "review-vocab.json"));
            var executor = new ReviewShotsExecutor();
            var coordinator = new TranslationCoordinator(history, vocab, executor);

            // 1. panel-cards-dark.png & panel-cards-light.png
            var panel = new TranslationPanelWindow(
                new Rect(0, 0, 100, 100),
                history,
                () => reviewShell,
                coordinator: coordinator)
            {
                Width = 520,
                Height = 580,
                Left = -12000,
                Top = -12000,
                ShowInTaskbar = false,
                ShowActivated = false,
            };
            try
            {
                ThemeService.Apply(ThemePreference.Dark);
                panel.Show();
                PumpUi();

                _ = panel.StartTextAsync(
                    "PopGlot now uses vertical collapsible comparison cards so users can compare OpenAI, Claude, DeepSeek, and Bing without cramped tabs.");
                PumpUntil(() => executor.OpenAiDone && executor.ClaudeStreaming && executor.BingDone,
                    "panel review comparison slots did not reach expected mixed states");
                panel.Height = 580;
                panel.UpdateLayout();

                // Ensure OpenAI displays the "已复制" badge even if clipboard access is contested on CI.
                var tabsField = typeof(TranslationPanelWindow).GetField("_comparisonTabs", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var tabList = (System.Collections.IList)tabsField.GetValue(panel)!;
                if (tabList.Count > 0)
                {
                    var openAiTab = tabList[0]!;
                    var copiedProp = openAiTab.GetType().GetProperty("WasAutoCopied")!;
                    if ((bool)copiedProp.GetValue(openAiTab)! == false)
                    {
                        copiedProp.SetValue(openAiTab, true);
                        typeof(TranslationPanelWindow).GetMethod("UpdateCardVisuals", BindingFlags.Instance | BindingFlags.NonPublic)!
                            .Invoke(panel, [openAiTab]);
                    }
                }

                // Expand and populate bottom [要点] drawer
                var summaryTask = panel.TriggerPanelSummaryAsync();
                PumpUntil(() => summaryTask.IsCompleted && executor.SummaryDone,
                    "panel summary drawer did not complete");
                PumpUi(5);

                SaveElementPng(panel, Path.Combine(outputDir, "panel-cards-dark.png"));

                ThemeService.Apply(ThemePreference.Light);
                PumpUi(5);
                SaveElementPng(panel, Path.Combine(outputDir, "panel-cards-light.png"));
            }
            finally
            {
                executor.ReleaseClaudeStream();
                panel.Close();
            }

            var workbench = new WebWorkbenchWindow(coordinator, _ => { })
            {
                ShowInTaskbar = false,
                ShowActivated = false,
                ForceClose = true,
            };
            try
            {
                ThemeService.Apply(ThemePreference.Dark);
                workbench.Show();
                PumpUntil(() => workbench.IsUiReady, "WebView2 workbench did not become ready", maxMs: 15000);
                var browser = ((Grid)workbench.Content).Children.OfType<WebView2>().Single().CoreWebView2;
                workbench.ShowSurface("engines", "comparison");
                SaveWebPreview(browser, Path.Combine(outputDir, "settings-comparison-v2-dark.png"),
                    "document.querySelector('#pane-engines.active [data-eh-tab=comparison].active') && document.querySelector('#ehContent').children.length > 0");
                ThemeService.Apply(ThemePreference.Light);
                SaveWebPreview(browser, Path.Combine(outputDir, "settings-comparison-v2-light.png"),
                    "document.documentElement.dataset.theme === 'light'");

                ThemeService.Apply(ThemePreference.Dark);
                workbench.OpenWithText("PopGlot can compare multiple translations in one workbench.", "en", "zh-CN",
                    translate: false, carriedComparisonItems:
                    [
                        new(ComparisonEngineRef.ForProfile(pOpenAi.Id), "OpenAI", "gpt-4o-mini",
                            "PopGlot 可以在一个工作台内对比多条译文。", ComparisonSlotStage.Completed, ElapsedMs: 420),
                        new(ComparisonEngineRef.ForProfile(pClaude.Id), "Claude", "claude-sonnet-4",
                            "在 PopGlot 工作台里，你可以对照阅读多条翻译结果。", ComparisonSlotStage.Completed, ElapsedMs: 580),
                        new(ComparisonEngineRef.ForProfile(pDeepSeek.Id, autoExpand: false), "DeepSeek", "deepseek-chat",
                            string.Empty, ComparisonSlotStage.Standby),
                    ]);
                SaveWebPreview(browser, Path.Combine(outputDir, "workbench-comparison-dark.png"),
                    "document.querySelector('#pane-workbench.active') && document.documentElement.dataset.theme === 'dark' && document.querySelector('#wbContentArea').textContent.includes('PopGlot 可以在一个工作台')");
            }
            finally
            {
                workbench.Close();
            }

            // quicksearch-v2-dark.png
            var quickSearch = new QuickSearchWindow(
                history,
                vocab,
                coordinator: coordinator,
                shellSettingsLoader: () => reviewShell)
            {
                Left = -12000,
                Top = -12000,
                ShowInTaskbar = false,
                ShowActivated = false,
                ForceClose = true,
                IsFreeRouteResolverForTest = () => false,
            };
            try
            {
                ThemeService.Apply(ThemePreference.Dark);
                quickSearch.Show();
                PumpUi(4);

                var searchBox = (TextBox)quickSearch.FindName("SearchBox")!;
                var enterBtn = (Button)quickSearch.FindName("SearchEnterKeycap")!;
                var dictBadge = (Border)quickSearch.FindName("DictionaryModeBadge")!;
                searchBox.Text = "ephemeral";
                PumpUi(2);
                enterBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                PumpUntil(() => executor.QuickSearchDone && dictBadge.Visibility == Visibility.Visible,
                    "quicksearch review shot did not render dictionary badge and translation");
                PumpUi(5);
                SaveElementPng(quickSearch, Path.Combine(outputDir, "quicksearch-v2-dark.png"));
            }
            finally
            {
                quickSearch.Close();
            }
        }
        finally
        {
            ThemeService.Apply(ThemePreference.Light);
            FreeTranslateService.HttpSenderOverride = originalHttpOverride;
            StartupRegistration.TrySetOverride = originalStartupOverride;
            CredentialStore.OverrideVault = originalVault;
            ProfileManager.ConfigPathOverride = originalConfigOverride;
            CoreBridge.SaveSettings(previousCore);
        }
    }

    private static void SaveWebPreview(CoreWebView2 browser, string path, string readyExpression)
    {
        Task<string>? probe = null;
        PumpUntil(() =>
        {
            if (probe?.IsCompleted == true)
            {
                if (probe.GetAwaiter().GetResult() == "true") return true;
                probe = null;
            }
            probe ??= browser.ExecuteScriptAsync($"Boolean({readyExpression})");
            return false;
        }, $"WebView2 did not render {Path.GetFileName(path)}");
        using var output = File.Create(path);
        var capture = browser.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, output);
        PumpUntil(() => capture.IsCompleted, $"WebView2 could not capture {Path.GetFileName(path)}");
        capture.GetAwaiter().GetResult();
        Console.WriteLine($"Saved WebView2 review shot: {path}");
    }

    private sealed class ReviewShotsExecutor : ITranslationExecutor
    {
        private readonly TaskCompletionSource<TranslationResponse> _claudeTcs = new();
        public volatile bool OpenAiDone;
        public volatile bool ClaudeStreaming;
        public volatile bool BingDone;
        public volatile bool SummaryDone;
        public volatile bool QuickSearchDone;

        public void ReleaseClaudeStream()
        {
            _claudeTcs.TrySetCanceled();
        }

        public ProviderSettings GetSettings() => CoreBridge.GetSettings();
        public (ProviderRoute? Text, ProviderRoute? Vision) ResolveRoutes() => ProfileManager.ResolveRoutes();
        public ResolvedRoute ResolveScreenshotRoute(ProviderSettings s, bool ocrAvailable) => ProfileManager.ResolveRoute(s, ocrAvailable);
        public string? LoadApiKey(string target) => CredentialStore.LoadApiKey(target);
        public bool IsOcrSupported => false;
        public Task<string> RecognizeOcrTextAsync(byte[] imageBytes, string sourceLang, CancellationToken cancellationToken = default) =>
            Task.FromResult(string.Empty);

        public TranslationStreamSession StreamText(
            string? apiKey,
            string source,
            string sourceLang,
            string targetLang,
            string sessionId,
            long epoch,
            CancellationToken cancellationToken)
        {
            var buf = new TranslationStreamBuffer(sessionId, sessionId, epoch);
            const string dictResult = "adj. 短暂的；瞬息的；朝生暮死的\n\n常见搭配：ephemeral beauty / ephemeral data";
            buf.TryAppend(dictResult);
            buf.Complete();
            QuickSearchDone = true;
            return new TranslationStreamSession(buf, Task.FromResult(new TranslationResponse(
                new TranslationResult(
                    dictResult,
                    "源自希腊语 ephēmeros（持续一天的），常用于形容转瞬即逝的事物或临时状态。",
                    "ɪˈfɛmərəl",
                    [],
                    []),
                new ProviderDiagnostics("qs", ProviderType.OpenAiCompatible, "https://api.openai.com/v1", 1, 200, 145))));
        }

        public TranslationStreamSession StreamTextDraft(
            ProviderSettings draftSettings,
            string apiKey,
            string source,
            string sourceLang,
            string targetLang,
            string sessionId,
            long epoch,
            CancellationToken cancellationToken)
        {
            if (string.Equals(source.Trim(), "ephemeral", StringComparison.OrdinalIgnoreCase))
            {
                return StreamText(apiKey, source, sourceLang, targetLang, sessionId, epoch, cancellationToken);
            }

            var buf = new TranslationStreamBuffer(sessionId, sessionId, epoch);
            if (draftSettings.TextModel == "claude-sonnet-4")
            {
                buf.TryAppend("正在以更自然的中文表达重排多引擎结果，保留关键术语与代码标记…");
                ClaudeStreaming = true;
                cancellationToken.Register(() => _claudeTcs.TrySetCanceled(cancellationToken));
                return new TranslationStreamSession(buf, _claudeTcs.Task);
            }

            const string openAiText = "PopGlot 现已使用**纵向可折叠对比卡片**，无需在拥挤的横向页签之间来回切换。\n- 支持多路并发流式对照\n- 支持按需触发高价模型";
            buf.TryAppend(openAiText);
            buf.Complete();
            OpenAiDone = true;
            return new TranslationStreamSession(buf, Task.FromResult(new TranslationResponse(
                new TranslationResult(openAiText, string.Empty, string.Empty, [], []),
                new ProviderDiagnostics("openai", ProviderType.OpenAiCompatible, draftSettings.ApiBaseUrl, 1, 200, 320))));
        }

        public TranslationStreamSession StreamTextTask(
            string? apiKey,
            string source,
            string sourceLang,
            string targetLang,
            TextTaskKind task,
            string sessionId,
            long epoch,
            CancellationToken cancellationToken,
            ProviderSettings? routeSettings = null,
            PromptAnchorSnapshot? preferenceAnchor = null)
        {
            var buf = new TranslationStreamBuffer(sessionId, sessionId, epoch);
            const string summaryText = "- 浮窗改用纵向可折叠多引擎对比卡片，提升窄屏可读性\n- 高价模型可设为折叠按需触发，避免每次自动消耗额度\n- 底部集中展示批次进度与要点抽屉";
            buf.TryAppend(summaryText);
            buf.Complete();
            SummaryDone = true;
            return new TranslationStreamSession(buf, Task.FromResult(new TranslationResponse(
                new TranslationResult(summaryText, string.Empty, string.Empty, [], []),
                new ProviderDiagnostics("summary", ProviderType.OpenAiCompatible, "https://api.openai.com/v1", 1, 200, 260))));
        }

        public TranslationStreamSession StreamVisionDraft(
            ProviderSettings draftSettings,
            string textApiKey,
            string visionApiKey,
            byte[] image,
            string sourceLang,
            string targetLang,
            string sessionId,
            long epoch,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<TranslationResponse> TranslateFreeAsync(
            string source,
            string sourceLang,
            string targetLang,
            FreeEngineAuthorization authorization,
            CancellationToken cancellationToken)
        {
            BingDone = true;
            return Task.FromResult(new TranslationResponse(
                new TranslationResult("PopGlot 现已采用纵向可折叠对比卡片，方便在同一视图中对照各引擎结果。", string.Empty, string.Empty, [], []),
                new ProviderDiagnostics("bing", ProviderType.OpenAiCompatible, "https://cn.bing.com", 1, 200, 180)));
        }
    }
}
