using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Windows;
using PopGlot.Windows.Services;

namespace PopGlot.Windows.LogicTests;

internal static partial class Program
{
    private static void AssertRequestTarget(JsonElement body, string target)
    {
        var systemMessage = body.GetProperty("messages").EnumerateArray()
            .First(message => message.GetProperty("role").GetString() == "system")
            .GetProperty("content").GetString();
        True(systemMessage?.Contains(target, StringComparison.OrdinalIgnoreCase) == true,
            $"the actual local request prompt must target {target}, got '{systemMessage}'");
    }

    private static async Task LanguageSwapLoopbackReplacesSourceAndRetranslates()
    {
        EnsureApplication();
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var originalConfig = ProfileManager.Load();
        var originalSettings = CoreBridge.GetSettings();
        var originalShell = ShellSettingsStore.Load();
        var credentialTarget = $"PopGlot/tests/language-swap-{Guid.NewGuid():N}";
        var historyPath = Path.Combine(TestIsolation.Root, $"language-swap-{Guid.NewGuid():N}.json");
        var history = new HistoryStore(historyPath);
        var received = Enumerable.Range(0, 4)
            .Select(_ => new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously))
            .ToArray();
        TranslationPanelWindow? panel = null;
        QuickSearchWindow? quickSearch = null;
        Task? server = null;

        try
        {
            var config = ProfileManager.Load();
            var profile = config.TryGetActiveProfile() ?? throw new InvalidOperationException("the isolated text profile is missing");
            profile.ApiBaseUrl = $"http://127.0.0.1:{port}/v1";
            profile.TextModel = "language-swap-loopback";
            profile.SupportsText = true;
            profile.IsLocal = true;
            profile.CredentialTarget = credentialTarget;
            ProfileManager.Save(config);
            ProfileManager.ApplyActiveToCore(config);
            CredentialStore.SaveApiKey("loopback-only-language-test-key", credentialTarget);
            await CoreBridge.UpdateSettingsAsync(settings => settings with
            {
                SourceLanguage = "en",
                TargetLanguage = "zh-CN",
                NetworkEnabled = true,
                SafeDevMode = false,
            });
            ShellSettingsStore.Save(originalShell with { HistoryEnabled = true });

            server = Task.Run(async () =>
            {
                var handlers = new List<Task>(received.Length);
                for (var index = 0; index < received.Length; index++)
                {
                    var client = await listener.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(20));
                    var requestIndex = index;
                    handlers.Add(HandleRequestAsync(client, requestIndex));
                }
                await Task.WhenAll(handlers);
            });

            async Task HandleRequestAsync(TcpClient client, int index)
            {
                using (client)
                using (var network = client.GetStream())
                {
                    received[index].TrySetResult(await ReadSummaryHttpRequestAsync(network));
                    await network.WriteAsync(Encoding.ASCII.GetBytes(
                        "HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nTransfer-Encoding: chunked\r\nConnection: close\r\n\r\n"));
                    await WriteSummarySseDeltaAsync(network, "loopback translation result");

                    var terminal = JsonSerializer.Serialize(new
                    {
                        choices = new[] { new { delta = new { }, finish_reason = "stop" } },
                    });
                    try
                    {
                        await WriteSummaryHttpChunkAsync(network, Encoding.UTF8.GetBytes($"data: {terminal}\n\n"));
                        await WriteSummaryHttpChunkAsync(network, "data: [DONE]\n\n"u8.ToArray());
                        await network.WriteAsync("0\r\n\r\n"u8.ToArray());
                    }
                    catch (IOException) { }
                    catch (SocketException) { }
                }
            }

            panel = new TranslationPanelWindow(
                new Rect(100, 100, 20, 20), history, () => ShellSettings.Default,
                vocabulary: new VocabularyStore(TestIsolation.VocabularyPath));
            panel.Show();
            FlushDispatcher(2);
            await panel.StartTextAsync("panel source").WaitAsync(TimeSpan.FromSeconds(8));
            var firstPanelRequest = await received[0].Task.WaitAsync(TimeSpan.FromSeconds(8));
            Equal("panel source", RequestSourceText(firstPanelRequest));
            ClickButton(panel.SwapLangButton);
            await WaitUntilAsync(() => panel.CurrentSessionState == TranslationSessionState.Completed &&
                panel.StatusTextBlock.Text == TranslationRoundTripCache.ReusedStatus,
                "floating-panel reverse swap must render a cached completion");
            Equal("loopback translation result", panel.SourceInputBox.Text);
            Equal(TranslationRoundTripCache.ReusedStatus, panel.StatusTextBlock.Text);
            var panelReverseText = new System.Windows.Documents.TextRange(
                panel.FinalRichBox.Document.ContentStart, panel.FinalRichBox.Document.ContentEnd).Text.Trim();
            Equal("panel source", panelReverseText,
                "floating-panel cache must restore the exact earlier source instead of issuing a request");

            var retryButton = (System.Windows.Controls.Button)typeof(TranslationPanelWindow)
                .GetField("RetryButton", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .GetValue(panel)!;
            ClickButton(retryButton);
            var panelRetryRequest = await received[1].Task.WaitAsync(TimeSpan.FromSeconds(8));
            Equal("loopback translation result", RequestSourceText(panelRetryRequest));
            AssertRequestTarget(panelRetryRequest, "English");
            await WaitUntilAsync(() => panel.CurrentSessionState == TranslationSessionState.Completed &&
                panel.StatusTextBlock.Text != TranslationRoundTripCache.ReusedStatus,
                "manual retry after cache reuse must reach a fresh provider completion");

            await CoreBridge.UpdateSettingsAsync(settings => settings with
            {
                SourceLanguage = "en",
                TargetLanguage = "zh-CN",
            });
            quickSearch = new QuickSearchWindow(history, new VocabularyStore(TestIsolation.VocabularyPath));
            quickSearch.Show();
            FlushDispatcher(2);
            quickSearch.SearchInputBox.Text = "quick search source";
            await InvokeQuickSearchTranslateAsync(quickSearch);
            var firstQuickSearchRequest = await received[2].Task.WaitAsync(TimeSpan.FromSeconds(8));
            Equal("quick search source", RequestSourceText(firstQuickSearchRequest));
            await WaitUntilAsync(() => quickSearch.State.FinalRenderedText == "loopback translation result",
                "quick-search initial result must complete before swap");
            await InvokeQuickSearchTranslateAsync(quickSearch);
            await WaitUntilAsync(() => quickSearch.State.Stage == QuickSearchUiStage.Completed &&
                quickSearch.State.CurrentQuery == "quick search source" &&
                quickSearch.State.FinalRenderedText == "loopback translation result",
                "repeating the same quick-search query must reuse the completed result");
            Equal(TranslationRoundTripCache.ReusedStatus, quickSearch.State.StatusText);

            await CoreBridge.UpdateSettingsAsync(settings => settings with { IncludeExplanation = false });
            var concurrentSettingsUpdate = Task.Run(async () =>
                await CoreBridge.UpdateSettingsAsync(settings => settings with { IncludeExplanation = true }));
            ClickButton(quickSearch.LangBadgeButton);
            await concurrentSettingsUpdate.WaitAsync(TimeSpan.FromSeconds(8));
            await WaitUntilAsync(() => quickSearch.State.Stage == QuickSearchUiStage.Completed &&
                quickSearch.State.CurrentQuery == "loopback translation result" &&
                quickSearch.State.FinalRenderedText == "quick search source",
                "quick-search reverse swap must restore the cached original without a provider request");
            Equal("loopback translation result", quickSearch.SearchInputBox.Text);
            Equal(TranslationRoundTripCache.ReusedStatus, quickSearch.State.StatusText);
            True(CoreBridge.GetSettings().IncludeExplanation,
                "language swap persistence must preserve a concurrent update to another setting");
            quickSearch.SearchInputBox.Text = "quick search source edited";
            await InvokeQuickSearchTranslateAsync(quickSearch);
            var editedQuickSearchRequest = await received[3].Task.WaitAsync(TimeSpan.FromSeconds(8));
            Equal("quick search source edited", RequestSourceText(editedQuickSearchRequest));
            AssertRequestTarget(editedQuickSearchRequest, "English");
            await WaitUntilAsync(() => quickSearch.State.FinalRenderedText == "loopback translation result",
                "changing quick-search source text must issue a fresh provider request");

            await server.WaitAsync(TimeSpan.FromSeconds(20));
            Equal(4, received.Count(item => item.Task.IsCompletedSuccessfully),
                "only initial translations, manual retry, and edited query may reach the provider");
        }
        finally
        {
            if (quickSearch is not null)
            {
                quickSearch.ForceClose = true;
                quickSearch.Close();
            }
            if (panel is not null)
            {
                panel.ForceClose = true;
                panel.Close();
            }
            listener.Stop();
            if (server is not null)
            {
                try { await server; }
                catch (Exception exception) when (exception is IOException or SocketException or ObjectDisposedException or TimeoutException) { }
            }
            try { CredentialStore.DeleteApiKey(credentialTarget); } catch (Exception) { }
            ProfileManager.Save(originalConfig);
            ProfileManager.ApplyActiveToCore(originalConfig);
            CoreBridge.SaveSettings(originalSettings);
            ShellSettingsStore.Save(originalShell);
            try { File.Delete(historyPath); } catch (IOException) { }
        }
    }

    private static string RequestSourceText(JsonElement body)
    {
        var userMessage = body.GetProperty("messages").EnumerateArray()
            .First(message => message.GetProperty("role").GetString() == "user");
        using var payload = JsonDocument.Parse(userMessage.GetProperty("content").GetString()!);
        return payload.RootElement.GetProperty("source_text").GetString()!;
    }

    private static void ClickButton(System.Windows.Controls.Button button) =>
        button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));

    private static async Task InvokeQuickSearchTranslateAsync(QuickSearchWindow window)
    {
        var method = typeof(QuickSearchWindow).GetMethod(
            "PerformTranslateAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("QuickSearchWindow.PerformTranslateAsync was not found");
        var operation = method.Invoke(window, null) as Task
            ?? throw new InvalidOperationException("QuickSearchWindow.PerformTranslateAsync returned no task");
        await operation.WaitAsync(TimeSpan.FromSeconds(8));
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string failure)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(8);
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return;
            await Task.Delay(10);
        }
        True(condition(), failure);
    }
}
