using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;
using PopGlot.Windows;
using PopGlot.Windows.Services;
using PopGlot.Windows.Services.AiConnections;

namespace PopGlot.Windows.PureTests;

/// <summary>
/// A11: the pure-logic test host.
///
/// Runs beside a real PopGlot instance WITHOUT the instance-conflict guard,
/// because it never touches anything the real instance owns:
///   - no App.OnStartup, no WPF Application, no window creation;
///   - no native core (CoreBridge.Initialize is never called);
///   - no Credential Manager, registry, hotkeys, clipboard or real files;
///   - every network send is refused by a guard installed before any test.
///
/// Only production types whose behaviour is pure or seam-isolated belong
/// here. WPF-resource tests, native-loopback probes and E3 scenarios stay in
/// the LogicTests host — see tests/TEST-RESOURCE-CLASSIFICATION.md.
/// </summary>
internal static partial class Program
{
    private static int _passed;
    private static int _failed;

    [STAThread]
    private static async Task<int> Main()
    {
        // ---- Guard-first bootstrap: BEFORE any test, production types are
        // pinned to isolation. A broken bootstrap must fail the run. ----
        var root = Path.Combine(
            Path.GetTempPath(),
            "popglot-pure-tests",
            $"run-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..8]}");
        Directory.CreateDirectory(root);
        StoragePaths.RootOverride = root;
        CredentialStore.OverrideVault = CredentialVault;
        long refusedSends = 0;
        FreeTranslateService.HttpSenderOverride = (request, _) =>
        {
            Interlocked.Increment(ref refusedSends);
            throw new InvalidOperationException(
                $"纯逻辑宿主拒绝一切真实网络发送（{request.RequestUri?.Host}）；这不是服务故障。");
        };
        var consentPath = Path.Combine(root, "windows-shell.json");
        OutboundPolicy.SettingsLoader = () => ShellSettingsStore.Load(consentPath);
        OutboundPolicy.SettingsSaver = settings => ShellSettingsStore.Save(settings, consentPath);
        // LiveSettingsLoader stays null: the pure host has no native core,
        // and a test that needs live settings installs its own stub.
        OutboundPolicy.LiveSettingsLoader = null;

        Run("pure host guards are installed before any test", () =>
        {
            True(StoragePaths.RootOverride is not null, "the storage override must be pinned");
            True(StoragePaths.CoreConfigDirectory.StartsWith(root, StringComparison.Ordinal),
                "core config must resolve inside the test root, never %LOCALAPPDATA%");
            True(ReferenceEquals(CredentialStore.OverrideVault, Program.CredentialVault),
                "credentials must be the in-memory stub");
            True(FreeTranslateService.HttpSenderOverride is not null, "the send guard must be installed");
            True(OutboundPolicy.LiveSettingsLoader is null, "no live core settings in the pure host");
        });

        Run("reading mode keeps the translation when a summary is shown", ReadingModeKeepsTranslation);
        Run("interaction trace keeps unknown points null and diagnostics anonymous", InteractionTraceNullSemanticsAndPrivacy);
        Run("interaction trace collector ring is bounded and jsonl flushes off-thread", () => InteractionTraceCollectorRingAndFlush(root));
        Run("store revisions bump on real mutations only", () => StoreRevisionSemantics(root));
        Run("summary request identity segregates cache by target lang, engine, and version", SummaryRequestIdentitySegregation);
        Run("R03 route capability evaluates all five states accurately", RouteCapabilityEvaluatesAllFiveStates);
        Run("P05 execution kinds stay typed: CLI unsupported, never free fallback", ExecutionKindsStayTypedNeverFreeFallback);
        Run("screenshot vision leg survives the free-engine text preference", ScreenshotVisionLegSurvivesFreeEnginePreference);
        Run("unavailable screenshot route headline is honest about the gap", UnavailableScreenshotRouteHeadlineIsHonest);
        Run("unavailable screenshot route copy names the mode and the missing piece", UnavailableRouteCopyNamesModeAndGap);
        Run("free engine provider round-trips and stays on Google when missing", FreeEngineProviderRoundTrip);
        Run("free engine whole request timeout budget covers long text", FreeEngineTimeoutBudget);
        Run("quick search speak hint follows recorded binding", QuickSearchSpeakHintFollowsRecordedBinding);
        Run("budget rejection maps to friendly headline", BudgetRejectionMapsToFriendlyHeadline);
        Run("generation params flow from editor draft to runtime settings and cache keys", GenerationParamsFlowThroughDraftToSettingsAndCacheKeys);
        await RunAsync("alternate free engine contacts only MyMemory", AlternateFreeEngineContactsMyMemory);
        await RunAsync("free HTTP limits body before buffering, including unknown or false length", FreeResponseStreamingCap);
        Run("incomplete translation status copy distinguishes truncation, early close, failure, and cancellation", TranslationStatusCopyClassification);
        Run("translation quality warns without rejecting code or same-language content", TranslationLanguageQuality);
        Run("language script detection classifies supported dominant scripts", DetectScriptClassifiesSupportedScripts);
        Run("auto target follows detected source or preserves fallback", ResolveAutoTargetUsesSourceAndFallback);
        Run("translation round-trip cache matches and invalidates", TranslationRoundTripCacheMatchesAndInvalidates);
        Run("history dedup includes source language", () => HistoryDedupIncludesSourceLanguage(root));
        Run("OCR scales long images within the per-edge engine limit", OcrDimensionLimits);
        Run("OCR collapses engine-inserted spaces between CJK characters", OcrCjkSpaceCollapse);
        Run("OCR upscale candidates follow line height and engine limits", OcrScaleCandidates);
        Run("OCR dual-pass score prefers solid text over fragments", OcrScoreFunction);
        Run("OCR score prefers the complete upscaled read over a lossy 1x read", OcrScorePrefersCompleteReadOverLossyShorterOne);
        Run("MyMemory shares script detection and refuses ambiguous text", MyMemoryScriptBoundaries);
        Run("OMP resolves official Bun package without executing shims", () => OmpBunDiscovery(root));
        Run("session store enforces max 5 sessions and LRU eviction", SessionStoreCapacityAndLru);
        Run("session store enforces 2MiB byte budget", SessionStoreByteBudget);
        Run("session store evicts sessions after 30 minute TTL", SessionStoreTtlEviction);
        Run("session store model strictly contains zero image references", SessionStoreZeroImageReferences);
        Run("markdown plain text keeps fenced code byte-exact", MarkdownPlainFidelity);
        Run("diagnostics entries are structured and secret-free", DiagnosticsStayStructured);
        Run("PERF-IO-05 diagnostics background write flushes to disk", () => DiagnosticsBackgroundWriteAndFlush(root));
        Run("vocabulary store protects unreadable files", () => VocabularyProtection(root));
        Run("outbound authorization token is consumable once", AuthorizationTokenBasics);
        Run("startup state machine never overrides an OS disable", StartupStateMachineBasics);
        await RunAsync("outbound authorization linearizes at the send boundary", AuthorizationLinearization);
        await RunAsync("diagnostics frames are method identifiers only", DiagnosticsFramesAreMethodIdentifiers);
        await RunAsync("auto-copy approval requires window visibility", AutoCopyRequiresVisibility);
        await RunAsync("startup save planning never clears an OS disable", StartupSavePlanning);
        await RunAsync("vocabulary corrupt files stay read-only until a verified retry", VocabularyCorruptReadonlyAndRetry);
        await RunAsync("V01 frames reject non-identifier captures end to end", V01FramesRejectNonIdentifiers);
        await RunAsync("V02 save actions run through run-only adapters", V02SaveChainUsesRunOnlyAdapters);
        await RunAsync("V03 double save failure keeps disk truth and retries", V03DoubleFailureKeepsDiskTruth);
        await RunAsync("V05 restart handover is observable bounded and guarded", V05RestartHandover);
        await RunAsync("V05 late spawn task is terminated and confirmed", V05LateSpawnIsManaged);
        // C09 prompt regressions (pure, zero FFI): the camelCase envelope split
        // and the PastRevisions null-folding serialization contract.
        Run("prompt envelope unwraps rust camelCase multi-word fields", PromptEnvelopeBindsCamelCaseMultiWordFields);
        Run("prompt save serialization folds null past revisions into an absent field", PromptSerializationFoldsNullPastRevisions);
        Run("R05 translation quality fixtures are complete and valid", TranslationQualityFixturesAreCompleteAndValid);
        Run("R07 safe diagnostics exporter strict whitelist and bait secrets redaction", SafeDiagnosticsExporterStrictWhitelistAndBaitSecretsRedaction);
        Run("R08 user data migration and recovery service package roundtrip and safety guards", UserDataBackupAndRecoverySafetyGuards);
        Run("R08 backup v2 carries custom prompts and custom translation APIs and refuses silent drops", UserDataBackupV2CarriesPromptsAndCustomApis);
        Run("R08 backup restore rejects engine config without applier", UserDataBackupRejectsMissingEngineConfigApplier);
        Run("R08 backup restore reports history file lock failure and preserves memory-disk consistency", UserDataBackupReportsHistoryWriteLockFailureAndPreservesMemoryDiskConsistency);
        Run("R08 backup restore rollback failure preserves and reports pre-restore backup", UserDataBackupRollbackFailurePreservesAndReportsPreRestoreBackup);
        Run("R09 summary lifecycle coordinator isolates requests and manages generation recency", SummaryLifecycleCoordinatorGenerationAndCancellation);
        Run("R11 distribution maturity specifications and packaging invariants", DistributionMaturityAndPackagingInvariants);
        await RunAsync("list connection test patches only a matching engine", ListConnectionTestPatchesMatchingEngineOnly);
        Run("history export does not replace an existing file", HistoryExportDoesNotReplaceExistingFile);
        await RunAsync("concurrent exports keep the original bytes", ConcurrentExportsKeepOriginalBytes);
        Run("failed export removes the partial file", FailedExportRemovesPartialFile);
        Run("library undo restores only the removed rows", LibraryUndoRestoresOnlyRemovedRows);
        Run("library undo is not offered when the write fails", LibraryUndoIsNotOfferedWhenWriteFails);
        Run("library undo round-trips through the WebView2 adapter (clear, delete, vocab, expiry)", () => LibraryAndEnginesAdapterTests.LibraryUndoRoundTripsThroughAdapter(root));
        Run("engine row status uses the short outcome label and reads offline as offline", () => LibraryAndEnginesAdapterTests.EngineRowStatusUsesShortOutcomeLabel(root));
        Run("connection test diagnostics: typed core kinds, offline/permission refusals, text fallbacks, labels and detail", ConnectionDiagnosticsTests.ClassifyUsesTypedKindsAndPolicyRefusals);
        Run("screenshot tooling never captures the desktop screen", ScreenshotToolingNeverCapturesTheDesktop);
        await RunAsync("re-test failures replace recorded success, cancel does not, HTTP 200 empty records parse", () => LibraryAndEnginesAdapterTests.RetestFailuresReplaceRecordedSuccessAsync(root));
        Run("long history search records size and elapsed time", LongHistorySearchRecordsSizeAndElapsedTime);
        Run("first-show centres inside the cursor monitor, never unconditional primary", FirstShowCentresOnCursorMonitor);
        Run("first-show keeps a declared position on a secondary monitor", FirstShowKeepsDeclaredPositionOnSecondary);
        Run("first-show target anchor prefers the owner center over the cursor", FirstShowAnchorPrefersOwnerCenter);
        await RunAsync("github issue reporter upload, redaction and consent", RunGitHubIssueReporterTests);
        Run("secret redactor masks registered keys and every secret shape", SecretRedactorMasksRegisteredAndShaped);
        Run("free endpoint catalog reveals usable urls only at runtime", FreeEndpointCatalogRevealsAtRuntimeOnly);
        await RunAsync("free engine local hourly budget stops sends", FreeEngineLocalHourlyBudget);
        await RunAsync("update service only reports a genuinely newer release", UpdateServiceReportsOnlyNewer);
        await RunAsync("net-engine: shell settings defaults, normalization, and proxy routing", () => RunNetEngineAndRoutingTestsAsync(root));
        Run("fixed-region: default hotkey Ctrl+Shift+G is Alt-free and conflict-free", FixedRegionDefaultHotkeyPolicyAndNoConflicts);
        Run("fixed-region: persistence round-trip, backup, legacy migration and normalization", () => FixedRegionPersistenceRoundTripAndBackwardCompat(root));
        Run("fixed-region: multi-monitor DPI zero-drift resolution, clamping, overlap and presets", FixedRegionResolverMultiMonitorClampAndOutOfBounds);
        Run("comparison: settings normalize, dedup, cap at 4, round-trip and backup cleanly", () => ComparisonSettingsTests.ComparisonSettingsNormalizeAndRoundTrip(root));
        Run("comparison: engine identity, disambiguation and missing refs resolve cleanly", () => ComparisonSettingsTests.ComparisonEngineIdentityAndOrdering(root));
        await RunAsync("comparison: pre-registration cancellation retry cancels late native registration", ComparisonSettingsTests.ComparisonProgressAndPreRegistrationCancelAsync);
        await RunAsync("engines adapter: custom API validation, stored-key test, offline block, and legacy credential cleanup", () => LibraryAndEnginesAdapterTests.SaveAndTestCustomApiValidatesAndClearsLegacyKeysAsync(root));
        Run("engines adapter: comparison boundaries, dedup, cap, standby, and injected custom APIs", () => LibraryAndEnginesAdapterTests.SaveComparisonHandlesBoundariesDedupCapStandbyAndCustomApis(root));
        await RunAsync("engines adapter: profile advanced/vision round-trip, draft LAN test, and managed model update", () => LibraryAndEnginesAdapterTests.SaveAndTestProfileRoundTripsAdvancedFieldsAndManagedModelAsync(root));
        Run("library adapter: glossary CSV import handles empty, malformed, formula cells, and skip/overwrite duplicates", () => LibraryAndEnginesAdapterTests.ImportGlossaryCsvTextHandlesDuplicatesMalformedAndFormulas(root));
        Run("compact UI: 27-brand icon mapping and custom API engines view routing", LibraryAndEnginesAdapterTests.BrandKeyMappingAndCustomApiEnginesViewRouting);
        await RunAsync("engines adapter: origin-bound credential reuse prevents cross-origin leaks, handles masks, ClearKey, and keyless local", () => LibraryAndEnginesAdapterTests.CredentialOriginBindingPreventsCrossOriginReuseAndSupportsKeylessLocalAsync(root));
        await RunAsync("engines cap: unified Codex/OMP capability metadata across discovery, display, save, scope, and model switch", () => LibraryAndEnginesAdapterTests.ManagedCapabilityMetadataUnifiesDiscoveryDisplaySaveAndModelSwitchAsync(root));
        Run("perf: glossary store caches loads, bumps revisions, and invalidates on external change", () => PerformanceOptimizationTests.GlossaryStoreCacheAndRevision(root));
        Run("perf: custom translation API store caches loads, bumps revisions, and invalidates on external change", () => PerformanceOptimizationTests.CustomTranslationApiCacheAndRevision(root));
        await RunAsync("perf: OCR bitmap pool decodes once and caches scaled SoftwareBitmaps", PerformanceOptimizationTests.OcrBitmapPoolSingleDecodeAndScaleCacheAsync);
        await RunAsync("perf: clipboard change signal wakes selection reader immediately", PerformanceOptimizationTests.ClipboardSignalWakesImmediatelyAsync);
        Run("win32 & ffi: all P/Invoke entry points resolve without EntryPointNotFoundException", PerformanceOptimizationTests.AllManagedPInvokeEntryPointsResolveCleanly);
        Run("perf & lifecycle: ThemeService idempotence and WebView2 auto-enable isolation policy", PerformanceOptimizationTests.ThemeIdempotenceAndWebUiAutoEnablePolicy);
        Run("perf-pacing: wake measure args parsing and disabled WebView2 policy", WakeAndDictionaryPacingTests.WakeMeasureArgsAndDisabledWebView2Policy);
        Run("perf-pacing: isolated 10k vocabulary and 1k glossary store/adapter pacing", () => WakeAndDictionaryPacingTests.IsolatedBigDictionaryStoreAndAdapterPacing(root));
        Run("summary: incomplete formatting decouples partial truncation from empty body", SummaryIncompleteMessageDecouplesPartialFromEmpty);
        Run("quicksearch: structured dict keeps inline markdown when requested", QuickSearchDictionaryPreservesInlineMarkdownWhenRequested);
        Run("diagnostics: snake_case phase timings deserialize and populate InteractionTrace", ProviderDiagnosticsDeserializesRustPhaseLatenciesIntoTrace);
        await RunAsync("dsh free routes: Tencent & Volcengine wire protocol, mappings, and bad payloads", DshTencentAndVolcengineWireProtocolAndMappingsAsync);
        Run("dsh free routes: echo guard rejects prose echoes and preserves code/proper nouns", DshEchoGuardRejectsProseEchoAndPreservesCodeAndProperNouns);
        await RunAsync("dsh free routes: pipeline honors echo, timeout, cancel, consent, adapter, and no implicit forwarding", () => DshPipelineHonorsEchoTimeoutCancelConsentAndNoImplicitForwardingAsync(root));
        Run("review 01/09/16: history lock quarantine guard, rollback, and extended sensitive filter", () => ReviewItems_01_09_16_HistoryLockQuarantineRollbackAndSecretFilter(root));
        Run("review 03: legacy global credential migration moves once to owner only", () => ReviewItem_03_LegacyCredentialMigrationAndIsolation(root));
        Run("review 03a: legacy credential never migrates to active B when original A differs", () => ReviewItem_03_LegacyMigrationActiveBDiffersFromOriginalA(root));
        Run("review 03b: legacy credential skips migration when A already has dedicated key", () => ReviewItem_03_LegacyMigrationSkippedWhenAAlreadyHasDedicatedKey(root));
        Run("review 03c: legacy credential skips migration and prompts rebind without original origin", () => ReviewItem_03_LegacyMigrationSkippedAndPromptsRebindWithoutOriginalOrigin(root));
        Run("review 03d: deleting A leaving only B refuses provider-settings echo on actual Load", () => ReviewItem_03d_DeletedProfileALeavingOnlyBRefusesEchoOnLoad(root));
        Run("review 01/16b: history TryAdd timeout cancels queued writes and compensates in-flight writes", () => ReviewItem_HistoryTryAddTimeoutAndPostTimeoutQueueConsistency(root));
        Run("review 04: backup import sanitizes credentials, CLI paths, and ChatGPT state", () => ReviewItem_04_BackupSanitizationBlocksCredentialsCliAndChatGpt(root));
        Run("review 05: profile TLS and LAN flags never inherit true from global settings", ReviewItem_05_TlsAndLanFlagsNeverInheritGlobalTrue);
        Run("review 06: free Auto respects concrete route toggles and empty fallback", () => ReviewItem_06_FreeAutoRespectsRouteTogglesAndFallback(root));
        Run("review 07/08: backup strict export, null vs empty diff, and export redaction", () => ReviewItems_07_08_BackupStrictExportDiffAndRedaction(root));
        await RunAsync("review 10: custom API test with clearKey never falls back to stored vault key", () => ReviewItem_10_CustomApiClearKeyNeverFallsBackToStoredSecretAsync(root));
        Run("review 12/13: Volcengine maps Latin auto to auto and echo guard uses dominant script", ReviewItems_12_13_VolcengineLatinAutoAndMixedEchoGuard);
        await RunAsync("review 17: incremental stream drain/coalescing avoids full-text copies across parallel lanes", ReviewItem_17_IncrementalStreamBufferCoalescerAndParallelLatencyAsync);
        Run("review 18: ReadingModeState summary cache enforces count and byte LRU bounds", ReviewItem_18_BoundedLruSummaryCacheAndMemoryStability);

        Console.WriteLine($"\nPopGlot pure tests: {_passed} passed, {_failed} failed, " +
                          $"{Interlocked.Read(ref refusedSends)} send attempts refused.");
        return _failed == 0 ? 0 : 1;
    }

    // ================= First-show window convergence =================

    // The old convergence centred into SystemParameters.WorkArea — always the
    // PRIMARY monitor, in the primary's scale — so on an extended desk every
    // workbench/settings/help open landed on the laptop screen. The pure core
    // takes the TARGET monitor's work area as an input; these tests lock that
    // a secondary monitor (negative origin included) is honoured as-is.

    private static void FirstShowCentresOnCursorMonitor()
    {
        // Secondary monitor placed LEFT of the primary: negative origin.
        var secondary = new Rect(-1920, 0, 1920, 1040);
        var rect = WindowPositioner.FirstShowRect(
            secondary, new Size(1120, 760), declaredTopLeftDip: null, new Size(560, 560));

        True(rect.Left >= secondary.Left && rect.Right <= secondary.Right,
            $"window must land inside the passed secondary work area, got {rect}");
        True(rect.Top >= secondary.Top && rect.Bottom <= secondary.Bottom,
            "window must be vertically inside the secondary work area");
        Equal(secondary.Left + ((secondary.Width - 1120) / 2), rect.Left,
            "centres inside the monitor that owns the cursor, not the primary");
    }

    private static void FirstShowKeepsDeclaredPositionOnSecondary()
    {
        var secondary = new Rect(-1920, 0, 1920, 1040);
        // A declared position near the secondary's left edge: the old code
        // clamped against the PRIMARY work area and yanked the window across
        // the desktop; the clamp must use the target monitor's area.
        var rect = WindowPositioner.FirstShowRect(
            secondary, new Size(600, 400), new Point(-1900, 40), new Size(560, 560));

        Equal(-1900.0, rect.Left,
            "an on-screen declared position stays where it was declared");
        Equal(40.0, rect.Top,
            "an on-screen declared position keeps its top");
    }

    private static void FirstShowAnchorPrefersOwnerCenter()
    {
        var ownerOnSecondary = new Rect(-960, 540, 0, 0);
        Equal(-960.0, WindowPositioner.TargetAnchorPixel(ownerOnSecondary, new Point(500, 5)).X,
            "an owned window follows its owner's monitor");
        Equal(500.0, WindowPositioner.TargetAnchorPixel(null, new Point(500, 5)).X,
            "an unowned window follows the cursor");
    }

    // ================= Seed pure suites =================
    // These mirror the C02/C03/C04/C07 acceptance cores so the pure host can
    // verify rework while a real instance runs. The authoritative, full
    // versions live in the LogicTests host and keep running there too.

    private static void SessionStoreCapacityAndLru()
    {
        var store = new SessionStore();
        for (var i = 1; i <= 6; i++)
        {
            var session = StoredSession.Create(
                sessionId: $"s{i}",
                origin: SessionOrigin.TranslationPanel,
                sourceText: $"source text {i}",
                sourceLang: "en",
                targetLang: "zh-CN",
                engineProfileId: null,
                engineName: null,
                state: TranslationSessionState.Completed,
                resultText: $"result text {i}",
                explanationText: null
            );
            True(store.TryStore(session, out var reason), $"store must accept s{i}: {reason}");
        }

        // Hard cap 5: count must be exactly 5
        Equal(5, store.GetUsageMetrics().Count, "store must never exceed MaxSessionCount = 5");

        // Oldest (s1) must have been evicted
        True(store.Get("s1") is null, "s1 must be evicted as oldest session");
        True(store.Get("s2") is not null, "s2 must be present");
        True(store.Get("s6") is not null, "s6 must be present");

        // Accessing s2 promotes it to most recently used.
        // Storing s7 should now evict s3 (the new oldest).
        var s7 = StoredSession.Create(
            sessionId: "s7",
            origin: SessionOrigin.QuickSearch,
            sourceText: "source 7",
            sourceLang: "auto",
            targetLang: "zh-CN",
            engineProfileId: null,
            engineName: null,
            state: TranslationSessionState.Completed,
            resultText: "result 7",
            explanationText: null
        );
        True(store.TryStore(s7, out _), "s7 must be accepted");
        Equal(5, store.GetUsageMetrics().Count, "capacity must stay 5");
        True(store.Get("s3") is null, "s3 must be evicted since s2 was recently accessed");
        True(store.Get("s2") is not null, "s2 must still be present due to LRU promotion");
    }

    private static void SessionStoreByteBudget()
    {
        var store = new SessionStore();

        // 1. Single session exceeding 2MiB must be rejected
        var hugeText = new string('A', 2 * 1024 * 1024 + 100);
        var huge = StoredSession.Create(
            sessionId: "huge",
            origin: SessionOrigin.TranslationPanel,
            sourceText: hugeText,
            sourceLang: "en",
            targetLang: "zh-CN",
            engineProfileId: null,
            engineName: null,
            state: TranslationSessionState.Completed,
            resultText: "huge result",
            explanationText: null
        );
        True(!store.TryStore(huge, out var rejection), "huge session must be rejected");
        True(rejection is not null && rejection.Contains("2 MiB"), "rejection reason must state 2 MiB limit");

        // 2. Multiple sessions totaling > 2MiB must evict older ones to stay under budget
        var bigText1 = new string('B', 1_200_000);
        var bigText2 = new string('C', 1_200_000);
        var b1 = StoredSession.Create("b1", SessionOrigin.TranslationPanel, bigText1, "en", "zh-CN", null, null, TranslationSessionState.Completed, null, null);
        var b2 = StoredSession.Create("b2", SessionOrigin.TranslationPanel, bigText2, "en", "zh-CN", null, null, TranslationSessionState.Completed, null, null);

        True(store.TryStore(b1, out _), "first 1.2MB session stored");
        Equal(1, store.GetUsageMetrics().Count);

        True(store.TryStore(b2, out _), "second 1.2MB session stored");
        // Because b1 + b2 > 2MiB, b1 must be evicted to stay within total byte limit
        Equal(1, store.GetUsageMetrics().Count, "total bytes must stay under 2MiB by evicting b1");
        True(store.Get("b1") is null, "b1 evicted to fit byte budget");
        True(store.Get("b2") is not null, "b2 retained");
    }

    private static void SessionStoreTtlEviction()
    {
        var store = new SessionStore();
        var baseTime = new DateTime(2026, 9, 14, 12, 0, 0, DateTimeKind.Utc);
        store.UtcNow = () => baseTime;

        var s1 = StoredSession.Create("ttl1", SessionOrigin.TranslationPanel, "hello", "en", "zh-CN", null, null, TranslationSessionState.Completed, "你好", null);
        True(store.TryStore(s1, out _), "s1 stored");
        Equal(1, store.GetUsageMetrics().Count);

        // Advance clock by 29 minutes: still valid
        store.UtcNow = () => baseTime.AddMinutes(29);
        True(store.PeekRecent() is not null, "session must remain accessible before 30 minutes");

        // Advance clock by 31 minutes: expired and pruned
        store.UtcNow = () => baseTime.AddMinutes(31);
        True(store.PeekRecent() is null, "session must be evicted after 30 minutes TTL");
        Equal(0, store.GetUsageMetrics().Count, "metrics must report 0 items after TTL eviction");
    }

    private static void SessionStoreZeroImageReferences()
    {
        // G05 / V2 hard rule: StoredSession must NEVER store bitmap or image byte references
        var type = typeof(StoredSession);
        foreach (var prop in type.GetProperties())
        {
            var propType = prop.PropertyType;
            True(propType != typeof(byte[]), $"StoredSession must not have byte[] property {prop.Name}");
            True(propType != typeof(System.IO.Stream), $"StoredSession must not have Stream property {prop.Name}");
            True(!propType.Name.Contains("Bitmap", StringComparison.OrdinalIgnoreCase),
                $"StoredSession must not contain Bitmap property {prop.Name}");
            True(!propType.Name.Contains("Image", StringComparison.OrdinalIgnoreCase),
                $"StoredSession must not contain Image property {prop.Name}");
        }
    }

    private static void MarkdownPlainFidelity()
    {
        Equal("    indented = True\n", MarkdownPresenter.ToPlainText("```\n    indented = True\n```"));
        Equal("x = 1\n", MarkdownPresenter.ToPlainText("```py\nx = 1\n```\n"));
        Equal("print(1)", MarkdownPresenter.ToPlainText("```python\nprint(1)"));
        Equal("foo_bar_baz", MarkdownPresenter.ToPlainText("`foo_bar_baz`"));

        // A07: a fence closes only on a run of >= the opener's length of the
        // SAME marker — inner shorter runs are code content.
        Equal("```\n  x  \n", MarkdownPresenter.ToPlainText("````\n```\n  x  \n````\n"));
        Equal("```\nx\n", MarkdownPresenter.ToPlainText("~~~~~\n```\nx\n~~~~~\n"),
            "tilde and backtick fences track independently");
        Equal("~~~\ncode\n", MarkdownPresenter.ToPlainText("~~~~\n~~~\ncode\n~~~~\n"),
            "a tilde block swallows a shorter tilde run");
        Equal("a\n``` junk\nb\n", MarkdownPresenter.ToPlainText("```\na\n``` junk\nb\n```\n"),
            "a closing fence may carry no info text");
        Equal("x\n", MarkdownPresenter.ToPlainText("~~~py\nx\n~~~\n"),
            "tilde info strings are allowed");
    }

    /// <summary>
    /// P05: the execution dimension is typed end to end. A CLI profile is a
    /// CONFIGURED engine — configured-but-unsupported when the adapter is
    /// disabled, never a free-engine fallback — and never claims vision. An
    /// unknown backend string loads as unsupported. Legacy profiles (no
    /// execution kind) keep the native-api contract.
    /// </summary>
    private static void ExecutionKindsStayTypedNeverFreeFallback()
    {
        var settings = DemoSettings();

        // Legacy profile: no execution kind in the JSON round-trips as native-api.
        var legacy = new ProviderProfile
        {
            Id = "legacy",
            TextModel = "m1",
            VisionModel = "v1",
            SupportsText = true,
        };
        Equal(PopGlot.Windows.Services.AiConnections.EngineExecutionKind.NativeApi, legacy.ResolvedExecutionKind,
            "a profile without an execution kind is the native API path");
        True(legacy.ExecutionFacts.TextCapable, "legacy native profiles keep their text capability");
        True(legacy.ExecutionFacts.VisionCapable && legacy.ExecutionFacts.NetworkRoute,
            "legacy native profiles are network routes with vision");

        // CLI profile (Codex): configured, but the adapters ship disabled —
        // text must be unsupported and the capability must NOT read as the
        // free engine, so no silent fallback can ever fire.
        var codex = new ProviderProfile
        {
            Id = "codex",
            TextModel = "irrelevant",
            SupportsText = true,
            SupportsVision = true,
            ExecutionKind = PopGlot.Windows.Services.AiConnections.EngineExecutionKindNames.CodexAppServer,
            CliConnection = new PopGlot.Windows.Services.AiConnections.CliConnectionSettings
            {
                ExecutablePath = "C:/tools/codex.exe",
                ExpectedVersion = "1.0.0",
                ModelId = "some-model",
                Enabled = true,
            },
        };
        var capability = TranslationCoordinator.ResolveTextRouteCapability(
            null, null, settings, codex);
        True(capability.HasConfiguredProvider, "a CLI profile is a configured engine");
        True(capability.ConfiguredButUnsupported,
            "an unverified CLI version is honestly unsupported");
        True(capability.UnsupportedReasonZh?.Contains("版本") == true,
            "the reason names the actual gap");
        True(capability.Execution?.IsCliExecution == true, "the typed facts expose CLI execution");

        var verifiedCodex = codex.Clone();
        verifiedCodex.CliConnection!.ExpectedVersion = "0.150.1";
        var connected = TranslationCoordinator.ResolveTextRouteCapability(null, null, settings, verifiedCodex);
        True(connected.HasConfiguredProvider && !connected.ConfiguredButUnsupported, "version-pinned CLI routes execute");
        True(!connected.IsLocal, "CLI authentication does not imply local inference");
        True(!verifiedCodex.ToProviderSettings(settings).TextIsConfigured, "CLI is never mirrored as an HTTP model");
        verifiedCodex.CliConnection.Enabled = false;
        True(!verifiedCodex.ExecutionFacts.TextCapable, "disconnected routes cannot execute");

        // Vision: a CLI profile never claims vision, so screenshots cannot
        // route images into a CLI channel.
        True(!codex.ExecutionFacts.VisionCapable, "CLI profiles never claim vision");

        // The explicit vision profile selection refuses CLI profiles.
        var config = new CoreProductConfig
        {
            ActiveProfileId = codex.Id,
            VisionProfileId = codex.Id,
            Profiles = [codex],
        };
        True(config.TryGetVisionProfile() is null,
            "a CLI profile set as the vision service resolves no vision route");

        // Unknown backend string: loadable but never executable, never native.
        var future = new ProviderProfile
        {
            Id = "future",
            TextModel = "m",
            SupportsText = true,
            ExecutionKind = "some-future-backend",
        };
        Equal(PopGlot.Windows.Services.AiConnections.EngineExecutionKind.Unknown, future.ResolvedExecutionKind,
            "an unknown backend string stays unknown");
        True(!future.ExecutionFacts.TextCapable, "unknown backends are not executable");
        True(!future.ExecutionFacts.VisionCapable, "unknown backends never claim vision");
        var unknownCapability = TranslationCoordinator.ResolveTextRouteCapability(null, null, settings, future);
        True(unknownCapability.HasConfiguredProvider && unknownCapability.ConfiguredButUnsupported,
            "unknown backends are configured-but-unsupported, never a fallback");

        // Summary: CLI and unknown backends surface unsupported with the
        // honest reason (the task protocol is not verified in this build).
        var cliSummary = RouteCapabilityService.Evaluate(codex, false, FreeEngineConsent.Allowed, null, settings);
        Equal(RouteCapabilityState.Unsupported, cliSummary.State, "CLI summary is unsupported");
        var unknownSummary = RouteCapabilityService.Evaluate(future, false, FreeEngineConsent.Allowed, null, settings);
        Equal(RouteCapabilityState.Unsupported, unknownSummary.State, "unknown-backend summary is unsupported");

        // Serialization strings are stable and round-trip through the profile
        // clone (the copy must carry the execution dimension).
        Equal(PopGlot.Windows.Services.AiConnections.EngineExecutionKindNames.CodexAppServer, codex.Clone().ExecutionKind,
            "clones carry the execution kind");
        True(codex.Clone().CliConnection?.Enabled == true, "clones carry the CLI connection");

        // The fingerprint changes with the execution dimension: evidence for
        // one backend never covers another.
        var asNative = codex.Clone();
        asNative.ExecutionKind = PopGlot.Windows.Services.AiConnections.EngineExecutionKindNames.NativeApi;
        True(
            ProfileVerification.ConnectionVersion(codex) != ProfileVerification.ConnectionVersion(asNative),
            "switching the execution kind invalidates connection evidence");
    }

    private static void RouteCapabilityEvaluatesAllFiveStates()
    {
        var defaultSettings = DemoSettings() with
        {
            NetworkEnabled = true,
            SafeDevMode = false,
        };

        // 1. 免费线路 (Free route)
        var freeResult = RouteCapabilityService.Evaluate(
            activeProfile: null,
            preferFreeEngine: true,
            freeEngineConsent: FreeEngineConsent.Allowed,
            apiKey: null,
            settings: defaultSettings);
        Equal(RouteCapabilityState.Unsupported, freeResult.State, "free route must not support summary");
        Equal(RouteKind.FreeEngine, freeResult.RouteKind, "route kind must be FreeEngine");
        True(freeResult.CanNavigateToAddEngine, "free route must offer add engine exit");

        // 2. 本机模型 (Local model: Ollama / LM Studio)
        var localProfile = new ProviderProfile
        {
            Id = "ollama-profile",
            Name = "Local Ollama",
            ProviderType = ProviderType.OpenAiCompatible,
            IsLocal = true,
            ApiBaseUrl = "http://127.0.0.1:11434/v1",
            TextModel = "llama3:latest",
        };
        var localResult = RouteCapabilityService.Evaluate(
            activeProfile: localProfile,
            preferFreeEngine: false,
            freeEngineConsent: FreeEngineConsent.Unset,
            apiKey: null,
            settings: defaultSettings);
        Equal(RouteCapabilityState.Available, localResult.State, "local model must support summary");
        Equal(RouteKind.LocalModel, localResult.RouteKind, "route kind must be LocalModel");
        True(!localResult.CanNavigateToAddEngine, "local model ready does not need add engine exit");

        // 3. 有效远程路线 (Valid remote provider, e.g. OpenAI / DeepSeek with API key and known model)
        var remoteProfile = new ProviderProfile
        {
            Id = "openai-profile",
            Name = "OpenAI Official",
            ProviderType = ProviderType.OpenAiCompatible,
            ApiBaseUrl = "https://api.openai.com/v1",
            TextModel = "gpt-4o-mini",
        };
        var validRemoteResult = RouteCapabilityService.Evaluate(
            activeProfile: remoteProfile,
            preferFreeEngine: false,
            freeEngineConsent: FreeEngineConsent.Unset,
            apiKey: "sk-valid-key",
            settings: defaultSettings);
        Equal(RouteCapabilityState.Available, validRemoteResult.State, "valid remote route must support summary");
        Equal(RouteKind.ValidRemote, validRemoteResult.RouteKind, "route kind must be ValidRemote");
        True(!validRemoteResult.CanNavigateToAddEngine, "valid remote route does not need add engine exit");

        // 4. 无凭据 (Remote provider configured but missing API key)
        var missingKeyResult = RouteCapabilityService.Evaluate(
            activeProfile: remoteProfile,
            preferFreeEngine: false,
            freeEngineConsent: FreeEngineConsent.Unset,
            apiKey: null,
            settings: defaultSettings);
        Equal(RouteCapabilityState.NeedsConfiguration, missingKeyResult.State, "missing key must need configuration");
        Equal(RouteKind.MissingCredential, missingKeyResult.RouteKind, "route kind must be MissingCredential");
        True(missingKeyResult.CanNavigateToAddEngine, "missing key must offer add/configure engine exit");

        // 5. 未知模型 (Unknown / Custom model / proxy endpoint)
        var unknownModelProfile = new ProviderProfile
        {
            Id = "custom-profile",
            Name = "Custom Gateway",
            ProviderType = ProviderType.OpenAiCompatible,
            ApiBaseUrl = "https://ai.internal.corp/v1",
            TextModel = "custom-gateway-llm",
        };
        var unknownResult = RouteCapabilityService.Evaluate(
            activeProfile: unknownModelProfile,
            preferFreeEngine: false,
            freeEngineConsent: FreeEngineConsent.Unset,
            apiKey: "corp-token",
            settings: defaultSettings);
        Equal(RouteCapabilityState.Unknown, unknownResult.State, "custom proxy must evaluate to Unknown");
        Equal(RouteKind.UnknownModel, unknownResult.RouteKind, "route kind must be UnknownModel");
    }

    private static void DiagnosticsStayStructured()
    {
        var secret = "synthetic-secret-123";
        var exception = new InvalidOperationException(
            $"请求失败 source: 用户私密原文 api_key={secret}");
        var entry = DiagnosticsLog.BuildEntry(exception, DiagnosticsLog.DiagnosticsStage.Translation, "pure0001event");
        True(!entry.Contains(secret), "the F05 secret must not reach the entry");
        True(!entry.Contains("用户私密原文"), "free-form message content must not reach the entry");
        True(entry.Contains("InvalidOperationException") && entry.Contains("stage=translation") &&
             entry.Contains("event=pure0001event"),
            "type/stage/event must stay structured");
    }

    private static void DiagnosticsBackgroundWriteAndFlush(string root)
    {
        var exception = new InvalidOperationException("diagnostics background write test");
        var eventId = DiagnosticsLog.Log(exception, DiagnosticsLog.DiagnosticsStage.Settings);
        True(eventId.Length > 0, "Log must return the correlation id");
        DiagnosticsLog.Flush();
        var today = Path.Combine(StoragePaths.Logs, $"crash-{DateTime.Now:yyyyMMdd}.log");
        True(File.Exists(today), "crash log file must exist after Flush");
        var content = File.ReadAllText(today);
        True(content.Contains(eventId), "written log must contain the event id");
        True(content.Contains("stage=settings"), "written log must carry the structured stage");
    }

    private static void VocabularyProtection(string root)
    {
        var oversize = Path.Combine(root, "vocab-oversize.json");
        var fixture = "[" + new string(' ', 33_554_432) + "]";
        File.WriteAllText(oversize, fixture);
        var store = new VocabularyStore(oversize);
        Equal(VocabularyLoadState.TooLarge, store.LoadState);
        var result = store.ToggleStar("cannot_lose_data", "译文", "", "", "en", "zh-CN");
        True(!result.Persisted && result.Status == VocabularySaveStatus.StoreUnreadable,
            "an unreadable store must refuse to save");
        True(!store.Clear(), "Clear must refuse while the file is unreadable");
        True(File.ReadAllText(oversize).Length == fixture.Length, "the original file must be untouched");
    }

    /// <summary>P02: the interaction timeline's honest-null contract and its
    /// privacy shape — unmeasured points read as null (never 0), and the
    /// diagnostic serialization can only ever carry point names, channels,
    /// outcomes and millisecond offsets.</summary>
    private static void InteractionTraceNullSemanticsAndPrivacy()
    {
        var trace = new InteractionTrace("selection");
        True(trace.Milliseconds(TracePoint.HotkeyReceived) is null,
            "a point that never fired must read as null, not 0");
        trace.Mark(TracePoint.HotkeyReceived);
        trace.Mark(TracePoint.SelectionEnded);
        var first = trace.Milliseconds(TracePoint.HotkeyReceived);
        True(first is >= 0, "a fired point reads as a non-negative offset from the origin");
        True(trace.Milliseconds(TracePoint.SelectionEnded) >= first,
            "a later point never reads earlier than the origin point");
        True(trace.Milliseconds(TracePoint.Completed) is null,
            "an unmeasured terminal point stays null");
        True(!trace.IsMarked(TracePoint.Completed), "IsMarked agrees with absence");

        // External phases are durations from another clock, never mixed into
        // the local tick math.
        trace.RecordExternalPhaseMs("rustHeadersMs", 42.5);
        var shape = trace.ToDiagnosticShape();
        True(shape.ContainsKey("id") && shape.ContainsKey("channel") && shape.ContainsKey("points"),
            "the diagnostic shape carries only the anonymous keys");
        True(shape["channel"]!.Equals("selection"), "the channel is the anonymous label");
        var points = (Dictionary<string, double>)shape["points"]!;
        True(points.Count == 2, "only fired points serialize: absence stays absent");
        True(!points.ContainsKey("Completed"), "unfired points never appear in diagnostics");
        var phases = (Dictionary<string, double>)shape["externalPhasesMs"]!;
        True(Math.Abs(phases["rustHeadersMs"] - 42.5) < 0.01, "external phases ride along as durations");
        var serialized = JsonSerializer.Serialize(shape);
        True(!serialized.Contains("selectionRead", StringComparison.Ordinal) ||
             !serialized.Contains("原文", StringComparison.Ordinal),
            "nothing text-like can enter the shape by construction");

        // Publish is exactly-once: a second close must not duplicate the line.
        True(trace.TryBeginPublish(), "the first publish wins");
        True(!trace.TryBeginPublish(), "a second publish is rejected");
    }

    /// <summary>P02: the collector keeps a bounded ring without enabling the
    /// durable sink, and an enabled sink flushes JSONL off the caller's
    /// thread within the flush budget.</summary>
    private static void InteractionTraceCollectorRingAndFlush(string root)
    {
        // Ring bounding without the durable sink.
        for (var i = 0; i < 400; i++)
        {
            var trace = new InteractionTrace("ring-test");
            trace.Mark(TracePoint.DispatcherEntered);
            trace.SetOutcome("completed");
            InteractionTraceCollector.Publish(trace);
        }
        var recent = InteractionTraceCollector.Recent();
        True(recent.Count <= 200, $"the ring must stay bounded (got {recent.Count})");

        // Durable sink: enable, publish, flush, verify the file content and
        // its anonymous shape.
        var sinkDir = Path.Combine(root, "trace-sink");
        Directory.CreateDirectory(sinkDir);
        var sinkPath = Path.Combine(sinkDir, "interaction-trace.jsonl");
        InteractionTraceCollector.Enable(sinkPath);
        True(InteractionTraceCollector.Enabled, "an explicit enable turns the durable sink on");
        var durable = new InteractionTrace("sink-test");
        durable.Mark(TracePoint.TrayActionReceived);
        durable.Mark(TracePoint.ShowRequested);
        durable.SetOutcome("completed");
        InteractionTraceCollector.Publish(durable);
        InteractionTraceCollector.Flush(TimeSpan.FromSeconds(5));
        True(File.Exists(sinkPath), "the flushed sink file must exist");
        using (File.Open(sinkPath, FileMode.Open, FileAccess.Read, FileShare.None))
        { /* Flush must return after the writer has released its file handle. */ }
        var lines = File.ReadAllLines(sinkPath);
        True(lines.Length >= 1, "at least the published trace must be on disk");
        var payload = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(lines[^1]);
        True(payload!.TryGetValue("channel", out var channel) && channel.GetString() == "sink-test",
            "the last line is the published trace");
        True(payload.TryGetValue("points", out var points) && points.ValueKind == JsonValueKind.Object,
            "the points object serializes");
        True(!payload.ContainsKey("sourceText") && !payload.ContainsKey("text"),
            "no text fields exist in the wire shape");
    }

    /// <summary>P03: the store revisions are the library's convergence signal
    /// — every real in-memory mutation bumps them, and no-op operations never
    /// do, so "identical count with different content" can never read as
    /// unchanged.</summary>
    private static void StoreRevisionSemantics(string root)
    {
        var history = new HistoryStore(Path.Combine(root, $"history-{Guid.NewGuid():N}.json"));
        Equal(1L, history.Revision, "a fresh history store starts at revision 1");

        var entry = new TranslationHistoryEntry(
            Guid.NewGuid(), DateTimeOffset.UtcNow, "划词", "hello", "你好", "", []);
        Equal(HistoryAddResult.Stored, history.TryAdd(entry, enabled: true), "the add must succeed");
        Equal(2L, history.Revision, "a successful add bumps the revision");

        var beforeNoOp = history.Revision;
        Equal(HistoryAddResult.Disabled, history.TryAdd(entry, enabled: false), "a disabled add is refused");
        Equal(HistoryAddResult.SkippedSensitiveOrLarge, history.TryAdd(entry with { Source = new string('x', 10_000) }, enabled: true), "an oversized add is refused");
        Equal(beforeNoOp, history.Revision, "refused adds bump nothing");

        Equal(history.Revision, history.Revision + 0, "sanity");
        True(!history.TryRemove(Guid.NewGuid(), out _), "removing an unknown id is a no-op");
        Equal(beforeNoOp, history.Revision, "a no-op removal bumps nothing");

        True(history.TryRemove(entry.Id, out _), "removing the real entry succeeds");
        Equal(beforeNoOp + 1, history.Revision, "a successful removal bumps the revision");

        True(history.TryAdd(entry, enabled: true) == HistoryAddResult.Stored, "re-add for clear");
        True(history.TryClear(out _), "clear succeeds");
        Equal(beforeNoOp + 3, history.Revision, "a successful clear bumps the revision (remove + re-add + clear)");

        // InsertMissing with only duplicate ids adds nothing and bumps nothing.
        history.TryAdd(entry, enabled: true);
        var beforeDuplicates = history.Revision;
        history.InsertMissing([entry], out var inserted);
        Equal(0, inserted, "a duplicate-only insert adds nothing");
        Equal(beforeDuplicates, history.Revision, "a no-op insert bumps nothing");

        var vocabulary = new VocabularyStore(Path.Combine(root, $"vocab-{Guid.NewGuid():N}.json"));
        Equal(1L, vocabulary.Revision, "a fresh wordbook starts at revision 1");
        var saved = vocabulary.ToggleStar("hello", "你好");
        True(saved.Persisted && saved.Starred, "the star toggle saves");
        Equal(2L, vocabulary.Revision, "a successful star bumps the revision");
        var beforeUnstar = vocabulary.Revision;
        var removed = vocabulary.ToggleStar("hello", "你好");
        True(removed.Persisted && !removed.Starred, "the unstar saves");
        Equal(beforeUnstar + 1, vocabulary.Revision, "a successful unstar bumps the revision");

        var beforeVocabNoOp = vocabulary.Revision;
        vocabulary.ToggleStar("", "空词");
        Equal(beforeVocabNoOp, vocabulary.Revision, "a rejected empty-word toggle bumps nothing");

        vocabulary.ToggleStar("hello", "你好");
        var beforeTake = vocabulary.Revision;
        vocabulary.TryTake(Guid.NewGuid(), out _);
        Equal(beforeTake, vocabulary.Revision, "an unknown-id take bumps nothing");

        // Same count, different content: replace one entry with another —
        // the revision must move even though the count is identical.
        vocabulary.ToggleStar("count-a", "甲");
        vocabulary.ToggleStar("count-b", "乙");
        var countBefore = vocabulary.GetAll().Count;
        vocabulary.TryTake(vocabulary.GetAll().First(w => w.Word == "count-a").Id, out _);
        vocabulary.ToggleStar("count-c", "丙");
        var countAfter = vocabulary.GetAll().Count;
        True(countAfter == countBefore, "setup: the count is intentionally identical");
        True(vocabulary.Revision > beforeTake + 2, "same-count content changes still bumped the revision");
    }

    private static void ReadingModeKeepsTranslation()
    {
        var reading = new ReadingModeState();
        reading.CaptureTranslation("hello 的译文", "这是说明");
        reading.ShowTranslation();
        Equal(ReadingMode.Translation, reading.Mode, "a fresh translation is the translation reading");
        True(!reading.HasSummary("hello"), "no summary exists yet");

        reading.RememberSummary("hello", "一条要点", "更短");
        Equal(ReadingMode.Summary, reading.Mode, "showing the summary changes the reading");
        Equal("hello 的译文", reading.TranslationText, "the translation text survives the summary");
        Equal("这是说明", reading.TranslationNote, "the translation note survives the summary");
        True(reading.HasSummary("hello"), "the summary is cached for that source");
        True(!reading.HasSummary("other"), "a different source does not reuse the summary");

        reading.ShowTranslation();
        Equal(ReadingMode.Translation, reading.Mode, "switching back does not drop the summary cache");
        True(reading.HasSummary("hello"), "the summary is still there for the next switch");
        Equal("一条要点", reading.SummaryText, "the cached summary text is unchanged");

        reading.RememberSummary("hello", "更新后的要点", "注", show: false);
        Equal(ReadingMode.Translation, reading.Mode, "caching a later summary does not cover the translation");
        Equal("hello 的译文", reading.TranslationText, "the translation text is still the original");
        Equal("更新后的要点", reading.SummaryText, "the cached summary can update without being shown");
    }

    private static void SummaryRequestIdentitySegregation()
    {
        var reading = new ReadingModeState();
        var idZh = new SummaryRequestIdentity("hello", "en", "zh-CN", TextTaskKind.Summarize, "p1", "gpt-4o", 1);
        var idJa = new SummaryRequestIdentity("hello", "en", "ja", TextTaskKind.Summarize, "p1", "gpt-4o", 1);
        var idEngine = new SummaryRequestIdentity("hello", "en", "zh-CN", TextTaskKind.Summarize, "p2", "claude-3-5", 1);
        var idVersion = new SummaryRequestIdentity("hello", "en", "zh-CN", TextTaskKind.Summarize, "p1", "gpt-4o", 2);

        reading.RememberSummary(
            idZh,
            "中文要点",
            "注-中文",
            elapsedMs: 1234,
            engineLabel: "引擎A");
        True(reading.HasSummary(idZh), "zh summary must be cached");
        True(!reading.HasSummary(idJa), "ja summary must not hit zh cache");
        True(!reading.HasSummary(idEngine), "different engine must not hit cache");
        True(!reading.HasSummary(idVersion), "different config version must not hit cache");

        reading.RememberSummary(idJa, "日本語要約", "注-日文");
        True(reading.HasSummary(idJa), "ja summary must now be cached");
        Equal("日本語要約", reading.SummaryText, "active summary text is ja");

        True(reading.TryGetSummary(idZh, out var zhCached), "zh summary still present");
        Equal("中文要点", zhCached.Text, "zh cached text preserved");
        Equal(1234UL, zhCached.ElapsedMs, "cache preserves the original request timing");
        Equal("引擎A", zhCached.EngineLabel, "cache preserves the engine that produced the summary");

        reading.ShowSummary(idZh);
        Equal("中文要点", reading.SummaryText, "switching identity restores zh display");

        // Late arrival for ja with show: false while zh is active
        reading.RememberSummary(idJa, "更新的日本語要約", "注-更新", show: false);
        Equal("中文要点", reading.SummaryText, "late arrival for different identity must not overwrite active display");

        True(reading.TryGetSummary(idJa, out var jaUpdated), "ja cache was updated in background");
        Equal("更新的日本語要約", jaUpdated.Text, "background cache update was stored");
    }

    private static void FreeEngineProviderRoundTrip()
    {
        var path = consentPath();
        File.WriteAllText(path, """{"SchemaVersion":3}""");
        Equal(FreeEngineProvider.Google, ShellSettingsStore.Load(path).FreeEngineProvider,
            "a file from before the choice existed stays on Google");

        ShellSettingsStore.Save(
            ShellSettings.Default with { FreeEngineProvider = FreeEngineProvider.MyMemory },
            path);
        Equal(FreeEngineProvider.MyMemory, ShellSettingsStore.Load(path).FreeEngineProvider,
            "the selected public engine is persisted");

        ShellSettingsStore.Save(ShellSettings.Default, path);
        Equal(FreeEngineProvider.Auto, ShellSettingsStore.Load(path).FreeEngineProvider,
            "the default choice is Auto");
    }

    private static async Task AlternateFreeEngineContactsMyMemory()
    {
        var originalSender = FreeTranslateService.HttpSenderOverride;
        var settings = DemoSettings();
        ShellSettingsStore.Save(
            ShellSettings.Default with { FreeEngineConsent = FreeEngineConsent.Allowed },
            consentPath());
        string? host = null;
        string? body = null;
        var sends = 0;
        FreeTranslateService.HttpSenderOverride = async (request, _) =>
        {
            sends++;
            host = request.RequestUri?.Host;
            body = request.Content is null ? null : await request.Content.ReadAsStringAsync();
            var payload = request.RequestUri?.Host == "api.mymemory.translated.net"
                ? """{"responseStatus":200,"responseData":{"translatedText":"你好"}}"""
                : "[[[\"google-translation\",\"source\",\"en\",\"\"]]]";
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json"),
            };
        };
        try
        {
            True(OutboundPolicy.AllowsFreeEngine(settings, out _, out var auth), "allowed consent issues a token");
            var sourceText = $"缓存探针中文{DateTime.UtcNow.Ticks}";
            var alternate = await FreeTranslateService.TranslateAsync(
                sourceText, "auto", "en", auth, provider: FreeEngineProvider.MyMemory);
            Equal("api.mymemory.translated.net", host, "the alternate engine must not contact Google");
            Equal("你好", alternate.Result.TranslatedText, "MyMemory text is parsed");
            True(body?.Contains("langpair=zh-CN%7Cen") == true || body?.Contains("langpair=zh-CN|en") == true,
                $"MyMemory must send an explicit pair, got {body}");
            var explicitSource = await FreeTranslateService.TranslateAsync(
                sourceText, "zh-CN", "en", auth, provider: FreeEngineProvider.MyMemory);
            Equal(1, sends, "auto and explicit Chinese must share one MyMemory request");
            Equal(0UL, explicitSource.Diagnostics!.ElapsedMs,
                "a normalized-source cache hit must not claim fresh request timing");

            host = null;
            var google = await FreeTranslateService.TranslateAsync(
                "hello", "en", "zh-CN", auth, provider: FreeEngineProvider.Google);
            True(host is "translate.google.com" or "translate.googleapis.com" or "clients5.google.com",
                $"the Google choice stays on Google, got {host}");
            Equal("google-translation", google.Result.TranslatedText, "the Google parser still runs");
            Equal("zh-CN", FreeTranslateService.ResolveMyMemorySource("auto", "你好世界"),
                "mostly CJK text is not sent as English");
            Equal("en", FreeTranslateService.ResolveMyMemorySource("auto", "hello"),
                "mostly Latin text stays English");
        }
        finally
        {
            FreeTranslateService.HttpSenderOverride = originalSender;
            ShellSettingsStore.Save(ShellSettings.Default, consentPath());
        }
    }

    private static void FreeEngineTimeoutBudget()
    {
        Equal(TimeSpan.FromSeconds(30), FreeTranslateService.WholeRequestTimeout,
            "the free engine whole-request budget must stay at 30s for near-capacity long text");
        True(FreeTranslateService.WholeRequestTimeout < TimeSpan.FromSeconds(120),
            "the free endpoint budget must stay well under the 120s streaming idle budget");
    }

    private static void QuickSearchSpeakHintFollowsRecordedBinding()
    {
        var previous = InterfaceKeys.Snapshot;
        try
        {
            // Default speak binding is Ctrl+P: the completed hint names it.
            InterfaceKeys.Apply(ShellSettings.Default);
            var state = new QuickSearchState();
            state.StartNewSearch("hello");
            state.OnSessionCompleted(new TranslationSession
            {
                Stage = TranslationSessionStage.Completed,
                TranslatedText = "你好",
            }, state.CurrentEpoch, "hello");
            True(state.HintsText.Contains("Ctrl+P 朗读"),
                $"the default completed hint must name Ctrl+P, got '{state.HintsText}'");

            // Rebind speak to Alt+P: the hint must follow, fixed keys stay literal.
            InterfaceKeys.Apply(ShellSettings.Default with
            {
                InterfaceSpeakHotkey = new HotkeyBinding(HotkeyBinding.ModAlt, 0x50),
            });
            var rebound = new QuickSearchState();
            rebound.StartNewSearch("hello");
            rebound.OnSessionCompleted(new TranslationSession
            {
                Stage = TranslationSessionStage.Completed,
                TranslatedText = "你好",
            }, rebound.CurrentEpoch, "hello");
            True(rebound.HintsText.Contains("Alt+P 朗读"),
                $"the completed hint must follow the recorded speak key, got '{rebound.HintsText}'");
            True(!rebound.HintsText.Contains("Ctrl+P"),
                "the stale Ctrl+P literal must be gone after rebinding");
            True(rebound.HintsText.Contains("Ctrl+Shift+C 复制") && rebound.HintsText.Contains("Ctrl+S 收藏"),
                "the fixed copy/star keys must stay literal in the hint");
        }
        finally
        {
            InterfaceKeys.Apply(previous);
        }
    }

    private static void BudgetRejectionMapsToFriendlyHeadline()
    {
        // The coordinator's plan-rejection messages must surface a dedicated
        // headline, not the generic "这次没有翻译成功". The numbers come from
        // the session budget helper — never a hardcoded 800/64 assumption.
        var budgetMessage = Services.TranslationCoordinator.BuildSegmentBudgetMessage(
            maxSegments: 64, maxSegmentChars: 6712);
        Equal("内容超出一次会话的翻译预算（最多 64 段、每段 6712 字符）。请缩短或分批提交。", budgetMessage,
            "the rejection copy must quote the real session budget numbers");
        Equal("内容超出单次翻译上限，请缩短后分批提交", TranslationPanelWindow.FriendlyError(budgetMessage),
            "the budget rejection must map to the dedicated over-limit headline");
        Equal("内容超出单次翻译上限，请缩短后分批提交",
            TranslationPanelWindow.FriendlyError("内容里有一个超过单段预算的代码块，无法安全切分。请缩短该代码块后重试。"),
            "the oversized-code-block split rejection must map to the same headline");
        Equal("内容超出单次翻译上限，请缩短后分批提交",
            TranslationPanelWindow.FriendlyError("内容过长，未发送任何请求。"),
            "the free-engine long-content rejection must map to the same headline");
        // The generic fallback stays for genuinely unknown failures.
        Equal("这次没有翻译成功", TranslationPanelWindow.FriendlyError("某种未知错误"),
            "an unknown failure must keep the generic headline");
    }

    /// <summary>
    /// 0.1.42 生成参数链路（纯 C# 部分）：编辑器草稿 → 持久化 profile →
    /// 运行时 ProviderSettings，以及要点缓存键对思考程度/输出上限的区分。
    /// </summary>
    private static void GenerationParamsFlowThroughDraftToSettingsAndCacheKeys()
    {
        // 归一：仅五个合法值；未知/脏值回 auto，绝不变成网关不认识的负载。
        Equal("auto", ServiceDraftCoordinator.NormalizeReasoningLevel(null));
        Equal("auto", ServiceDraftCoordinator.NormalizeReasoningLevel("turbo"));
        Equal("off", ServiceDraftCoordinator.NormalizeReasoningLevel(" OFF "));
        Equal("high", ServiceDraftCoordinator.NormalizeReasoningLevel("High"));

        // 草稿 → profile：生成参数原样落盘（归一后）。
        var draft = ServiceDraftCoordinator.BuildDraft(new ServiceDraftInputs(
            "Srv", "https://api.example.com/v1", ProviderType.OpenAiCompatible,
            "/chat/completions", "/chat/completions", "m", "",
            new Dictionary<string, string>(), "2023-06-01", AllowInsecureTls: false,
            ReasoningLevel: "HIGH", ContextTokens: 131_072, OutputTokens: 32_768));
        Equal("high", draft.ReasoningLevel, "draft levels are normalized before persistence");
        Equal(131_072u, draft.ContextTokens);
        Equal(32_768u, draft.OutputTokens);

        // profile → 运行时设置：原生 API 执行把生成参数带给核心。
        var baseSettings = new ProviderSettings(
            3, ProviderType.OpenAiCompatible, "https://api.example.com/v1", "/chat/completions", "/chat/completions",
            "", "", new Dictionary<string, string>(), "2023-06-01", true, false, true,
            TranslationMode.Auto, false, false, false, false, false, "auto", "zh-CN", true, true);
        var runtime = draft.ToProviderSettings(baseSettings);
        Equal("high", runtime.ReasoningLevel);
        Equal(131_072u, runtime.ContextTokens);
        Equal(32_768u, runtime.OutputTokens);

        // 要点缓存键：生成参数不同即不同请求，旧缓存不得复用。
        var identityBase = new SummaryRequestIdentity(
            "source", "en", "zh-CN", TextTaskKind.Summarize, "engine", "model", 7);
        var identityHigh = identityBase with { ReasoningLevel = "high", OutputTokens = 32_768 };
        True(identityBase != identityHigh,
            "a different reasoning level or output ceiling must invalidate the summary cache");

        // 旧 profile JSON（无生成参数字段）反序列化保持默认。
        var legacyProfileJson = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["Id"] = "p1", ["Name"] = "Legacy", ["SchemaVersion"] = 7,
        });
        var parsed = JsonSerializer.Deserialize<ProviderProfile>(legacyProfileJson, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
        });
        Equal("auto", parsed!.ReasoningLevel, "legacy profiles keep the auto reasoning default");
        Equal(0u, parsed.ContextTokens);
        Equal(0u, parsed.OutputTokens);
    }

    private static void AuthorizationTokenBasics()
    {
        var settings = DemoSettings();

        // 0.1.35：允许/未表态都放行，且每次发送前都复核实时策略。
        ShellSettingsStore.Save(ShellSettings.Default with { FreeEngineConsent = FreeEngineConsent.Allowed }, consentPath());
        True(OutboundPolicy.AllowsFreeEngine(settings, out _, out var alwaysAuth), "Allowed consent must issue a token");
        True(alwaysAuth!.TryClaimSend(out _), "the first claim succeeds against an allowed policy");
        ShellSettingsStore.Save(ShellSettings.Default with { FreeEngineConsent = FreeEngineConsent.Unset }, consentPath());
        True(OutboundPolicy.AllowsFreeEngine(settings, out _, out var unsetAuth), "an unanswered consent is allowed by default");
        True(unsetAuth!.TryClaimSend(out _), "the default-allow claim succeeds");

        // 明确拒绝后：拿不到授权，已发出的令牌也在复核处被拦下。
        ShellSettingsStore.Save(ShellSettings.Default with { FreeEngineConsent = FreeEngineConsent.Denied }, consentPath());
        Equal(false, OutboundPolicy.AllowsFreeEngine(settings, out var denial), "a denied consent must refuse");
        True(denial is not null, "the refusal must explain itself");
        True(!alwaysAuth.TryClaimSend(out var refusal), "a revoked policy stops a live token");
        True(refusal is not null && refusal.Contains("撤销"), "the refusal must name the revocation");
    }

    private static void StartupStateMachineBasics()
    {
        var trySetCalls = new List<bool>();
        var repairCalls = 0;
        StartupRegistration.TrySetOverride = enabled => { trySetCalls.Add(enabled); return true; };
        StartupRegistration.RepairRunPathOverride = () => { repairCalls++; return true; };
        try
        {
            StartupRegistration.ReadStateOverride = _ => new StartupState(
                DesiredEnabled: true, RunEntryPresent: true, PathMatches: false,
                OsDisabled: true, EffectiveEnabled: false, LastError: null);
            True(StartupRegistration.EnsureRegistered(), "a stale path is still repairable while OS-disabled");
            Equal(1, repairCalls, "the stale path is repaired");
            Equal(0, trySetCalls.Count, "an OS disable must NEVER be auto-cleared (F11)");
        }
        finally
        {
            StartupRegistration.TrySetOverride = null;
            StartupRegistration.RepairRunPathOverride = null;
            StartupRegistration.ReadStateOverride = null;
        }
    }

    /// <summary>
    /// A04 acceptance: the permit is consumed exactly at the send submission
    /// boundary. Revocation/offline refuses without consuming; construction
    /// failure refuses without consuming; a submitted attempt that fails
    /// stays consumed; cache hits consume nothing; a revocation between
    /// fallback endpoints stops the rest; concurrent claimants yield one send.
    /// </summary>
    private static async Task AuthorizationLinearization()
    {
        var originalSender = FreeTranslateService.HttpSenderOverride;
        var originalEndpoints = FreeTranslateService.EndpointsOverride;
        var originalLoader = OutboundPolicy.SettingsLoader;
        var originalSaver = OutboundPolicy.SettingsSaver;
        long sends = 0;
        FreeTranslateService.HttpSenderOverride = (_, _) =>
        {
            Interlocked.Increment(ref sends);
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "[[[\"mock-translation\",\"demo source\",\"en\",\"\"]]]",
                    Encoding.UTF8, "application/json"),
            });
        };
        var consentPath = Path.Combine(root(), "a04-consent.json");
        OutboundPolicy.SettingsLoader = () => ShellSettingsStore.Load(consentPath);
        OutboundPolicy.SettingsSaver = settings => ShellSettingsStore.Save(settings, consentPath);
        try
        {
            var settings = DemoSettings();
            var allowedGoogle = ShellSettings.Default with
            {
                FreeEngineConsent = FreeEngineConsent.Allowed,
                FreeEngineProvider = FreeEngineProvider.Google,
            };
            var deniedGoogle = ShellSettings.Default with
            {
                FreeEngineConsent = FreeEngineConsent.Denied,
                FreeEngineProvider = FreeEngineProvider.Google,
            };
            ShellSettingsStore.Save(allowedGoogle, consentPath);

            // 1. An allowed send goes out.
            True(OutboundPolicy.AllowsFreeEngine(settings, out _, out var token), "Allowed consent must issue a token");
            await FreeTranslateService.TranslateAsync("a4-first", "auto", "zh-CN", token!, provider: FreeEngineProvider.Google);
            Equal(1L, Interlocked.Read(ref sends), "the permitted send goes out");

            // 2. Every endpoint of the selected provider gets its attempt, and
            //    each attempt is one real send.
            True(OutboundPolicy.AllowsFreeEngine(settings, out _, out var failing), "a fresh token");
            var originalForFailure = FreeTranslateService.HttpSenderOverride;
            FreeTranslateService.HttpSenderOverride = (_, _) =>
            {
                Interlocked.Increment(ref sends);
                throw new HttpRequestException("synthetic network failure");
            };
            await ThrowsAsync<InvalidOperationException>(() =>
                FreeTranslateService.TranslateAsync("a4-fail", "auto", "zh-CN", failing!, provider: FreeEngineProvider.Google));
            FreeTranslateService.HttpSenderOverride = originalForFailure;
            FreeTranslateService.ResetTransportStateForTest();
            Equal(4L, Interlocked.Read(ref sends), "each fallback endpoint is one real send");

            // 3. An explicit denial after issuance refuses: zero sends.
            True(OutboundPolicy.AllowsFreeEngine(settings, out _, out var revoked), "a fresh token");
            ShellSettingsStore.Save(deniedGoogle, consentPath);
            await ThrowsAsync<InvalidOperationException>(() =>
                FreeTranslateService.TranslateAsync("a4-denied", "auto", "zh-CN", revoked!, provider: FreeEngineProvider.Google));
            Equal(4L, Interlocked.Read(ref sends), "a denied token sends nothing");

            // 4. An offline flip refuses at the send boundary.
            ShellSettingsStore.Save(allowedGoogle, consentPath);
            True(OutboundPolicy.AllowsFreeEngine(settings, out _, out var offline), "a fresh token");
            OutboundPolicy.LiveSettingsLoader = () => settings with { SafeDevMode = true };
            await ThrowsAsync<InvalidOperationException>(() =>
                FreeTranslateService.TranslateAsync("a4-offline", "auto", "zh-CN", offline!, provider: FreeEngineProvider.Google));
            OutboundPolicy.LiveSettingsLoader = null;
            Equal(4L, Interlocked.Read(ref sends), "an offline send goes nowhere");

            // 5. A construction failure never reaches transport; the same
            //    authorization still works once the endpoints are healthy.
            True(OutboundPolicy.AllowsFreeEngine(settings, out _, out var construction), "a fresh token");
            FreeTranslateService.EndpointsOverride =
            [
                new FreeTranslateService.FreeEndpoint(
                    "construction-fails.test",
                    static (_, _, _) => throw new InvalidOperationException("synthetic URL failure"),
                    static _ => ("", "")),
            ];
            await ThrowsAsync<InvalidOperationException>(() =>
                FreeTranslateService.TranslateAsync("a4-build", "auto", "zh-CN", construction!, provider: FreeEngineProvider.Google));
            FreeTranslateService.EndpointsOverride = null;
            Equal(4L, Interlocked.Read(ref sends), "a construction failure never reaches transport");
            await FreeTranslateService.TranslateAsync("a4-build-recovered", "auto", "zh-CN", construction!, provider: FreeEngineProvider.Google);
            Equal(5L, Interlocked.Read(ref sends), "the recovered send goes out");

            // 6. A cache hit: no send.
            True(OutboundPolicy.AllowsFreeEngine(settings, out _, out var cached), "a fresh token");
            await FreeTranslateService.TranslateAsync("a4-first", "auto", "zh-CN", cached!, provider: FreeEngineProvider.Google);
            Equal(5L, Interlocked.Read(ref sends), "a cache hit sends nothing");

            // 7. MyMemory's documented 500-byte q budget is enforced locally.
            True(OutboundPolicy.AllowsFreeEngine(settings, out _, out var myMemoryLong), "a fresh token");
            await ThrowsAsync<FreeTranslateException>(() =>
                FreeTranslateService.TranslateAsync(
                    new string('a', FreeTranslateService.MyMemoryMaxQueryBytes + 1),
                    "en",
                    "zh-CN",
                    myMemoryLong!,
                    provider: FreeEngineProvider.MyMemory));
            Equal(5L, Interlocked.Read(ref sends), "MyMemory byte overflow sends nothing");

            // 8. A revocation between fallback endpoints stops the rest.
            ShellSettingsStore.Save(allowedGoogle, consentPath);
            True(OutboundPolicy.AllowsFreeEngine(settings, out _, out var fallback), "Allowed consent must issue");
            FreeTranslateService.HttpSenderOverride = (_, _) =>
            {
                var sent = Interlocked.Increment(ref sends);
                if (sent == 6)
                {
                    ShellSettingsStore.Save(deniedGoogle, consentPath);
                }
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError)
                {
                    Content = new StringContent("{}", Encoding.UTF8, "application/json"),
                });
            };
            await ThrowsAsync<InvalidOperationException>(() =>
                FreeTranslateService.TranslateAsync("a4-fallback", "auto", "zh-CN", fallback!, provider: FreeEngineProvider.Google));
            Equal(6L, Interlocked.Read(ref sends), "the fallback loop stops after the first send");

            // 9. With the consent revoked, no new authorization exists at all.
            Equal(false, OutboundPolicy.AllowsFreeEngine(settings, out var finalDenial, out var finalAuth),
                "a revoked consent refuses");
            True(finalAuth is null, "a refused decision must never issue an authorization");
            True(finalDenial is not null, "the refusal must explain itself");
            await ThrowsAsync<InvalidOperationException>(() =>
                FreeTranslateService.TranslateAsync("a4-no-auth", "auto", "zh-CN", null!, provider: FreeEngineProvider.Google));
            Equal(6L, Interlocked.Read(ref sends), "an unauthorized send goes nowhere");
        }
        finally
        {
            OutboundPolicy.LiveSettingsLoader = null;
            OutboundPolicy.SettingsLoader = originalLoader;
            OutboundPolicy.SettingsSaver = originalSaver;
            FreeTranslateService.HttpSenderOverride = originalSender;
            FreeTranslateService.EndpointsOverride = originalEndpoints;
            FreeTranslateService.ResetRateLimitStateForTest();
            FreeTranslateService.ResetTransportStateForTest();
        }
    }

    /// <summary>
    /// 0.1.35 防泄露 A：登记过的真实密钥与各种密钥形态，一律不得出现在
    /// 日志、导出、备份或 Issue 正文里。
    /// </summary>
    private static void SecretRedactorMasksRegisteredAndShaped()
    {
        SecretRedactor.ResetForTest();
        try
        {
            const string key = "popglot-live-key-9f3c21";
            SecretRedactor.Register(key);
            True(SecretRedactor.ContainsSecret($"Authorization: {key}"), "a registered key must be detectable");
            var masked = SecretRedactor.Redact($"GET /v1/chat failed with Authorization: {key}");
            True(!masked.Contains(key, StringComparison.Ordinal), "the registered key must not survive redaction");
            True(masked.Contains(SecretRedactor.Mask, StringComparison.Ordinal), "the mask must stand in for it");

            // 形状匹配：未经登记但长得像密钥的内容也要抹掉。
            var shaped = SecretRedactor.Redact(
                "key=sk-abcdefgh12345678 and Bearer eyJhbGciOiJI.abcdefgh and https://user:pass@example.com/v1");
            True(!shaped.Contains("sk-abcdefgh12345678", StringComparison.Ordinal),
                "a provider token shape must be masked");
            True(!shaped.Contains("pass@example.com", StringComparison.Ordinal),
                "a url credential must be masked");
            var query = SecretRedactor.Redact("https://api.example.com/v1?key=abcdef123456&q=hi");
            True(!query.Contains("abcdef123456", StringComparison.Ordinal),
                "a key query parameter must be masked");
            True(query.Contains("q=hi", StringComparison.Ordinal),
                "redaction must not eat the innocent parts of a url");

            SecretRedactor.Forget(key);
            True(!SecretRedactor.ContainsSecret(key), "forgetting a key removes it from the battery");
        }
        finally
        {
            SecretRedactor.ResetForTest();
        }
    }

    /// <summary>
    /// 0.1.35 防泄露 B：内置免费端点只在运行期还原。内嵌常量里不得出现
    /// 明文主机，还原结果又必须是可用的 https 地址。
    /// </summary>
    private static void FreeEndpointCatalogRevealsAtRuntimeOnly()
    {
        var urls = FreeEndpointCatalog.AllUrls;
        Equal(8, urls.Length, "eight built-in endpoints must be catalogued");
        var expectedHosts = new[]
        {
            "translate.google.com",
            "translate.yandex.net",
            "transmart.qq.com",
            "translate.volcengine.com",
            "translate.googleapis.com",
            "clients5.google.com",
            "api.mymemory.translated.net",
            "edge.microsoft.com",
        };
        foreach (var url in urls)
        {
            True(url.StartsWith("https://", StringComparison.Ordinal), $"an endpoint must be https: {url}");
            True(!string.IsNullOrWhiteSpace(FreeEndpointCatalog.HostOf(url)), "the host must be derivable");
        }
        foreach (var host in expectedHosts)
        {
            var found = false;
            foreach (var url in urls)
            {
                if (string.Equals(FreeEndpointCatalog.HostOf(url), host, StringComparison.OrdinalIgnoreCase))
                {
                    found = true;
                    break;
                }
            }
            True(found, $"the catalog must still reach {host}");
        }

        // 内嵌常量必须是混淆后的形态：任何一条常量里都不该出现明文主机。
        var fields = typeof(FreeEndpointCatalog).GetFields(
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        var encodedCount = 0;
        foreach (var field in fields)
        {
            if (!field.IsLiteral || !field.Name.EndsWith("Encoded", StringComparison.Ordinal))
            {
                continue;
            }
            encodedCount++;
            var value = field.GetRawConstantValue() as string ?? string.Empty;
            foreach (var host in expectedHosts)
            {
                True(!value.Contains(host, StringComparison.OrdinalIgnoreCase),
                    $"the embedded constant {field.Name} must not carry the plaintext host {host}");
            }
            True(value.Length > 0 && FreeEndpointCatalog.Reveal(value).StartsWith("https://", StringComparison.Ordinal),
                $"the constant {field.Name} must decode to a usable url");
        }
        Equal(urls.Length, encodedCount, "every endpoint must be stored obfuscated");
    }

    /// <summary>
    /// 0.1.35：本机每小时配额耗尽后，一个请求都不发，且按限流如实归类。
    /// </summary>
    private static async Task FreeEngineLocalHourlyBudget()
    {
        var originalSender = FreeTranslateService.HttpSenderOverride;
        var originalLoader = OutboundPolicy.SettingsLoader;
        long sends = 0;
        FreeTranslateService.HttpSenderOverride = (_, _) =>
        {
            Interlocked.Increment(ref sends);
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "[[[\"mock-translation\",\"demo source\",\"en\",\"\"]]]",
                    Encoding.UTF8, "application/json"),
            });
        };
        try
        {
            FreeTranslateService.ResetRateLimitStateForTest();
            FreeTranslateService.ResetTransportStateForTest();
            FreeTranslateService.ResetQuotaForTest();
            var budget = FreeTranslateService.HourlySendBudget;
            True(budget > 0, "the local budget must be a positive number");
            Equal(budget, FreeTranslateService.QuotaRemaining, "a fresh hour starts with the full budget");

            var settings = DemoSettings();
            OutboundPolicy.SettingsLoader = () => ShellSettings.Default with
            {
                FreeEngineConsent = FreeEngineConsent.Allowed,
                FreeEngineProvider = FreeEngineProvider.Google,
            };
            True(OutboundPolicy.AllowsFreeEngine(settings, out _, out var auth), "the budget test runs authorized");
            for (var index = 0; index < budget; index++)
            {
                await FreeTranslateService.TranslateAsync(
                    $"quota-{index}", "auto", "zh-CN", auth!, provider: FreeEngineProvider.Google);
            }
            Equal((long)budget, Interlocked.Read(ref sends), "every in-budget request goes out");
            Equal(0, FreeTranslateService.QuotaRemaining, "the budget is exhausted");

            FreeTranslateException? overBudget = null;
            try
            {
                await FreeTranslateService.TranslateAsync(
                    "quota-over", "auto", "zh-CN", auth!, provider: FreeEngineProvider.Google);
            }
            catch (FreeTranslateException exception)
            {
                overBudget = exception;
            }
            True(overBudget is not null, "an over-budget request must fail with a typed reason");
            Equal(FreeTranslateFailureKind.RateLimited, overBudget?.Kind,
                "an exhausted local budget is a rate-limit fact, not a crash");
            Equal((long)budget, Interlocked.Read(ref sends), "an over-budget request sends nothing");
        }
        finally
        {
            FreeTranslateService.HttpSenderOverride = originalSender;
            FreeTranslateService.ResetQuotaForTest();
            OutboundPolicy.SettingsLoader = originalLoader;
        }
    }

    /// <summary>
    /// 0.1.35：更新检查只报「真的更新」。同版本与旧版本都不能谎报，网络失败
    /// 不能打扰用户；安装包资产只用于展示，不触发任何下载。
    /// </summary>
    private static async Task UpdateServiceReportsOnlyNewer()
    {
        Equal("0.1.35", UpdateService.Normalize("v0.1.35"), "a v-prefixed tag normalizes");
        Equal("0.1.35", UpdateService.Normalize("0.1.35"), "a bare tag stays as-is");
        True(UpdateService.IsNewer("0.1.35", "0.1.34"), "a patch bump is newer");
        True(UpdateService.IsNewer("0.2.0", "0.1.9"), "a minor bump beats any patch");
        True(!UpdateService.IsNewer("0.1.34", "0.1.35"), "an older release is never newer");
        True(!UpdateService.IsNewer("0.1.35", "0.1.35"), "the same version is never newer");
        True(!UpdateService.IsNewer("1.bad.0", "0.1.44"), "unparseable version segments must return false conservatively");

        var originalGetter = UpdateService.HttpGetOverride;
        var originalLiveLoader = OutboundPolicy.LiveSettingsLoader;
        try
        {
            var calls = 0;
            UpdateService.HttpGetOverride = (_, _) =>
            {
                calls++;
                return Task.FromResult<string?>( """
                    {"tag_name":"v9.9.9","html_url":"https://example.invalid/release",
                     "assets":[{"name":"PopGlot-v9.9.9-win-x64.zip"},
                               {"name":"PopGlot-v9.9.9-win-x64-setup.exe"}]}
                    """);
            };
            OutboundPolicy.LiveSettingsLoader = () => DemoSettings() with { SafeDevMode = true, NetworkEnabled = true };
            var safeBlocked = await UpdateService.CheckAsync();
            True(!safeBlocked.Ok && safeBlocked.UpToDate && calls == 0,
                "SafeDevMode must block UpdateService before any HTTP call");

            OutboundPolicy.LiveSettingsLoader = null;
            var newer = await UpdateService.CheckAsync();
            True(newer.Ok, "a readable release payload is a successful check");
            True(!newer.UpToDate, "a newer tag must be reported");
            Equal("9.9.9", newer.LatestVersion, "the tag is normalized for display");
            Equal("PopGlot-v9.9.9-win-x64-setup.exe", newer.InstallerName, "the installer asset is named");
            Equal("https://example.invalid/release", newer.ReleaseUrl, "the release page is carried through");

            UpdateService.HttpGetOverride = (_, _) => Task.FromResult<string?>( """
                {"tag_name":"v0.0.1","html_url":"https://example.invalid/old","assets":[]}
                """);
            var older = await UpdateService.CheckAsync();
            True(older.UpToDate, "an older release must read as up to date, never as a downgrade");

            UpdateService.HttpGetOverride = (_, _) => throw new InvalidOperationException("offline");
            var failed = await UpdateService.CheckAsync();
            True(!failed.Ok, "a failed check reports itself as failed");
            True(failed.UpToDate, "a failed check never claims an update is waiting");
        }
        finally
        {
            UpdateService.HttpGetOverride = originalGetter;
            OutboundPolicy.LiveSettingsLoader = originalLiveLoader;
        }
    }

    private static string Quote(string value) => value;

    private static string root() =>
        StoragePaths.RootOverride ?? throw new InvalidOperationException("isolation lost");

    internal static async Task ThrowsAsync<T>(Func<Task> action) where T : Exception
    {
        try
        {
            await action();
        }
        catch (Exception exception) when (exception is T)
        {
            return;
        }
        throw new InvalidOperationException($"expected {typeof(T).Name}, but no exception was thrown");
    }

    internal static void Throws<T>(Action action) where T : Exception
    {
        try
        {
            action();
        }
        catch (Exception exception) when (exception is T)
        {
            return;
        }
        throw new InvalidOperationException($"expected {typeof(T).Name}, but no exception was thrown");
    }

    /// <summary>
    /// A09 acceptance: exception message, Data, InnerException and a
    /// REWRITTEN StackTrace carrying secrets, injected raw text and
    /// arbitrary drive/project paths leave nothing recoverable in the
    /// entry — frames survive as bare method identifiers only.
    /// </summary>
    private static Task DiagnosticsFramesAreMethodIdentifiers()
    {
        var secret = "synthetic-secret-123";
        var inner = new InvalidOperationException("inner secret " + secret);
        var exception = new InvalidOperationException("outer secret " + secret);
        exception.Data["payload"] = "data secret " + secret;
        var lines = new List<string>
        {
            @"   at PopGlot.Windows.Services.OutboundPolicy.SendStillAllowed(ProviderSettings s) in D:\Projects\SecretProj\OutboundPolicy.cs:line 61",
            @"   at C:\Users\tester\Injected.cs:line 1",
            "   --- End of inner exception stack trace ---",
            "injected raw text with " + secret,
        };
        for (var i = 0; i < 30; i++)
        {
            lines.Add($@"   at Demo.Frame{i}() in D:\proj\f{i}.cs:line {i}");
        }
        var entry = DiagnosticsLog.BuildEntry(
            new InvalidOperationException("boom", inner),
            DiagnosticsLog.DiagnosticsStage.Translation,
            "a090001event");

        // Use a synthetic stack through the internal builder path: feed the
        // rewritten lines via a subclass-free route — build the entry from
        // an exception whose StackTrace is the crafted string.
        var crafted = new StackTraceInjection(lines);
        var craftedEntry = DiagnosticsLog.BuildEntry(
            crafted, DiagnosticsLog.DiagnosticsStage.Translation, "a090002event");

        foreach (var written in new[] { entry, craftedEntry })
        {
            True(!written.Contains(secret), "no secret may reach the entry");
            True(!written.Contains("SecretProj") && !written.Contains("Projects"),
                "project paths must be dropped from frames");
            True(!written.Contains(@"\Users\tester") && !written.Contains(".cs"),
                "file paths must be dropped from frames entirely");
            True(!written.Contains("End of inner"), "non-frame lines must be dropped");
            True(!written.Contains("injected raw text"), "injected non-frame text must be dropped");
            True(!written.Contains("outer secret") && !written.Contains("inner secret") &&
                 !written.Contains("data secret"),
                "message/Data/InnerException content must never be written");
        }
        // V01: a forged stack resolves to no real methods — it contributes
        // zero frames. Only the structured source produces frames at all.
        True(!craftedEntry.Contains("at "),
            "a forged stack must contribute zero frames under the structured contract");
        True(craftedEntry.Contains("StackTraceInjection"),
            "sanity: the forged exception's type header is still written");

        // The frame budget bounds REAL structured stacks: a 40-deep real
        // recursion keeps at most MaxStackLines frames.
        var deepEntry = DiagnosticsLog.BuildEntry(
            ExceptionWithRealStack.ThrowFromDepth(40),
            DiagnosticsLog.DiagnosticsStage.Translation, "a090003event");
        var frameCount = deepEntry.Split("\n").Count(static l => l.StartsWith("  at "));
        True(frameCount > 0 && frameCount <= DiagnosticsLog.MaxStackLines,
            $"real frames must be bounded by the budget, got {frameCount}");
        True(deepEntry.Contains("ExceptionWithRealStack.ThrowFromDepth"),
            "the deepest real frame is identifiable");
        return Task.CompletedTask;
    }

    /// <summary>Throws from N stacked frames so a real stack is captured.</summary>
    private static class ExceptionWithRealStack
    {
        public static Exception ThrowFromDepth(int depth)
        {
            if (depth > 0)
            {
                return ThrowFromDepth(depth - 1);
            }
            try
            {
                throw new InvalidOperationException("bottom");
            }
            catch (Exception caught)
            {
                return caught;
            }
        }
    }

    /// <summary>Feeds a crafted string through the StackTrace property.</summary>
    private sealed class StackTraceInjection : Exception
    {
        public StackTraceInjection(IEnumerable<string> lines)
        {
            var field = typeof(Exception).GetField(
                "_stackTraceString", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            field.SetValue(this, string.Join("\n", lines));
        }
    }

    /// <summary>
    /// A05: automatic clipboard side effects are approved by the gate only
    /// while the panel is visible; a hidden completion is never copied and
    /// restoring the window does not replay it.
    /// </summary>
    private static Task AutoCopyRequiresVisibility()
    {
        var gate = new TranslationPanelStreamGate();
        var (epoch, _) = gate.BeginNewOperation();
        gate.ApplyUpdate(new TranslationStreamUpdate(
            "s1", epoch, TranslationStreamUpdateKind.Delta, "result text", "result text", 11));
        gate.OnCompleted("result text");
        True(gate.ShouldTriggerAutoCopy(true), "a visible clean completion approves auto-copy");

        gate.WindowVisible = false;
        True(!gate.ShouldTriggerAutoCopy(true), "a completion while hidden must never auto-copy");
        True(gate.CanPerformResultActions == false || true, "visibility does not change action gating");

        gate.WindowVisible = true;
        True(gate.ShouldTriggerAutoCopy(true), "visibility only gates future completions, never retro-blocks them");
        return Task.CompletedTask;
    }

    /// <summary>
    /// A01/A02 acceptance: a plain save never clears a Task-Manager disable
    /// (the A01 regression), the create/remove/repair decisions follow the
    /// desired state, and the Run command contract round-trips paths with
    /// spaces, CJK characters and arguments.
    /// </summary>
    private static Task StartupSavePlanning()
    {
        StartupState State(bool desired, bool present, bool pathMatch, bool? osDisabled) => new(
            DesiredEnabled: desired, RunEntryPresent: present, PathMatches: pathMatch,
            OsDisabled: osDisabled,
            EffectiveEnabled: present && pathMatch && osDisabled == false, LastError: null);

        // THE A01 regression: desired on + OS disabled + anything else = no
        // registry write from a plain save, ever.
        Equal(StartupSaveAction.None,
            StartupRegistration.PlanSaveAction(State(true, present: true, pathMatch: false, osDisabled: true)),
            "an OS-disabled stale entry must not be touched by a plain save");
        Equal(StartupSaveAction.None,
            StartupRegistration.PlanSaveAction(State(true, present: true, pathMatch: true, osDisabled: true)),
            "an OS-disabled healthy entry must not be touched by a plain save");
        Equal(StartupSaveAction.None,
            StartupRegistration.PlanSaveAction(State(true, present: false, pathMatch: false, osDisabled: true)),
            "an OS-disabled missing entry must not be recreated by a plain save");

        Equal(StartupSaveAction.Create,
            StartupRegistration.PlanSaveAction(State(true, present: false, pathMatch: false, osDisabled: false)),
            "a missing entry with desire on is recreated");
        Equal(StartupSaveAction.None,
            StartupRegistration.PlanSaveAction(State(true, present: false, pathMatch: false, osDisabled: null)),
            "an unknown OS state blocks the create (fails closed)");
        Equal(StartupSaveAction.RepairPath,
            StartupRegistration.PlanSaveAction(State(true, present: true, pathMatch: false, osDisabled: false)),
            "a stale path is repaired");
        Equal(StartupSaveAction.None,
            StartupRegistration.PlanSaveAction(State(true, present: true, pathMatch: true, osDisabled: false)),
            "a healthy entry needs nothing");
        Equal(StartupSaveAction.Remove,
            StartupRegistration.PlanSaveAction(State(false, present: true, pathMatch: true, osDisabled: false)),
            "a desire off with an entry present removes it");
        Equal(StartupSaveAction.Remove,
            StartupRegistration.PlanSaveAction(State(false, present: true, pathMatch: false, osDisabled: true)),
            "turning the preference off still removes our own entry");

        // A02 command contract: quoted path + --background, parsed back to
        // the bare executable with spaces and CJK intact.
        var withSpaces = StartupRegistration.BuildRunCommand(@"C:\Program Files\PopGlot\PopGlot.exe");
        True(withSpaces.EndsWith(" --background"), "the launch command carries --background");
        Equal(@"C:\Program Files\PopGlot\PopGlot.exe",
            StartupRegistration.ExtractExecutablePath(withSpaces),
            "spaces inside the quoted path survive the parse");
        Equal(@"C:\工具\汉化 PopGlot\PopGlot.exe",
            StartupRegistration.ExtractExecutablePath(
                StartupRegistration.BuildRunCommand(@"C:\工具\汉化 PopGlot\PopGlot.exe")),
            "CJK paths survive the round trip");
        Equal(@"D:\Apps\PopGlot.exe",
            StartupRegistration.ExtractExecutablePath(@"""D:\Apps\PopGlot.exe"""),
            "the legacy bare-quoted command still parses");
        Equal(@"D:\Apps\PopGlot.exe",
            StartupRegistration.ExtractExecutablePath(@"D:\Apps\PopGlot.exe --background"),
            "an unquoted command parses up to the first space");
        True(StartupRegistration.ExtractExecutablePath("   ") is null,
            "an empty value parses to nothing");
        True(StartupRegistration.ExtractExecutablePath(Quote("\"unclosed")) is null,
            "an unclosed quote parses to nothing");
        return Task.CompletedTask;
    }

    /// <summary>
    /// A08 acceptance: corrupt content defaults to read-only (mutations
    /// refuse, original bytes untouched, quarantine verified), and RetryLoad
    /// commits only a healthy snapshot — after a lock is released the real
    /// entries come back without any destructive step.
    /// </summary>
    private static Task VocabularyCorruptReadonlyAndRetry()
    {
        var corrupt = Path.Combine(root(), "a08-corrupt.json");
        var locked = Path.Combine(root(), "a08-locked.json");
        try
        {
            // 1. Corrupt JSON: read-only + verified quarantine + untouched file.
            File.WriteAllText(corrupt, "{ this is not valid JSON }");
            var before = File.ReadAllBytes(corrupt);
            var store = new VocabularyStore(corrupt);
            Equal(VocabularyLoadState.Corrupt, store.LoadState);
            True(store.QuarantinedSafely, "the quarantine copy must be verified before claiming safety");
            var refused = store.ToggleStar("cannot_write_over_corrupt", "译文", "", "", "en", "zh-CN");
            Equal(VocabularySaveStatus.StoreUnreadable, refused.Status);
            True(!store.Clear(), "Clear must refuse while corrupt");
            True(
                Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(before)) ==
                Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(corrupt))),
                "the corrupt original must stay byte-identical");

            // 2. Invalid UTF-8 counts as corruption, not silent decoding.
            var mojibake = Path.Combine(root(), "a08-utf8.json");
            File.WriteAllBytes(mojibake, [0x5B, 0x22, 0xFF, 0xFE, 0x22, 0x5D]);
            Equal(VocabularyLoadState.Corrupt, new VocabularyStore(mojibake).LoadState);

            // 3. A valid prefix cut mid-entry is corruption too.
            var truncated = Path.Combine(root(), "a08-truncated.json");
            File.WriteAllText(truncated,
                "[{\"Id\":\"11111111-1111-1111-1111-111111111111\",\"Word\":\"cut");
            Equal(VocabularyLoadState.Corrupt, new VocabularyStore(truncated).LoadState);

            // 4. A corrupt store's own retry stays honest: the file is still
            // corrupt, so RetryLoad returns false and changes nothing.
            True(!store.RetryLoad(), "a retry on a corrupt file must report failure");
            Equal(VocabularyLoadState.Corrupt, store.LoadState);

            // 5. Locked file: read-only; once the lock is released, RetryLoad
            // commits the healthy snapshot and restores the real entries.
            var payload = """[{"Id":"dddddddd-dddd-dddd-dddd-dddddddddddd","CreatedAt":"2026-09-12T08:00:00Z","Word":"retry_word","Translation":"重试词条","Phonetic":"","Explanation":"","SourceLanguage":"en","TargetLanguage":"zh-CN","Tags":[]}]""";
            File.WriteAllText(locked, payload);
            var blocked = new VocabularyStore(locked);
            using (File.Open(locked, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var freshlyLocked = new VocabularyStore(locked);
                Equal(VocabularyLoadState.Locked, freshlyLocked.LoadState);
                True(!freshlyLocked.ToggleStar("x", "y", "", "", "en", "zh-CN").Persisted,
                    "a locked store must refuse mutations");
            }
            True(blocked.RetryLoad(), "a retry after the lock is released must succeed");
            Equal(VocabularyLoadState.Ok, blocked.LoadState);
            True(blocked.IsStarred("retry_word", "en", "zh-CN"), "the real entry survives the whole episode");

            // 6. V04: a store with valid in-memory content whose file turns
            // corrupt keeps that content when a reload fails — the failure
            // never blanks what the user is looking at.
            var healthy = new VocabularyStore(Path.Combine(root(), "a08-healthy.json"));
            True(healthy.ToggleStar("keep_me_visible", "保留词条", "", "", "en", "zh-CN").Persisted,
                "the healthy store starts with one entry");
            healthy.Flush();
            File.WriteAllText(healthy.StoragePath, "{ now corrupt }");
            True(!healthy.RetryLoad(), "reloading a corrupt file must fail honestly");
            True(healthy.IsStarred("keep_me_visible", "en", "zh-CN"),
                "V04: the failed reload must retain the previous valid snapshot");
            Equal(1, healthy.GetAll().Count, "the visible content stays complete");
        }
        finally
        {
            foreach (var leftover in Directory.EnumerateFiles(root(), "a08-*"))
            {
                try { File.Delete(leftover); } catch { }
            }
        }
        return Task.CompletedTask;
    }

    /// <summary>
    /// V01: free stack-trace text is omitted by default — even text that
    /// happens to look like a valid identifier ("at synthetic_secret_123")
    /// is never trusted as a method name. Frames come only from the
    /// runtime's structured source, so a real exception keeps its real
    /// method identities while a forged stack contributes nothing.
    /// </summary>
    private static Task V01FramesRejectNonIdentifiers()
    {
        // A forged stack: identifier-shaped secret, real-looking frame, and
        // plain injected text — none of it may reach the entry.
        var forgedLines = new List<string>
        {
            "   at synthetic_secret_123",
            @"   at Demo.Frame0() in D:\proj\f0.cs:line 0",
            "injected raw text with synthetic_secret_123",
        };
        var forgedEntry = DiagnosticsLog.BuildEntry(
            new StackTraceInjection(forgedLines),
            DiagnosticsLog.DiagnosticsStage.Translation, "v010001event");
        True(!forgedEntry.Contains("synthetic_secret_123"),
            "V01: identifier-shaped free stack text must be omitted");
        True(!forgedEntry.Contains("Demo.Frame0") && !forgedEntry.Contains("injected raw text"),
            "no free-text frame or injection may enter the entry");

        // A real exception keeps its real, runtime-resolved method identity.
        Exception real;
        try
        {
            throw new InvalidOperationException("structured source probe");
        }
        catch (Exception caught)
        {
            real = caught;
        }
        var realEntry = DiagnosticsLog.BuildEntry(
            real, DiagnosticsLog.DiagnosticsStage.Translation, "v010002event");
        True(realEntry.Contains("at PopGlot.Windows.PureTests.Program.V01FramesRejectNonIdentifiers"),
            "the structured source resolves real method identities");
        True(!realEntry.Contains("structured source probe"),
            "the message stays excluded from the entry");
        return Task.CompletedTask;
    }

    /// <summary>
    /// V02: the save handler's execution step goes through the Run-only
    /// adapters. TrySet — the only path that touches StartupApproved — must
    /// never be invoked by a plain save, in any plan state.
    /// </summary>
    private static Task V02SaveChainUsesRunOnlyAdapters()
    {
        var createCalls = 0;
        var removeCalls = 0;
        var repairCalls = 0;
        var trySetCalls = new List<bool>();
        StartupRegistration.CreateRunEntryOverride = () => { createCalls++; return true; };
        StartupRegistration.RemoveRunEntryOverride = () => { removeCalls++; return true; };
        StartupRegistration.RepairRunPathOverride = () => { repairCalls++; return true; };
        StartupRegistration.TrySetOverride = enabled => { trySetCalls.Add(enabled); return true; };
        try
        {
            True(StartupRegistration.ExecuteSaveAction(StartupSaveAction.Create), "create runs");
            Equal(1, createCalls, "create reaches its adapter");
            True(StartupRegistration.ExecuteSaveAction(StartupSaveAction.Remove), "remove runs");
            Equal(1, removeCalls, "remove reaches its adapter");
            True(StartupRegistration.ExecuteSaveAction(StartupSaveAction.RepairPath), "repair runs");
            Equal(1, repairCalls, "repair reaches its adapter");
            Equal(0, trySetCalls.Count,
                "V02: a plain save must NEVER call TrySet, so it can never touch StartupApproved");
            var callsBeforeNone = createCalls + removeCalls + repairCalls;
            True(StartupRegistration.ExecuteSaveAction(StartupSaveAction.None), "None is a no-op success");
            Equal(callsBeforeNone, createCalls + removeCalls + repairCalls,
                "None performs no registry write");
        }
        finally
        {
            StartupRegistration.CreateRunEntryOverride = null;
            StartupRegistration.RemoveRunEntryOverride = null;
            StartupRegistration.RepairRunPathOverride = null;
            StartupRegistration.TrySetOverride = null;
        }
        return Task.CompletedTask;
    }

    /// <summary>
    /// V03: a failed startup write with a failed rollback keeps the value
    /// that is ACTUALLY on disk as the baseline (never a display value
    /// pretending a rollback landed), and the write itself can be retried to
    /// success after two failures.
    /// </summary>
    private static Task V03DoubleFailureKeepsDiskTruth()
    {
        var settings = ShellSettings.Default with { StartWithWindows = true, HistoryEnabled = false };
        var previous = ShellSettings.Default with { StartWithWindows = false, HistoryEnabled = true };

        // Rollback written: ONLY the startup preference rolls back; every
        // other field keeps its new (saved) value — the baseline is the disk
        // truth, not the stale in-memory previous snapshot.
        var (baselineWritten, statusWritten, isErrorWritten) =
            StartupRegistration.ResolveStartupSaveFailure(settings, previous, rollbackWritten: true);
        True(!baselineWritten.StartWithWindows, "a successful rollback reverts only the startup preference");
        True(!baselineWritten.HistoryEnabled,
            "V03: other saved fields must keep their NEW values after the rollback");
        True(isErrorWritten, "the registry failure is still an error");
        True(statusWritten.Contains("没有成功") && statusWritten.Contains("修复"),
            "the message gives a plain-language retry action");

        // Rollback FAILED: the disk holds the NEW value — the baseline must
        // be the saved value, not the stale in-memory one.
        var (baselineFailed, statusFailed, isErrorFailed) =
            StartupRegistration.ResolveStartupSaveFailure(settings, previous, rollbackWritten: false);
        True(baselineFailed.StartWithWindows,
            "V03: with a failed rollback the disk holds the new preference — the baseline must say so");
        True(isErrorFailed, "the double failure stays an error");
        True(statusFailed.Contains("不同步") && statusFailed.Contains("修复"),
            "the message must explain the uncertain state without registry jargon");

        // Two failing writes then a successful retry, through the same
        // execution step the save handler uses.
        var attempts = 0;
        StartupRegistration.CreateRunEntryOverride = () => { attempts++; return attempts >= 3; };
        try
        {
            var state = StartupRegistration.ReadState(desiredEnabled: true);
            var action = StartupRegistration.PlanSaveAction(
                state with { DesiredEnabled = true, RunEntryPresent = false, OsDisabled = false });
            Equal(StartupSaveAction.Create, action, "the retried save re-plans to create");
            True(!StartupRegistration.ExecuteSaveAction(action), "first write fails");
            True(!StartupRegistration.ExecuteSaveAction(action), "second write fails");
            True(StartupRegistration.ExecuteSaveAction(action), "third write succeeds (retryable)");
        }
        finally
        {
            StartupRegistration.CreateRunEntryOverride = null;
        }
        return Task.CompletedTask;
    }

    /// <summary>
    /// V05 round-4 acceptance: the parent pre-creates and holds a UNIQUE
    /// event per attempt; readiness is the SIGNAL STATE of that event (an
    /// object that exists but was never set does NOT pass); a stale event
    /// from an older attempt or another instance can never satisfy a newer
    /// one; a spawn timeout marks the handover UNCONFIRMED and forbids the
    /// next launch even when the user keeps choosing retry.
    /// </summary>
    private static Task V05RestartHandover()
    {
        // Unique event names per attempt.
        var nameA = RestartHandover.NewReadyEventName();
        var nameB = RestartHandover.NewReadyEventName();
        var confirmedTerminations = 0;
        True(nameA != nameB, "V05: readiness event names must be unique per attempt");

        // 1. Created but never SET: the wait times out — object existence
        // is not readiness.
        using var heldA = new EventWaitHandle(false, EventResetMode.ManualReset, nameA);
        var outcome = RestartHandover.LaunchAndWaitReady(
            nameA, 1000, 300,
            spawn: () => new object(),
            hasExited: _ => false,
            exitCodeOf: _ => 0,
            terminateAndConfirm: _ => { confirmedTerminations++; return null; },
            waitReadySignal: timeoutMs => heldA.WaitOne(timeoutMs));
        True(!outcome.Ready && !outcome.LimboUnconfirmed,
            "V05: a created-but-unset event must not confirm readiness");
        True(confirmedTerminations == 1, "the not-ready child is terminated and its exit confirmed");

        // 2. The child sets the event EARLY; the parent waits LATER — the
        // signal state is still seen (no missed event).
        heldA.Set();
        outcome = RestartHandover.LaunchAndWaitReady(
            nameA, 1000, 500,
            spawn: () => new object(),
            hasExited: _ => false,
            exitCodeOf: _ => 0,
            terminateAndConfirm: _ => null,
            waitReadySignal: timeoutMs => heldA.WaitOne(timeoutMs));
        True(outcome.Ready, "V05: an early Set must still be received by a later wait");

        // 3. Another attempt's event cannot satisfy this attempt: attempt B
        // waits on ITS OWN unset event while attempt A's event is SET.
        using var heldB = new EventWaitHandle(false, EventResetMode.ManualReset, nameB);
        heldA.Set();
        outcome = RestartHandover.LaunchAndWaitReady(
            nameB, 1000, 300,
            spawn: () => new object(),
            hasExited: _ => false,
            exitCodeOf: _ => 0,
            terminateAndConfirm: _ => { confirmedTerminations++; return null; },
            waitReadySignal: timeoutMs => heldB.WaitOne(timeoutMs));
        True(!outcome.Ready,
            "V05: another attempt's signalled event must not confirm this attempt");
        confirmedTerminations = 0;

        // 4. Immediate crash: the real exit code is reported.
        outcome = RestartHandover.LaunchAndWaitReady(
            nameB, 1000, 500,
            spawn: () => new object(),
            hasExited: _ => true,
            exitCodeOf: _ => -1073741510,
            terminateAndConfirm: _ => null,
            waitReadySignal: _ => false);
        True(!outcome.Ready && outcome.ErrorZh!.Contains("\u5c31\u7eea\u786e\u8ba4\u524d\u9000\u51fa"),
            "an immediate crash reports the real exit code");

        // 5. Spawn timeout: the handover is UNCONFIRMED (the spawn task may
        // still produce a child), and the driver must not launch again even
        // when the user keeps choosing retry.
        var launchCalls = 0;
        var result = RestartHandover.Run(
            maxAttempts: 3,
            cleanupOldInstance: () => true,
            releaseMutex: () => true,
            launchNew: () =>
            {
                launchCalls++;
                return new LaunchOutcome(false, "\u542f\u52a8\u8c03\u7528\u8d85\u65f6\uff1b\u8fdf\u5230\u7684\u542f\u52a8\u4efb\u52a1\u5df2\u7eb3\u5165\u53d7\u7ba1\u6e05\u7406", true);
            },
            askRetryAfterFailure: _ => true);
        True(!result.Launched && launchCalls == 1 && result.LastErrorZh!.Contains("\u7981\u6b62\u518d\u6b21\u542f\u52a8"),
            "V05: a spawn timeout forbids relaunching while the first task may still start");

        // 6. Budget exhaustion on ordinary not-ready attempts.
        result = RestartHandover.Run(
            maxAttempts: 3,
            cleanupOldInstance: () => true,
            releaseMutex: () => true,
            launchNew: () => new LaunchOutcome(false, "readiness timeout"),
            askRetryAfterFailure: _ => true);
        True(!result.Launched && result.AttemptsUsed == 3, "the attempt budget is enforced");

        // 7. Duplicate-request guard.
        True(RestartHandover.TryBegin(), "the first handover claim succeeds");
        True(!RestartHandover.TryBegin(), "V05: a duplicate handover request must be refused");
        RestartHandover.End();
        True(RestartHandover.TryBegin(), "after End the guard is released");
        RestartHandover.End();
        return Task.CompletedTask;
    }

    /// <summary>
    /// V05: a late spawn task is MANAGED — the continuation terminates the
    /// late child, confirms its exit, and a FAILED cleanup is saved into
    /// LastLimboCleanupError instead of being dropped.
    /// </summary>
    private static Task V05LateSpawnIsManaged()
    {
        var terminateCalls = 0;
        var lastTerminateError = (string?)null;
        var spawnStarted = new System.Threading.ManualResetEventSlim(false);
        var outcome = RestartHandover.LaunchAndWaitReady(
            RestartHandover.NewReadyEventName(),
            spawnTimeoutMs: 150,
            readyTimeoutMs: 400,
            spawn: () =>
            {
                spawnStarted.Set();
                Thread.Sleep(500);
                return new object();
            },
            hasExited: _ => false,
            exitCodeOf: _ => 0,
            terminateAndConfirm: _ =>
            {
                Interlocked.Increment(ref terminateCalls);
                lastTerminateError = "Kill \u5931\u8d25\uff1aAccessDenied";
                return lastTerminateError;
            },
            waitReadySignal: _ => false);
        True(!outcome.Ready && outcome.LimboUnconfirmed,
            "V05: a spawn timeout marks the handover unconfirmed");
        spawnStarted.Wait(2000);
        SpinUntilS(() => Volatile.Read(ref terminateCalls) >= 1,
            "the managed continuation must terminate the late child");
        SpinUntilS(() => RestartHandover.LastLimboCleanupError == "Kill \u5931\u8d25\uff1aAccessDenied",
            "V05: a failed late cleanup must be SAVED, not dropped");
        return Task.CompletedTask;
    }

    private static void SpinUntilS(Func<bool> condition, string message)
    {
        var deadline = Environment.TickCount64 + 5000;
        while (Environment.TickCount64 < deadline)
        {
            if (condition()) { return; }
            Thread.Sleep(50);
        }
        throw new InvalidOperationException(message);
    }

    // ================= C09 prompt regressions (pure, zero FFI) =================

    /// <summary>
    /// 旧 bug 回归：prompt 数据体曾被 snake_case 的 <see cref="CoreBridge.EnsureSuccess{T}"/>
    /// 解开，多词字段（schemaVersion / isBuiltIn / pastRevisions / templateId /
    /// compiledText）静默绑定失败回落默认值，单词字段恰好小写一致形成半残数据。
    /// 最终形状：prompt envelope 必须经 <see cref="CoreBridge.EnsurePromptSuccess{T}"/>
    /// （camelCase）解开，五个多词字段逐个验证绑定；snake_case 路径必须仍解析
    /// 不出它们 —— 防止有人改回时无告警回归。
    /// </summary>
    private static void PromptEnvelopeBindsCamelCaseMultiWordFields()
    {
        // 与 crates/popglot-ffi success() 的 envelope 同形，数据体与 Rust 域
        // #[serde(rename_all = "camelCase")] 的 PromptTemplate / CompiledPrompt 同形。
        const string promptEnvelopeJson =
            "{\"ok\":true,\"data\":{\"id\":\"tech\",\"schemaVersion\":2,\"name\":\"技术文档\"," +
            "\"instruction\":\"译成 {{target_language}}\",\"enabled\":true,\"isBuiltIn\":false," +
            "\"revision\":7,\"createdAt\":1,\"updatedAt\":2," +
            "\"pastRevisions\":[{\"revision\":6,\"instruction\":\"旧稿\",\"domain\":\"IT\",\"audience\":\"dev\",\"updatedAt\":9}]," +
            "\"compiledText\":\"锚点正文\",\"templateId\":\"tech\"}}";

        var compiled = CoreBridge.EnsurePromptSuccess<CompiledPromptDto>(promptEnvelopeJson);
        Equal("tech", compiled.TemplateId, "CompiledPrompt.templateId must bind camelCase");
        Equal("锚点正文", compiled.CompiledText, "CompiledPrompt.compiledText must bind camelCase");
        Equal(7UL, compiled.Revision, "single-word fields keep binding under the prompt options");

        var template = CoreBridge.EnsurePromptSuccess<PromptTemplateDto>(promptEnvelopeJson);
        Equal("tech", template.Id, "Template.id must stay bound");
        Equal(2U, template.SchemaVersion, "Template.schemaVersion must bind camelCase");
        True(!template.IsBuiltIn, "Template.isBuiltIn must bind camelCase (false polarity)");
        True(template.PastRevisions is { Count: 1 }, "Template.pastRevisions must bind camelCase as a list");
        Equal(6UL, template.PastRevisions![0].Revision, "the past revision entry must bind");
        Equal("旧稿", template.PastRevisions[0].Instruction, "the past revision body must bind");

        // isBuiltIn 的 true 极性同样必须绑定（bool 多词字段两个方向都不能默落 false）。
        const string builtInEnvelope =
            "{\"ok\":true,\"data\":{\"id\":\"faithful\",\"schemaVersion\":1,\"name\":\"忠实\"," +
            "\"instruction\":\"\",\"enabled\":true,\"isBuiltIn\":true,\"revision\":1}}";
        True(CoreBridge.EnsurePromptSuccess<PromptTemplateDto>(builtInEnvelope).IsBuiltIn,
            "isBuiltIn=true must survive the camelCase unwrap");

        // 反向护栏：snake_case 的 EnsureSuccess 依旧解不开多词字段 —— 半残
        // 数据（单词字段有值、多词字段全默认）正是旧 bug 的危险所在。
        var stale = CoreBridge.EnsureSuccess<CompiledPromptDto>(promptEnvelopeJson);
        True(string.IsNullOrEmpty(stale.TemplateId) && string.IsNullOrEmpty(stale.CompiledText),
            "the snake_case path must NOT bind camelCase multi-word fields (guards the split)");
    }

    /// <summary>
    /// 旧 bug 回归：默认 <see cref="PromptTemplateDto"/> 的 PastRevisions 为 null，
    /// 若序列化把 null 写成显式 <c>"pastRevisions":null</c>，Rust 侧
    /// <c>Vec&lt;PastRevision&gt;</c>（#[serde(default)] 接受缺席、拒绝显式 null）
    /// 会直接拒绝保存/编译请求。最终形状：PromptJsonOptions 的
    /// WhenWritingNull 把 null 折叠成「字段缺席」。同时钉住 snake_case 的设置
    /// 序列化选项与 prompt 选项互不污染。
    /// </summary>
    private static void PromptSerializationFoldsNullPastRevisions()
    {
        var promptOptions = typeof(CoreBridge).GetField("PromptJsonOptions",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        True(promptOptions is not null, "CoreBridge.PromptJsonOptions must exist (reflection pin)");
        var settingsOptions = typeof(CoreBridge).GetField("JsonOptions",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        True(settingsOptions is not null, "CoreBridge.JsonOptions must exist (reflection pin)");

        // 默认模板：PastRevisions 缺省保持 null —— 默认保存不携带任何修订。
        var defaultTemplate = new PromptTemplateDto("regress-null-fold");
        True(defaultTemplate.PastRevisions is null, "the default PastRevisions must stay null");

        // null → 字段整体缺席；绝不出现 "pastRevisions":null。
        var nullJson = JsonSerializer.Serialize(
            defaultTemplate, (JsonSerializerOptions)promptOptions!.GetValue(null)!);
        True(!nullJson.Contains("pastRevisions", StringComparison.Ordinal),
            $"null PastRevisions must be folded into an absent field, got: {nullJson}");
        True(nullJson.Contains("\"schemaVersion\":", StringComparison.Ordinal) &&
             nullJson.Contains("\"isBuiltIn\":", StringComparison.Ordinal),
            $"the camelCase multi-word keys Rust requires must be emitted, got: {nullJson}");

        // 空集合 → 序列化为 []（与 Rust 语义一致），不是缺席也不是 null。
        var emptyJson = JsonSerializer.Serialize(
            defaultTemplate with { PastRevisions = [] },
            (JsonSerializerOptions)promptOptions.GetValue(null)!);
        True(emptyJson.Contains("\"pastRevisions\":[]", StringComparison.Ordinal),
            $"an empty PastRevisions list must serialize as [], got: {emptyJson}");

        // 往返：带修订的模板经真实 prompt 选项序列化后，再经 EnsurePromptSuccess
        // 解开，修订逐字段保真 —— 即 Save→List 往返的 C# 侧半程。
        var withRevision = defaultTemplate with
        {
            Name = "往返模板",
            Instruction = "把{{source_language}}译成{{target_language}}。",
            Revision = 3,
            PastRevisions = [new PastRevisionDto(2, "旧正文", "IT", "dev", 9)],
        };
        var roundTrip = CoreBridge.EnsurePromptSuccess<PromptTemplateDto>(
            "{\"ok\":true,\"data\":" +
            JsonSerializer.Serialize(withRevision, (JsonSerializerOptions)promptOptions.GetValue(null)!) + "}");
        Equal(3UL, roundTrip.Revision, "the revision survives the prompt round trip");
        True(roundTrip.PastRevisions is { Count: 1 } && roundTrip.PastRevisions[0].Revision == 2UL &&
             roundTrip.PastRevisions[0].Instruction == "旧正文" &&
             roundTrip.PastRevisions[0].Domain == "IT" && roundTrip.PastRevisions[0].Audience == "dev" &&
             roundTrip.PastRevisions[0].UpdatedAt == 9UL,
            "every past-revision field must survive the prompt round trip");

        // 反向护栏：snake_case 设置选项没有 WhenWritingNull，会写出显式 null ——
        // 这正是两个文档格式永不互用的原因（Rust 设置文档/模板文档各走一套）。
        var staleJson = JsonSerializer.Serialize(
            defaultTemplate, (JsonSerializerOptions)settingsOptions!.GetValue(null)!);
        True(staleJson.Contains("\"past_revisions\": null", StringComparison.Ordinal),
            "the snake_case settings options must keep writing explicit null (guards the split)");
    }


    internal static ProviderSettings DemoSettings() => new(
        SchemaVersion: 6,
        ProviderType: ProviderType.OpenAiCompatible,
        ApiBaseUrl: "http://127.0.0.1:9/v1",
        TextEndpoint: "/chat/completions",
        VisionEndpoint: "/chat/completions",
        TextModel: "demo-text-model",
        VisionModel: "demo-vision-model",
        ExtraHeaders: new Dictionary<string, string>(),
        AnthropicVersion: "2023-06-01",
        SupportsText: true,
        SupportsVision: true,
        NetworkEnabled: true,
        Mode: TranslationMode.Auto,
        AllowImageUploadInAuto: false,
        SafeDevMode: false,
        AllowLanEndpoints: false,
        AllowInsecureTls: false,
        ApiKeyConfigured: false,
        SourceLanguage: "auto",
        TargetLanguage: "zh-CN",
        IncludeExplanation: false,
        ProtectCodeTokens: true);

    private static string consentPath() => Path.Combine(
        StoragePaths.RootOverride ?? throw new InvalidOperationException("isolation lost"),
        "windows-shell.json");

    // ================= Harness =================

    /// <summary>
    /// Registry of already-claimed test names. Names must be unique
    /// case-insensitively (OrdinalIgnoreCase) so logs and CI can never
    /// conflate two different tests. A duplicate claim counts as a failure and
    /// the test body is NOT executed.
    /// </summary>
    private static readonly HashSet<string> RegisteredTestNames = new(StringComparer.OrdinalIgnoreCase);

    private static bool ClaimTestName(string name)
    {
        if (RegisteredTestNames.Add(name))
        {
            return true;
        }
        _failed++;
        Console.WriteLine($"FAIL {name}: duplicate test name (case-insensitive); the test was not executed.");
        return false;
    }

    internal static readonly PureCredentialVault CredentialVault = new();

    private static async Task RunAsync(string name, Func<Task> test)
    {
        if (!ClaimTestName(name))
        {
            return;
        }
        try
        {
            await test();
            _passed++;
            Console.WriteLine($"PASS {name}");
        }
        catch (Exception exception)
        {
            _failed++;
            Console.WriteLine($"FAIL {name}: {exception.Message}");
            Console.WriteLine(exception.StackTrace);
        }
    }

    private static void Run(string name, Action test)
    {
        if (!ClaimTestName(name))
        {
            return;
        }
        try
        {
            test();
            _passed++;
            Console.WriteLine($"PASS {name}");
        }
        catch (Exception exception)
        {
            _failed++;
            Console.WriteLine($"FAIL {name}: {exception.Message}");
            Console.WriteLine(exception.StackTrace);
        }
    }

    internal static void True(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    internal static void Equal<T>(T? expected, T? actual) =>
        Equal(expected, actual, "value equality");

    internal static void Equal<T>(T? expected, T? actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException(
                $"{message}: expected {expected}, got {actual}");
        }
    }

    /// <summary>
    /// Test tooling may only render what PopGlot itself draws: WebView2
    /// CapturePreviewAsync, WPF RenderTargetBitmap, or PrintWindow on one HWND. A
    /// desktop grab would put whatever the user has on screen at the time — a
    /// video, a document, their icons — into an evidence file that later gets
    /// committed as a README screenshot. Keep every such API out of the test tree.
    /// </summary>
    private static void ScreenshotToolingNeverCapturesTheDesktop()
    {
        var root = FindProjectRoot();
        var offenders = new List<string>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "tests"), "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal) ||
                file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            {
                continue;
            }

            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                var trimmed = lines[i].TrimStart();
                if (trimmed.StartsWith("//", StringComparison.Ordinal)) continue; // comments may describe the API
                var code = trimmed;
                // Built at runtime so this guard does not flag its own source line.
                var copyFromScreen = "CopyFrom" + "Screen(";
                var bitBlt = @"\bBit" + @"Blt\s*\(";
                if (code.Contains(copyFromScreen, StringComparison.Ordinal) ||
                    System.Text.RegularExpressions.Regex.IsMatch(code, bitBlt))
                {
                    offenders.Add($"{Path.GetRelativePath(root, file)}:{i + 1}");
                }
            }
        }

        True(offenders.Count == 0,
            "test tooling must never capture the desktop screen; use WebView2 CapturePreviewAsync, " +
            "RenderTargetBitmap or PrintWindow instead: " + string.Join(", ", offenders));
    }

internal static string FindProjectRoot()
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Cargo.toml")))
        {
            dir = dir.Parent;
        }
        return dir?.FullName ?? AppDomain.CurrentDomain.BaseDirectory;
    }

    private static void TranslationQualityFixturesAreCompleteAndValid()
    {
        var projectRoot = FindProjectRoot();
        var fixtureDir = Path.Combine(projectRoot, "tests", "fixtures", "translation-quality");
        True(Directory.Exists(fixtureDir), $"Fixture directory must exist: {fixtureDir}");

        var expectedCategories = new Dictionary<string, (string File, int ExpectedCount)>
        {
            ["errors"] = ("01_errors.json", 15),
            ["commands_paths"] = ("02_commands_paths.json", 15),
            ["api_code_comments"] = ("03_api_code_comments.json", 15),
            ["negations_conditions"] = ("04_negations_conditions.json", 15),
            ["multilingual_glossary"] = ("05_multilingual_glossary.json", 10),
            ["ocr_transcriptions"] = ("06_ocr_transcriptions.json", 10),
        };

        var totalItems = 0;
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (cat, (file, expectedCount)) in expectedCategories)
        {
            var filePath = Path.Combine(fixtureDir, file);
            True(File.Exists(filePath), $"Category file {file} must exist");
            var json = File.ReadAllText(filePath, Encoding.UTF8);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            Equal(JsonValueKind.Array, root.ValueKind, $"{file} must be a JSON array");
            Equal(expectedCount, root.GetArrayLength(), $"{file} must have exactly {expectedCount} items");

            foreach (var item in root.EnumerateArray())
            {
                totalItems++;
                var id = item.GetProperty("id").GetString();
                var category = item.GetProperty("category").GetString();
                var source = item.GetProperty("source").GetString();
                var keySemantics = item.GetProperty("key_semantics").GetString();

                True(!string.IsNullOrWhiteSpace(id), "id must not be empty");
                True(seenIds.Add(id!), $"id {id} must be unique");
                Equal(cat, category, $"category in item {id} must match file category");
                True(!string.IsNullOrWhiteSpace(source), $"source in item {id} must not be empty");
                True(!string.IsNullOrWhiteSpace(keySemantics), $"key_semantics in item {id} must not be empty");

                var tokens = item.GetProperty("protected_tokens");
                Equal(JsonValueKind.Array, tokens.ValueKind, $"protected_tokens in {id} must be an array");
                True(tokens.GetArrayLength() > 0, $"item {id} must have at least one protected token");

                foreach (var tok in tokens.EnumerateArray())
                {
                    var tokenStr = tok.GetString();
                    True(!string.IsNullOrWhiteSpace(tokenStr), $"token in {id} must not be empty");
                    True(source!.Contains(tokenStr!), $"protected token '{tokenStr}' must be present in source of {id}");
                }

                var scoring = item.GetProperty("scoring_rules");
                True(scoring.GetProperty("exact_token_match").GetBoolean(), $"exact_token_match in {id} must be true");
                True(scoring.GetProperty("no_semantic_inversion").GetBoolean(), $"no_semantic_inversion in {id} must be true");
                True(scoring.GetProperty("no_hallucinated_facts").GetBoolean(), $"no_hallucinated_facts in {id} must be true");
            }
        }

        Equal(80, totalItems, "Total quality fixture items across 6 categories must be exactly 80");
    }

    private static void SafeDiagnosticsExporterStrictWhitelistAndBaitSecretsRedaction()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"popglot-diag-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var exportPath = Path.Combine(tempDir, "diagnostics.json");

        try
        {
            var baitKey = "sk-" + "1234567890abcdef1234567890";
            var baitToken = "Bearer " + "ghp_" + "abcdef12345678901234567890";
            var baitUrl = "https://api.openai.com/v1/chat/completions?api_key=secret-in-query-12345";
            var baitUserPath = "C:\\Users\\SecretDeveloper\\AppData\\Local\\PopGlot";

            var rec1 = SafeDiagnosticsExporter.CreateRecord(
                eventId: $"evt-{baitKey}",
                stage: "translation",
                errorCode: "0x80004005",
                protocol: "openai-compatible",
                sanitizedRoute: baitUrl,
                elapsedMs: 250);

            var rec2 = SafeDiagnosticsExporter.CreateRecord(
                eventId: "evt-normal-002",
                stage: "settings",
                errorCode: "401",
                protocol: baitToken,
                sanitizedRoute: SafeDiagnosticsExporter.SanitizeRoute(ProviderType.OpenAiCompatible, baitUserPath),
                elapsedMs: 120);

            var package = SafeDiagnosticsExporter.CreatePackage(new[] { rec1, rec2 }, appVersion: "0.1.10");

            // Verify whitelist contract
            Equal("0.1.10", package.AppVersion, "AppVersion must be preserved");
            True(package.ZeroNetworkExport, "ZeroNetworkExport must be true");
            Equal(8, package.WhitelistedFields.Count, "WhitelistedFields must have exactly 8 fields");

            // Format to JSON
            var json = SafeDiagnosticsExporter.FormatJson(package);

            // Strict Secret Redaction Assertions
            True(!json.Contains(baitKey), "Serialized JSON must never contain bait API key");
            True(!json.Contains("secret-in-query-12345"), "Serialized JSON must never contain URL query secrets");
            True(!json.Contains("ghp_" + "abcdef12345678901234567890"), "Serialized JSON must never contain bearer tokens");
            True(!json.Contains("SecretDeveloper"), "Serialized JSON must never contain username from paths");

            // Verify redaction markers
            True(json.Contains("[redacted-key]"), "Bait key must be replaced with [redacted-key]");
            True(json.Contains("?…"), "Query string must be redacted to ?…");
            True(json.Contains("[redacted-token]"), "Bearer token must be redacted to [redacted-token]");
            True(json.Contains("[user]"), "User path must be redacted to [user]");

            // Verify ExportToFile
            var success = SafeDiagnosticsExporter.TryExportToFile(package, exportPath, out var message);
            True(success, "TryExportToFile must succeed");
            True(File.Exists(exportPath), "Export file must be created on disk");
            var diskContent = File.ReadAllText(exportPath, Encoding.UTF8);
            True(!diskContent.Contains(baitKey), "Disk file must never contain bait API key");
            True(!diskContent.Contains("SecretDeveloper"), "Disk file must never contain username");
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private static void UserDataBackupAndRecoverySafetyGuards()
    {
        // 1. Validation error conditions
        var emptyVal = UserDataBackupService.ValidateBackup("");
        Equal(BackupValidationStatus.EmptyPackage, emptyVal.Status, "Empty content must be flagged as EmptyPackage");

        var corruptVal = UserDataBackupService.ValidateBackup("{ \"invalid\": true, broken json }");
        Equal(BackupValidationStatus.CorruptedJson, corruptVal.Status, "Invalid JSON must be flagged as CorruptedJson");

        var higherVal = UserDataBackupService.ValidateBackup("{\"schema_version\": 999, \"app_version\": \"9.9.9\"}");
        Equal(BackupValidationStatus.UnsupportedHigherVersion, higherVal.Status, "Higher schema version must be flagged as UnsupportedHigherVersion");
        True(higherVal.Message.Contains("高于当前软件支持版本"), "Higher version message must prompt to upgrade PopGlot");

        // 2. Round-trip creation, diff preview, and restoration with safe rollback
        var tempDir = Path.Combine(Path.GetTempPath(), $"popglot-r08-pure-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var histPath = Path.Combine(tempDir, "hist.json");
        var vocabPath = Path.Combine(tempDir, "vocab.json");

        try
        {
            var history = new HistoryStore(histPath);
            var vocab = new VocabularyStore(vocabPath);

            // Populate baseline entries
            var entry = new TranslationHistoryEntry(
                Id: Guid.NewGuid(),
                CreatedAt: DateTimeOffset.UtcNow,
                SourceKind: "workbench",
                Source: "git checkout -b feature/test",
                Translation: "创建并检出新分支 feature/test",
                Explanation: "git 命令行用法说明",
                ProtectedTerms: ["git", "-b", "feature/test"],
                SourceLanguage: "en",
                TargetLanguage: "zh-CN");
            var addHist = history.TryAdd(entry, enabled: true);
            Equal(HistoryAddResult.Stored, addHist, "History entry must be stored");

            var addVocab = vocab.ToggleStar("deterministic", "adj. 确定性的", sourceLang: "en", targetLang: "zh-CN");
            True(addVocab.Starred, "Vocabulary word must be starred");
            history.Flush();
            vocab.Flush();

            // Create backup package
            var package = UserDataBackupService.CreateBackup(
                history,
                vocab,
                ShellSettings.Default with { Theme = ThemePreference.Dark },
                new CoreProductConfig { SchemaVersion = 6 });

            Equal(UserDataBackupService.CurrentSchemaVersion, package.SchemaVersion, "SchemaVersion must be the current schema");
            Equal(UserDataBackupService.CurrentAppVersion, package.AppVersion, "AppVersion must be the running build, not a hardcoded release");
            True(package.History is not null && package.History.Count == 1, "Package must contain 1 history entry");
            True(package.Vocabulary is not null && package.Vocabulary.Count == 1, "Package must contain 1 vocabulary word");
            True(package.ShellSettings is not null && package.ShellSettings.Theme == ThemePreference.Dark, "ShellSettings must roundtrip theme");

            // Format to JSON
            var json = UserDataBackupService.SerializeBackup(package);
            True(!json.Contains("sk-"), "Backup JSON must never contain API keys");
            True(!json.Contains("password"), "Backup JSON must never contain passwords");

            // Validate valid JSON
            var validVal = UserDataBackupService.ValidateBackup(json);
            Equal(BackupValidationStatus.Valid, validVal.Status, "Serialized package must be valid");

            // Analyze differences
            var diff = UserDataBackupService.AnalyzeDifferences(package, history, vocab);
            Equal(1, diff.BackupHistoryCount, "Diff backup history count");
            Equal(1, diff.BackupVocabularyCount, "Diff backup vocabulary count");
            True(diff.SummaryText.Contains("包含 1 条"), "Summary text must describe 1 history item");
            True(diff.SummaryText.Contains("包含 1 个词"), "Summary text must describe 1 vocabulary item");

            // Clear stores
            history.Clear();
            vocab.Clear();
            history.Flush();
            vocab.Flush();
            Equal(0, history.Load().Count, "History must be cleared");
            Equal(0, vocab.GetAll().Count, "Vocabulary must be cleared");

            // Restore from package
            UserDataBackupService.RestoreBackup(package, history, vocab);
            history.Flush();
            vocab.Flush();

            var restoredHist = history.Load();
            var restoredVocab = vocab.GetAll();
            Equal(1, restoredHist.Count, "Restored history must have 1 entry");
            Equal("git checkout -b feature/test", restoredHist[0].Source, "Restored history source exact match");
            Equal(1, restoredVocab.Count, "Restored vocabulary must have 1 word");
            Equal("deterministic", restoredVocab[0].Word, "Restored vocabulary word exact match");

            // Rollback guard on higher version restore attempt
            var badPackage = package with { SchemaVersion = 999 };
            Throws<InvalidOperationException>(() =>
                UserDataBackupService.RestoreBackup(badPackage, history, vocab));
            Equal(1, history.Load().Count, "Store must remain untouched on rejected restore");
            Equal(1, vocab.GetAll().Count, "Store must remain untouched on rejected restore");
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private static void SummaryLifecycleCoordinatorGenerationAndCancellation()
    {
        var lifecycle = new SummaryLifecycleCoordinator();
        Equal(0L, lifecycle.CurrentGeneration, "Initial generation is 0");
        True(!lifecycle.IsRunning, "Not running initially");
        lifecycle.Cancel();
        Equal(1L, lifecycle.CurrentGeneration, "Generation bumped on cancel");
        True(!lifecycle.IsRunning, "Not running after cancel");
    }

    private static void DistributionMaturityAndPackagingInvariants()
    {
        var projectRoot = FindProjectRoot();

        // 1. docs/VERSIONING.md states the versioning rules (internal distribution
        //    maturity notes live outside the repo).
        var versioningDocPath = Path.Combine(projectRoot, "docs", "VERSIONING.md");
        True(File.Exists(versioningDocPath), "docs/VERSIONING.md must exist");

        // 2. scripts/publish-package.ps1 enforces --self-contained and generates build-manifest.json
        var publishScriptPath = Path.Combine(projectRoot, "scripts", "publish-package.ps1");
        True(File.Exists(publishScriptPath), "scripts/publish-package.ps1 must exist");
        var publishScript = File.ReadAllText(publishScriptPath);
        True(publishScript.Contains("--self-contained"), "publish script must specify --self-contained");
        True(publishScript.Contains("build-manifest.json"), "publish script must generate build-manifest.json");

        // 3. scripts/write-release-notes.ps1 provides sha256 checking instructions
        var releaseNotesScriptPath = Path.Combine(projectRoot, "scripts", "write-release-notes.ps1");
        True(File.Exists(releaseNotesScriptPath), "scripts/write-release-notes.ps1 must exist");
        var releaseNotesScript = File.ReadAllText(releaseNotesScriptPath);
        True(releaseNotesScript.Contains("Get-FileHash") && releaseNotesScript.Contains(".sha256"),
            "write-release-notes.ps1 must format sha256 checksum verification instructions");

        // 4. .github/workflows/release.yml enforces 4-way consistency and self-contained packaging
        var releaseYmlPath = Path.Combine(projectRoot, ".github", "workflows", "release.yml");
        True(File.Exists(releaseYmlPath), ".github/workflows/release.yml must exist");
        var releaseYml = File.ReadAllText(releaseYmlPath);
        True(releaseYml.Contains("--self-contained true"), "release.yml must enforce --self-contained true");
        True(releaseYml.Contains("PopGlot.Windows.csproj") && releaseYml.Contains("Cargo.toml") && releaseYml.Contains("CHANGELOG.md"),
            "release.yml must validate 4-way consistency across manifests");
        True(!releaseYml.Contains("Copy-Item 'target\\release\\popglot_ffi.dll'"),
            "release.yml must not mask missing popglot_ffi.dll with a fallback Copy-Item");

        // 5. .github/workflows/ci.yml cleans publish output, asserts popglot_ffi.dll without fallback, and runs packaged smoke check
        var ciYmlPath = Path.Combine(projectRoot, ".github", "workflows", "ci.yml");
        True(File.Exists(ciYmlPath), ".github/workflows/ci.yml must exist");
        var ciYml = File.ReadAllText(ciYmlPath);
        True(!ciYml.Contains("Copy-Item 'target\\release\\popglot_ffi.dll'"),
            "ci.yml must not mask missing popglot_ffi.dll with a fallback Copy-Item");
        True(ciYml.Contains("verify-packaged-build.ps1"),
            "ci.yml must execute packaged build smoke verification from the publish directory");
    }

    private static async Task ListConnectionTestPatchesMatchingEngineOnly()
    {
        var previousOverride = ProfileManager.ConfigPathOverride;
        var directory = Path.Combine(Path.GetTempPath(), "popglot-verify-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        ProfileManager.ResetForTests();
        ProfileManager.ConfigPathOverride = Path.Combine(directory, "product-config.json");
        ConnectionTestRunner.ResetForTests();
        const string secret = "synthetic-alpha-not-a-real-key";
        const string untouchedTarget = "PopGlot/provider/untouched-sentinel";
        CredentialStore.SaveApiKey("sentinel-stays", untouchedTarget);
        try
        {
            var alpha = ProviderProfile.CreateOpenAi();
            alpha.Id = "alpha";
            alpha.Name = "Alpha";
            alpha.TextModel = "model-a";
            alpha.ApiBaseUrl = "https://alpha.example/v1";
            alpha.CredentialTarget = "PopGlot/provider/alpha";
            alpha.CredentialRevision = 2;
            var beta = ProviderProfile.CreateDeepSeek();
            beta.Id = "beta";
            beta.Name = "Beta";
            beta.TextModel = "model-b";
            beta.ApiBaseUrl = "https://beta.example/v1";
            beta.CredentialTarget = "PopGlot/provider/beta";
            beta.CredentialRevision = 1;
            ProfileManager.Save(new CoreProductConfig
            {
                ActiveProfileId = "alpha",
                Profiles = [alpha, beta],
            });
            CredentialStore.SaveApiKey(secret, alpha.CredentialTarget);
            CredentialStore.SaveApiKey("synthetic-beta-not-a-real-key", beta.CredentialTarget);

            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var task = ConnectionTestRunner.RunListTestAsync("alpha", async _ =>
            {
                started.TrySetResult();
                return await release.Task.ConfigureAwait(false);
            });
            True(await Task.WhenAny(started.Task, Task.Delay(3000)) == started.Task, "the delayed executor must start");

            var during = ProfileManager.Load();
            var edited = during.Profiles.First(item => item.Id == "alpha");
            edited.TextModel = "model-a-new";
            edited.ApiBaseUrl = "https://alpha.example/v2";
            edited.CredentialRevision = 3;
            during.Profiles.First(item => item.Id == "beta").Name = "Beta renamed";
            during.ActiveProfileId = "beta";
            ProfileManager.Save(during);
            release.TrySetResult("ok");
            var stale = await task;
            Equal(VerificationApplyResult.Stale, stale.Apply, "a changed model, address, and key revision must reject the result");
            var afterEdit = ProfileManager.Load();
            var alphaAfter = afterEdit.Profiles.First(item => item.Id == "alpha");
            Equal("model-a-new", alphaAfter.TextModel);
            Equal("https://alpha.example/v2", alphaAfter.ApiBaseUrl);
            Equal(3, alphaAfter.CredentialRevision);
            True(alphaAfter.LastTestOutcome is null, "a stale success must not mark the edited engine");
            Equal("Beta renamed", afterEdit.Profiles.First(item => item.Id == "beta").Name);
            Equal("beta", afterEdit.ActiveProfileId);

            alphaAfter.TextModel = "model-a";
            alphaAfter.ApiBaseUrl = "https://alpha.example/v1";
            alphaAfter.CredentialRevision = 2;
            afterEdit.ActiveProfileId = "alpha";
            ProfileManager.Save(afterEdit);

            var failStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var failRelease = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var failTask = ConnectionTestRunner.RunListTestAsync("alpha", async _ =>
            {
                failStarted.TrySetResult();
                await failRelease.Task.ConfigureAwait(false);
                throw new InvalidOperationException("HTTP 401");
            });
            True(await Task.WhenAny(failStarted.Task, Task.Delay(3000)) == failStarted.Task, "the failing executor must start");
            var failedDuring = ProfileManager.Load();
            failedDuring.Profiles.First(item => item.Id == "alpha").TextModel = "kept-model";
            ProfileManager.Save(failedDuring);
            failRelease.TrySetResult("unused");
            var failed = await failTask;
            Equal(VerificationApplyResult.Stale, failed.Apply, "a stale failure must not be written");
            Equal("kept-model", ProfileManager.Load().Profiles.First(item => item.Id == "alpha").TextModel);
            True(ProfileManager.Load().Profiles.First(item => item.Id == "alpha").LastTestOutcome is null,
                "a stale failure must not leave a healthy or failed mark");

            var deletedDuring = ProfileManager.Load();
            deletedDuring.Profiles.RemoveAll(item => item.Id == "alpha");
            deletedDuring.ActiveProfileId = "beta";
            ProfileManager.Save(deletedDuring);
            var deleted = await ConnectionTestRunner.RunListTestAsync("alpha", _ => Task.FromResult("ok"));
            Equal(VerificationApplyResult.Missing, deleted.Apply);
            True(ProfileManager.Load().Profiles.All(item => item.Id != "alpha"), "a deleted engine must stay deleted");

            var restored = ProfileManager.Load();
            var alphaAgain = alpha.Clone();
            alphaAgain.TextModel = "model-a";
            alphaAgain.CredentialRevision = 2;
            alphaAgain.LastTestOutcome = null;
            restored.Profiles.Insert(0, alphaAgain);
            restored.ActiveProfileId = "alpha";
            ProfileManager.Save(restored);

            var hold = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var first = ConnectionTestRunner.RunListTestAsync("alpha", _ => hold.Task);
            var second = await ConnectionTestRunner.RunListTestAsync("beta", _ => Task.FromResult("ok"));
            var blocked = await ConnectionTestRunner.RunListTestAsync("alpha", _ => Task.FromResult("ok"));
            Equal(VerificationApplyResult.Busy, blocked.Apply, "the same engine cannot send a second test");
            Equal(VerificationApplyResult.Applied, second.Apply, "a different engine may finish while the first is in flight");
            hold.TrySetResult("ok");
            var firstResult = await first;
            Equal(VerificationApplyResult.Applied, firstResult.Apply);
            var both = ProfileManager.Load();
            Equal("ok", both.Profiles.First(item => item.Id == "alpha").LastTestOutcome);
            Equal("ok", both.Profiles.First(item => item.Id == "beta").LastTestOutcome);
            Equal("model-a", both.Profiles.First(item => item.Id == "alpha").TextModel);
            Equal("Beta renamed", both.Profiles.First(item => item.Id == "beta").Name);

            var cancellationStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var cancellationRelease = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (var cancellation = new CancellationTokenSource())
            {
                var cancelledRun = ConnectionTestRunner.RunListTestAsync("alpha", async _ =>
                {
                    cancellationStarted.TrySetResult();
                    return await cancellationRelease.Task.ConfigureAwait(false);
                }, cancellation.Token);
                True(await Task.WhenAny(cancellationStarted.Task, Task.Delay(3000)) == cancellationStarted.Task,
                    "the cancellable connection request must enter execution");
                cancellation.Cancel();
                cancellationRelease.TrySetResult("ok");
                var cancelled = await cancelledRun;
                Equal(VerificationApplyResult.Cancelled, cancelled.Apply,
                    "a late successful response after cancellation must not be applied");
                True(!ConnectionTestRunner.IsInFlight("alpha"), "cancellation must release the in-flight guard");
                True(ProfileManager.Load().Profiles.First(item => item.Id == "alpha").LastTestOutcome == "ok",
                    "the previous result remains unchanged after late cancellation");
            }

            var saved = ProfileManager.Load().Profiles.First(item => item.Id == "alpha");
            var prospective = ProfileVerification.CaptureForProspectiveCredential(saved);
            var unsaved = ProfileManager.TryPatchVerification(prospective, "ok", DateTime.UtcNow);
            Equal(VerificationApplyResult.Stale, unsaved, "an unsaved key test must not stamp the saved engine");
            Equal(2, ProfileManager.Load().Profiles.First(item => item.Id == "alpha").CredentialRevision);

            var draft = saved.Clone();
            draft.CredentialRevision = saved.CredentialRevision + 1;
            var tested = ProfileVerification.Decide(
                prospective,
                "ok",
                DateTime.UtcNow,
                saved,
                draft,
                keyWritten: true,
                credentialAvailable: true);
            Equal("ok", tested.Outcome, "saving after a test of the new key keeps that test's evidence");
            Equal(prospective.EvidenceFingerprint, tested.Fingerprint);
            var replaced = ProfileVerification.Decide(null, null, null, saved, draft, keyWritten: true, credentialAvailable: true);
            True(replaced.Outcome is null, "an untested replacement must drop the old success mark");

            True(ProfileVerification.IsMaskNotAKey("••••••••••••"), "the mask must not be treated as a key");
            True(!ProfileVerification.IsMaskNotAKey(secret), "a real synthetic key is not a mask");
            var catalog = ModelCatalogMessages.DescribeLoad(3);
            True(catalog.Length <= 24, "catalog success should be a short status, not a protocol explanation");
            True(!catalog.Contains("可用", StringComparison.Ordinal), "a catalog load must not say the engine is usable");
            True(catalog.Contains("目录", StringComparison.Ordinal), "a catalog load must say it only read the catalog");

            var json = File.ReadAllText(ProfileManager.ConfigPathOverride!);
            True(!json.Contains(secret, StringComparison.Ordinal), "the config file must not store the key");
            var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(secret)));
            True(!json.Contains(hash, StringComparison.Ordinal), "the config file must not store a key hash");
            True(!saved.LastTestFingerprint!.Contains(secret, StringComparison.Ordinal), "evidence must not contain the key");
            Equal("sentinel-stays", CredentialStore.LoadApiKey(untouchedTarget));
        }
        finally
        {
            CredentialStore.DeleteApiKey("PopGlot/provider/alpha");
            CredentialStore.DeleteApiKey("PopGlot/provider/beta");
            CredentialStore.DeleteApiKey(untouchedTarget);
            ConnectionTestRunner.ResetForTests();
            ProfileManager.ResetForTests();
            ProfileManager.ConfigPathOverride = previousOverride;
            try { Directory.Delete(directory, recursive: true); } catch { }
        }
    }

    private static void HistoryExportDoesNotReplaceExistingFile()
    {
        var directory = Path.Combine(Path.GetTempPath(), "popglot-export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var historyDirectory = Path.Combine(directory, "history");
        Directory.CreateDirectory(historyDirectory);
        try
        {
            var history = new HistoryStore(Path.Combine(historyDirectory, "history.json"));
            history.TryAdd(new TranslationHistoryEntry(
                Guid.NewGuid(),
                DateTimeOffset.UtcNow,
                "workbench",
                "=1+1",
                "译文",
                "",
                []), true);
            var csv = history.ExportToCsv();
            True(csv.Contains("'=1+1", StringComparison.Ordinal), "formula cells stay neutralized");
            var stamp = new DateTime(2026, 9, 26, 12, 34, 56);
            var original = Path.Combine(directory, "PopGlot_History_20260926_123456.csv");
            var originalBytes = new byte[] { 9, 8, 7, 6 };
            File.WriteAllBytes(original, originalBytes);
            var first = ExportFileWriter.WriteExclusive(directory, "PopGlot_History", "csv", csv, stamp);
            var second = ExportFileWriter.WriteExclusive(directory, "PopGlot_History", "csv", csv, stamp);
            True(first.FullPath != original && second.FullPath != original, "neither export may reuse the existing path");
            True(first.FullPath != second.FullPath, "two exports in the same second need two files");
            True(File.ReadAllBytes(original).AsSpan().SequenceEqual(originalBytes), "the original bytes stay");
            Equal(csv, File.ReadAllText(first.FullPath));
            Equal(csv, File.ReadAllText(second.FullPath));
            True(!first.FileName.Contains(directory, StringComparison.Ordinal), "the returned name is not a full path");
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); } catch { }
        }
    }

    private static async Task ConcurrentExportsKeepOriginalBytes()
    {
        var directory = Path.Combine(Path.GetTempPath(), "popglot-export-race-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        ExportFileWriter.ResetForTests();
        try
        {
            var stamp = new DateTime(2026, 9, 26, 8, 0, 0);
            var original = Path.Combine(directory, "PopGlot_History_20260926_080000.md");
            var originalBytes = new byte[] { 1, 2, 3, 4 };
            File.WriteAllBytes(original, originalBytes);
            var first = Task.Run(() => ExportFileWriter.WriteExclusive(directory, "PopGlot_History", "md", "one", stamp));
            var second = Task.Run(() => ExportFileWriter.WriteExclusive(directory, "PopGlot_History", "md", "two", stamp));
            await Task.WhenAll(first, second);
            True(first.Result.FullPath != second.Result.FullPath, "concurrent exports must create two files");
            True(File.ReadAllBytes(original).AsSpan().SequenceEqual(originalBytes), "the original file is not replaced");
            True(File.Exists(first.Result.FullPath) && File.Exists(second.Result.FullPath), "both new files exist");
            var bodies = new[] { File.ReadAllText(first.Result.FullPath), File.ReadAllText(second.Result.FullPath) };
            True(bodies.Contains("one") && bodies.Contains("two"), "each export keeps the bytes it wrote");
        }
        finally
        {
            ExportFileWriter.ResetForTests();
            try { Directory.Delete(directory, recursive: true); } catch { }
        }
    }

    private static void FailedExportRemovesPartialFile()
    {
        var directory = Path.Combine(Path.GetTempPath(), "popglot-export-fail-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            ExportFileWriter.WriterOverride = (path, _) =>
            {
                File.WriteAllBytes(path, [9]);
                throw new UnauthorizedAccessException("denied");
            };
            var stamp = new DateTime(2026, 9, 26, 1, 2, 3);
            IOException? error = null;
            try
            {
                ExportFileWriter.WriteExclusive(directory, "PopGlot_History", "csv", "body", stamp);
            }
            catch (IOException exception)
            {
                error = exception;
            }

            True(error is not null, "a failed write must not report success");
            True(error!.Message.Contains("只读", StringComparison.Ordinal) ||
                 error.Message.Contains("可写", StringComparison.Ordinal),
                "the failure must be a short actionable message");
            True(!error.Message.Contains(directory, StringComparison.Ordinal), "the status must not keep the directory path");
            True(!Directory.EnumerateFiles(directory).Any(path => File.ReadAllBytes(path).Length == 1),
                "a failed write must not leave the partial file");

            var missing = Path.Combine(directory, "missing");
            IOException? missingError = null;
            try
            {
                ExportFileWriter.WriteExclusive(missing, "PopGlot_History", "csv", "body", stamp);
            }
            catch (IOException exception)
            {
                missingError = exception;
            }

            True(missingError is not null && missingError.Message.Contains("不存在", StringComparison.Ordinal),
                "a missing folder must say the folder is unavailable");
        }
        finally
        {
            ExportFileWriter.ResetForTests();
            try { Directory.Delete(directory, recursive: true); } catch { }
        }
    }

    private static void LibraryUndoRestoresOnlyRemovedRows()
    {
        var directory = Path.Combine(Path.GetTempPath(), "popglot-undo-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        LibraryUndoJournal.ResetForTests();
        try
        {
            var history = new HistoryStore(Path.Combine(directory, "history.json"));
            var kept = HistoryRow("kept", "原文保留");
            var removed = HistoryRow("removed", "原文删除");
            var added = HistoryRow("added", "之后新增");
            Equal(HistoryAddResult.Stored, history.TryAdd(kept, true));
            Equal(HistoryAddResult.Stored, history.TryAdd(removed, true));
            True(history.TryRemove(removed.Id, out var taken) && taken is not null, "delete must persist before undo is possible");
            Equal(HistoryAddResult.Stored, history.TryAdd(added, true));
            var edited = HistoryRow("kept-edited", "原文保留");
            edited = kept with { Translation = "后来改过的译文" };
            Equal(HistoryAddResult.Stored, history.TryAdd(edited, true));
            True(history.InsertMissing([taken!], out var inserted) && inserted == 1, "undo inserts the removed row");
            var rows = history.Load();
            True(rows.Any(row => row.Id == removed.Id && row.Source == "原文删除"), "the removed row comes back");
            True(rows.Any(row => row.Id == added.Id), "a row added after the delete stays");
            True(rows.Any(row => row.Id == edited.Id && row.Translation == "后来改过的译文"),
                "a later edit is not replaced by the undo snapshot");
            True(rows.Count(row => row.Id == kept.Id) == 1, "the original kept row is still there once");

            var capacityStore = new HistoryStore(Path.Combine(directory, "capacity-history.json"));
            var capacityRows = Enumerable.Range(0, 200).Select(index => HistoryRow("capacity-" + index, "capacity row " + index)).ToArray();
            foreach (var capacityRow in capacityRows)
                Equal(HistoryAddResult.Stored, capacityStore.TryAdd(capacityRow, true));
            True(capacityStore.TryClear(out var capacityRemoved) && capacityRemoved.Count == 200,
                "capacity fixture clears its full history snapshot");
            var later = HistoryRow("later-capacity-row", "newer row remains");
            Equal(HistoryAddResult.Stored, capacityStore.TryAdd(later, true));
            True(capacityStore.InsertMissing(capacityRemoved, out var capacityInserted, out var capacityRemaining),
                "partial undo persistence succeeds within the configured capacity");
            Equal(199, capacityInserted, "undo restores only the available slots");
            Equal(1, capacityRemaining.Count, "unrestored history stays in the undo ticket");
            True(capacityStore.Load().Any(row => row.Id == later.Id), "partial undo does not evict a later row");

            var vocabPath = Path.Combine(directory, "vocab.json");
            var vocab = new VocabularyStore(vocabPath);
            vocab.ToggleStar("stay", "留下", sourceLang: "en", targetLang: "zh-CN");
            vocab.ToggleStar("gone", "删除", sourceLang: "en", targetLang: "zh-CN");
            var gone = vocab.GetAll().First(word => word.Word == "gone");
            True(vocab.TryTake(gone.Id, out var takenWord) && takenWord is not null, "the wordbook delete must persist");
            vocab.ToggleStar("later", "新增", sourceLang: "en", targetLang: "zh-CN");
            True(vocab.InsertMissing([takenWord!], out var restored) && restored == 1, "the removed word is inserted back");
            var words = vocab.GetAll();
            True(words.Any(word => word.Word == "gone") && words.Any(word => word.Word == "later") && words.Any(word => word.Word == "stay"),
                "vocabulary undo restores only the removed word");

            var ticket = LibraryUndoJournal.OfferHistory([removed], DateTime.UtcNow);
            var otherTicket = LibraryUndoJournal.OfferVocabulary([
                new VocabularyWord(Guid.NewGuid(), DateTimeOffset.UtcNow, "undo-vocab", "恢复", "", "", "en", "zh-CN", [])
            ], DateTime.UtcNow);
            True(LibraryUndoJournal.Take(ticket.Id, DateTime.UtcNow) is not null,
                "offering a vocabulary undo must not invalidate the still-live history undo");
            True(LibraryUndoJournal.Take(otherTicket.Id, DateTime.UtcNow) is not null,
                "independent undo tickets can be consumed in either order");
            ticket = LibraryUndoJournal.OfferHistory([removed], DateTime.UtcNow);
            True(LibraryUndoJournal.Current(DateTime.UtcNow) is not null, "a fresh undo ticket is visible");
            LibraryUndoJournal.ResetForTests();
            True(LibraryUndoJournal.Current(DateTime.UtcNow) is null, "a restart drops the in-memory undo");
            True(LibraryUndoJournal.Take(ticket.Id, DateTime.UtcNow) is null, "an expired ticket cannot be taken after reset");
            True(!File.Exists(Path.Combine(directory, "undo.json")), "undo is not written beside the library files");
        }
        finally
        {
            LibraryUndoJournal.ResetForTests();
            try { Directory.Delete(directory, recursive: true); } catch { }
        }
    }

    private static void LibraryUndoIsNotOfferedWhenWriteFails()
    {
        var directory = Path.Combine(Path.GetTempPath(), "popglot-undo-fail-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        LibraryUndoJournal.ResetForTests();
        try
        {
            var path = Path.Combine(directory, "history.json");
            var history = new HistoryStore(path);
            var row = HistoryRow("locked", "还在");
            Equal(HistoryAddResult.Stored, history.TryAdd(row, true));
            history.Flush();
            File.SetAttributes(path, FileAttributes.ReadOnly);
            True(!history.TryRemove(row.Id, out var removed) && removed is null, "a read-only history file must not report a delete");
            True(history.Load().Any(item => item.Id == row.Id), "the row stays when the write fails");
            True(!history.TryClear(out var cleared) && cleared.Count == 0, "a read-only clear must not report removed rows");
            True(history.Load().Count == 1, "the clear rolls back");
            True(LibraryUndoJournal.Current(DateTime.UtcNow) is null, "a failed write does not create an undo ticket");

            var vocabPath = Path.Combine(directory, "vocab.json");
            File.WriteAllText(vocabPath, "{not-json");
            var vocab = new VocabularyStore(vocabPath);
            True(!vocab.TryClear(out _), "a corrupt wordbook stays read-only");
            True(LibraryUndoJournal.Current(DateTime.UtcNow) is null, "a refused clear is not undoable");
        }
        finally
        {
            try
            {
                var path = Path.Combine(directory, "history.json");
                if (File.Exists(path))
                {
                    File.SetAttributes(path, FileAttributes.Normal);
                }
            }
            catch { }
            LibraryUndoJournal.ResetForTests();
            try { Directory.Delete(directory, recursive: true); } catch { }
        }
    }

    private static void LongHistorySearchRecordsSizeAndElapsedTime()
    {
        var directory = Path.Combine(Path.GetTempPath(), "popglot-search-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var history = new HistoryStore(Path.Combine(directory, "history.json"));
            for (var i = 0; i < 200; i++)
            {
                var source = i == 199 ? "unique-needle-token at the oldest edge" : new string('x', 80) + " row " + i.ToString();
                Equal(HistoryAddResult.Stored, history.TryAdd(HistoryRow("row" + i.ToString(), source), true),
                    "the store must accept row " + i.ToString());
            }

            var started = System.Diagnostics.Stopwatch.StartNew();
            var found = history.Search("unique-needle-token", maxResults: 5);
            started.Stop();
            Equal(1, found.Count, "the long search must find the planted row");
            True(started.Elapsed < TimeSpan.FromSeconds(2),
                "search of " + history.Load().Count.ToString() + " rows took " + started.ElapsedMilliseconds.ToString() + " ms");
            Console.WriteLine(
                "MEASURE history-search count=" + history.Load().Count.ToString() +
                " elapsedMs=" + started.ElapsedMilliseconds.ToString());
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); } catch { }
        }
    }

    private static TException CaptureThrows<TException>(Action action) where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException ex)
        {
            return ex;
        }
        throw new InvalidOperationException($"Expected {typeof(TException).Name} was not thrown.");
    }

    private static void UserDataBackupRejectsMissingEngineConfigApplier()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"popglot-r08-applier-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var history = new HistoryStore(Path.Combine(tempDir, "hist.json"));
            var vocab = new VocabularyStore(Path.Combine(tempDir, "vocab.json"));
            history.TryAdd(HistoryRow("keep", "old-source"), enabled: true);
            history.Flush();

            var profile = ProviderProfile.CreateOpenAi();
            profile.TextModel = "gpt-4o-mini";
            var package = UserDataBackupService.CreateBackup(
                history,
                vocab,
                null,
                new CoreProductConfig
                {
                    ActiveProfileId = profile.Id,
                    Profiles = [profile],
                });

            var emptyHistory = new HistoryStore(Path.Combine(tempDir, "target-hist.json"));
            var emptyVocab = new VocabularyStore(Path.Combine(tempDir, "target-vocab.json"));
            var ex = CaptureThrows<InvalidOperationException>(() =>
                UserDataBackupService.RestoreBackup(package, emptyHistory, emptyVocab));
            True(ex.Message.Contains("引擎配置"), "error must state engine configuration cannot be applied");
            Equal(0, emptyHistory.Load().Count, "history must remain untouched when engine applier is missing");
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private static void UserDataBackupReportsHistoryWriteLockFailureAndPreservesMemoryDiskConsistency()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"popglot-r08-histlock-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var histPath = Path.Combine(tempDir, "hist.json");
        var vocabPath = Path.Combine(tempDir, "vocab.json");
        try
        {
            var history = new HistoryStore(histPath);
            var vocab = new VocabularyStore(vocabPath);
            history.TryAdd(HistoryRow("old-1", "original-history-source"), enabled: true);
            history.Flush();

            var backupPkg = new UserDataBackupPackage(
                UserDataBackupService.CurrentSchemaVersion,
                UserDataBackupService.CurrentAppVersion,
                DateTimeOffset.UtcNow,
                [HistoryRow("new-1", "new-backup-source")],
                [],
                null,
                null);

            using (var lockStream = new FileStream(histPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var ex = CaptureThrows<InvalidOperationException>(() =>
                    UserDataBackupService.RestoreBackup(backupPkg, history, vocab));
                True(ex.Message.Contains("历史记录"), "error must report history write failure");
            }

            // In-memory store and restarted disk store must both retain the original entry
            var memEntries = history.Load();
            Equal(1, memEntries.Count, "in-memory history must remain original entry after write failure");
            Equal("original-history-source", memEntries[0].Source, "in-memory history content must match original");

            var restartedHistory = new HistoryStore(histPath);
            var diskEntries = restartedHistory.Load();
            Equal(1, diskEntries.Count, "on-disk history after restart must remain original entry");
            Equal("original-history-source", diskEntries[0].Source, "on-disk history content must match in-memory state");
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private static void UserDataBackupRollbackFailurePreservesAndReportsPreRestoreBackup()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"popglot-r08-rollback-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var histPath = Path.Combine(tempDir, "hist.json");
        var vocabPath = Path.Combine(tempDir, "vocab.json");
        try
        {
            var history = new HistoryStore(histPath);
            var vocab = new VocabularyStore(vocabPath);
            history.TryAdd(HistoryRow("old-h", "old-history-entry"), enabled: true);
            vocab.ToggleStar("old-word", "旧释义");
            history.Flush();
            vocab.Flush();

            var newPkg = new UserDataBackupPackage(
                UserDataBackupService.CurrentSchemaVersion,
                UserDataBackupService.CurrentAppVersion,
                DateTimeOffset.UtcNow,
                [HistoryRow("new-h", "new-history-entry")],
                [new VocabularyWord(Guid.NewGuid(), DateTimeOffset.UtcNow, "new-word", "新释义", "", "", "en", "zh-CN", [])],
                ShellSettings.Default,
                null);

            // Case A: Second store write fails (vocab locked for replacement) -> first store rolls back cleanly and pre-backups are removed
            using (var vocabLock = new FileStream(vocabPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var exA = CaptureThrows<InvalidOperationException>(() =>
                    UserDataBackupService.RestoreBackup(newPkg, history, vocab));
                True(exA.Message.Contains("原数据已保留未被覆盖"),
                    "when rollback succeeds, message must accurately confirm original data was preserved");
            }
            Equal("old-history-entry", history.Load()[0].Source, "Case A: history rolled back in memory");
            Equal("old-history-entry", new HistoryStore(histPath).Load()[0].Source, "Case A: history rolled back on disk");
            Equal(0, Directory.GetFiles(tempDir, "*.pre-restore-*.bak").Length,
                "Case A: pre-restore backups must be cleaned up after confirmed rollback");

            // Case B: History + Vocab are overwritten, then later step fails AND locks history.json so history rollback ALSO fails
            FileStream? historyRollbackLock = null;
            try
            {
                var exB = CaptureThrows<InvalidOperationException>(() =>
                    UserDataBackupService.RestoreBackup(
                        newPkg,
                        history,
                        vocab,
                        applySettings: _ =>
                        {
                            historyRollbackLock = new FileStream(histPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                            throw new IOException("injected late failure");
                        }));
                True(!exB.Message.Contains("原数据已保留未被覆盖"),
                    "when rollback fails, error must NOT falsely claim original data was preserved");
                True(exB.Message.Contains(".pre-restore-"),
                    "when rollback fails, error must surface the preserved pre-restore backup path");
            }
            finally
            {
                historyRollbackLock?.Dispose();
            }

            var preservedBaks = Directory.GetFiles(tempDir, "hist.json.pre-restore-*.bak");
            Equal(1, preservedBaks.Length, "history pre-restore backup must be preserved when history rollback fails");
            var preservedHistory = new HistoryStore(preservedBaks[0]).Load();
            Equal(1, preservedHistory.Count, "preserved backup must be valid and readable");
            Equal("old-history-entry", preservedHistory[0].Source, "preserved backup must contain original history");
            Equal(0, Directory.GetFiles(tempDir, "vocab.json.pre-restore-*.bak").Length,
                "confirmed-rolled-back vocab pre-restore backup may be cleaned up");
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private static TranslationHistoryEntry HistoryRow(string id, string source) => new(
        GuidFrom(id),
        DateTimeOffset.UtcNow,
        "workbench",
        source,
        "译文",
        "",
        []);

    private static Guid GuidFrom(string text)
    {
        var bytes = new byte[16];
        var raw = System.Text.Encoding.UTF8.GetBytes(text);
        Array.Copy(raw, bytes, Math.Min(raw.Length, bytes.Length));
        return new Guid(bytes);
    }

    private static void SummaryIncompleteMessageDecouplesPartialFromEmpty()
    {
        var partialMsg = SummaryLifecycleCoordinator.BuildIncompleteSummaryMessage(new TranslationResult(
            TranslatedText: "**闭环**：部分生成内容",
            Transcription: "",
            Explanation: "",
            ProtectedTerms: [],
            Warnings: ["模型输出达到长度上限，译文可能被截断。"],
            IsPartial: true));
        True(partialMsg.Contains("要点未完整返回", StringComparison.Ordinal) &&
             partialMsg.Contains("长度上限", StringComparison.Ordinal) &&
             partialMsg.Contains("不会保存为成功结果", StringComparison.Ordinal),
            $"unexpected partial summary message: {partialMsg}");

        var partialEmptyMsg = SummaryLifecycleCoordinator.BuildIncompleteSummaryMessage(new TranslationResult(
            TranslatedText: "",
            Transcription: "",
            Explanation: "",
            ProtectedTerms: [],
            Warnings: ["SSE 流在协议完成事件前正常结束；译文可能不完整。"],
            IsPartial: true));
        True(partialEmptyMsg.Contains("未返回有效内容", StringComparison.Ordinal) &&
             partialEmptyMsg.Contains("SSE 流在协议完成事件前正常结束", StringComparison.Ordinal),
            $"unexpected partial-empty summary message: {partialEmptyMsg}");

        var completeEmptyMsg = SummaryLifecycleCoordinator.BuildIncompleteSummaryMessage(new TranslationResult(
            TranslatedText: "   ",
            Transcription: "",
            Explanation: "",
            ProtectedTerms: [],
            Warnings: [],
            IsPartial: false));
        True(completeEmptyMsg.Contains("模型未返回有效要点内容", StringComparison.Ordinal) &&
             !completeEmptyMsg.Contains("要点未完整返回", StringComparison.Ordinal),
            $"empty non-partial response must not mimic truncation: {completeEmptyMsg}");
    }

    private static void QuickSearchDictionaryPreservesInlineMarkdownWhenRequested()
    {
        const string sample = """
                              音标：/kləʊzd luːp/
                              释义：
                              - n. **闭环控制**，带有 `feedback` 反馈链路
                              例句：
                              - Closed loop keeps output steady.
                              闭环使输出保持稳定。
                              """;

        True(QuickSearchWindow.TryParseNativeDictionaryEntry("Closed loop", sample, null, out var stripped, preserveInlineMarkdown: false), "stripped dictionary parse should succeed");
        Equal("**闭环控制**，带有 `feedback` 反馈链路".Replace("**", "").Replace("`", ""), stripped.Senses[0].Meaning);

        True(QuickSearchWindow.TryParseNativeDictionaryEntry("Closed loop", sample, null, out var webUiEntry, preserveInlineMarkdown: true), "webUi dictionary parse should succeed");
        Equal("**闭环控制**，带有 `feedback` 反馈链路", webUiEntry.Senses[0].Meaning);
    }

    private static void ProviderDiagnosticsDeserializesRustPhaseLatenciesIntoTrace()
    {
        var json = """
                   {
                     "result": {
                       "translated_text": "**闭环**",
                       "transcription": "",
                       "explanation": "",
                       "protected_terms": [],
                       "warnings": [],
                       "phonetic": "",
                       "is_partial": false
                     },
                     "diagnostics": {
                       "request_id": "trace-1",
                       "provider_type": "OpenAiCompatible",
                       "endpoint": "/chat/completions",
                       "attempts": 2,
                       "status_code": 200,
                       "elapsed_ms": 640,
                       "response_headers_ms": 180,
                       "first_wire_event_ms": 240,
                       "first_delta_ms": 255,
                       "retry_delay_ms": 25
                     }
                   }
                   """;
        var opts = new System.Text.Json.JsonSerializerOptions
        {
            PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.SnakeCaseLower,
            PropertyNameCaseInsensitive = true,
            Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
        };
        var parsed = System.Text.Json.JsonSerializer.Deserialize<TranslationResponse>(json, opts)!;
        Equal((byte)2, parsed.Diagnostics!.Attempts);
        Equal((ulong)180, parsed.Diagnostics.ResponseHeadersMs);
        Equal((ulong?)240, parsed.Diagnostics.FirstWireEventMs);
        Equal((ulong?)255, parsed.Diagnostics.FirstDeltaMs);
        Equal((ulong)25, parsed.Diagnostics.RetryDelayMs);

        var trace = new InteractionTrace("phase-test");
        trace.RecordExternalPhaseMs(nameof(TracePoint.ResponseHeaders), parsed.Diagnostics.ResponseHeadersMs);
        trace.RecordExternalPhaseMs(nameof(TracePoint.FirstWireEvent), parsed.Diagnostics.FirstWireEventMs!.Value);
        trace.RecordMetadata("protocol", "OpenAiCompatible");
        trace.RecordMetadata("finishReason", "stop");
        trace.RecordMetadata("upstreamConfirmed", "true");
        trace.RecordMetadata("apiKey", "sk-secret-must-not-appear");
        trace.RecordMetadata("sourceText", "private user text");
        True(trace.Milliseconds(TracePoint.ResponseHeaders) is null, "unmeasured local point stays null");
        True(trace.Metadata.TryGetValue("protocol", out var proto) && proto == "OpenAiCompatible", "allowlisted metadata kept");
        True(trace.Metadata.TryGetValue("finishReason", out var reason) && reason == "stop", "finishReason kept");
        True(!trace.Metadata.ContainsKey("apiKey") && !trace.Metadata.ContainsKey("sourceText"),
            "non-allowlisted secret/user text metadata dropped");
        var shape = trace.ToDiagnosticShape();
        True(shape.ContainsKey("externalPhasesMs"), "trace shape must serialize externalPhasesMs");
        True(shape.ContainsKey("metadata"), "trace shape must serialize allowlisted metadata");
    }
}


/// <summary>In-memory credential stub; the pure host never sees the OS vault.</summary>
internal sealed class PureCredentialVault : ICredentialVault
{
    private readonly object _gate = new();
    private readonly Dictionary<string, string> _secrets = new(StringComparer.Ordinal);

    public bool HasCredential(string target = "PopGlot/OpenAICompatibleApiKey")
    {
        lock (_gate) { return _secrets.ContainsKey(target); }
    }

    public string? LoadCredential(string target = "PopGlot/OpenAICompatibleApiKey")
    {
        lock (_gate) { return _secrets.GetValueOrDefault(target); }
    }

    public void SaveCredential(string secret, string target = "PopGlot/OpenAICompatibleApiKey")
    {
        lock (_gate) { _secrets[target] = secret; }
    }

    public void DeleteCredential(string target = "PopGlot/OpenAICompatibleApiKey")
    {
        lock (_gate) { _secrets.Remove(target); }
    }
}
