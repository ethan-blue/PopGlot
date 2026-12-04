using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using PopGlot.Windows;
using PopGlot.Windows.Services;

namespace PopGlot.Windows.PureTests;

internal static partial class Program
{
    private static async Task DshTencentAndVolcengineWireProtocolAndMappingsAsync()
    {
        // 1. Tencent request mapping, anonymous process client_key, headers, and unsupported language rejection.
        const string sample = "Hello & \"world\"\n第二行";
        using var tencentReq = TencentPublicTranslation.BuildRequest("auto", "zh-TW", sample);
        Equal(HttpMethod.Post, tencentReq.Method, "Tencent must use POST");
        Equal("transmart.qq.com", tencentReq.RequestUri!.Host, "Tencent must target transmart.qq.com");
        Equal("transmart.qq.com", tencentReq.Headers.Referrer?.Host, "Tencent must set Referer");
        using (var tencentDoc = JsonDocument.Parse(await tencentReq.Content!.ReadAsStringAsync()))
        {
            var root = tencentDoc.RootElement;
            Equal("auto_translation", root.GetProperty("header").GetProperty("fn").GetString(),
                "Tencent fn must be auto_translation");
            var clientKey = root.GetProperty("header").GetProperty("client_key").GetString() ?? string.Empty;
            True(clientKey.StartsWith("browser-chrome-", StringComparison.Ordinal),
                "Tencent client_key must be an anonymous browser fingerprint");
            Equal("auto", root.GetProperty("source").GetProperty("lang").GetString(),
                "Tencent auto source must map to auto");
            Equal(sample, root.GetProperty("source").GetProperty("text_list")[0].GetString(),
                "Tencent request must preserve source text verbatim");
            Equal("zh-tw", root.GetProperty("target").GetProperty("lang").GetString(),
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
        True(tencentUnsupported, "Tencent must reject unsupported language directions before sending");

        Equal("你好\n世界",
            TencentPublicTranslation.ParseResponse("{\"header\":{\"ret_code\":\"succ\"},\"auto_translation\":[\"你好\",\"世界\"]}").Translated,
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
            Equal(string.Empty, TencentPublicTranslation.ParseResponse(bad).Translated,
                $"Tencent must reject non-translation payload: {bad}");
        }

        // 2. Volcengine request mapping: auto source resolves dominant script (fixing zh->en echo).
        using var volcZhAutoReq = VolcenginePublicTranslation.BuildRequest("auto", "en", "今天天气真好。");
        Equal(HttpMethod.Post, volcZhAutoReq.Method, "Volcengine must use POST");
        Equal("translate.volcengine.com", volcZhAutoReq.RequestUri!.Host, "Volcengine must target translate.volcengine.com");
        using (var volcDoc = JsonDocument.Parse(await volcZhAutoReq.Content!.ReadAsStringAsync()))
        {
            var root = volcDoc.RootElement;
            Equal("zh", root.GetProperty("source_language").GetString(),
                "Volcengine auto Chinese input must declare explicit zh source_language");
            Equal("en", root.GetProperty("target_language").GetString(),
                "Volcengine English target must map to en");
            Equal("今天天气真好。", root.GetProperty("text").GetString(),
                "Volcengine must preserve source text verbatim");
        }

        using var volcExplicitFrReq = VolcenginePublicTranslation.BuildRequest("fr", "zh-TW", "Bonjour");
        using (var volcFrDoc = JsonDocument.Parse(await volcExplicitFrReq.Content!.ReadAsStringAsync()))
        {
            var root = volcFrDoc.RootElement;
            Equal("fr", root.GetProperty("source_language").GetString(),
                "Volcengine explicit source must override script heuristic");
            Equal("zh-Hant", root.GetProperty("target_language").GetString(),
                "Volcengine zh-TW must map to zh-Hant");
        }

        Equal("Hello",
            VolcenginePublicTranslation.ParseResponse("{\"translation\":\"Hello\",\"base_resp\":{\"status_code\":0}}").Translated,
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
            Equal(string.Empty, VolcenginePublicTranslation.ParseResponse(bad).Translated,
                $"Volcengine must reject bad payload: {bad}");
        }

        // 3. Preserved enum serialization values, POST batching, and outbound disclosures.
        Equal(5, (int)FreeEngineProvider.Custom, "Custom enum value must remain 5");
        Equal(6, (int)FreeEngineProvider.Yandex, "Yandex enum value must remain 6");
        True(!FreeTranslateService.NeedsBatching(new string('a', 2000), FreeEngineProvider.Tencent, out _),
            "Tencent POST JSON must not split at GET URL budgets");
        True(!FreeTranslateService.NeedsBatching(new string('a', 2000), FreeEngineProvider.Volcengine, out _),
            "Volcengine POST JSON must not split at GET URL budgets");
        foreach (var host in new[] { "transmart.qq.com", "translate.volcengine.com" })
        {
            True(OutboundPolicy.FreeEngineDestination.Contains(host, StringComparison.Ordinal) &&
                 EngineWording.FreeEngineOnlineServiceNote.Contains(host, StringComparison.Ordinal),
                $"every added host must be disclosed: {host}");
        }
    }

    private static void DshEchoGuardRejectsProseEchoAndPreservesCodeAndProperNouns()
    {
        True(PublicTranslationEchoGuard.LooksLikeEcho("今天天气真好。", "今天天气真好。", "auto", "en"),
            "Chinese prose echoed verbatim for English target must be flagged as echo");
        True(PublicTranslationEchoGuard.LooksLikeEcho("Good morning, how are you?", "Good morning, how are you?", "auto", "zh-CN"),
            "English prose echoed verbatim for Chinese target must be flagged as echo");
        True(PublicTranslationEchoGuard.LooksLikeEcho("Hello, how are you?", "Hello, how are you?", "en", "ru"),
            "English prose echoed verbatim for Russian target must be flagged as echo");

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
            True(!PublicTranslationEchoGuard.LooksLikeEcho(source, output, sl, tl),
                $"legitimate output must not be rejected as echo ({label})");
        }
    }

    private static async Task DshPipelineHonorsEchoTimeoutCancelConsentAndNoImplicitForwardingAsync(string root)
    {
        var oldSender = FreeTranslateService.HttpSenderOverride;
        var oldEndpoints = FreeTranslateService.EndpointsOverride;
        var oldLoader = OutboundPolicy.SettingsLoader;
        var oldLive = OutboundPolicy.LiveSettingsLoader;

        try
        {
            var settings = DemoSettings() with { NetworkEnabled = true, SafeDevMode = false };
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
                True(autoChoice is not FreeEngineProvider.Tencent and not FreeEngineProvider.Volcengine,
                    "Auto must never silently route to manual Tencent or Volcengine");
            }

            // 2. Successful isolated execution + cache hit + proper noun preservation.
            var tencentText = "Tencent fixture " + Guid.NewGuid().ToString("N");
            var tRes = await FreeTranslateService.TranslateAsync(tencentText, "en", "zh-CN", auth, provider: FreeEngineProvider.Tencent);
            Equal("腾讯译文", tRes.Result.TranslatedText, "Tencent must return translated text");
            Equal("腾讯翻译（实验性）", tRes.EngineLabel, "Tencent must report experimental engine label");
            var tCached = await FreeTranslateService.TranslateAsync(tencentText, "en", "zh-CN", auth, provider: FreeEngineProvider.Tencent);
            Equal(1, seenHosts.Count, "Tencent cache hit must avoid duplicate send");
            Equal(0UL, tCached.ElapsedMs, "Tencent cache hit must report zero latency");

            var volcText = "Volcengine fixture " + Guid.NewGuid().ToString("N");
            var vRes = await FreeTranslateService.TranslateAsync(volcText, "en", "zh-CN", auth, provider: FreeEngineProvider.Volcengine);
            Equal("火山译文", vRes.Result.TranslatedText, "Volcengine must return translated text");
            Equal("火山翻译（实验性）", vRes.EngineLabel, "Volcengine must report experimental engine label");
            True(seenHosts.SequenceEqual(["transmart.qq.com", "translate.volcengine.com"]),
                "Each selected provider must contact only its own declared host");

            mode = "proper-noun";
            var nounRes = await FreeTranslateService.TranslateAsync("GitHub", "en", "zh-CN", auth, provider: FreeEngineProvider.Volcengine);
            Equal("GitHub", nounRes.Result.TranslatedText, "Proper noun GitHub must succeed even when identical");

            // 3. Echo guard rejection: fails cleanly without forwarding to another provider.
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
            True(echoFailed && seenHosts.Count == 4 && seenHosts[^1] == "translate.volcengine.com",
                "Echo failure must fail cleanly without forwarding to another provider");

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
            True(badJsonFailed && seenHosts.Count == 5 && seenHosts[^1] == "transmart.qq.com",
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
            True(http500Failed && seenHosts.Count == 6 && seenHosts[^1] == "translate.volcengine.com",
                "Volcengine HTTP 500 must fail cleanly without contacting another provider");

            // 5. Caller cancellation must propagate without fallback.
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
            True(cancelled && seenHosts.Count == 7 && seenHosts[^1] == "translate.volcengine.com",
                "Caller cancellation must propagate without fallback");

            // 6. Transport timeout must surface as NetworkOrTimeout without forwarding.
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
            True(timedOut && seenHosts.Count == 7, "Transport timeout must surface as NetworkOrTimeout");

            // 7. Consent revocation and offline policy must block before any send.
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
            True(denied && extraSends == 0, "Consent revocation must block send completely");

            // 8. Adapter & comparison integration in isolated root.
            var dir = Path.Combine(root, $"dsh-adapter-{Guid.NewGuid():N}");
            Directory.CreateDirectory(dir);
            var adapterShell = ShellSettings.Default with { FreeEngineConsent = FreeEngineConsent.Allowed };
            var adapter = new LibraryAndEnginesAdapter(
                historyOverride: new HistoryStore(Path.Combine(dir, "history.json")),
                vocabularyOverride: new VocabularyStore(Path.Combine(dir, "vocab.json")),
                dependencies: new LibraryAndEnginesDependencies
                {
                    LoadShellSettings = () => adapterShell,
                    UpdateShellSettings = fn => { adapterShell = fn(adapterShell); return adapterShell; },
                    LoadConfig = () => new CoreProductConfig { PreferFreeEngine = true },
                    GetCoreSettings = () => settings,
                    LoadCustomApis = () => [],
                    LoadActiveCustomApi = _ => new CustomTranslationApiOptions(),
                });
            var enginesState = adapter.GetEnginesState();
            True(enginesState.FreeRoutes.Any(r => r.Id == "Tencent" && r.BrandKey == "tencent"),
                "Adapter FreeRoutes must expose Tencent");
            True(enginesState.FreeRoutes.Any(r => r.Id == "Volcengine" && r.BrandKey == "volcengine"),
                "Adapter FreeRoutes must expose Volcengine");
            True(enginesState.Comparison.Candidates.Any(c => c.Kind == "FreeProvider" && c.Id == "Tencent") &&
                 enginesState.Comparison.Candidates.Any(c => c.Kind == "FreeProvider" && c.Id == "Volcengine"),
                "Adapter comparison candidates must expose Tencent and Volcengine");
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
}
