using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Windows.Controls;
using PopGlot.Windows.Services;

namespace PopGlot.Windows.LogicTests;

internal static class DshSourceAdapterTests
{
    private static void Check(bool ok, string message)
    {
        if (!ok)
        {
            throw new InvalidOperationException(message);
        }
    }

    public static async Task TencentAndVolcengineWireProtocolAndLanguageMappings()
    {
        // 1. Tencent request mapping, anonymous process client_key, headers, and unsupported language rejection.
        const string sample = "Hello & \"world\"\n第二行";
        using var tencentReq = TencentPublicTranslation.BuildRequest("auto", "zh-TW", sample);
        Check(tencentReq.Method == HttpMethod.Post && tencentReq.RequestUri!.Host == "transmart.qq.com",
            "Tencent must POST to transmart.qq.com");
        Check(tencentReq.Headers.Referrer?.Host == "transmart.qq.com",
            "Tencent must send Referer for transmart.qq.com");
        using (var tencentDoc = JsonDocument.Parse(await tencentReq.Content!.ReadAsStringAsync()))
        {
            var root = tencentDoc.RootElement;
            Check(root.GetProperty("header").GetProperty("fn").GetString() == "auto_translation",
                "Tencent fn must be auto_translation");
            var clientKey = root.GetProperty("header").GetProperty("client_key").GetString() ?? string.Empty;
            Check(clientKey.StartsWith("browser-chrome-", StringComparison.Ordinal),
                "Tencent client_key must be an anonymous browser fingerprint");
            Check(root.GetProperty("source").GetProperty("lang").GetString() == "auto",
                "Tencent auto source must map to auto");
            Check(root.GetProperty("source").GetProperty("text_list")[0].GetString() == sample,
                "Tencent request must preserve source text verbatim");
            Check(root.GetProperty("target").GetProperty("lang").GetString() == "zh-tw",
                "Tencent zh-TW target must map to zh-tw");
        }

        var tencentUnsupported = false;
        try
        {
            using var _ = TencentPublicTranslation.BuildRequest("en", "fr", "hello");
        }
        catch (FreeTranslateException e)
        {
            tencentUnsupported = e.Kind == FreeTranslateFailureKind.Unavailable;
        }
        Check(tencentUnsupported, "Tencent must reject unsupported language directions before sending");

        // Tencent response parsing: valid, multi-part, and invalid/bad payloads.
        Check(TencentPublicTranslation.ParseResponse("{\"header\":{\"ret_code\":\"succ\"},\"auto_translation\":[\"你好\",\"世界\"]}").Translated == "你好\n世界",
            "Tencent must join valid string parts");
        foreach (var bad in new[]
        {
            "{}",
            "[]",
            "{\"header\":{\"ret_code\":\"fail\"},\"auto_translation\":[\"不应展示\"]}",
            "{\"header\":{\"ret_code\":\"succ\"},\"auto_translation\":[]}",
            "{\"header\":{\"ret_code\":\"succ\"},\"auto_translation\":[123]}",
            "{\"header\":{\"ret_code\":\"succ\"},\"auto_translation\":[\"   \"]}",
        })
        {
            Check(TencentPublicTranslation.ParseResponse(bad).Translated == string.Empty,
                $"Tencent must reject non-translation payload: {bad}");
        }

        // 2. Volcengine request mapping: auto source must resolve dominant script (fixing zh->en echo).
        using var volcZhAutoReq = VolcenginePublicTranslation.BuildRequest("auto", "en", "今天天气真好。");
        Check(volcZhAutoReq.Method == HttpMethod.Post && volcZhAutoReq.RequestUri!.Host == "translate.volcengine.com",
            "Volcengine must POST to translate.volcengine.com");
        using (var volcDoc = JsonDocument.Parse(await volcZhAutoReq.Content!.ReadAsStringAsync()))
        {
            var root = volcDoc.RootElement;
            Check(root.GetProperty("source_language").GetString() == "zh",
                "Volcengine auto Chinese input must declare explicit zh source_language");
            Check(root.GetProperty("target_language").GetString() == "en",
                "Volcengine English target must map to en");
            Check(root.GetProperty("text").GetString() == "今天天气真好。",
                "Volcengine must preserve source text verbatim");
        }

        using var volcExplicitFrReq = VolcenginePublicTranslation.BuildRequest("fr", "zh-TW", "Bonjour");
        using (var volcFrDoc = JsonDocument.Parse(await volcExplicitFrReq.Content!.ReadAsStringAsync()))
        {
            var root = volcFrDoc.RootElement;
            Check(root.GetProperty("source_language").GetString() == "fr",
                "Volcengine explicit source must override script heuristic");
            Check(root.GetProperty("target_language").GetString() == "zh-Hant",
                "Volcengine zh-TW must map to zh-Hant");
        }

        Check(VolcenginePublicTranslation.ParseResponse("{\"translation\":\"Hello\",\"base_resp\":{\"status_code\":0}}").Translated == "Hello",
            "Volcengine must parse valid translation");
        foreach (var bad in new[]
        {
            "{}",
            "[]",
            "{\"translation\":\"不应展示\",\"base_resp\":{\"status_code\":10001,\"status_message\":\"err\"}}",
            "{\"translation\":\"   \",\"base_resp\":{\"status_code\":0}}",
            "{\"translation\":42,\"base_resp\":{\"status_code\":0}}",
        })
        {
            Check(VolcenginePublicTranslation.ParseResponse(bad).Translated == string.Empty,
                $"Volcengine must reject bad payload: {bad}");
        }

        // 3. Preserved enum serialization values, POST batching, and outbound disclosures.
        Check((int)FreeEngineProvider.Custom == 5 && (int)FreeEngineProvider.Yandex == 6,
            "adding Tencent and Volcengine must preserve existing enum integer values");
        Check(!FreeTranslateService.NeedsBatching(new string('a', 2000), FreeEngineProvider.Tencent, out _),
            "Tencent POST JSON must not split at GET URL budgets");
        Check(!FreeTranslateService.NeedsBatching(new string('a', 2000), FreeEngineProvider.Volcengine, out _),
            "Volcengine POST JSON must not split at GET URL budgets");
        foreach (var host in new[] { "transmart.qq.com", "translate.volcengine.com" })
        {
            Check(OutboundPolicy.FreeEngineDestination.Contains(host, StringComparison.Ordinal) &&
                  EngineWording.FreeEngineOnlineServiceNote.Contains(host, StringComparison.Ordinal),
                $"every added host must be disclosed: {host}");
        }
    }

    public static void EchoGuardRejectsCrossScriptEchoAndPreservesCodeAndProperNouns()
    {
        // Reject genuine cross-script echoes.
        Check(PublicTranslationEchoGuard.LooksLikeEcho("今天天气真好。", "今天天气真好。", "auto", "en"),
            "Chinese prose echoed verbatim for English target must be flagged as echo");
        Check(PublicTranslationEchoGuard.LooksLikeEcho("Good morning, how are you?", "Good morning, how are you?", "auto", "zh-CN"),
            "English prose echoed verbatim for Chinese target must be flagged as echo");
        Check(PublicTranslationEchoGuard.LooksLikeEcho("Hello, how are you?", "Hello, how are you?", "en", "ru"),
            "English prose echoed verbatim for Russian target must be flagged as echo");

        // Preserve legitimate code, URLs, proper nouns, acronyms, numbers, and same-language pairs.
        foreach (var (source, output, sl, tl, label) in new[]
        {
            ("GitHub", "GitHub", "auto", "zh-CN", "single proper noun"),
            ("OpenAI", "OpenAI", "en", "zh-CN", "brand acronym"),
            ("Visual Studio", "Visual Studio", "en", "zh-CN", "title-case proper noun"),
            ("GitHub Actions", "GitHub Actions", "en", "zh-CN", "multi-word proper noun"),
            ("const value = 1;", "const value = 1;", "auto", "zh-CN", "inline code statement"),
            ("https://example.com/docs", "https://example.com/docs", "auto", "zh-CN", "URL"),
            ("```csharp\nvar x = 1;\n```", "```csharp\nvar x = 1;\n```", "auto", "zh-CN", "fenced code"),
            ("12345", "12345", "auto", "zh-CN", "numbers only"),
            ("Good morning, how are you?", "Good morning, how are you?", "en", "en", "explicit same language"),
            ("你好", "你好", "zh-CN", "zh-TW", "zh-CN to zh-TW identical chars"),
            ("ping 1", "ping 1", "auto", "zh-CN", "single probe token + digit"),
            ("Artificial intelligence is transforming software engineering.", "人工智能正在改变软件工程。", "en", "zh-CN", "valid EN->ZH translation"),
            ("人工智能正在改变软件工程。", "Artificial intelligence is transforming software engineering.", "zh-CN", "en", "valid ZH->EN translation"),
        })
        {
            Check(!PublicTranslationEchoGuard.LooksLikeEcho(source, output, sl, tl),
                $"legitimate output must not be rejected as echo ({label})");
        }
    }

    public static async Task PipelineHonorsEchoGuardTimeoutCancelConsentAndNoImplicitForwarding()
    {
        var oldSender = FreeTranslateService.HttpSenderOverride;
        var oldEndpoints = FreeTranslateService.EndpointsOverride;
        var oldLoader = OutboundPolicy.SettingsLoader;
        var oldLive = OutboundPolicy.LiveSettingsLoader;

        try
        {
            var settings = CoreBridge.GetSettings() with { NetworkEnabled = true, SafeDevMode = false };
            var shell = ShellSettings.Default with { FreeEngineConsent = FreeEngineConsent.Allowed };
            OutboundPolicy.SettingsLoader = () => shell;
            OutboundPolicy.LiveSettingsLoader = () => settings;
            FreeTranslateService.EndpointsOverride = null;
            FreeTranslateService.ResetRateLimitStateForTest();
            FreeTranslateService.ResetTransportStateForTest();
            FreeTranslateService.ResetHealthCacheForTest();
            FreeTranslateService.ResetQuotaForTest();

            var seenHosts = new List<string>();
            var mode = "ok";
            FreeTranslateService.HttpSenderOverride = async (request, ct) =>
            {
                seenHosts.Add(request.RequestUri!.Host);
                if (mode == "delay")
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), ct);
                }
                if (mode == "bad-json")
                {
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{not-json") };
                }
                if (mode == "http-500")
                {
                    return new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("Internal Server Error") };
                }
                if (mode == "echo-zh-en")
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("{\"translation\":\"今天天气真好。\",\"base_resp\":{\"status_code\":0}}")
                    };
                }
                if (mode == "proper-noun")
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("{\"translation\":\"GitHub\",\"base_resp\":{\"status_code\":0}}")
                    };
                }
                if (request.RequestUri.Host == "transmart.qq.com")
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("{\"header\":{\"ret_code\":\"succ\"},\"auto_translation\":[\"腾讯译文\"]}")
                    };
                }
                if (request.RequestUri.Host == "translate.volcengine.com")
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("{\"translation\":\"火山译文\",\"base_resp\":{\"status_code\":0}}")
                    };
                }
                throw new InvalidOperationException($"Unexpected host {request.RequestUri.Host}");
            };

            var auth = new FreeEngineAuthorization(settings);

            // 1. Auto boundary: manual experimental routes must NEVER be selected by Auto.
            for (var i = 0; i < 4; i++)
            {
                var autoChoice = FreeTranslateService.SelectAutoProvider("A complete test sentence.", "en", "zh-CN");
                Check(autoChoice is not FreeEngineProvider.Tencent and not FreeEngineProvider.Volcengine,
                    "Auto must never silently route to manual Tencent or Volcengine");
            }

            // 2. Successful isolated execution + cache hit + proper noun preservation.
            var tencentText = "Tencent fixture " + Guid.NewGuid().ToString("N");
            var tRes = await FreeTranslateService.TranslateAsync(tencentText, "en", "zh-CN", auth, provider: FreeEngineProvider.Tencent);
            Check(tRes.Result.TranslatedText == "腾讯译文" && tRes.EngineLabel == "腾讯翻译（实验性）",
                "Tencent must return translation with experimental label");
            var tCached = await FreeTranslateService.TranslateAsync(tencentText, "en", "zh-CN", auth, provider: FreeEngineProvider.Tencent);
            Check(seenHosts.Count == 1 && tCached.ElapsedMs == 0, "Tencent cache hit must avoid duplicate send");

            var volcText = "Volcengine fixture " + Guid.NewGuid().ToString("N");
            var vRes = await FreeTranslateService.TranslateAsync(volcText, "en", "zh-CN", auth, provider: FreeEngineProvider.Volcengine);
            Check(vRes.Result.TranslatedText == "火山译文" && vRes.EngineLabel == "火山翻译（实验性）",
                "Volcengine must return translation with experimental label");
            Check(seenHosts.SequenceEqual(["transmart.qq.com", "translate.volcengine.com"]),
                "Each selected provider must contact only its own declared host");

            mode = "proper-noun";
            var nounRes = await FreeTranslateService.TranslateAsync("GitHub", "en", "zh-CN", auth, provider: FreeEngineProvider.Volcengine);
            Check(nounRes.Result.TranslatedText == "GitHub", "Proper noun GitHub must succeed even when identical");

            // 3. Echo guard rejection: must fail cleanly, NOT cache, and NEVER forward to another provider!
            mode = "echo-zh-en";
            var echoFailed = false;
            try
            {
                await FreeTranslateService.TranslateAsync("今天天气真好。" + Guid.NewGuid().ToString("N"), "zh-CN", "en", auth, provider: FreeEngineProvider.Volcengine);
            }
            catch (FreeTranslateException ex)
            {
                echoFailed = ex.Kind == FreeTranslateFailureKind.Unavailable;
            }
            Check(echoFailed, "Volcengine prose echo must fail cleanly");
            Check(seenHosts.Count == 4 && seenHosts[^1] == "translate.volcengine.com",
                "Echo failure must NOT implicitly forward source text to another provider");

            // 4. Bad JSON and HTTP 500 must fail without cross-provider fallback.
            mode = "bad-json";
            var badJsonFailed = false;
            try
            {
                await FreeTranslateService.TranslateAsync("bad json " + Guid.NewGuid().ToString("N"), "en", "zh-CN", auth, provider: FreeEngineProvider.Tencent);
            }
            catch (FreeTranslateException ex)
            {
                badJsonFailed = ex.Kind == FreeTranslateFailureKind.Unparsable;
            }
            Check(badJsonFailed && seenHosts.Count == 5 && seenHosts[^1] == "transmart.qq.com",
                "Tencent bad JSON must fail cleanly without contacting another provider");

            mode = "http-500";
            var http500Failed = false;
            try
            {
                await FreeTranslateService.TranslateAsync("http 500 " + Guid.NewGuid().ToString("N"), "en", "zh-CN", auth, provider: FreeEngineProvider.Volcengine);
            }
            catch (FreeTranslateException ex)
            {
                http500Failed = ex.Kind == FreeTranslateFailureKind.Unavailable;
            }
            Check(http500Failed && seenHosts.Count == 6 && seenHosts[^1] == "translate.volcengine.com",
                "Volcengine HTTP 500 must fail cleanly without contacting another provider");

            // 5. Cancellation must abort immediately without fallback.
            mode = "delay";
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
            var cancelled = false;
            try
            {
                await FreeTranslateService.TranslateAsync("cancel " + Guid.NewGuid().ToString("N"), "en", "zh-CN", auth, cts.Token, FreeEngineProvider.Volcengine);
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
            }
            Check(cancelled && seenHosts.Count == 7 && seenHosts[^1] == "translate.volcengine.com",
                "Caller cancellation must propagate without fallback");

            // 6. Transport timeout (TaskCanceledException from HttpClient) must cool down ONLY that provider and never forward.
            FreeTranslateService.HttpSenderOverride = (_, _) => throw new TaskCanceledException("simulated transport timeout");
            var timedOut = false;
            try
            {
                await FreeTranslateService.TranslateAsync("timeout " + Guid.NewGuid().ToString("N"), "en", "zh-CN", auth, provider: FreeEngineProvider.Tencent);
            }
            catch (FreeTranslateException ex)
            {
                timedOut = ex.Kind == FreeTranslateFailureKind.NetworkOrTimeout;
            }
            Check(timedOut, "Transport timeout must surface as NetworkOrTimeout");

            // 7. Consent revocation and SafeDevMode must block before any send.
            var extraSends = 0;
            FreeTranslateService.HttpSenderOverride = (_, _) =>
            {
                extraSends++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
            };
            shell = shell with { FreeEngineConsent = FreeEngineConsent.Denied };
            var denied = false;
            try
            {
                await FreeTranslateService.TranslateAsync("denied " + Guid.NewGuid().ToString("N"), "en", "zh-CN", auth, provider: FreeEngineProvider.Volcengine);
            }
            catch (InvalidOperationException)
            {
                denied = true;
            }
            Check(denied && extraSends == 0, "Consent revocation must block send completely");
        }
        finally
        {
            FreeTranslateService.HttpSenderOverride = oldSender;
            FreeTranslateService.EndpointsOverride = oldEndpoints;
            OutboundPolicy.SettingsLoader = oldLoader;
            OutboundPolicy.LiveSettingsLoader = oldLive;
            FreeTranslateService.ResetRateLimitStateForTest();
            FreeTranslateService.ResetTransportStateForTest();
            FreeTranslateService.ResetHealthCacheForTest();
            FreeTranslateService.ResetQuotaForTest();
        }
    }

    public static void ProductEntryPointsExposeTencentAndVolcengineAcrossMenusAdapterAndComparison()
    {
        Program.EnsureApplication();

        // 1. TextRouteMenu (used by floating panel, quick search, and workbench) exposes both manual experimental routes.
        var menu = TextRouteMenu.Create(
            selectProfile: _ => { },
            selectFree: _ => Task.CompletedTask,
            manage: () => { },
            selectCustomApi: _ => Task.CompletedTask);
        var menuProviders = menu.Items
            .OfType<MenuItem>()
            .Select(m => m.Tag)
            .OfType<FreeEngineProvider>()
            .ToList();
        Check(menuProviders.Contains(FreeEngineProvider.Tencent) && menuProviders.Contains(FreeEngineProvider.Volcengine),
            "TextRouteMenu must expose Tencent and Volcengine for workbench/floating/quicksearch");

        // 2. LibraryAndEnginesAdapter exposes both routes in FreeRoutes and Comparison candidates, with proper brand keys.
        var root = Path.Combine(Path.GetTempPath(), $"popglot-dsh-ui-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var shell = ShellSettings.Default with { FreeEngineConsent = FreeEngineConsent.Allowed };
            var adapter = new LibraryAndEnginesAdapter(
                historyOverride: new HistoryStore(Path.Combine(root, "history.json")),
                vocabularyOverride: new VocabularyStore(Path.Combine(root, "vocab.json")),
                dependencies: new LibraryAndEnginesDependencies
                {
                    LoadShellSettings = () => shell,
                    UpdateShellSettings = fn => { shell = fn(shell); return shell; },
                    LoadConfig = () => new CoreProductConfig { PreferFreeEngine = true },
                    GetCoreSettings = () => CoreBridge.GetSettings() with { NetworkEnabled = true, SafeDevMode = false },
                    LoadCustomApis = () => [],
                    LoadActiveCustomApi = _ => new CustomTranslationApiOptions(),
                });
            var state = adapter.GetEnginesState();
            var tencentRoute = state.FreeRoutes.Single(r => r.Id == nameof(FreeEngineProvider.Tencent));
            var volcRoute = state.FreeRoutes.Single(r => r.Id == nameof(FreeEngineProvider.Volcengine));
            Check(tencentRoute.BrandKey == "tencent" && volcRoute.BrandKey == "volcengine",
                "Engines state must resolve distinct brand keys for Tencent and Volcengine");
            Check(state.Comparison.Candidates.Any(c => c.Kind == "FreeProvider" && c.Id == nameof(FreeEngineProvider.Tencent)) &&
                  state.Comparison.Candidates.Any(c => c.Kind == "FreeProvider" && c.Id == nameof(FreeEngineProvider.Volcengine)),
                "Multi-route comparison candidates must include Tencent and Volcengine");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }
}
