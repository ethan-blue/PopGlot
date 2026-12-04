using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using PopGlot.Windows;
using PopGlot.Windows.Services;
using PopGlot.Windows.Services.AiConnections;
using Drawing = System.Drawing;

namespace PopGlot.Windows.CliTests;

internal static partial class Program
{
    private static int _passes;
    private static int _failures;
    [STAThread]
    public static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (args.Length == 2 && args[0] == "--probe-app-construction")
        {
            StoragePaths.RootOverride = args[1];
            CredentialStore.OverrideVault = new MemoryCredentialVault();
            _ = new App { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            return Directory.EnumerateFiles(args[1], "history.json.corrupt-*").Any() ? 1 : 0;
        }
        if (args.Contains("--version"))
        {
            var version = Environment.GetEnvironmentVariable("POPGLOT_FAKE_VERSION");
            if (version == "unsupported-version-query") return 2;
            if (version == "hanging-version-query") { Thread.Sleep(30000); return 2; }
            Console.WriteLine(Environment.GetEnvironmentVariable("POPGLOT_FAKE_PROTOCOL") == "omp"
                ? version ?? (Environment.GetEnvironmentVariable("POPGLOT_FAKE_SCENARIO") == "legacy_terminal" ? "18.2.11" : "18.11.2")
                : "codex-cli 0.150.1"); return 0;
        }
        if (args.Contains("app-server") || args.Contains("rpc")) return FakeServer(args.Contains("rpc"));
        var root = Path.Combine(Path.GetTempPath(), $"popglot-cli-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        StoragePaths.RootOverride = root;
        CredentialStore.OverrideVault = new MemoryCredentialVault();
        Environment.SetEnvironmentVariable("POPGLOT_DATA_ROOT", root);
        CoreBridge.Initialize(root);
        var settings = CoreBridge.GetSettings();
        CoreBridge.SaveSettings(settings with { NetworkEnabled = true, SafeDevMode = false });
        try
        {
            Check("application construction leaves stores untouched before startup isolation", AppConstructionDoesNotReadStores);
            Check("Codex protocol + FFI stream", () => StreamFake(EngineExecutionKind.CodexAppServer));
            Check("OMP protocol + FFI stream", () => StreamFake(EngineExecutionKind.OmpRpc));
            Check("Codex/OMP auto reasoning omits effort and set_thinking_level", AutoReasoningOmitsControls);
            Check("Codex/OMP unified capability metadata (none, low-only, omp reasoning=false, unknown, model switch, auto)", UnifiedCapabilityMetadataEndToEnd);
            Check("OMP translation respects the explanation setting", ExplanationSetting);
            Check("OMP prompt terminal is correlated and cannot succeed at agent_end", OmpPromptTerminals);
            Check("settings field updates merge inside the queue and notify saved language", SettingsFieldUpdates);
            Check("profile editor commits preserve newer engines and route choices", ProfileCommitIsolation);
            Check("OMP compatibility follows protocol, not exact version or saved pin", OmpVersionCompatibility);
            Check("OMP login browser/callback/final confirmation", OmpLoginSuccess);
            Check("OMP login failure/cancel/unsafe URL isolation", OmpLoginFailures);
            Check("late OMP prompt error is not success", () => FailureFake("late_error"));
            Check("OMP HTTP error shows status without leaking upstream text", OmpHttpFailure);
            Check("process crash completes turn", () => FailureFake("crash"));
            Check("no tool access accepted", () => FailureFake("tools"));
            Check("cancel kills owned process", CancellationFake);
            Check("offline gate: zero processes/prompts", Offline);
            Check("save, reload, switch, disable", Persistence);
            Check("main translation/history/summary/recognized-text route", CoordinatorRoutes);
        Check("screenshot: real OCR then CLI text engine, image never leaves", ScreenshotThroughCliTextEngine);
            Check("advisory language warning preserves complete text and remains visible", WrongLanguageFinal);
            Check("lost protected token remains partial through the OMP job bridge", TokenIntegrityFinal);
            Check("segment ToolReportedCompletion follows the real terminal, not warning count", ToolReportedCompletionFollowsRealTerminal);
            Check("disconnect cancels active saved connection", DisconnectActive);
            Check("immediate disconnect fences queued request", DisconnectQueued);
            Check("official OAuth/PKCE/callback/JWT/encrypted credentials", DirectTests.SignInAndValidation);
            Check("direct HTTP main route/model list/summary/quick switch", DirectTests.DirectRoutes);
            Check("direct account and model snapshots cannot leak across registrations", DirectTests.AccountAndModelSnapshotIsolation);
            Check("direct late failure and EOF never become success", DirectTests.TerminalFailures);
            Check("direct offline and disconnect fence HTTP requests", DirectTests.OfflineAndDisconnect);
            Check("serialized refresh rotation and logout isolation", DirectTests.RefreshAndLogout);
            Check("OMP API-key import consent and provider/OAuth isolation", DirectTests.ImportBoundaries);
            Check("review 02: CoreBridge.ReplacePromptTemplatesAsync rollback preserves templates and active id", ReviewItem02AtomicPromptRestoreAsync);
            Check("review 03/06: end-to-end legacy credential migration isolation and disabled Auto refusal", ReviewItem03And06CoreProfileIsolationAsync);
            Check("review 14/17: Workbench summary lifecycle and incremental delta protocol", ReviewItem14And17WorkbenchSummaryAndIncrementalJsAsync);
            DirectTests.Restore();
            if (args.Contains("--live-import")) Check("installed OMP selected API key -> native HTTP translation", DirectTests.LiveImportedNative);
            if (args.Contains("--live"))
            {
                Check("installed Codex login/models/translation", () => Live("codex"));
                Check("installed OMP zero tools/models/translation", () => Live("omp"));
            }
            if (args.Contains("--live-omp")) Check("installed OMP providers/models/translation", () => Live("omp"));
            if (args.Contains("--probe-omp")) Check("installed OMP RPC with stale saved version, without inference", ProbeOmp);
            if (args.Contains("--ui-shots"))
            {
                // Evidence only: renders the new WebView2 popovers and the legacy WPF menus side by side.
                var shotsDir = args.Length > Array.IndexOf(args, "--ui-shots") + 1
                    ? args[Array.IndexOf(args, "--ui-shots") + 1]
                    : Path.Combine(root, "ui-shots");
                UiComparisonShots.Run(root, shotsDir);
                Console.WriteLine($"RESULT UI comparison shots written to {shotsDir}");
                return 0;
            }
            if (args.Contains("--ui"))
            {
                Check("WPF floating multi-engine comparison tabs and sentence alignment", () => { TranslationComparisonUiTests.Run(root); return Task.CompletedTask; });
                Check("WebView2 floating & quicksearch unified route/style/language popovers", () => { CompactPopoverUiTests.Run(root); return Task.CompletedTask; });
            }
        }
        finally { DirectTests.Restore(); Environment.SetEnvironmentVariable("POPGLOT_FAKE_PROTOCOL", null); Environment.SetEnvironmentVariable("POPGLOT_FAKE_SCENARIO", null); }
        Console.WriteLine($"RESULT {_passes} passed / {_failures} failed; isolated data: {root}");
        return _failures == 0 ? 0 : 1;
    }
    private static void Check(string name, Func<Task> test)
    {
        try { test().GetAwaiter().GetResult(); _passes++; Console.WriteLine($"PASS {name}"); }
        catch (Exception ex) { _failures++; Console.WriteLine($"FAIL {name}: {ex.GetType().Name}: {ex.Message}"); }
        // A failed test must not poison the next one: scenario cleanup lives
        // here, not in the test body, or a leaked "hang" makes every later
        // fake server sleep through its 3-minute deadline.
        finally { Environment.SetEnvironmentVariable("POPGLOT_FAKE_SCENARIO", null); }
    }
    internal static void Assert(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    private static ProviderProfile FakeProfile(EngineExecutionKind kind)
    {
        Environment.SetEnvironmentVariable("POPGLOT_FAKE_PROTOCOL", kind == EngineExecutionKind.OmpRpc ? "omp" : "codex");
        return new() { Id = "fake-" + kind, Name = "fixture", ApiBaseUrl = "", CredentialTarget = "", SupportsVision = false,
            ExecutionKind = EngineExecutionKindNames.Format(kind), TextModel = "fixture",
            CliConnection = new() { ExecutablePath = Environment.ProcessPath!, ExpectedVersion = CliLauncher.ReferenceToolVersion(kind), ModelId = "fixture", UpstreamProviderId = "fixture-provider", Enabled = true } };
    }
    private static async Task StreamFake(EngineExecutionKind kind)
    {
        Environment.SetEnvironmentVariable("POPGLOT_FAKE_SCENARIO", null);
        var profile = FakeProfile(kind);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var backend = CliTranslationExecutor.CreateBackend(kind, profile.CliConnection!);
        var account = await backend.CheckAccountAsync(timeout.Token);
        var models = await backend.ListModelsAsync(timeout.Token);
        Assert(account.State == CliConnectionState.PendingRequestVerification && models.Count == 1, "status/models must be real protocol results");
        var stream = CliTranslationExecutor.Stream(profile, "Hello world", "en", "zh", null, timeout.Token);
        var response = await stream.Completion;
        Assert(response.Result.TranslatedText == "你好，世界", "translation must use visible deltas");
        Assert(response.Diagnostics is null && response.CliDiagnostics?.ToolReportedCompletion == true, "no fabricated HTTP status");
        Assert(response.CliDiagnostics?.RequestPreparationMs is not null && response.CliDiagnostics.FirstProtocolDeltaMs >= response.CliDiagnostics.RequestPreparationMs,
            "CLI timing must separate preparation from the first protocol text delta");
        Assert(stream.Buffer.GetAccumulatedText() == "你好，世界", "stream matches result");
    }
    private static async Task AutoReasoningOmitsControls()
    {
        foreach (var kind in new[] { EngineExecutionKind.CodexAppServer, EngineExecutionKind.OmpRpc })
        {
            Environment.SetEnvironmentVariable("POPGLOT_FAKE_SCENARIO", "verify_auto_omits");
            var profile = FakeProfile(kind);
            profile.ReasoningLevel = "auto";
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var response = await CliTranslationExecutor.Stream(profile, "Closed loop", "en", "zh", null, timeout.Token).Completion;
            Assert(response.Result.TranslatedText == "你好，世界", $"auto omission response ok for {kind}");
            Assert(response.CliDiagnostics?.EffectiveReasoning == "omitted/follow-service",
                $"expected omitted/follow-service diagnostics for {kind}, got {response.CliDiagnostics?.EffectiveReasoning}");
            Assert(response.CliDiagnostics?.UpstreamConfirmed == true, $"expected upstreamConfirmed for {kind}");
        }
    }
    private static async Task UnifiedCapabilityMetadataEndToEnd()
    {
        ManagedModelCapabilityCatalog.ClearForTests();
        Environment.SetEnvironmentVariable("POPGLOT_FAKE_SCENARIO", "capability_matrix");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        try
        {
            // 1. Codex discovery & runtime enforcement
            var codexCustom = FakeProfile(EngineExecutionKind.CodexAppServer);
            codexCustom.CliConnection!.ModelId = "custom-codex-none";
            codexCustom.TextModel = "custom-codex-none";
            using (var discovery = CliTranslationExecutor.CreateBackend(EngineExecutionKind.CodexAppServer, codexCustom.CliConnection!))
            {
                var models = await discovery.ListModelsAsync(timeout.Token);
                Assert(models.Any(m => m.Id == "custom-codex-none" && m.SupportedEfforts is not null && m.SupportedEfforts.Contains("none")),
                    "custom-codex-none must advertise none");
                Assert(models.Any(m => m.Id == "gpt-5.1" && m.SupportedEfforts is { Count: 1 } && m.SupportedEfforts[0] == "low"),
                    "gpt-5.1 fixture must advertise only low");
            }

            // Custom model reporting none runs with effort=none
            codexCustom.ReasoningLevel = "off";
            var capCustom = GenerationCapabilityCoordinator.AssessManaged(codexCustom);
            Assert(capCustom.IsValid && capCustom.SupportedLevels.SequenceEqual(["auto", "off", "low"]), "UI assessment reflects [auto, off, low]");
            var customOffRes = await CliTranslationExecutor.Stream(codexCustom, "Hello", "en", "zh", null, timeout.Token).Completion;
            Assert(customOffRes.CliDiagnostics?.EffectiveReasoning == "turn.effort=none",
                $"expected turn.effort=none, got {customOffRes.CliDiagnostics?.EffectiveReasoning}");

            // gpt-5.1 reporting ONLY [low] refuses off/medium/high (no name inference override!), accepts low & auto
            var codexLowOnly = FakeProfile(EngineExecutionKind.CodexAppServer);
            codexLowOnly.CliConnection!.ModelId = "gpt-5.1";
            codexLowOnly.TextModel = "gpt-5.1";
            codexLowOnly.ReasoningLevel = "off";
            Assert(!GenerationCapabilityCoordinator.AssessManaged(codexLowOnly).IsValid, "gpt-5.1 low-only UI assessment rejects off");
            bool rejectedOff = false;
            try { await CliTranslationExecutor.Stream(codexLowOnly, "Hello", "en", "zh", null, timeout.Token).Completion; }
            catch (InvalidOperationException) { rejectedOff = true; }
            Assert(rejectedOff, "gpt-5.1 low-only must refuse off at execution time");

            codexLowOnly.ReasoningLevel = "low";
            var lowRes = await CliTranslationExecutor.Stream(codexLowOnly, "Hello", "en", "zh", null, timeout.Token).Completion;
            Assert(lowRes.CliDiagnostics?.EffectiveReasoning == "turn.effort=low", "gpt-5.1 accepts supported low");

            // Unknown Codex model (no supportedReasoningEfforts metadata): auto works, non-auto refuses
            var codexUnknown = FakeProfile(EngineExecutionKind.CodexAppServer);
            codexUnknown.CliConnection!.ModelId = "codex-unknown";
            codexUnknown.TextModel = "codex-unknown";
            codexUnknown.ReasoningLevel = "low";
            Assert(!GenerationCapabilityCoordinator.AssessManaged(codexUnknown).IsValid, "unknown Codex model rejects non-auto in assessment");
            bool rejectedUnknownCodex = false;
            try { await CliTranslationExecutor.Stream(codexUnknown, "Hello", "en", "zh", null, timeout.Token).Completion; }
            catch (InvalidOperationException) { rejectedUnknownCodex = true; }
            Assert(rejectedUnknownCodex, "unknown Codex model must refuse explicit effort");

            codexUnknown.ReasoningLevel = "auto";
            var unknownAutoRes = await CliTranslationExecutor.Stream(codexUnknown, "Hello", "en", "zh", null, timeout.Token).Completion;
            Assert(unknownAutoRes.CliDiagnostics?.EffectiveReasoning == "omitted/follow-service", "unknown Codex auto omits effort");

            // 2. OMP discovery & runtime enforcement (reasoning=false & unknown model)
            var ompFixed = FakeProfile(EngineExecutionKind.OmpRpc);
            ompFixed.CliConnection!.ModelId = "omp-no-think";
            ompFixed.TextModel = "omp-no-think";
            using (var ompDiscovery = CliTranslationExecutor.CreateBackend(EngineExecutionKind.OmpRpc, ompFixed.CliConnection!))
            {
                var models = await ompDiscovery.ListModelsAsync(timeout.Token);
                Assert(models.Any(m => m.Id == "omp-no-think" && m.SupportsThinking == false), "omp-no-think reasoning=false parsed");
            }

            foreach (var badOmpLevel in new[] { "off", "low" })
            {
                ompFixed.ReasoningLevel = badOmpLevel;
                Assert(!GenerationCapabilityCoordinator.AssessManaged(ompFixed).IsValid, $"OMP reasoning=false rejects {badOmpLevel}");
                bool rejectedOmp = false;
                try { await CliTranslationExecutor.Stream(ompFixed, "Hello", "en", "zh", null, timeout.Token).Completion; }
                catch (InvalidOperationException) { rejectedOmp = true; }
                Assert(rejectedOmp, $"OMP reasoning=false must refuse {badOmpLevel}");
            }

            ompFixed.ReasoningLevel = "auto";
            var ompAutoRes = await CliTranslationExecutor.Stream(ompFixed, "Hello", "en", "zh", null, timeout.Token).Completion;
            Assert(ompAutoRes.CliDiagnostics?.EffectiveReasoning == "omitted/follow-service", "OMP reasoning=false auto omits set_thinking_level");

            var ompUnknown = FakeProfile(EngineExecutionKind.OmpRpc);
            ompUnknown.CliConnection!.ModelId = "omp-unknown";
            ompUnknown.TextModel = "omp-unknown";
            ompUnknown.ReasoningLevel = "low";
            bool rejectedUnknownOmp = false;
            try { await CliTranslationExecutor.Stream(ompUnknown, "Hello", "en", "zh", null, timeout.Token).Completion; }
            catch (InvalidOperationException) { rejectedUnknownOmp = true; }
            Assert(rejectedUnknownOmp, "unknown OMP model must refuse non-auto");
        }
        finally
        {
            ManagedModelCapabilityCatalog.ClearForTests();
            Environment.SetEnvironmentVariable("POPGLOT_FAKE_SCENARIO", null);
        }
    }
    private static async Task ExplanationSetting()
    {
        var profile = FakeProfile(EngineExecutionKind.OmpRpc);
        var saved = CoreBridge.GetSettings();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        Environment.SetEnvironmentVariable("POPGLOT_FAKE_SCENARIO", "explanation_disabled");
        try
        {
            CoreBridge.SaveSettings(saved with { IncludeExplanation = false });
            var response = await CliTranslationExecutor.Stream(profile, "Hello world", "en", "zh", null, timeout.Token).Completion;
            Assert(response.Result.TranslatedText == "setting-observed", "PrepareTextJob passed IncludeExplanation=false from saved settings");
        }
        finally
        {
            CoreBridge.SaveSettings(saved);
            Environment.SetEnvironmentVariable("POPGLOT_FAKE_SCENARIO", null);
        }
    }
    private static async Task FailureFake(string scenario)
    {
        var profile = FakeProfile(EngineExecutionKind.OmpRpc);
        Environment.SetEnvironmentVariable("POPGLOT_FAKE_SCENARIO", scenario);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var failed = false;
        try { await CliTranslationExecutor.Stream(profile, "Hello", "en", "zh", null, timeout.Token).Completion; }
        catch (InvalidOperationException) { failed = true; }
        Assert(failed, "must fail without reporting completed");
        Environment.SetEnvironmentVariable("POPGLOT_FAKE_SCENARIO", null);
    }
    private static async Task OmpLoginSuccess()
    {
        var profile = FakeProfile(EngineExecutionKind.OmpRpc);
        Environment.SetEnvironmentVariable("POPGLOT_FAKE_SCENARIO", "login_input");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var backend = new OmpRpcBackend(profile.CliConnection!);
        var providers = await backend.ListLoginProvidersAsync(timeout.Token);
        Assert(providers.All(provider => provider.Id != "anthropic") &&
            providers.Single(provider => provider.Id == "google-antigravity").Authenticated &&
            !providers.Single(provider => provider.Id == "unavailable").Available,
            "disallowed providers are excluded without turning unavailable accounts into authenticated choices");
        int browser = 0, input = 0;
        await backend.LoginAsync("google-antigravity", (uri, instructions, ct) => { browser++; Assert(uri.Host == "accounts.google.com" && instructions == "fixture device instructions", "browser URL and device instructions"); return Task.CompletedTask; },
            (_, ct) => { input++; return Task.FromResult("fixture-oauth-code"); }, timeout.Token);
        Assert(browser == 1 && input == 1, "must handle browser and matching callback input");
    }
    private static async Task OmpVersionCompatibility()
    {
        try
        {
            foreach (var version in new[] { "omp/18.2.12", "omp/20.0.0-beta.1", "custom omp build", "unsupported-version-query", "hanging-version-query" })
            {
                var profile = FakeProfile(EngineExecutionKind.OmpRpc);
                profile.CliConnection!.ExpectedVersion = "old-saved-version";
                Assert(profile.ExecutionFacts.TextCapable, "saved OMP version cannot disable a configured route");
                Environment.SetEnvironmentVariable("POPGLOT_FAKE_VERSION", version);
                using var ct = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                var response = await CliTranslationExecutor.Stream(profile, "Hello world", "en", "zh", null, ct.Token).Completion;
                Assert(response.Result.TranslatedText == "你好，世界", "compatible RPC must work regardless of reported version");
                var expected = version.StartsWith("omp/") ? version[4..] : "unknown";
                Assert(response.CliDiagnostics?.ToolVersion == expected, "diagnostics record the observed version, not a hardcoded pin");
            }
            Environment.SetEnvironmentVariable("POPGLOT_FAKE_SCENARIO", "incompatible_state");
            using var backend = new OmpRpcBackend(FakeProfile(EngineExecutionKind.OmpRpc).CliConnection!);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            bool refused = false;
            try { await backend.RunAsync("translate", "Hello", _ => { }, timeout.Token); }
            catch (InvalidOperationException ex) { refused = ex.Message.Contains("RPC") && ex.Message.Contains("工具状态"); }
            Assert(refused && backend.PromptCount == 0, "missing isolation proof must reject before sending source text");
        }
        finally { Environment.SetEnvironmentVariable("POPGLOT_FAKE_VERSION", null); Environment.SetEnvironmentVariable("POPGLOT_FAKE_SCENARIO", null); }
    }
    private static async Task OmpHttpFailure()
    {
        var profile = FakeProfile(EngineExecutionKind.OmpRpc);
        Environment.SetEnvironmentVariable("POPGLOT_FAKE_SCENARIO", "http_error");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try { await CliTranslationExecutor.Stream(profile, "Hello", "en", "zh", null, timeout.Token).Completion; }
        catch (InvalidOperationException ex)
        {
            Assert(ex.Message.Contains("429") && !ex.Message.Contains("private-upstream-text"), "only HTTP status may be displayed");
            return;
        }
        throw new InvalidOperationException("HTTP failure must not complete a translation");
    }
    private static async Task OmpLoginFailures()
    {
        foreach (var scenario in new[] { "login_error", "login_unsafe", "login_hang", "login_preinput", "login_policy" })
        {
            var profile = FakeProfile(EngineExecutionKind.OmpRpc);
            Environment.SetEnvironmentVariable("POPGLOT_FAKE_SCENARIO", scenario);
            using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(scenario == "login_hang" ? 1200 : 10000));
            using var backend = new OmpRpcBackend(profile.CliConnection!);
            bool failed = false; int browser = 0;
            var settings = CoreBridge.GetSettings();
            try { await backend.LoginAsync("google-antigravity", (_, instructions, ct) => {
                browser++;
                if (scenario == "login_policy") CoreBridge.SaveSettings(settings with { NetworkEnabled = false });
                return Task.CompletedTask;
            }, (_, ct) => Task.FromResult("fixture-oauth-code"), timeout.Token); }
            catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException) { failed = true; }
            finally { CoreBridge.SaveSettings(settings); }
            Assert(failed && (scenario != "login_unsafe" || browser == 0), "failed/cancelled/unsafe login cannot become success");
        }
    }
    private static async Task CancellationFake()
    {
        var profile = FakeProfile(EngineExecutionKind.OmpRpc);
        Environment.SetEnvironmentVariable("POPGLOT_FAKE_SCENARIO", "hang");
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        var watch = Stopwatch.StartNew(); var cancelled = false;
        try { await CliTranslationExecutor.Stream(profile, "hello", "en", "zh", null, cancel.Token).Completion; }
        catch (OperationCanceledException) { cancelled = true; }
            Assert(cancelled && watch.Elapsed < TimeSpan.FromSeconds(5), "cancellation must finish promptly");
            Assert(!Directory.EnumerateDirectories(Path.Combine(StoragePaths.CoreConfigDirectory, "cli-run")).Any(), "owned work directories reclaimed");
            Environment.SetEnvironmentVariable("POPGLOT_FAKE_SCENARIO", null);
    }
    private static async Task Offline()
    {
        var profile = FakeProfile(EngineExecutionKind.CodexAppServer);
        var settings = CoreBridge.GetSettings();
        CoreBridge.SaveSettings(settings with { NetworkEnabled = false });
        try
        {
            using var backend = new CodexAppServerBackend(profile.CliConnection!);
            var denied = false;
            try { await backend.CheckAccountAsync(CancellationToken.None); } catch (InvalidOperationException) { denied = true; }
            Assert(denied && backend.SpawnCount == 0 && backend.PromptCount == 0, "offline must refuse before any spawn");
        }
        finally { CoreBridge.SaveSettings(settings); }
    }
    private static Task Persistence()
    {
        var profile = FakeProfile(EngineExecutionKind.CodexAppServer);
        ProfileManager.SaveCliProfile(profile, null, true);
        var active = ProfileManager.Load().TryGetActiveProfile();
        Assert(active?.ExecutionFacts.TextCapable == true && active.Id == profile.Id, "saved CLI is usable");
        Assert(CoreBridge.GetSettings().TextModel == "", "native API route cleared");
        Assert(ProfileManager.TrySwitchActiveProfile(profile.Id, out _), "quick switch accepts CLI without API key");
        ProfileManager.DisableCliProfile(profile.Id);
        Assert(ProfileManager.Load().TryGetActiveProfile()?.ExecutionFacts.TextCapable == false, "disconnect disables saved engine");
        return Task.CompletedTask;
    }
    private static async Task CoordinatorRoutes()
    {
        var profile = FakeProfile(EngineExecutionKind.CodexAppServer);
        ProfileManager.SaveCliProfile(profile, profile.Id, true);
        Assert(TranslationStyleMenu.ProbeNextTextRoute() == TranslationStyleSupport.Supported, "CLI style probe must not require an API credential");
        var history = new HistoryStore(); var before = history.Load().Count;
        var coordinator = new TranslationCoordinator(history);
        var session = await coordinator.TranslateTextAsync("Hello world", "en", "zh", TranslationInputSource.Manual);
        Assert(session.Stage == TranslationSessionStage.Completed, "main coordinator failed: " + session.Error?.Message);
        Assert(session.TextExecutor == TranslationTextExecutor.CodexAppServer && session.TranslatedText == "你好，世界", "must dispatch CLI instead of native/free provider");
        Assert(session.HistoryCommitted && history.Load().Count == before + 1, "one completed session persists once");
        Assert(coordinator.EvaluateSummaryCapability().State == RouteCapabilityState.Available, "CLI summary is advertised only when executable");
        var summary = await coordinator.RunTextTaskAsync("Hello world", "en", "zh", TextTaskKind.Summarize);
        Assert(summary.CliDiagnostics is not null && summary.Diagnostics is null, "summary must dispatch CLI");
        var recognizedSession = new TranslationSession { TextEngineProfile = profile.Clone() };
        var method = typeof(TranslationCoordinator).GetMethod("TranslateRecognizedTextAsync", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        var settings = CoreBridge.GetSettings();
        var task = (Task<TranslationResponse>)method.Invoke(coordinator, new object?[] { recognizedSession, "Hello world", "en", "zh", settings,
            profile.ToProviderSettings(settings), null, 0L, null, null, CancellationToken.None })!;
        var recognized = await task;
        Assert(recognized.CliDiagnostics is not null && recognizedSession.TextExecutor == TranslationTextExecutor.CodexAppServer, "recognized OCR text must dispatch CLI");
    }
    /// <summary>
    /// The FULL screenshot path with a CLI text engine: rendered PNG → real
    /// Windows OCR → coordinator route (Auto/LocalOcr) → recognized text
    /// dispatched to the fake app-server. Proves the typed text gate lets a
    /// ready CLI profile through and that nothing is sent to the native HTTP
    /// stack or the free engine. Skips honestly when no OCR pack is installed.
    /// </summary>
    private static async Task ScreenshotThroughCliTextEngine()
    {
        if (!WindowsOcrService.IsSupported)
        {
            Console.WriteLine("      (no Windows OCR language pack on this machine; screenshot-through-CLI not exercised)");
            return;
        }
        var profile = FakeProfile(EngineExecutionKind.CodexAppServer);
        ProfileManager.SaveCliProfile(profile, profile.Id, true);
        var settings = CoreBridge.GetSettings();
        CoreBridge.SaveSettings(settings with { NetworkEnabled = true, SafeDevMode = false, Mode = TranslationMode.Auto });
        FreeTranslateService.HttpSenderOverride = (_, _) => throw new InvalidOperationException("the free engine must never receive screenshot text when a CLI engine is the text route");
        try
        {
            var png = RenderCliFixturePng("Hello world from a screenshot");
            var route = ProfileManager.ResolveRoute(CoreBridge.GetSettings(), WindowsOcrService.IsSupported);
            Assert(route.ScreenshotPipeline == ScreenshotPipeline.LocalOcr, "Auto + OCR available must choose LocalOcr, got " + route.ScreenshotPipeline + ": " + route.ExplanationZh);
            var coordinator = new TranslationCoordinator();
            var session = await coordinator.TranslateScreenshotAsync(png, LanguageCatalog.Auto, "zh").WaitAsync(TimeSpan.FromSeconds(60));
            Assert(session.Stage == TranslationSessionStage.Completed, "screenshot through CLI failed: " + session.Error?.Message);
            Assert(session.TextExecutor == TranslationTextExecutor.CodexAppServer, "the text stage must dispatch the CLI, got " + session.TextExecutor);
            Assert(session.PipelineKind == TranslationPipelineKind.OcrUserText &&
                session.PipelineLabel is not null &&
                session.PipelineLabel.StartsWith("本地 OCR", StringComparison.Ordinal) &&
                session.PipelineLabel.Contains(profile.Name, StringComparison.Ordinal),
                $"pipeline label must be the local OCR leg with engine name, got: {session.PipelineLabel}");
            Assert(session.SourceText.Contains("Hello world", StringComparison.OrdinalIgnoreCase), "the real OCR text is the session source: " + session.SourceText);
            Assert(session.TranslatedText == "你好，世界", "the fake app-server translation must arrive");
            Assert(!session.ImageSentToProvider && !session.ImageLeftDevice, "a CLI engine never receives the image");
        }
        finally
        {
            FreeTranslateService.HttpSenderOverride = null;
            CoreBridge.SaveSettings(settings);
            ProfileManager.ResetForTests();
        }
    }
    private static byte[] RenderCliFixturePng(string text)
    {
        using var bitmap = new Drawing.Bitmap(760, 120);
        using (var g = Drawing.Graphics.FromImage(bitmap))
        {
            g.Clear(Drawing.Color.White);
            g.TextRenderingHint = Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            using var font = new Drawing.Font("Segoe UI", 30f, Drawing.FontStyle.Regular, Drawing.GraphicsUnit.Pixel);
            g.DrawString(text, font, Drawing.Brushes.Black, new Drawing.PointF(12, 36));
        }
        using var stream = new MemoryStream();
        bitmap.Save(stream, Drawing.Imaging.ImageFormat.Png);
        return stream.ToArray();
    }
    private static async Task DisconnectActive()
    {
        var profile = FakeProfile(EngineExecutionKind.OmpRpc);
        ProfileManager.SaveCliProfile(profile, null, true);
        Environment.SetEnvironmentVariable("POPGLOT_FAKE_SCENARIO", "hang");
        var stream = CliTranslationExecutor.Stream(profile, "hello", "en", "zh", null, CancellationToken.None);
        await Task.Delay(500);
        ProfileManager.DisableCliProfile(profile.Id);
        var failed = false;
        try { await stream.Completion.WaitAsync(TimeSpan.FromSeconds(5)); } catch (InvalidOperationException) { failed = true; }
        Assert(failed, "disconnect must terminate ongoing CLI jobs");
        Environment.SetEnvironmentVariable("POPGLOT_FAKE_SCENARIO", null);
    }
    private static async Task DisconnectQueued()
    {
        var profile = FakeProfile(EngineExecutionKind.OmpRpc);
        ProfileManager.SaveCliProfile(profile, null, true);
        Environment.SetEnvironmentVariable("POPGLOT_FAKE_SCENARIO", "hang");
        var stream = CliTranslationExecutor.Stream(profile, "hello", "en", "zh", null, CancellationToken.None);
        ProfileManager.DisableCliProfile(profile.Id);
        var failed = false;
        try { await stream.Completion.WaitAsync(TimeSpan.FromSeconds(5)); } catch (InvalidOperationException) { failed = true; }
        Assert(failed, "disconnect must fence a request even before its worker starts");
        Environment.SetEnvironmentVariable("POPGLOT_FAKE_SCENARIO", null);
    }
    private static async Task Live(string tool)
    {
        Environment.SetEnvironmentVariable("POPGLOT_FAKE_PROTOCOL", null);
        Environment.SetEnvironmentVariable("POPGLOT_FAKE_SCENARIO", null);
        var entry = CliDiscovery.Discover(tool).First();
        var kind = tool == "codex" ? EngineExecutionKind.CodexAppServer : EngineExecutionKind.OmpRpc;
        var connection = new CliConnectionSettings { ExecutablePath = entry.ExecutablePath, Enabled = true };
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        using var backend = CliTranslationExecutor.CreateBackend(kind, connection);
        var status = await backend.CheckAccountAsync(timeout.Token);
        var models = await backend.ListModelsAsync(timeout.Token);
        Console.WriteLine($"LIVE {tool}: state={status.State}, models={models.Count}, version={connection.ExpectedVersion}");
        if (backend is OmpRpcBackend ompBackend)
        {
            var providers = await ompBackend.ListLoginProvidersAsync(timeout.Token);
            Assert(providers.Count > 0, "installed OMP must return login providers");
            Console.WriteLine($"LIVE OMP: login providers={providers.Count}; authenticated={providers.Count(p => p.Authenticated)}; Antigravity listed={providers.Any(p => p.Id == "google-antigravity")}");
        }
        Assert(models.Count > 0, "no available models");
        var model = tool == "codex" ? models.FirstOrDefault(m => m.IsDefault) ?? models[0] :
            models.FirstOrDefault(m => m.Provider == "zhipu-coding-plan" && m.Id == "glm-4.7") ?? models[0];
        connection.ModelId = model.Id; connection.UpstreamProviderId = model.Provider;
        var profile = new ProviderProfile { Id = "live-" + tool, Name = tool, ExecutionKind = EngineExecutionKindNames.Format(kind),
            CliConnection = connection, TextModel = model.Id, SupportsVision = false };
        var response = await CliTranslationExecutor.Stream(profile, "Hello world", "en", "zh", null, timeout.Token).Completion;
        Assert(!response.Result.IsPartial && response.Result.Warnings.Count == 0 && !string.IsNullOrWhiteSpace(response.Result.TranslatedText), "real translation must complete");
        Console.WriteLine($"LIVE {tool}: {response.Result.TranslatedText} ({response.ElapsedMs} ms)");
        Console.WriteLine($"LIVE {tool}: preparation={response.CliDiagnostics?.RequestPreparationMs} ms; submit-to-first-text={response.CliDiagnostics?.FirstProtocolDeltaMs - response.CliDiagnostics?.RequestPreparationMs} ms");
    }
    private static async Task ProbeOmp()
    {
        Environment.SetEnvironmentVariable("POPGLOT_FAKE_PROTOCOL", null);
        Environment.SetEnvironmentVariable("POPGLOT_FAKE_VERSION", null);
        var entry = CliDiscovery.Discover(CliDiscovery.OmpToolId).First();
        var connection = new CliConnectionSettings { ExecutablePath = entry.ExecutablePath, ExpectedVersion = "stale-saved-version", Enabled = true };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        using var backend = new OmpRpcBackend(connection);
        var providers = await backend.ListLoginProvidersAsync(timeout.Token);
        var models = await backend.ListModelsAsync(timeout.Token);
        Assert(providers.Count > 0 && models.Count > 0 && connection.ExpectedVersion != "stale-saved-version", "actual RPC handshake and catalogs must work with old saved metadata");
        Assert(backend.PromptCount == 0, "probe never sends text for inference");
        Console.WriteLine($"OMP PROBE: observed={connection.ExpectedVersion}; providers={providers.Count}; models={models.Count}; inference prompts=0");
    }
    private static int FakeServer(bool omp)
    {
        var scenario = Environment.GetEnvironmentVariable("POPGLOT_FAKE_SCENARIO");
        var instructions = "";
        if (omp)
        {
            var args = Environment.GetCommandLineArgs();
            var index = Array.IndexOf(args, "--system-prompt");
            if (index >= 0) instructions = File.ReadAllText(args[index + 1]);
        }
        string? line;
        while ((line = Console.ReadLine()) is not null)
        {
            var root = JsonDocument.Parse(line).RootElement;
            var id = root.TryGetProperty("id", out var i) ? i.Clone() : default;
            var method = root.TryGetProperty(omp ? "type" : "method", out var m) ? m.GetString() : "";
            if (id.ValueKind == JsonValueKind.Undefined) continue;
            void Reply(object? data) => Emit(omp ? new { id, type = "response", command = method, success = true, data } : (object)new { id, result = data });
            switch (method)
            {
                case "initialize": Reply(new { userAgent = "fixture" }); break;
                case "config/read": Reply(new { config = new { mcp_servers = new { } } }); break;
                case "account/read": Reply(new { account = new { type = "chatgpt" }, requiresOpenaiAuth = true }); break;
                case "model/list":
                    if (scenario == "capability_matrix")
                    {
                        Reply(new
                        {
                            data = new object[]
                            {
                                new { model = "custom-codex-none", displayName = "Custom None", isDefault = true, supportedReasoningEfforts = new[] { "none", "low" } },
                                new { model = "gpt-5.1", displayName = "GPT-5.1 Low Only", isDefault = false, supportedReasoningEfforts = new[] { "low" } },
                                new { model = "codex-unknown", displayName = "Unknown Metadata", isDefault = false },
                            }
                        });
                    }
                    else
                    {
                        Reply(new { data = new[] { new { model = "fixture", displayName = "fixture", isDefault = true } } });
                    }
                    break;
                case "get_available_models":
                    if (scenario == "capability_matrix")
                    {
                        Reply(new
                        {
                            models = new object[]
                            {
                                new { id = "omp-no-think", name = "No Think", provider = "fixture-provider", reasoning = false },
                                new { id = "omp-think-yes", name = "Think Yes", provider = "fixture-provider", reasoning = true },
                                new { id = "omp-unknown", name = "Unknown", provider = "fixture-provider" },
                            }
                        });
                    }
                    else
                    {
                        Reply(new { models = scenario == "login_input"
                            ? new[] { new { id = "authenticated-model", name = "Authenticated model", provider = "google-antigravity" },
                                new { id = "unlogged-model", name = "Unlogged model", provider = "signed-out" } }
                            : new[] { new { id = "fixture", name = "fixture", provider = "fixture-provider" } } });
                    }
                    break;
                case "get_login_providers": Reply(new { providers = new[] {
                    new { id = "google-antigravity", name = "Google Antigravity", available = true, authenticated = true },
                    new { id = "signed-out", name = "Other provider", available = true, authenticated = false },
                    new { id = "unavailable", name = "Unavailable", available = false, authenticated = false },
                    new { id = "anthropic", name = "Anthropic", available = true, authenticated = false } } }); break;
                case "login":
                    if (scenario == "login_preinput") { Emit(new { type = "extension_ui_request", id = "auth-ui", method = "input", title = "Account" }); break; }
                    Emit(new { type = "extension_ui_request", id = "auth-url", method = "open_url",
                        url = scenario == "login_unsafe" ? "https://accounts.google.com.evil.test/oauth" : "https://accounts.google.com/o/oauth2/v2/auth?state=fixture", instructions = "fixture device instructions" });
                    if (scenario is "login_hang" or "login_policy") { Thread.Sleep(30000); break; }
                    if (scenario == "login_input")
                    {
                        Emit(new { type = "extension_ui_request", id = "auth-ui", method = "input", title = "Paste callback" });
                        using var answer = JsonDocument.Parse(Console.ReadLine()!);
                        Assert(answer.RootElement.GetProperty("type").GetString() == "extension_ui_response" &&
                            answer.RootElement.GetProperty("id").GetString() == "auth-ui" &&
                            answer.RootElement.GetProperty("value").GetString() == "fixture-oauth-code", "OAuth callback matches UI request id");
                    }
                    if (scenario == "login_error") Emit(new { id, type = "response", command = "login", success = false, error = "fixture auth failure" });
                    else Reply(new { providerId = "google-antigravity" });
                    break;
                case "get_state": Reply(scenario == "incompatible_state" ? new { unsupported = true } : (object)new { dumpTools = scenario == "tools" ? new[] { new { name = "bash" } } : Array.Empty<object>() }); break;
                case "set_model": Reply(null); break;
                case "set_thinking_level":
                    if (scenario is "verify_auto_omits" or "capability_matrix")
                        throw new InvalidOperationException("auto or reasoning=false must not call set_thinking_level in this scenario");
                    Reply(null);
                    break;
                case "thread/start":
                    instructions = root.GetProperty("params").GetProperty("baseInstructions").GetString()!;
                    Assert(root.GetProperty("params").GetProperty("environments").GetArrayLength() == 0, "no environment");
                    Reply(new { thread = new { id = "thread" } }); break;
                case "turn/start": case "prompt":
                    if (scenario == "verify_auto_omits" && !omp &&
                        root.TryGetProperty("params", out var turnParams) &&
                        turnParams.TryGetProperty("effort", out _))
                    {
                        throw new InvalidOperationException("auto reasoning must omit turn/start.effort");
                    }
                    if (scenario == "capability_matrix" && !omp &&
                        root.TryGetProperty("params", out var capTurnParams) &&
                        capTurnParams.TryGetProperty("effort", out var capEffEl))
                    {
                        var sentEffort = capEffEl.GetString();
                        if (sentEffort is not ("none" or "low"))
                            throw new InvalidOperationException($"unexpected turn.effort={sentEffort}");
                    }
                    if (scenario == "crash") return 3;
                    Reply(omp ? null : new { turn = new { id = "turn" } });
                    if (scenario == "http_error")
                    {
                        Emit(new { type = "message_end", message = new { stopReason = "error", errorMessage = "HTTP 429 private-upstream-text" } });
                        Emit(new { type = "agent_end", isTerminal = true }); break;
                    }
                    if (scenario == "hang") { Thread.Sleep(30000); break; }
                    if (scenario == "late_error") { Emit(new { id, type = "response", command = "prompt", success = false, error = "fixture" }); break; }
                    var marker = System.Text.RegularExpressions.Regex.Match(instructions, @"PGMETA-[a-f0-9-]+").Value;
                    var metadata = "\n" + marker + "\n{\"explanation\":\"\",\"warnings\":[]}";
                    if (omp)
                    {
                        if (scenario == "multi_run") Emit(new { type = "agent_end", isTerminal = false });
                        var firstDelta = scenario == "explanation_disabled"
                            ? instructions.Contains("explanation must always be the empty string.", StringComparison.Ordinal)
                                ? "setting-observed" : "setting-missing"
                            : scenario == "wrong_language"
                                ? "Please restart the application before changing the translation settings again." : "你好，";
                        Emit(new { type = "message_update", assistantMessageEvent = new { type = "text_delta", delta = firstDelta } });
                        if (scenario is not ("wrong_language" or "explanation_disabled")) Emit(new { type = "message_update", assistantMessageEvent = new { type = "text_delta", delta = "世界" } });
                        Emit(new { type = "message_update", assistantMessageEvent = new { type = "text_delta", delta = metadata } });
                        Emit(new { type = "message_end", message = new { stopReason = scenario == "terminal_length" ? "length" : "stop" } });
                        if (scenario != "terminal_only") Emit(new { type = "agent_end", isTerminal = true });
                        if (scenario == "terminal_eof") return 0;
                        if (scenario == "legacy_terminal") break;
                        // A later prompt failure must override an earlier run end.
                        if (scenario is "terminal_error" or "terminal_aborted" or "terminal_wrong_id") Thread.Sleep(50);
                        if (scenario == "terminal_wrong_id") Emit(new { type = "prompt_result", id = "unrelated", agentInvoked = true, status = "completed" });
                        Emit(new { type = "prompt_result", id, agentInvoked = true,
                            status = scenario == "terminal_aborted" ? "aborted" : scenario is "terminal_error" or "terminal_wrong_id" ? "error" : "completed",
                            error = new { httpStatus = 429, message = "private-upstream-text", retryable = true }, sessionSettled = true });
                    }
                    else
                    {
                        Emit(new { method = "item/agentMessage/delta", @params = new { threadId = "thread", turnId = "turn", itemId = "answer", delta = "你好，" } });
                        Emit(new { method = "item/agentMessage/delta", @params = new { threadId = "thread", turnId = "turn", itemId = "answer", delta = "世界" } });
                        Emit(new { method = "item/agentMessage/delta", @params = new { threadId = "thread", turnId = "turn", itemId = "answer", delta = metadata } });
                        Emit(new { method = "turn/completed", @params = new { threadId = "thread", turn = new { id = "turn", status = "completed" } } });
                    }
                    break;
                default: Reply(null); break;
            }
        }
        return 0;
    }
    private static void Emit(object value) { Console.WriteLine(JsonSerializer.Serialize(value)); Console.Out.Flush(); }
}
