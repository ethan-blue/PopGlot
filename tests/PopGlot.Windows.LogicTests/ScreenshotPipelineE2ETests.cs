using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using PopGlot.Windows;
using PopGlot.Windows.Services;
using Drawing = System.Drawing;

namespace PopGlot.Windows.LogicTests;

/// <summary>
/// Real end-to-end coverage for the screenshot pipeline: a rendered PNG → the
/// real Windows OCR engine → the real <see cref="TranslationCoordinator"/>
/// with the default executor → the real CoreBridge → the Rust core → a
/// loopback mock provider. Nothing between OCR and HTTP is faked, so a
/// regression in routing, credential resolution, request shape or SSE
/// handling surfaces here exactly as a user would hit it.
/// </summary>
internal static class ScreenshotPipelineE2ETests
{
    internal sealed record CapturedRequest(string Method, string Path, JsonElement Body);

    /// <summary>
    /// One loopback mock that answers every OpenAI-compatible chat stream
    /// with a fixed translation and records each request it received.
    /// </summary>
    private sealed class MockOpenAiServer : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly List<CapturedRequest> _requests = new();
        private readonly object _gate = new();
        private readonly string _translation;
        private readonly int _expectedRequests;
        private readonly Task _acceptLoop;
        private int _received;

        public int Port { get; }

        public MockOpenAiServer(string translation, int expectedRequests = 1)
        {
            _translation = translation;
            _expectedRequests = expectedRequests;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _acceptLoop = Task.Run(() => AcceptLoopAsync(_translation));
        }

        public IReadOnlyList<CapturedRequest> Requests
        {
            get { lock (_gate) return _requests.ToList(); }
        }

        /// <summary>Waits until the expected number of requests has been served.</summary>
        public async Task WaitForRequestsAsync()
        {
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
            while (Volatile.Read(ref _received) < _expectedRequests && DateTime.UtcNow < deadline)
            {
                await Task.Delay(25);
            }
            True(Volatile.Read(ref _received) >= _expectedRequests,
                $"the mock provider must receive {_expectedRequests} request(s), got {Volatile.Read(ref _received)}");
        }

        private async Task AcceptLoopAsync(string translation)
        {
            try
            {
                while (true)
                {
                    using var client = await _listener.AcceptTcpClientAsync();
                    using var network = client.GetStream();
                    var request = await ReadRequestAsync(network);
                    lock (_gate) _requests.Add(request);
                    Interlocked.Increment(ref _received);
                    await WriteChatStreamAsync(network, translation);
                }
            }
            catch (ObjectDisposedException) { }
            catch (SocketException) { }
        }

        public async ValueTask DisposeAsync()
        {
            _listener.Stop();
            try { await _acceptLoop.WaitAsync(TimeSpan.FromSeconds(3)); }
            catch (Exception) { }
        }
    }

    /// <summary>Answers every request with HTTP 500 and counts them (the core retries 5xx once before any visible delta).</summary>
    private sealed class AlwaysFailServer : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly Task _loop;
        private int _failed;
        public int Port { get; }
        public int Failed => Volatile.Read(ref _failed);

        public AlwaysFailServer()
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _loop = Task.Run(LoopAsync);
        }

        private async Task LoopAsync()
        {
            try
            {
                while (true)
                {
                    using var client = await _listener.AcceptTcpClientAsync();
                    using var network = client.GetStream();
                    _ = await ReadRequestAsync(network);
                    Interlocked.Increment(ref _failed);
                    var body = "{\"error\":{\"message\":\"vision upstream exploded\",\"type\":\"server_error\"}}"u8.ToArray();
                    await network.WriteAsync(Encoding.ASCII.GetBytes(
                        $"HTTP/1.1 500 Internal Server Error\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"));
                    await network.WriteAsync(body);
                }
            }
            catch (ObjectDisposedException) { }
            catch (SocketException) { }
        }

        public async ValueTask DisposeAsync()
        {
            _listener.Stop();
            try { await _loop.WaitAsync(TimeSpan.FromSeconds(3)); } catch (Exception) { }
        }
    }

    internal static async Task WriteChatStreamAsync(NetworkStream network, string translation)
    {
        await network.WriteAsync(Encoding.ASCII.GetBytes(
            "HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nTransfer-Encoding: chunked\r\nConnection: close\r\n\r\n"));
        var delta = JsonSerializer.Serialize(new { choices = new[] { new { delta = new { content = translation } } } });
        var terminal = JsonSerializer.Serialize(new { choices = new[] { new { delta = new { }, finish_reason = "stop" } } });
        try
        {
            await WriteChunkAsync(network, Encoding.UTF8.GetBytes($"data: {delta}\n\n"));
            await WriteChunkAsync(network, Encoding.UTF8.GetBytes($"data: {terminal}\n\n"));
            await WriteChunkAsync(network, "data: [DONE]\n\n"u8.ToArray());
            await network.WriteAsync("0\r\n\r\n"u8.ToArray());
        }
        catch (IOException) { }
        catch (SocketException) { }
    }

    internal static async Task<CapturedRequest> ReadRequestAsync(NetworkStream network)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        var bodyStart = -1;
        var contentLength = 0;
        var requestLine = string.Empty;
        while (buffer.Length < 16L * 1024 * 1024)
        {
            var count = await network.ReadAsync(chunk);
            if (count == 0) throw new IOException("native request ended before its body");
            buffer.Write(chunk, 0, count);
            if (bodyStart < 0)
            {
                var headerEnd = buffer.GetBuffer().AsSpan(0, (int)buffer.Length).IndexOf("\r\n\r\n"u8);
                if (headerEnd >= 0)
                {
                    bodyStart = headerEnd + 4;
                    var headers = Encoding.ASCII.GetString(buffer.GetBuffer(), 0, headerEnd);
                    requestLine = headers.Split("\r\n")[0];
                    var lengthLine = headers.Split("\r\n")
                        .FirstOrDefault(line => line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase));
                    contentLength = lengthLine is null ? 0 : int.Parse(lengthLine[(lengthLine.IndexOf(':') + 1)..].Trim());
                }
            }
            if (bodyStart >= 0 && buffer.Length >= bodyStart + contentLength)
            {
                var body = contentLength == 0
                    ? JsonSerializer.SerializeToElement(new { })
                    : JsonDocument.Parse(buffer.GetBuffer().AsMemory(bodyStart, contentLength)).RootElement.Clone();
                var parts = requestLine.Split(' ');
                return new CapturedRequest(parts.ElementAtOrDefault(0) ?? string.Empty, parts.ElementAtOrDefault(1) ?? string.Empty, body);
            }
        }
        throw new IOException("native request exceeded fixture bound");
    }

    private static async Task WriteChunkAsync(NetworkStream network, byte[] chunk)
    {
        await network.WriteAsync(Encoding.ASCII.GetBytes($"{chunk.Length:X}\r\n"));
        await network.WriteAsync(chunk);
        await network.WriteAsync("\r\n"u8.ToArray());
        await network.FlushAsync();
    }

    /// <summary>Renders clear, large English text into a PNG (what the capture path produces).</summary>
    private static byte[] RenderTextPng(string text)
    {
        using var bitmap = new Drawing.Bitmap(720, 120);
        bitmap.SetResolution(96, 96);
        using (var graphics = Drawing.Graphics.FromImage(bitmap))
        {
            graphics.Clear(Drawing.Color.White);
            graphics.TextRenderingHint = Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            using var font = new Drawing.Font("Segoe UI", 30f, Drawing.FontStyle.Regular, Drawing.GraphicsUnit.Pixel);
            graphics.DrawString(text, font, Drawing.Brushes.Black, new Drawing.PointF(12, 36));
        }
        using var stream = new MemoryStream();
        bitmap.Save(stream, Drawing.Imaging.ImageFormat.Png);
        return stream.ToArray();
    }

    private static ProviderProfile LocalOpenAiProfile(int port, bool vision = false, string id = "e2e-openai") => new()
    {
        Id = id,
        Name = "E2E OpenAI",
        ProviderType = ProviderType.OpenAiCompatible,
        ApiBaseUrl = $"http://127.0.0.1:{port}/v1",
        TextEndpoint = "/chat/completions",
        VisionEndpoint = "/chat/completions",
        TextModel = "e2e-text-model",
        VisionModel = vision ? "e2e-vision-model" : string.Empty,
        SupportsText = true,
        SupportsVision = vision,
        IsLocal = true,
        CredentialTarget = $"PopGlot/provider/{id}",
    };

    /// <summary>The user's real shape: a Gemini-type profile behind a relay Base URL that already carries /v1beta.</summary>
    private static ProviderProfile RelayGeminiProfile(int port) => new()
    {
        Id = "e2e-gemini-relay",
        Name = "E2E Gemini relay",
        ProviderType = ProviderType.GeminiGenerateContent,
        ApiBaseUrl = $"http://127.0.0.1:{port}/v1beta",
        TextEndpoint = "/v1beta/models/{model}:generateContent",
        VisionEndpoint = "/v1beta/models/{model}:generateContent",
        TextModel = "gemini-relay-model",
        VisionModel = string.Empty,
        SupportsText = true,
        SupportsVision = false,
        IsLocal = true,
        CredentialTarget = "PopGlot/provider/e2e-gemini-relay",
    };

    private static void InstallProfiles(string? visionProfileId, bool preferFree, params ProviderProfile[] profiles)
    {
        ProfileManager.ResetForTests();
        var config = new CoreProductConfig
        {
            ActiveProfileId = profiles[0].Id,
            VisionProfileId = visionProfileId,
            PreferFreeEngine = preferFree,
            Profiles = profiles.ToList(),
        };
        ProfileManager.Save(config);
        ProfileManager.ApplyActiveToCore(config);
    }

    private static async Task SetModeAsync(TranslationMode mode, bool allowUpload = true)
    {
        await CoreBridge.UpdateSettingsAsync(settings => settings with
        {
            Mode = mode,
            NetworkEnabled = true,
            SafeDevMode = false,
            AllowImageUploadInAuto = allowUpload,
            SourceLanguage = LanguageCatalog.Auto,
            TargetLanguage = "zh-CN",
        });
    }

    private static void True(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    private static void Equal<T>(T expected, T actual, string message = "") { if (!Equals(expected, actual)) throw new InvalidOperationException($"{message} expected={expected} actual={actual}"); }

    internal static string Describe(TranslationSession session) =>
        $"stage={session.Stage} pipeline='{session.PipelineLabel}' kind={session.PipelineKind} executor={session.TextExecutor} " +
        $"src='{Trim(session.SourceText)}' out='{Trim(session.TranslatedText)}' err={session.Error?.Kind}:'{session.Error?.Message}' " +
        $"suggest='{session.Error?.ActionableSuggestion}' reason='{session.RoutingReason}'";

    private static string Trim(string? value) =>
        value is null ? string.Empty : value.Length > 70 ? value[..70] + "…" : value;

    private static string Body(CapturedRequest request) => request.Body.GetRawText();


    /// <summary>
    /// Each scenario installs its own profiles and core settings; the fixture
    /// is restored afterwards so later suites never observe a stale engine.
    /// </summary>
    private static async Task RunIsolated(Func<Task> scenario)
    {
        try
        {
            await scenario();
        }
        finally
        {
            TestIsolation.RestoreFixtureState();
        }
    }

    public static async Task AutoModeLocalOcrThenUserProfileTranslatesAsync() => await RunIsolated(AutoModeLocalOcrThenUserProfileTranslatesAsyncCore);

    public static async Task RelayGeminiProfileReachesProviderWithoutDoublePrefixAsync() => await RunIsolated(RelayGeminiProfileReachesProviderWithoutDoublePrefixAsyncCore);

    public static async Task ForcedLocalOcrNeverUploadsEvenWithVisionModelAsync() => await RunIsolated(ForcedLocalOcrNeverUploadsEvenWithVisionModelAsyncCore);

    public static async Task FreeEnginePreferredWithVisionDirectModeRouteAsync() => await RunIsolated(FreeEnginePreferredWithVisionDirectModeRouteAsyncCore);

    public static async Task VisionDirectWithoutAnyVisionServiceNamesTheModeAndTheGapAsync() => await RunIsolated(VisionDirectWithoutAnyVisionServiceNamesTheModeAndTheGapAsyncCore);

    public static async Task FreeEnginePreferredAutoModeUsesOcrThenFreeEngineAsync() => await RunIsolated(FreeEnginePreferredAutoModeUsesOcrThenFreeEngineAsyncCore);

    public static async Task AutoWithoutOcrUsesVisionProfileAndSendsImageAsync() => await RunIsolated(AutoWithoutOcrUsesVisionProfileAndSendsImageAsyncCore);

    public static async Task VisionFailureWithoutOcrFailsHonestlyWithoutFreeFallbackAsync() => await RunIsolated(VisionFailureWithoutOcrFailsHonestlyWithoutFreeFallbackAsyncCore);

    public static async Task ForcedVisionDirectSendsImageEvenWhenOcrExistsAsync() => await RunIsolated(ForcedVisionDirectSendsImageEvenWhenOcrExistsAsyncCore);

    // ------------------------------------------------------------------
    // A. Auto + a text-capable local OpenAI profile → real OCR → text stream.
    // ------------------------------------------------------------------
    private static async Task AutoModeLocalOcrThenUserProfileTranslatesAsyncCore()
    {
        await using var server = new MockOpenAiServer("本地 OCR 之后经用户 API 的译文");
        InstallProfiles(null, preferFree: false, LocalOpenAiProfile(server.Port));
        await SetModeAsync(TranslationMode.Auto);

        var png = RenderTextPng("PopGlot screenshot pipeline test");
        var ocrText = await WindowsOcrService.RecognizeTextAsync(png, LanguageCatalog.Auto);
        True(!string.IsNullOrWhiteSpace(ocrText), "the fixture PNG must be readable by the installed Windows OCR engine");
        Console.WriteLine($"      OCR: '{ocrText.ReplaceLineEndings(" ")}'");

        var coordinator = new TranslationCoordinator(history: null, vocabulary: null);
        var session = await coordinator.TranslateScreenshotAsync(png, LanguageCatalog.Auto, "zh-CN")
            .WaitAsync(TimeSpan.FromSeconds(30));

        Console.WriteLine("      " + Describe(session));
        Equal(TranslationSessionStage.Completed, session.Stage, Describe(session));
        Equal("本地 OCR · E2E OpenAI", session.PipelineLabel);
        Equal(TranslationPipelineKind.OcrUserText, session.PipelineKind);
        Equal(TranslationTextExecutor.LocalModel, session.TextExecutor, "a loopback profile is a local model by contract");
        Equal("本地 OCR 之后经用户 API 的译文", session.TranslatedText);
        True(session.SourceText.Contains("screenshot pipeline", StringComparison.OrdinalIgnoreCase), "the recognized text is the session source");

        await server.WaitForRequestsAsync();
        var request = server.Requests.Single();
        True(request.Path.EndsWith("/v1/chat/completions", StringComparison.Ordinal), $"request path: {request.Path}");
        Equal("e2e-text-model", request.Body.GetProperty("model").GetString());
        True(request.Body.GetProperty("stream").GetBoolean(), "text stage must stream");
        var messages = request.Body.GetProperty("messages");
        var userContent = messages.EnumerateArray().Last().GetProperty("content").GetString() ?? string.Empty;
        True(userContent.Contains("screenshot pipeline", StringComparison.OrdinalIgnoreCase),
            $"the OCR text must reach the provider inside the user message, got: {userContent[..Math.Min(userContent.Length, 200)]}");
        True(!request.Body.TryGetProperty("image_url", out _), "no image may be sent on the local OCR pipeline");

        // Swapped language direction (zh-CN -> en) on an English screenshot must self-heal
        // via ResolveSelectionDirection to auto -> zh-CN instead of stalling as en -> en.
        await using var swappedServer = new MockOpenAiServer("冲突自愈后的中文译文");
        InstallProfiles(null, preferFree: false, LocalOpenAiProfile(swappedServer.Port));
        var swappedSession = await coordinator.TranslateScreenshotAsync(png, "zh-CN", "en")
            .WaitAsync(TimeSpan.FromSeconds(30));
        Equal(TranslationSessionStage.Completed, swappedSession.Stage, Describe(swappedSession));
        Equal(LanguageCatalog.Auto, swappedSession.SourceLanguage,
            "swapped zh-CN->en on English screenshot must auto-heal source language to auto");
        Equal("zh-CN", swappedSession.TargetLanguage,
            "swapped zh-CN->en on English screenshot must auto-heal target language to zh-CN");
        Equal("本地 OCR · E2E OpenAI", swappedSession.PipelineLabel);
        Equal("冲突自愈后的中文译文", swappedSession.TranslatedText);
        await swappedServer.WaitForRequestsAsync();
    }

    // ------------------------------------------------------------------
    // B. The user's real profile shape: Gemini-type provider behind a relay
    //    Base URL that already carries the /v1beta prefix. The request must
    //    carry /v1beta exactly once and the mock must be reached.
    // ------------------------------------------------------------------
    private static async Task RelayGeminiProfileReachesProviderWithoutDoublePrefixAsyncCore()
    {
        await using var server = new MockOpenAiServer("ignored", expectedRequests: 1);
        InstallProfiles(null, preferFree: false, RelayGeminiProfile(server.Port));
        await SetModeAsync(TranslationMode.Auto);

        var png = RenderTextPng("Relay base URL join test");
        var coordinator = new TranslationCoordinator(history: null, vocabulary: null);
        var session = await coordinator.TranslateScreenshotAsync(png, LanguageCatalog.Auto, "zh-CN")
            .WaitAsync(TimeSpan.FromSeconds(30));

        Console.WriteLine("      " + Describe(session));
        await server.WaitForRequestsAsync();
        var path = server.Requests.Single().Path;
        True(path.StartsWith("/v1beta/models/gemini-relay-model:", StringComparison.Ordinal),
            $"the relay path must carry /v1beta exactly once, got: {path}");
        True(!path.Contains("/v1beta/v1beta", StringComparison.Ordinal), $"double prefix: {path}");
        // The mock speaks chat-completions, not Gemini, so the body parse fails
        // AFTER the request reached the relay: the session is Failed but the
        // wire shape is what this test pins down.
        Equal(TranslationSessionStage.Failed, session.Stage, Describe(session));
    }

    // ------------------------------------------------------------------
    // C. Forced LocalOcr: the profile translates the recognized text and the
    //    image is never uploaded, whatever the vision capability.
    // ------------------------------------------------------------------
    private static async Task ForcedLocalOcrNeverUploadsEvenWithVisionModelAsyncCore()
    {
        await using var server = new MockOpenAiServer("强制本地 OCR 译文");
        InstallProfiles(null, preferFree: false, LocalOpenAiProfile(server.Port, vision: true));
        await SetModeAsync(TranslationMode.LocalOcr, allowUpload: false);

        var png = RenderTextPng("Forced local OCR never uploads");
        var coordinator = new TranslationCoordinator(history: null, vocabulary: null);
        var session = await coordinator.TranslateScreenshotAsync(png, LanguageCatalog.Auto, "zh-CN")
            .WaitAsync(TimeSpan.FromSeconds(30));

        Console.WriteLine("      " + Describe(session));
        Equal(TranslationSessionStage.Completed, session.Stage, Describe(session));
        Equal("强制本地 OCR 译文", session.TranslatedText);
        Equal(false, session.ImageSentToProvider);
        Equal(false, session.ImageLeftDevice);

        await server.WaitForRequestsAsync();
        var request = server.Requests.Single();
        Equal("e2e-text-model", request.Body.GetProperty("model").GetString());
        var serialized = Body(request);
        True(!serialized.Contains("image_url", StringComparison.Ordinal) && !serialized.Contains("\"image\"", StringComparison.Ordinal),
            "forced LocalOcr must send text only");
    }

    // ------------------------------------------------------------------
    // D. The user's configuration: PreferFreeEngine=true AND Mode=VisionDirect,
    //    with one vision-capable profile. Switching TEXT to the free engine
    //    must not kill the vision leg: it still follows the configured default
    //    engine, so the screenshot goes to the vision model.
    // ------------------------------------------------------------------
    private static async Task FreeEnginePreferredWithVisionDirectModeRouteAsyncCore()
    {
        await using var server = new MockOpenAiServer("免费引擎文字 + 视觉线路仍在的译文");
        var profile = LocalOpenAiProfile(server.Port, vision: true);
        InstallProfiles(null, preferFree: true, profile);
        await SetModeAsync(TranslationMode.VisionDirect, allowUpload: true);

        var route = ProfileManager.ResolveRoute(CoreBridge.GetSettings(), WindowsOcrService.IsSupported);
        Console.WriteLine($"      route: pipeline={route.ScreenshotPipeline} reason='{route.ExplanationZh}' text={(route.Text is null ? "null" : route.Text.Profile.Name)} vision={(route.Vision is null ? "null" : route.Vision.Profile.Name)}");
        Equal(ScreenshotPipeline.VisionDirect, route.ScreenshotPipeline, $"pipeline={route.ScreenshotPipeline} reason={route.ExplanationZh}");
        True(route.Text is null, "the free engine keeps the HTTP text route empty");
        True(route.Vision?.Profile.Id == profile.Id, "the vision leg still follows the configured default engine");

        var png = RenderTextPng("Free engine preferred but vision mode");
        var coordinator = new TranslationCoordinator(history: null, vocabulary: null);
        var session = await coordinator.TranslateScreenshotAsync(png, LanguageCatalog.Auto, "zh-CN")
            .WaitAsync(TimeSpan.FromSeconds(30));
        Console.WriteLine("      " + Describe(session));
        Equal(TranslationSessionStage.Completed, session.Stage, Describe(session));
        Equal("免费引擎文字 + 视觉线路仍在的译文", session.TranslatedText);
        Equal(true, session.ImageSentToProvider);

        await server.WaitForRequestsAsync();
        Equal("e2e-vision-model", server.Requests.Single().Body.GetProperty("model").GetString());
    }

    // D2. Same free-engine preference, but NO vision-capable engine at all and
    //     Mode=VisionDirect: the failure must name the mode and the missing
    //     piece instead of a generic "no route".
    private static async Task VisionDirectWithoutAnyVisionServiceNamesTheModeAndTheGapAsyncCore()
    {
        await using var server = new MockOpenAiServer("never", expectedRequests: 0);
        InstallProfiles(null, preferFree: true, LocalOpenAiProfile(server.Port, vision: false));
        await SetModeAsync(TranslationMode.VisionDirect, allowUpload: true);

        var png = RenderTextPng("No vision service at all");
        var coordinator = new TranslationCoordinator(history: null, vocabulary: null);
        var session = await coordinator.TranslateScreenshotAsync(png, LanguageCatalog.Auto, "zh-CN")
            .WaitAsync(TimeSpan.FromSeconds(30));
        Console.WriteLine("      " + Describe(session));
        Equal(TranslationSessionStage.Failed, session.Stage, Describe(session));
        Equal(TranslationErrorKind.OcrFailed, session.Error?.Kind);
        True(session.Error?.Message.Contains("视觉模型直接翻译图片", StringComparison.Ordinal) == true,
            $"the message must name the forced mode: {session.Error?.Message}");
        True(session.Error?.Message.Contains("未配置可用的图片服务", StringComparison.Ordinal) == true,
            $"the Rust route explanation must be preserved: {session.Error?.Message}");
        True(session.Error?.ActionableSuggestion?.Contains("自动选择", StringComparison.Ordinal) == true,
            $"the suggestion must offer the realistic way out: {session.Error?.ActionableSuggestion}");
        Equal(0, server.Requests.Count, "nothing may be sent when the route is unavailable");
    }

    // D3. PreferFreeEngine=true + vision-capable engine + Mode=Auto (OCR
    //     available): local OCR, then the free engine — the Gemini engine is
    //     NOT used for text, and nothing is uploaded.
    private static async Task FreeEnginePreferredAutoModeUsesOcrThenFreeEngineAsyncCore()
    {
        var oldSender = FreeTranslateService.HttpSenderOverride;
        var oldLoader = OutboundPolicy.SettingsLoader;
        var oldLive = OutboundPolicy.LiveSettingsLoader;
        var freeSends = 0;
        string? freeSource = null;
        try
        {
            await using var server = new MockOpenAiServer("never", expectedRequests: 0);
            InstallProfiles(null, preferFree: true, LocalOpenAiProfile(server.Port, vision: true));
            await SetModeAsync(TranslationMode.Auto, allowUpload: true);
            var settings = CoreBridge.GetSettings();
            OutboundPolicy.SettingsLoader = () => ShellSettings.Default with { FreeEngineConsent = FreeEngineConsent.Allowed };
            OutboundPolicy.LiveSettingsLoader = () => settings;
            FreeTranslateService.ResetTransportStateForTest();
            FreeTranslateService.ResetRateLimitStateForTest();
            FreeTranslateService.HttpSenderOverride = async (request, ct) =>
            {
                Interlocked.Increment(ref freeSends);
                var query = request.RequestUri?.Query ?? string.Empty;
                freeSource = System.Web.HttpUtility.ParseQueryString(query)["q"];
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[[[\"免费引擎译文\"]]]") };
            };

            var route = ProfileManager.ResolveRoute(settings, WindowsOcrService.IsSupported);
            Equal(ScreenshotPipeline.LocalOcr, route.ScreenshotPipeline, $"pipeline={route.ScreenshotPipeline} reason={route.ExplanationZh}");

            var png = RenderTextPng("Free engine preferred in auto mode");
            var coordinator = new TranslationCoordinator(history: null, vocabulary: null);
            var session = await coordinator.TranslateScreenshotAsync(png, LanguageCatalog.Auto, "zh-CN")
                .WaitAsync(TimeSpan.FromSeconds(30));
            Console.WriteLine("      " + Describe(session));
            Equal(TranslationSessionStage.Completed, session.Stage, Describe(session));
            Equal("免费引擎译文", session.TranslatedText);
            Equal(TranslationTextExecutor.FreeEngine, session.TextExecutor);
            Equal(false, session.ImageSentToProvider);
            Equal(1, freeSends, "the free engine must be called exactly once");
            True(freeSource?.Contains("preferred in auto", StringComparison.Ordinal) == true,
                $"the OCR text must reach the free engine, got: {freeSource}");
            Equal(0, server.Requests.Count, "the vision-capable engine must not be used for text or images in Auto+OCR");
        }
        finally
        {
            FreeTranslateService.HttpSenderOverride = oldSender;
            OutboundPolicy.SettingsLoader = oldLoader;
            OutboundPolicy.LiveSettingsLoader = oldLive;
            FreeTranslateService.ResetTransportStateForTest();
            FreeTranslateService.ResetRateLimitStateForTest();
        }
    }

    // ------------------------------------------------------------------
    // E. Auto + vision-capable profile + NO local OCR → the image goes to
    //    the vision model once, embedded in the request body.
    // ------------------------------------------------------------------
    private static async Task AutoWithoutOcrUsesVisionProfileAndSendsImageAsyncCore()
    {
        await using var server = new MockOpenAiServer("视觉直译译文");
        InstallProfiles(null, preferFree: false, LocalOpenAiProfile(server.Port, vision: true));
        await SetModeAsync(TranslationMode.Auto, allowUpload: true);

        var route = ProfileManager.ResolveRoute(CoreBridge.GetSettings(), localOcrAvailable: false);
        Equal(ScreenshotPipeline.VisionDirect, route.ScreenshotPipeline, $"pipeline={route.ScreenshotPipeline} reason={route.ExplanationZh}");
        Equal(false, route.MayUploadImage, "a loopback vision service never uploads");

        var coordinator = new TranslationCoordinator(executor: new NoOcrExecutor());
        var png = RenderTextPng("Vision direct without OCR");
        var session = await coordinator.TranslateScreenshotAsync(png, LanguageCatalog.Auto, "zh-CN")
            .WaitAsync(TimeSpan.FromSeconds(30));

        Console.WriteLine("      " + Describe(session));
        Equal(TranslationSessionStage.Completed, session.Stage, Describe(session));
        Equal("视觉直译译文", session.TranslatedText);
        Equal(true, session.ImageSentToProvider);

        await server.WaitForRequestsAsync();
        var request = server.Requests.Single();
        Equal("e2e-vision-model", request.Body.GetProperty("model").GetString());
        var serialized = Body(request);
        True(serialized.Contains("image_url", StringComparison.Ordinal) && serialized.Contains("data:image/png;base64,", StringComparison.Ordinal),
            "the screenshot must be embedded as a data URL image");
    }

    /// <summary>Default executor with only the OCR fact overridden ("no engine installed"), everything else real.</summary>
    private sealed class NoOcrExecutor : ITranslationExecutor
    {
        private readonly DefaultTranslationExecutor _inner = new();
        public bool IsOcrSupported => false;
        public ProviderSettings GetSettings() => _inner.GetSettings();
        public (ProviderRoute? Text, ProviderRoute? Vision) ResolveRoutes() => _inner.ResolveRoutes();
        public ResolvedRoute ResolveScreenshotRoute(ProviderSettings settings, bool ocrAvailable) => _inner.ResolveScreenshotRoute(settings, ocrAvailable);
        public string? LoadApiKey(string target) => _inner.LoadApiKey(target);
        public Task<string> RecognizeOcrTextAsync(byte[] imageBytes, string sourceLang, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("OCR must not run when no engine is installed");
        public TranslationStreamSession StreamText(string? apiKey, string source, string sourceLang, string targetLang, string sessionId, long epoch, CancellationToken cancellationToken) =>
            _inner.StreamText(apiKey, source, sourceLang, targetLang, sessionId, epoch, cancellationToken);
        public TranslationStreamSession StreamTextDraft(ProviderSettings draftSettings, string apiKey, string source, string sourceLang, string targetLang, string sessionId, long epoch, CancellationToken cancellationToken) =>
            _inner.StreamTextDraft(draftSettings, apiKey, source, sourceLang, targetLang, sessionId, epoch, cancellationToken);
        public TranslationStreamSession StreamVisionDraft(ProviderSettings draftSettings, string textApiKey, string visionApiKey, byte[] image, string sourceLang, string targetLang, string sessionId, long epoch, CancellationToken cancellationToken) =>
            _inner.StreamVisionDraft(draftSettings, textApiKey, visionApiKey, image, sourceLang, targetLang, sessionId, epoch, cancellationToken);
        public Task<TranslationResponse> TranslateFreeAsync(string source, string sourceLang, string targetLang, FreeEngineAuthorization authorization, CancellationToken cancellationToken) =>
            _inner.TranslateFreeAsync(source, sourceLang, targetLang, authorization, cancellationToken);
    }

    // ------------------------------------------------------------------
    // F. Auto + NO local OCR + explicit vision profile that fails with 500
    //    before any delta: the session must fail with the provider's own
    //    message, never silently reroute to the free engine.
    // ------------------------------------------------------------------
    private static async Task VisionFailureWithoutOcrFailsHonestlyWithoutFreeFallbackAsyncCore()
    {
        var oldSender = FreeTranslateService.HttpSenderOverride;
        var freeSends = 0;
        FreeTranslateService.HttpSenderOverride = (request, _) =>
        {
            Interlocked.Increment(ref freeSends);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[\"免费\"]") });
        };
        try
        {
            await using var failing = new AlwaysFailServer();
            InstallProfiles(visionProfileId: "e2e-vision", preferFree: false,
                LocalOpenAiProfile(9, id: "e2e-text"),
                LocalOpenAiProfile(failing.Port, vision: true, id: "e2e-vision"));
            await SetModeAsync(TranslationMode.Auto, allowUpload: true);

            var coordinator = new TranslationCoordinator(executor: new NoOcrExecutor());
            var png = RenderTextPng("Vision fails without OCR");
            var session = await coordinator.TranslateScreenshotAsync(png, LanguageCatalog.Auto, "zh-CN")
                .WaitAsync(TimeSpan.FromSeconds(30));

            Console.WriteLine("      " + Describe(session));
            Equal(TranslationSessionStage.Failed, session.Stage, Describe(session));
            Equal(0, freeSends, "a failed vision route must never be re-sent through the free engine");
            True(failing.Failed is >= 1 and <= 3, $"one attempt plus at most two bounded 5xx retries, got {failing.Failed}");
            Equal("Provider 暂时不可用（HTTP 500）：vision upstream exploded。", session.Error?.Message,
                "the sanitized upstream message must accompany the classified status (Rust classify_http_error)");
        }
        finally
        {
            FreeTranslateService.HttpSenderOverride = oldSender;
        }
    }

    // ------------------------------------------------------------------
    // G. Forced VisionDirect with a vision-capable active profile: the image
    //    goes to the vision model even when local OCR is available.
    // ------------------------------------------------------------------
    private static async Task ForcedVisionDirectSendsImageEvenWhenOcrExistsAsyncCore()
    {
        await using var server = new MockOpenAiServer("强制视觉直译译文");
        InstallProfiles(null, preferFree: false, LocalOpenAiProfile(server.Port, vision: true));
        await SetModeAsync(TranslationMode.VisionDirect, allowUpload: true);

        var png = RenderTextPng("Forced vision direct sends image");
        var coordinator = new TranslationCoordinator(history: null, vocabulary: null);
        var session = await coordinator.TranslateScreenshotAsync(png, LanguageCatalog.Auto, "zh-CN")
            .WaitAsync(TimeSpan.FromSeconds(30));

        Console.WriteLine("      " + Describe(session));
        Equal(TranslationSessionStage.Completed, session.Stage, Describe(session));
        Equal("强制视觉直译译文", session.TranslatedText);
        Equal(true, session.ImageSentToProvider);

        await server.WaitForRequestsAsync();
        Equal("e2e-vision-model", server.Requests.Single().Body.GetProperty("model").GetString());
    }

    public static async Task ComparisonScreenshotRunsOcrOnceAndFansOutWithoutImageUploadAsync() =>
        await RunIsolated(ComparisonScreenshotRunsOcrOnceAndFansOutWithoutImageUploadAsyncCore);

    private static async Task ComparisonScreenshotRunsOcrOnceAndFansOutWithoutImageUploadAsyncCore()
    {
        await using var server1 = new MockOpenAiServer("对比译文-A");
        await using var server2 = new MockOpenAiServer("对比译文-B");
        var p1 = LocalOpenAiProfile(server1.Port, vision: true, id: "cmp-s1");
        var p2 = LocalOpenAiProfile(server2.Port, vision: true, id: "cmp-s2");
        InstallProfiles(null, preferFree: false, p1, p2);
        // Global mode forced to VisionDirect: comparison screenshot must still use local OCR ONCE & zero image upload.
        await SetModeAsync(TranslationMode.VisionDirect, allowUpload: true);

        var png = RenderTextPng("Multi engine screenshot OCR fanout");
        var coordinator = new TranslationCoordinator(history: null, vocabulary: null);
        var routes = coordinator.ResolveComparisonRoutes(new ComparisonSettings(true,
        [
            ComparisonEngineRef.ForProfile(p1.Id),
            ComparisonEngineRef.ForProfile(p2.Id),
        ]));

        var ocrCount = 0;
        var result = await coordinator.TranslateComparisonScreenshotAsync(
            png, LanguageCatalog.Auto, "zh-CN", resolvedRoutes: routes,
            onOcrRecognized: _ => Interlocked.Increment(ref ocrCount)).WaitAsync(TimeSpan.FromSeconds(30));

        Equal(1, ocrCount, "comparison screenshot must invoke local OCR once");
        Equal("对比译文-A", result.SlotSessions[0]!.TranslatedText);
        Equal("对比译文-B", result.SlotSessions[1]!.TranslatedText);
        True(!result.SlotSessions[0]!.ImageUploaded && !result.SlotSessions[1]!.ImageUploaded,
            "comparison screenshots must never upload image bytes");

        await server1.WaitForRequestsAsync();
        await server2.WaitForRequestsAsync();
        var body1 = Body(server1.Requests.Single());
        var body2 = Body(server2.Requests.Single());
        True(!body1.Contains("image_url", StringComparison.Ordinal) && !body2.Contains("image_url", StringComparison.Ordinal),
            "neither endpoint may receive image_url in comparison screenshot mode");
    }

    public static async Task ComparisonScreenshotOcrFailureSendsZeroTranslationsAsync() =>
        await RunIsolated(ComparisonScreenshotOcrFailureSendsZeroTranslationsAsyncCore);

    private static async Task ComparisonScreenshotOcrFailureSendsZeroTranslationsAsyncCore()
    {
        await using var server = new MockOpenAiServer("should-not-run");
        var p1 = LocalOpenAiProfile(server.Port, vision: true, id: "cmp-noocr1");
        var p2 = LocalOpenAiProfile(server.Port, vision: true, id: "cmp-noocr2");
        InstallProfiles(null, preferFree: false, p1, p2);
        await SetModeAsync(TranslationMode.VisionDirect, allowUpload: true);

        var coordinator = new TranslationCoordinator(executor: new NoOcrExecutor());
        var routes = coordinator.ResolveComparisonRoutes(new ComparisonSettings(true,
        [
            ComparisonEngineRef.ForProfile(p1.Id),
            ComparisonEngineRef.ForProfile(p2.Id),
        ]));
        var png = RenderTextPng("No OCR engine installed");
        var result = await coordinator.TranslateComparisonScreenshotAsync(
            png, LanguageCatalog.Auto, "zh-CN", resolvedRoutes: routes).WaitAsync(TimeSpan.FromSeconds(15));

        Equal(0, server.Requests.Count, "when local OCR is unavailable for comparison screenshot, zero translation requests may leave");
        True(result.SlotSessions.All(s => s!.Stage == TranslationSessionStage.Failed && s.Error?.Kind == TranslationErrorKind.OcrFailed),
            "all comparison slots must surface honest OcrFailed reason");
    }
}
