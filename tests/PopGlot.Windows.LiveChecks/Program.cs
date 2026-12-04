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
using PopGlot.Windows.Services;
using Drawing = System.Drawing;

internal static class Program
{
    private static App? _wpfApp;

    [STAThread]
    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (!args.Any(a => a is "--public" or "--configured-ai" or "--configured-vision" or "--screenshots" or "--review-shots" or "--readme-shots" or "--ocr-probe" or "--route-probe" or "--verify-webview2-closed-loop"))
        { Console.WriteLine("Explicit opt-in required: --public / --configured-ai / --configured-vision / --screenshots / --review-shots / --readme-shots / --verify-webview2-closed-loop. Only fixed synthetic text is sent."); return 2; }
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
                var providers = new[] { FreeEngineProvider.Google, FreeEngineProvider.Bing, FreeEngineProvider.MyMemory, FreeEngineProvider.Yandex, FreeEngineProvider.Tencent, FreeEngineProvider.Volcengine };
                var providerIndex = Array.IndexOf(args, "--providers");
                if (providerIndex >= 0 && providerIndex + 1 < args.Length)
                {
                    var requested = args[providerIndex + 1].Split(',');
                    providers = providers.Where(p => requested.Contains(p.ToString(), StringComparer.OrdinalIgnoreCase)).ToArray();
                    if (providers.Length == 0) throw new ArgumentException("No matching explicitly requested public providers.");
                }
                foreach (var provider in providers)
                {
                    var sampleCount = provider == FreeEngineProvider.Google ? 3 : 2;
                    for (var i = 0; i < sampleCount; i++)
                    {
                        var isReverseZhToEn = i == 1 && provider is FreeEngineProvider.Tencent or FreeEngineProvider.Volcengine;
                        var sourceLang = isReverseZhToEn ? "auto" : "en";
                        var targetLang = isReverseZhToEn ? "en" : "zh-CN";
                        var text = provider == FreeEngineProvider.Youdao ? (i == 0 ? "compiler" : "dependency")
                            : isReverseZhToEn ? "人工智能正在改变软件工程。"
                            : (i == 0 ? "Please restart the computer after installing the update." : "The build failed because a required dependency is missing.");
                        if (provider == FreeEngineProvider.Google && i == 2)
                            text = string.Concat(Enumerable.Repeat("The build failed because a dependency is missing. ", 50));
                        var sendsBefore = wireSends;
                        var postsBefore = postSends;
                        var watch = Stopwatch.StartNew();
                        try
                        {
                            using var ct = new CancellationTokenSource(TimeSpan.FromSeconds(32));
                            var response = FreeTranslateService.TranslateAsync(text, sourceLang, targetLang, new FreeEngineAuthorization(settings), ct.Token, provider).GetAwaiter().GetResult();
                            var translated = response.Result.TranslatedText;
                            var validScript = isReverseZhToEn
                                ? translated.Any(char.IsAsciiLetter) && translated != text
                                : translated.Any(c => c is >= '\u4e00' and <= '\u9fff') && translated != text;
                            if (!validScript)
                                throw new InvalidOperationException($"No valid {(isReverseZhToEn ? "English" : "Chinese")} translation returned");
                            var row = new { route = provider.ToString(), sample = i + 1, direction = $"{sourceLang}->{targetLang}", ok = true, ms = watch.ElapsedMilliseconds,
                                sourceChars = text.Trim().Length, requests = wireSends - sendsBefore, posts = postSends - postsBefore,
                                translatedChars = translated.Length, translation = translated[..Math.Min(translated.Length, 120)] };
                            results.Add(row); Console.WriteLine(JsonSerializer.Serialize(row));
                        }
                        catch (Exception ex)
                        {
                            failures++;
                            var row = new { route = provider.ToString(), sample = i + 1, direction = $"{sourceLang}->{targetLang}", ok = false, ms = watch.ElapsedMilliseconds, error = SecretRedactor.Redact(ex.Message) };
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
            if (args.Contains("--readme-shots"))
            {
                var shotIdx = Array.IndexOf(args, "--readme-shots");
                var shotDir = shotIdx >= 0 && shotIdx + 1 < args.Length && !args[shotIdx + 1].StartsWith("--", StringComparison.Ordinal)
                    ? Path.GetFullPath(args[shotIdx + 1])
                    : Path.Combine(evidence, "readme-shots");
                ReadmeShots(shotDir, root);
            }
            if (args.Contains("--verify-webview2-closed-loop"))
            {
                VerifyWebView2ClosedLoop(root);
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

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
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
        void Save(FrameworkElement view, string name) => SaveElementPng(view, Path.Combine(evidence, name + ".png"));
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

    private static string EvalWebScript(CoreWebView2 browser, string script)
    {
        var task = browser.ExecuteScriptAsync(script);
        PumpUntil(() => task.IsCompleted, "ExecuteScriptAsync timed out", maxMs: 10000);
        return task.GetAwaiter().GetResult();
    }

    /// <summary>
    /// README screenshots from the real WebView2 surfaces: workbench (dark/light) with
    /// three completed comparison lanes, the floating panel, and the engines comparison
    /// view. Fixed synthetic text only; no network I/O. Opt-in: <c>--readme-shots &lt;dir&gt;</c>.
    /// </summary>
    private static void ReadmeShots(string outputDir, string isolatedRoot)
    {
        Directory.CreateDirectory(outputDir);
        var originalConfigOverride = ProfileManager.ConfigPathOverride;
        var originalVault = CredentialStore.OverrideVault;
        var previousCore = CoreBridge.GetSettings();
        var prevWebView2Disable = Environment.GetEnvironmentVariable("POPGLOT_DISABLE_WEBVIEW2");
        var prevWebView2Enable = Environment.GetEnvironmentVariable("POPGLOT_ENABLE_WEBVIEW2");
        var originalShell = ShellSettingsStore.Load();

        Environment.SetEnvironmentVariable("POPGLOT_DISABLE_WEBVIEW2", null);
        Environment.SetEnvironmentVariable("POPGLOT_ENABLE_WEBVIEW2", "1");
        ProfileManager.ConfigPathOverride = Path.Combine(isolatedRoot, "product-config.json");
        CredentialStore.OverrideVault = new MemoryCredentialVault();
        FreeTranslateService.HttpSenderOverride = (_, _) =>
            throw new InvalidOperationException("readme-shots must never perform real network I/O");

        try
        {
            static ProviderProfile Demo(string id, string name, ProviderType type, string baseUrl, string endpoint, string model)
            {
                var target = $"PopGlot/readme/{id}";
                CredentialStore.SaveApiKey("demo-only-key", target);
                return new ProviderProfile
                {
                    Id = id,
                    Name = name,
                    ProviderType = type,
                    ApiBaseUrl = baseUrl,
                    TextEndpoint = endpoint,
                    TextModel = model,
                    SupportsText = true,
                    IsEnabled = true,
                    ReasoningLevel = "auto",
                    CredentialTarget = target,
                    CredentialOrigin = CredentialOriginBinding.NormalizeOrEmpty(baseUrl),
                };
            }

            var openAi = Demo("readme-openai", "OpenAI", ProviderType.OpenAiCompatible, "https://api.openai.com/v1", "/chat/completions", "gpt-4o-mini");
            var claude = Demo("readme-claude", "Claude", ProviderType.AnthropicMessages, "https://api.anthropic.com/v1", "/v1/messages", "claude-sonnet-4");
            var deepSeek = Demo("readme-deepseek", "DeepSeek", ProviderType.OpenAiCompatible, "https://api.deepseek.com/v1", "/chat/completions", "deepseek-chat");
            var cfg = new CoreProductConfig { ActiveProfileId = openAi.Id, PreferFreeEngine = false, Profiles = [openAi, claude, deepSeek] };
            ProfileManager.ResetForTests();
            ProfileManager.Save(cfg);
            ProfileManager.ApplyActiveToCore(cfg);
            CoreBridge.SaveSettings(previousCore with
            {
                NetworkEnabled = true,
                SafeDevMode = false,
                SourceLanguage = "en",
                TargetLanguage = "zh-CN",
                IncludeExplanation = true,
            });

            EnsureWpfApp();
            string DecodeJs(string raw) => string.IsNullOrWhiteSpace(raw) ? string.Empty : (JsonSerializer.Deserialize<string>(raw) ?? string.Empty);
            var history = new HistoryStore(Path.Combine(isolatedRoot, "readme-history.json"));
            var vocab = new VocabularyStore(Path.Combine(isolatedRoot, "readme-vocab.json"));
            var exec = new ReadmeShotsExecutor();
            var coordinator = new TranslationCoordinator(history, vocab, exec);

            var comparison = new ComparisonSettings(
                Enabled: true,
                Engines:
                [
                    ComparisonEngineRef.ForProfile(openAi.Id, autoExpand: true),
                    ComparisonEngineRef.ForProfile(claude.Id, autoExpand: true),
                    ComparisonEngineRef.ForProfile(deepSeek.Id, autoExpand: false),
                ]);

            const string source = "Run the tests before pushing your changes. If a test fails, check the log for the first error.";
            const string panelSource = "The build failed because one test timed out. Increase the timeout or split the test into smaller cases.";

            foreach (var (theme, fileName) in new[] { (ThemePreference.Dark, "workbench-dark.png"), (ThemePreference.Light, "workbench-light.png") })
            {
                ShellSettingsStore.Save(ShellSettings.Default with
                {
                    Theme = theme,
                    FreeEngineConsent = FreeEngineConsent.Denied,
                    LiveTranslateEnabled = false,
                    TranslationComparison = comparison,
                });
                ThemeService.Apply(theme);
                exec.Reset();
                var workbench = new WebWorkbenchWindow(coordinator, _ => { })
                {
                    Width = 1180,
                    Height = 440,
                    Left = -12000,
                    Top = -12000,
                    ShowInTaskbar = false,
                    ShowActivated = false,
                    ForceClose = true,
                };
                try
                {
                    workbench.Show();
                    PumpUntil(() => workbench.IsUiReady, "WebWorkbenchWindow WebView2 ready", maxMs: 15000);
                    var browser = ((Grid)workbench.Content).Children.OfType<WebView2>().Single().CoreWebView2;
                    workbench.OpenWithText(source, "en", "zh-CN", translate: true, routes: 3);
                    PumpUi(15);
                    var laneDiag = string.Empty;
                    if (exec.DoneCount == 0)
                    {
                        var probe = DecodeJs(EvalWebScript(browser,
                            "JSON.stringify({ src: (document.querySelector('#wbSource')?.value || '').slice(0, 60), runDisabled: document.querySelector('#wbRunBtn')?.disabled, toast: document.querySelector('.toast, .wb-toast, [role=alert]')?.textContent || '', pending: Boolean(document.querySelector('#wbContentArea .streaming, #wbContentArea [data-stage]')) })"));
                        EvalWebScript(browser, "document.querySelector('#wbRunBtn')?.click()");
                        PumpUi(20);
                        laneDiag = probe + " | after-click done=" + exec.DoneCount;
                    }
                    PumpUntil(() =>
                    {
                        laneDiag = DecodeJs(EvalWebScript(browser, "document.querySelector('#wbContentArea')?.textContent?.slice(0, 600) || ''"));
                        return exec.DoneCount >= 3;
                    }, $"workbench comparison lanes did not complete (done={exec.DoneCount}); content={laneDiag}", maxMs: 15000);
                    PumpUi(40);
                    CaptureWeb(browser, Path.Combine(outputDir, fileName));

                    if (theme == ThemePreference.Dark)
                    {
                        workbench.ShowSurface("engines", "comparison");
                        PumpUntil(() => DecodeJs(EvalWebScript(browser,
                            "String(Boolean(document.querySelector('#pane-engines.active') && document.querySelector('#ehCompSelected')))")) == "true",
                            "engines comparison view did not open", maxMs: 10000);
                        PumpUi(20);
                        CaptureWeb(browser, Path.Combine(outputDir, "engine-comparison-dark.png"));
                    }
                }
                finally
                {
                    workbench.Close();
                }
            }

            // Floating panel (dark) with one completed translation.
            ShellSettingsStore.Save(ShellSettings.Default with
            {
                Theme = ThemePreference.Dark,
                FreeEngineConsent = FreeEngineConsent.Denied,
                LiveTranslateEnabled = false,
                TranslationComparison = ComparisonSettings.Empty,
            });
            ThemeService.Apply(ThemePreference.Dark);
            exec.Reset();
            var panel = new TranslationPanelWindow(new Rect(-12000, -12000, 100, 100), history, () => ShellSettingsStore.Load(), coordinator: coordinator)
            {
                ShowInTaskbar = false,
                ShowActivated = false,
                ForceClose = true,
            };
            try
            {
                panel.Show();
                PumpUntil(() => panel.IsWebUiActive && panel.WebViewForTest?.CoreWebView2 is not null,
                    "floating panel WebView2 did not become ready", maxMs: 15000);
                _ = panel.StartTextAsync(panelSource);
                PumpUntil(() => exec.PanelDone, "floating panel translation did not complete", maxMs: 15000);
                PumpUi(30);
                CaptureWeb(panel.WebViewForTest!.CoreWebView2!, Path.Combine(outputDir, "selection-panel-dark.png"));
            }
            finally
            {
                panel.ForceClose = true;
                panel.Close();
            }
            Console.WriteLine($"README screenshots written to {outputDir}");
        }
        finally
        {
            Environment.SetEnvironmentVariable("POPGLOT_DISABLE_WEBVIEW2", prevWebView2Disable);
            Environment.SetEnvironmentVariable("POPGLOT_ENABLE_WEBVIEW2", prevWebView2Enable);
            ProfileManager.ConfigPathOverride = originalConfigOverride;
            CredentialStore.OverrideVault = originalVault;
            ShellSettingsStore.Save(originalShell);
            CoreBridge.SaveSettings(previousCore);
        }
    }

    private static void CaptureWeb(CoreWebView2 browser, string path)
    {
        using var output = File.Create(path);
        var capture = browser.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, output);
        PumpUntil(() => capture.IsCompleted, $"CapturePreviewAsync timed out for {Path.GetFileName(path)}", maxMs: 15000);
        capture.GetAwaiter().GetResult();
        Console.WriteLine($"SHOT {path}");
    }

    private sealed class ReadmeShotsExecutor : ITranslationExecutor
    {
        private int _done;
        private int _panelDone;
        public int DoneCount => Volatile.Read(ref _done);
        public bool PanelDone => Volatile.Read(ref _panelDone) != 0;
        public void Reset()
        {
            Interlocked.Exchange(ref _done, 0);
            Interlocked.Exchange(ref _panelDone, 0);
        }

        public ProviderSettings GetSettings() => CoreBridge.GetSettings();
        public (ProviderRoute? Text, ProviderRoute? Vision) ResolveRoutes() => ProfileManager.ResolveRoutes();
        public ResolvedRoute ResolveScreenshotRoute(ProviderSettings s, bool ocrAvailable) => ProfileManager.ResolveRoute(s, ocrAvailable);
        public string? LoadApiKey(string target) => CredentialStore.LoadApiKey(target);
        public bool IsOcrSupported => false;
        public Task<string> RecognizeOcrTextAsync(byte[] imageBytes, string sourceLang, CancellationToken cancellationToken = default) =>
            Task.FromResult(string.Empty);

        public TranslationStreamSession StreamText(
            string? apiKey, string source, string sourceLang, string targetLang, string sessionId, long epoch, CancellationToken cancellationToken) =>
            Build(source, "gpt-4o-mini", sessionId, epoch);

        public TranslationStreamSession StreamTextDraft(
            ProviderSettings draftSettings, string apiKey, string source, string sourceLang, string targetLang,
            string sessionId, long epoch, CancellationToken cancellationToken) =>
            Build(source, draftSettings.TextModel, sessionId, epoch);

        public TranslationStreamSession StreamTextTask(
            string? apiKey, string source, string sourceLang, string targetLang, TextTaskKind task, string sessionId, long epoch,
            CancellationToken cancellationToken, ProviderSettings? routeSettings = null, PromptAnchorSnapshot? preferenceAnchor = null) =>
            Build(source, routeSettings?.TextModel ?? "gpt-4o-mini", sessionId, epoch);

        public TranslationStreamSession StreamVisionDraft(
            ProviderSettings draftSettings, string textApiKey, string visionApiKey, byte[] image, string sourceLang, string targetLang,
            string sessionId, long epoch, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<TranslationResponse> TranslateFreeAsync(
            string source, string sourceLang, string targetLang, FreeEngineAuthorization authorization, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("ReadmeShotsExecutor must never fall back to free translation routes.");

        private TranslationStreamSession Build(string source, string modelId, string sessionId, long epoch)
        {
            var isPanel = source.Contains("timed out", StringComparison.OrdinalIgnoreCase);
            var text = isPanel
                ? "构建失败，因为有一个测试超时了。可以增加超时时间，或者把这个测试拆成更小的用例。"
                : modelId switch
                {
                    "claude-sonnet-4" => "提交改动前先把测试跑一遍；如果有测试失败，先去日志里找第一条报错。",
                    "deepseek-chat" => "在推送你的更改之前运行测试。若有测试失败，请检查日志中的第一个错误。",
                    _ => "推送更改之前先运行测试。如果测试失败，请查看日志中的第一个错误。",
                };
            var explanation = !isPanel && modelId == "gpt-4o-mini"
                ? "push changes 在团队协作语境里通常说「推送更改」；check the log for the first error 指从日志里最早出现的报错开始排查，后面的错误多半是它连带出来的。"
                : string.Empty;

            var buf = new TranslationStreamBuffer(sessionId, sessionId, epoch);
            buf.TryAppend(text);
            buf.Complete();
            if (isPanel) Interlocked.Exchange(ref _panelDone, 1); else Interlocked.Increment(ref _done);
            return new TranslationStreamSession(buf, Task.FromResult(new TranslationResponse(
                new TranslationResult(text, explanation, string.Empty, [], []),
                new ProviderDiagnostics("readme", ProviderType.OpenAiCompatible, "https://api.openai.com/v1", 1, 200, 180, ModelId: modelId, FinishReason: "stop"))));
        }
    }

    private static void VerifyWebView2ClosedLoop(string isolatedRoot)
    {
        var previousCore = CoreBridge.GetSettings();
        var originalConfigOverride = ProfileManager.ConfigPathOverride;
        var originalVault = CredentialStore.OverrideVault;
        var originalStartupOverride = StartupRegistration.TrySetOverride;
        var prevWebView2Disable = Environment.GetEnvironmentVariable("POPGLOT_DISABLE_WEBVIEW2");
        var prevWebView2Enable = Environment.GetEnvironmentVariable("POPGLOT_ENABLE_WEBVIEW2");

        Environment.SetEnvironmentVariable("POPGLOT_DISABLE_WEBVIEW2", null);
        Environment.SetEnvironmentVariable("POPGLOT_ENABLE_WEBVIEW2", "1");
        StartupRegistration.TrySetOverride = _ => true;
        CredentialStore.OverrideVault = new MemoryCredentialVault();
        var configPath = Path.Combine(isolatedRoot, "product-config.closedloop.json");
        ProfileManager.ConfigPathOverride = configPath;

        try
        {
            var profile = new ProviderProfile
            {
                Id = "closedloop-openai",
                Name = "ClosedLoop",
                ProviderType = ProviderType.OpenAiCompatible,
                ApiBaseUrl = "http://127.0.0.1:18080/v1",
                TextEndpoint = "/chat/completions",
                TextModel = "closedloop-main-model",
                SupportsText = true,
                ReasoningLevel = "low",
                CredentialTarget = "PopGlot/provider/closedloop",
                CredentialOrigin = "http://127.0.0.1:18080",
            };
            var partialProfile = new ProviderProfile
            {
                Id = "closedloop-partial",
                Name = "PartialEngine",
                ProviderType = ProviderType.OpenAiCompatible,
                ApiBaseUrl = "http://127.0.0.1:18081/v1",
                TextEndpoint = "/chat/completions",
                TextModel = "closedloop-partial-model",
                SupportsText = true,
                ReasoningLevel = "auto",
                CredentialTarget = "PopGlot/provider/closedloop-partial",
                CredentialOrigin = "http://127.0.0.1:18081",
            };
            CredentialStore.SaveApiKey("local-only-key", profile.CredentialTarget);
            CredentialStore.SaveApiKey("local-only-key", partialProfile.CredentialTarget);
            var cfg = new CoreProductConfig
            {
                ActiveProfileId = profile.Id,
                PreferFreeEngine = false,
                Profiles = [profile, partialProfile],
            };
            ProfileManager.Save(cfg);
            ProfileManager.ApplyActiveToCore(cfg);
            CoreBridge.SaveSettings(previousCore with
            {
                NetworkEnabled = true,
                SafeDevMode = false,
                SourceLanguage = "en",
                TargetLanguage = "zh-CN",
            });

            EnsureWpfApp();
            ThemeService.Apply(ThemePreference.Dark);

            var history = new HistoryStore(Path.Combine(isolatedRoot, "cl-history.json"));
            var vocab = new VocabularyStore(Path.Combine(isolatedRoot, "cl-vocab.json"));
            var exec = new ClosedLoopExecutor();
            var coordinator = new TranslationCoordinator(history, vocab, exec);

            // 1. WebWorkbenchWindow (WebView2) — trigger real translation request with 2 comparison routes:
            // lane 0 returns completed **Closed loop** Markdown, lane 1 returns partial truncated output.
            var workbenchShell = ShellSettings.Default with
            {
                FreeEngineConsent = FreeEngineConsent.Denied,
                LiveTranslateEnabled = false,
                TranslationComparison = new ComparisonSettings(
                    Enabled: true,
                    Engines:
                    [
                        ComparisonEngineRef.ForProfile(profile.Id, autoExpand: true),
                        ComparisonEngineRef.ForProfile(partialProfile.Id, autoExpand: true),
                    ]),
            };
            ShellSettingsStore.Save(workbenchShell);

            var workbench = new WebWorkbenchWindow(coordinator, _ => { })
            {
                Left = -12000,
                Top = -12000,
                ShowInTaskbar = false,
                ShowActivated = false,
                ForceClose = true,
            };
            try
            {
                workbench.Show();
                PumpUntil(() => workbench.IsUiReady, "WebWorkbenchWindow WebView2 ready", maxMs: 15000);
                var browser = ((Grid)workbench.Content).Children.OfType<WebView2>().Single().CoreWebView2;

                var callsBeforeWb = exec.CallCount;
                workbench.OpenWithText("Verify workbench closed loop", "en", "zh-CN", translate: true, routes: 2);
                string DecodeJs(string raw) => string.IsNullOrWhiteSpace(raw) ? string.Empty : (JsonSerializer.Deserialize<string>(raw) ?? string.Empty);
                var wbDiag = string.Empty;
                try
                {
                    PumpUntil(() =>
                    {
                        var textRaw = DecodeJs(EvalWebScript(browser, "document.querySelector('#wbContentArea')?.textContent || ''"));
                        var strongRaw = DecodeJs(EvalWebScript(browser, "document.querySelector('#wbContentArea strong')?.textContent || ''"));
                        wbDiag = $"calls={exec.CallCount - callsBeforeWb}, strong={strongRaw}, text={textRaw}";
                        return exec.CallCount >= callsBeforeWb + 2 &&
                               strongRaw.Contains("Closed loop", StringComparison.Ordinal) &&
                               textRaw.Contains("工作台完整译文", StringComparison.Ordinal) &&
                               textRaw.Contains("工作台局部译文", StringComparison.Ordinal) &&
                               textRaw.Contains("截断", StringComparison.Ordinal);
                    }, "WebWorkbenchWindow real translation check timed out", maxMs: 12000);
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException($"{ex.Message} [{wbDiag}]", ex);
                }
                Console.WriteLine("PASS WebView2 window 1 (WebWorkbenchWindow): real request entry rendered <strong>Closed loop</strong>, actual text, and partial truncation hint in #wbContentArea.");

                // 1b. WebWorkbenchWindow Engines surface (library-engines.js) — dynamic thinking selector,
                // Toggle semantics, invalid old value preservation, out-of-order & view-switch guards.
                workbench.ShowSurface("engines", $"profile:{profile.Id}");
                PumpUntil(() =>
                {
                    var hasSel = DecodeJs(EvalWebScript(browser, "document.querySelector('#ehReasoningSel')?.id || ''"));
                    return hasSel == "ehReasoningSel";
                }, "Engines surface did not render #ehReasoningSel", maxMs: 10000);

                // Switch capability override to Toggle -> #ehReasoningSel must present toggle labels (关闭思考 / 开启思考)
                EvalWebScript(browser,
                    "(() => { const m = document.querySelector('#ehCapabilityModeSel'); m.value = 'Toggle'; m.dispatchEvent(new Event('change', { bubbles: true })); })()");
                PumpUntil(() =>
                {
                    var labelsRaw = EvalWebScript(browser,
                        "JSON.stringify([...document.querySelectorAll('#ehReasoningSel option')].map(o => ({ v: o.value, t: o.textContent })))");
                    var labels = DecodeJs(labelsRaw);
                    return labels.Contains("关闭思考", StringComparison.Ordinal) &&
                           labels.Contains("开启思考", StringComparison.Ordinal) &&
                           !labels.Contains("\"medium\"", StringComparison.Ordinal);
                }, "Engines Toggle mode did not present toggle options in #ehReasoningSel", maxMs: 8000);

                // Switch to FollowModel + deepseek-chat (None capability) while 'low' is selected:
                // 'low' must remain visibly selected & marked invalid without silent rewrite, not fixed 5 options.
                EvalWebScript(browser,
                    "(() => { const m = document.querySelector('#ehCapabilityModeSel'); m.value = 'FollowModel'; m.dispatchEvent(new Event('change', { bubbles: true })); const inp = document.querySelector('#ehModelInput'); inp.value = 'deepseek-chat'; inp.dispatchEvent(new Event('input', { bubbles: true })); })()");
                PumpUntil(() =>
                {
                    var val = DecodeJs(EvalWebScript(browser, "document.querySelector('#ehReasoningSel')?.value || ''"));
                    var ariaInvalid = DecodeJs(EvalWebScript(browser, "document.querySelector('#ehReasoningSel')?.getAttribute('aria-invalid') || ''"));
                    var opts = DecodeJs(EvalWebScript(browser,
                        "JSON.stringify([...document.querySelectorAll('#ehReasoningSel option')].map(o => ({ v: o.value, t: o.textContent })))"));
                    return val == "low" &&
                           ariaInvalid == "true" &&
                           opts.Contains("不支持", StringComparison.Ordinal) &&
                           !opts.Contains("\"medium\"", StringComparison.Ordinal) &&
                           !opts.Contains("\"high\"", StringComparison.Ordinal);
                }, "Engines selector failed to preserve old invalid 'low' without silent rewrite", maxMs: 8000);

                // Host-message guards, delivered the way the real host does it: chrome.webview is not an
                // EventTarget, so a page-side dispatchEvent never reaches the page's listener. A valid
                // message for the active view is sent first as a positive control — if delivery were
                // broken the control would fail instead of the negative checks passing for nothing.
                var activeView = $"profile:{profile.Id}";
                browser.PostWebMessageAsJson(
                    $$$"""{"type":"engines:assessment","viewKey":"{{{activeView}}}","capability":{"supportedLevels":["auto","off","low","medium","high"],"effectiveCapabilityMode":"EffortWithNone","isValid":true,"capabilityLabel":"PROBE-POS","effectiveLevelLabel":"probe","wireControlPreview":"probe"}}""");
                PumpUntil(() =>
                {
                    var hint = DecodeJs(EvalWebScript(browser, "document.querySelector('#ehCapHintBox')?.textContent || ''"));
                    var opts = DecodeJs(EvalWebScript(browser,
                        "JSON.stringify([...document.querySelectorAll('#ehReasoningSel option')].map(o => o.value))"));
                    return hint.Contains("PROBE-POS", StringComparison.Ordinal) &&
                           opts.Contains("\"medium\"", StringComparison.Ordinal) &&
                           opts.Contains("\"high\"", StringComparison.Ordinal);
                }, "Positive control failed: a host-posted assessment for the active view did not reach the page listener", maxMs: 8000);

                // Baseline after the control: the active selector offers all five levels.
                Func<string> ReadOptions = () => DecodeJs(EvalWebScript(browser,
                    "JSON.stringify([...document.querySelectorAll('#ehReasoningSel option')].map(o => o.value))"));
                var baseline = ReadOptions();
                Require(baseline.Contains("\"medium\"", StringComparison.Ordinal) && baseline.Contains("\"high\"", StringComparison.Ordinal),
                    $"baseline must offer medium/high before the stale checks: {baseline}");

                // Stale requestId for the active view: would collapse the options to ['auto'] if applied.
                browser.PostWebMessageAsJson(
                    $$$"""{"type":"engines:assessment","requestId":"eng-assess-stale-0","viewKey":"{{{activeView}}}","capability":{"supportedLevels":["auto"],"effectiveCapabilityMode":"FollowModel","isValid":true,"capabilityLabel":"STALE","effectiveLevelLabel":"stale","wireControlPreview":"stale"}}""");
                PumpUi(4);
                var afterStale = ReadOptions();
                Require(afterStale == baseline, $"A stale requestId assessment mutated the active selector: {baseline} -> {afterStale}");

                // Another view's assessment: must not touch the active view either.
                browser.PostWebMessageAsJson(
                    $$$"""{"type":"engines:assessment","viewKey":"profile:closedloop-partial","capability":{"supportedLevels":["auto"],"effectiveCapabilityMode":"FollowModel","isValid":true,"capabilityLabel":"OTHER-VIEW","effectiveLevelLabel":"other","wireControlPreview":"other"}}""");
                PumpUi(4);
                var afterOtherView = ReadOptions();
                Require(afterOtherView == baseline, $"Another view's assessment mutated the active selector: {baseline} -> {afterOtherView}");
                var activeHint = DecodeJs(EvalWebScript(browser, "document.querySelector('#ehCapHintBox')?.textContent || ''"));
                Require(!activeHint.Contains("OTHER-VIEW", StringComparison.Ordinal) && !activeHint.Contains("STALE", StringComparison.Ordinal),
                    $"Stale/other-view capability text leaked into the active hint: {activeHint}");

                Console.WriteLine("PASS WebView2 Engines UI (library-engines.js): dynamic supportedLevels, Toggle semantics, invalid preservation, and stale/other-view guards verified via host-posted messages with a positive control.");

                // Library undo, end to end through the real host: the isolated library holds one
                // history row; a two-step "clear all" must come back with a live undo ticket that
                // renders the bar, and clicking 撤销 must restore the row through the real adapter.
                // (chrome.webview is not an EventTarget, so synthetic dispatchEvent cannot reach the
                // page's host-message listener; the real round trip is the only honest check here.)
                EvalWebScript(browser,
                    "(() => { window.__undoErrs = []; window.addEventListener('error', (e) => { window.__undoErrs.push(String(e.message || e)); }); document.querySelector('[data-jump=library]')?.click(); })()");
                PumpUi(3);
                EvalWebScript(browser, "document.querySelector('.seg-btn[data-lib=history]')?.click()");
                PumpUntil(() => DecodeJs(EvalWebScript(browser, "String(!!document.querySelector('#libClearHistoryBtn'))")) == "true",
                    "Library history tab did not render the clear-all button", maxMs: 10000);
                var historyBefore = DecodeJs(EvalWebScript(browser, "document.querySelector('#cntHistory')?.textContent || ''"));
                if (string.IsNullOrWhiteSpace(historyBefore) || historyBefore == "0")
                {
                    throw new InvalidOperationException($"Closed-loop library should hold the translated row before clearing; #cntHistory='{historyBefore}'");
                }

                EvalWebScript(browser, "document.querySelector('#libClearHistoryBtn')?.click()");
                PumpUi(2);
                var armedLabel = DecodeJs(EvalWebScript(browser, "document.querySelector('#libClearHistoryBtn')?.textContent || ''"));
                if (!armedLabel.Contains("确认清空", StringComparison.Ordinal))
                {
                    throw new InvalidOperationException($"Clear-all must arm on the first click; got '{armedLabel}'");
                }
                EvalWebScript(browser, "document.querySelector('#libClearHistoryBtn')?.click()");
                PumpUntil(() =>
                {
                    var bar = DecodeJs(EvalWebScript(browser,
                        "(() => { const b = document.querySelector('#libUndoBar'); return b ? (b.textContent || '') : ''; })()"));
                    return bar.Contains("撤销", StringComparison.Ordinal) && bar.Contains("内可撤销", StringComparison.Ordinal);
                }, $"Clear-all did not surface the undo bar (host must advertise a live ticket); errs={DecodeJs(EvalWebScript(browser, "JSON.stringify(window.__undoErrs || [])"))}", maxMs: 10000);
                var clearedCount = DecodeJs(EvalWebScript(browser, "document.querySelector('#cntHistory')?.textContent || ''"));
                if (clearedCount != "0" && clearedCount != "")
                {
                    throw new InvalidOperationException($"Clear-all must empty the history count; #cntHistory='{clearedCount}'");
                }

                EvalWebScript(browser, "document.querySelector('#libUndoBtn')?.click()");
                PumpUntil(() =>
                {
                    var barGone = DecodeJs(EvalWebScript(browser, "String(!!document.querySelector('#libUndoBar'))")) == "false";
                    var count = DecodeJs(EvalWebScript(browser, "document.querySelector('#cntHistory')?.textContent || ''"));
                    return barGone && count == historyBefore;
                }, $"Undo must remove the bar and restore the cleared row through the real host; errs={DecodeJs(EvalWebScript(browser, "JSON.stringify(window.__undoErrs || [])"))}", maxMs: 10000);

                Console.WriteLine("PASS WebView2 Library UI (library-engines.js): clear-all surfaces the undo bar from a real host ticket, and 撤销 restores the row through the real adapter.");

                // Second cycle: a routine library refresh re-announces the same live ticket; the bar
                // must survive the refresh and still auto-dismiss when the 20s ticket expires.
                EvalWebScript(browser, "document.querySelector('#libClearHistoryBtn')?.click()");
                PumpUi(2);
                EvalWebScript(browser, "document.querySelector('#libClearHistoryBtn')?.click()");
                PumpUntil(() => DecodeJs(EvalWebScript(browser, "String(!!document.querySelector('#libUndoBar'))")) == "true",
                    "Second clear-all must surface the undo bar again", maxMs: 10000);
                // Switching tabs and back is a routine refresh: both tab loads re-announce the same
                // live ticket through real library:state replies.
                EvalWebScript(browser, "document.querySelector('.seg-btn[data-lib=vocab]')?.click()");
                PumpUi(6);
                EvalWebScript(browser, "document.querySelector('.seg-btn[data-lib=history]')?.click()");
                PumpUi(12);
                Require(DecodeJs(EvalWebScript(browser, "String(!!document.querySelector('#libUndoBar'))")) == "true",
                    "A routine library refresh must not drop a still-live undo ticket");
                PumpUntil(() => DecodeJs(EvalWebScript(browser, "String(!!document.querySelector('#libUndoBar'))")) == "false",
                    "The undo bar must auto-dismiss once the ticket expires even after a same-ticket refresh", maxMs: 30000);
                Require(DecodeJs(EvalWebScript(browser, "document.querySelector('#cntHistory')?.textContent || ''")) is "0" or "",
                    "An expired undo must leave the library cleared");
                Console.WriteLine("PASS WebView2 Library UI (library-engines.js): a same-ticket refresh keeps the undo bar alive and it still auto-dismisses at expiry.");
            }
            finally
            {
                workbench.Close();
            }

            // Switch to single-engine shell settings for TranslationPanelWindow & QuickSearchWindow tests.
            var singleShell = ShellSettings.Default with
            {
                FreeEngineConsent = FreeEngineConsent.Denied,
                LiveTranslateEnabled = false,
                TranslationComparison = new ComparisonSettings(),
            };
            ShellSettingsStore.Save(singleShell);

            // 2. TranslationPanelWindow — exercise StartTextAsync request entry for completed Markdown & partial truncated output.
            var panel = new TranslationPanelWindow(new Rect(0, 0, 100, 100), history, () => singleShell, coordinator: coordinator)
            {
                Left = -12000,
                Top = -12000,
                ShowInTaskbar = false,
                ShowActivated = false,
            };
            try
            {
                panel.Show();
                var panelWvField = typeof(TranslationPanelWindow).GetField("_webView", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var panelReadyField = typeof(TranslationPanelWindow).GetField("_webUiPageReady", BindingFlags.Instance | BindingFlags.NonPublic)!;
                WebView2? panelWv = null;
                PumpUntil(() =>
                {
                    panelWv = panelWvField.GetValue(panel) as WebView2;
                    return panelWv?.CoreWebView2 is not null && panelReadyField.GetValue(panel) is true;
                }, "TranslationPanelWindow WebView2 page did not become ready", maxMs: 15000);
                var panelCore = panelWv!.CoreWebView2;

                var callsBeforePanel1 = exec.CallCount;
                var panelTask1 = panel.StartTextAsync("Panel closed loop complete");
                PumpUntil(() => panelTask1.IsCompleted, "TranslationPanelWindow StartTextAsync (completed) timed out", maxMs: 10000);
                panelTask1.GetAwaiter().GetResult();
                string DecodePanelJs(string raw) => string.IsNullOrWhiteSpace(raw) ? string.Empty : (JsonSerializer.Deserialize<string>(raw) ?? string.Empty);
                var fpDiag = string.Empty;
                try
                {
                    PumpUntil(() =>
                    {
                        var strongRaw = DecodePanelJs(EvalWebScript(panelCore, "document.querySelector('#fpStream strong')?.textContent || ''"));
                        var cardsRaw = DecodePanelJs(EvalWebScript(panelCore, "document.querySelector('#fpStream')?.textContent || ''"));
                        fpDiag = $"calls={exec.CallCount - callsBeforePanel1}, strong={strongRaw}, cards={cardsRaw}";
                        return exec.CallCount >= callsBeforePanel1 + 1 &&
                               strongRaw.Contains("Closed loop", StringComparison.Ordinal) &&
                               cardsRaw.Contains("浮窗完整译文", StringComparison.Ordinal);
                    }, "TranslationPanelWindow did not render <strong>Closed loop</strong> and actual text in #fpStream", maxMs: 10000);
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException($"{ex.Message} [{fpDiag}]", ex);
                }

                var callsBeforePanel2 = exec.CallCount;
                var panelTask2 = panel.StartTextAsync("Panel __partial__ truncated");
                PumpUntil(() => panelTask2.IsCompleted, "TranslationPanelWindow StartTextAsync (partial) timed out", maxMs: 10000);
                panelTask2.GetAwaiter().GetResult();
                var fpDiag2 = string.Empty;
                try
                {
                    PumpUntil(() =>
                    {
                        var cardsRaw = DecodePanelJs(EvalWebScript(panelCore, "document.querySelector('#fpStream')?.textContent || ''"));
                        var errRaw = DecodePanelJs(EvalWebScript(panelCore, "document.querySelector('#fpStream .fp-err-text')?.textContent || ''"));
                        fpDiag2 = $"calls={exec.CallCount - callsBeforePanel2}, cards={cardsRaw}, err={errRaw}";
                        return exec.CallCount >= callsBeforePanel2 + 1 &&
                               cardsRaw.Contains("浮窗局部截断片段", StringComparison.Ordinal) &&
                               (errRaw.Contains("不完整", StringComparison.Ordinal) || errRaw.Contains("截断", StringComparison.Ordinal));
                    }, "TranslationPanelWindow did not render partial text and truncation hint in #fpStream", maxMs: 10000);
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException($"{ex.Message} [{fpDiag2}]", ex);
                }
                Console.WriteLine("PASS WebView2 window 2 (TranslationPanelWindow): real request entry rendered <strong>Closed loop</strong>, actual text, and partial truncation hint in #fpStream.");
            }
            finally
            {
                panel.Close();
            }

            // 3. QuickSearchWindow — submit real search queries via WebView2 #qsInput + #qsEnterBtn for completed Markdown & partial truncation.
            var qs = new QuickSearchWindow(history, vocab, coordinator: coordinator, shellSettingsLoader: () => singleShell)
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
                qs.Show();
                var qsWvField = typeof(QuickSearchWindow).GetField("_webView", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var qsReadyField = typeof(QuickSearchWindow).GetField("_webUiPageReady", BindingFlags.Instance | BindingFlags.NonPublic)!;
                WebView2? qsWv = null;
                PumpUntil(() =>
                {
                    qsWv = qsWvField.GetValue(qs) as WebView2;
                    return qsWv?.CoreWebView2 is not null && qsReadyField.GetValue(qs) is true;
                }, "QuickSearchWindow WebView2 page did not become ready", maxMs: 15000);
                var qsCore = qsWv!.CoreWebView2;

                var callsBeforeQs1 = exec.CallCount;
                string DecodeQsJs(string raw) => string.IsNullOrWhiteSpace(raw) ? string.Empty : (JsonSerializer.Deserialize<string>(raw) ?? string.Empty);
                EvalWebScript(qsCore,
                    "(() => { const i = document.querySelector('#qsInput'); i.focus(); i.value = 'QuickSearch closed loop complete'; i.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true })); })()");
                var qsDiag1 = string.Empty;
                try
                {
                    PumpUntil(() =>
                    {
                        var strongRaw = DecodeQsJs(EvalWebScript(qsCore, "document.querySelector('#qsBody strong')?.textContent || ''"));
                        var bodyRaw = DecodeQsJs(EvalWebScript(qsCore, "document.querySelector('#qsBody')?.textContent || ''"));
                        qsDiag1 = $"calls={exec.CallCount - callsBeforeQs1}, strong={strongRaw}, body={bodyRaw}";
                        return exec.CallCount >= callsBeforeQs1 + 1 &&
                               strongRaw.Contains("Closed loop", StringComparison.Ordinal) &&
                               bodyRaw.Contains("查词完整译文", StringComparison.Ordinal);
                    }, "QuickSearchWindow did not render <strong>Closed loop</strong> and actual text in #qsBody", maxMs: 10000);
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException($"{ex.Message} [{qsDiag1}]", ex);
                }

                var callsBeforeQs2 = exec.CallCount;
                EvalWebScript(qsCore,
                    "(() => { const i = document.querySelector('#qsInput'); i.focus(); i.value = 'QuickSearch __partial__ truncated'; i.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true })); })()");
                var qsDiag2 = string.Empty;
                try
                {
                    PumpUntil(() =>
                    {
                        var bodyRaw = DecodeQsJs(EvalWebScript(qsCore, "document.querySelector('#qsBody')?.textContent || ''"));
                        var badgeRaw = DecodeQsJs(EvalWebScript(qsCore, "document.querySelector('#qsBody .qs-badge-pill')?.textContent || ''"));
                        qsDiag2 = $"calls={exec.CallCount - callsBeforeQs2}, badge={badgeRaw}, body={bodyRaw}";
                        return exec.CallCount >= callsBeforeQs2 + 1 &&
                               bodyRaw.Contains("查词局部截断片段", StringComparison.Ordinal) &&
                               badgeRaw.Contains("截断", StringComparison.Ordinal);
                    }, "QuickSearchWindow did not render partial text and truncation badge in #qsBody", maxMs: 10000);
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException($"{ex.Message} [{qsDiag2}]", ex);
                }
                Console.WriteLine("PASS WebView2 window 3 (QuickSearchWindow): real query entry rendered <strong>Closed loop</strong>, actual text, and partial truncation hint in #qsBody.");
            }
            finally
            {
                qs.Close();
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("POPGLOT_DISABLE_WEBVIEW2", prevWebView2Disable);
            Environment.SetEnvironmentVariable("POPGLOT_ENABLE_WEBVIEW2", prevWebView2Enable);
            StartupRegistration.TrySetOverride = originalStartupOverride;
            CredentialStore.OverrideVault = originalVault;
            ProfileManager.ConfigPathOverride = originalConfigOverride;
            CoreBridge.SaveSettings(previousCore);
        }
    }

    private sealed class ClosedLoopExecutor : ITranslationExecutor
    {
        private int _callCount;
        public int CallCount => Volatile.Read(ref _callCount);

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
            CancellationToken cancellationToken) =>
            BuildFixedSession(source, modelId: "closedloop-main-model", sessionId, epoch);

        public TranslationStreamSession StreamTextDraft(
            ProviderSettings draftSettings,
            string apiKey,
            string source,
            string sourceLang,
            string targetLang,
            string sessionId,
            long epoch,
            CancellationToken cancellationToken) =>
            BuildFixedSession(source, draftSettings.TextModel, sessionId, epoch);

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
            PromptAnchorSnapshot? preferenceAnchor = null) =>
            BuildFixedSession(source, routeSettings?.TextModel ?? "closedloop-main-model", sessionId, epoch);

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
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException("ClosedLoopExecutor must never fall back to free translation routes.");

        private TranslationStreamSession BuildFixedSession(string source, string modelId, string sessionId, long epoch)
        {
            Interlocked.Increment(ref _callCount);
            var buf = new TranslationStreamBuffer(sessionId, sessionId, epoch);
            var isPartial = string.Equals(modelId, "closedloop-partial-model", StringComparison.Ordinal) ||
                            source.Contains("__partial__", StringComparison.OrdinalIgnoreCase);

            if (isPartial)
            {
                var partialText = source.Contains("Panel", StringComparison.OrdinalIgnoreCase)
                    ? "浮窗局部截断片段"
                    : source.Contains("QuickSearch", StringComparison.OrdinalIgnoreCase)
                        ? "查词局部截断片段"
                        : "工作台局部译文";
                buf.TryAppend(partialText);
                buf.Complete();
                return new TranslationStreamSession(buf, Task.FromResult(new TranslationResponse(
                    new TranslationResult(
                        partialText,
                        string.Empty,
                        string.Empty,
                        ProtectedTerms: [],
                        Warnings: ["模型输出达到长度上限，译文可能被截断。"],
                        IsPartial: true),
                    new ProviderDiagnostics("closedloop", ProviderType.OpenAiCompatible, "http://127.0.0.1:18081/v1", 1, 200, 12))));
            }

            var completeText = source.Contains("Panel", StringComparison.OrdinalIgnoreCase)
                ? "**Closed loop** 浮窗完整译文"
                : source.Contains("QuickSearch", StringComparison.OrdinalIgnoreCase)
                    ? "**Closed loop** 查词完整译文"
                    : "**Closed loop** 工作台完整译文";
            buf.TryAppend(completeText);
            buf.Complete();
            return new TranslationStreamSession(buf, Task.FromResult(new TranslationResponse(
                new TranslationResult(completeText, string.Empty, string.Empty, [], []),
                new ProviderDiagnostics("closedloop", ProviderType.OpenAiCompatible, "http://127.0.0.1:18080/v1", 1, 200, 15))));
        }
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
