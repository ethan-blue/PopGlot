using System.IO;
using System.Text;
using System.Text.Json;
using PopGlot.Windows.Services;

namespace PopGlot.Windows.PureTests;

internal static class ComparisonSettingsTests
{
    private static void True(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    private static void Equal<T>(T expected, T actual, string message = "")
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException($"{message}: expected <{expected}>, got <{actual}>.");
        }
    }

    public static void ComparisonSettingsNormalizeAndRoundTrip(string root)
    {
        var dir = Path.Combine(root, $"cmp-settings-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "windows-shell.json");

        // 1. Legacy file with no TranslationComparison field -> defaults to disabled empty
        File.WriteAllText(path, "{\"SchemaVersion\":3,\"HistoryEnabled\":true}", Encoding.UTF8);
        var loadedLegacy = ShellSettingsStore.Load(path);
        var cmpLegacy = ComparisonSettings.NormalizeOrEmpty(loadedLegacy.TranslationComparison);
        True(!cmpLegacy.Enabled && !cmpLegacy.IsComparisonActive, "legacy config must keep comparison disabled");
        Equal(0, cmpLegacy.Engines?.Count ?? -1, "legacy config must have zero comparison entries");

        // 2. Normalization: dedup, keep Auto and drop Custom/empty/invalid, cap at MaxEngines (6)
        var raw = new ComparisonSettings(
            Enabled: true,
            Engines:
            [
                new ComparisonEngineRef(ComparisonEngineKind.FreeProvider, "Auto"),
                new ComparisonEngineRef(ComparisonEngineKind.FreeProvider, "Custom"),
                new ComparisonEngineRef(ComparisonEngineKind.Profile, ""),
                new ComparisonEngineRef((ComparisonEngineKind)99, "bad"),
                new ComparisonEngineRef(ComparisonEngineKind.FreeProvider, "google"),
                new ComparisonEngineRef(ComparisonEngineKind.Profile, "p-1"),
                new ComparisonEngineRef(ComparisonEngineKind.FreeProvider, "Google"), // duplicate
                new ComparisonEngineRef(ComparisonEngineKind.CustomApi, "ca-1"),
                new ComparisonEngineRef(ComparisonEngineKind.FreeProvider, "Bing"),
                new ComparisonEngineRef(ComparisonEngineKind.FreeProvider, "Youdao"),
                new ComparisonEngineRef(ComparisonEngineKind.FreeProvider, "MyMemory"),
                new ComparisonEngineRef(ComparisonEngineKind.FreeProvider, "Yandex"),
            ]);
        var normalized = raw.Normalize();
        True(normalized.Enabled && normalized.IsComparisonActive, "6 valid unique engines must activate comparison");
        Equal(ComparisonSettings.MaxEngines, normalized.Engines!.Count, "comparison group must cap at 6 engines");
        Equal("FreeProvider:auto", normalized.Engines[0].CanonicalKey, "first order must be preserved");
        Equal("FreeProvider:google", normalized.Engines[1].CanonicalKey, "second order must be preserved");
        Equal("Profile:p-1", normalized.Engines[2].CanonicalKey, "third order must be preserved");
        Equal("CustomApi:ca-1", normalized.Engines[3].CanonicalKey, "fourth order must be preserved");
        Equal("FreeProvider:bing", normalized.Engines[4].CanonicalKey, "fifth order must be preserved");
        Equal("FreeProvider:mymemory", normalized.Engines[5].CanonicalKey, "sixth order must be preserved");

        // 3. Single item -> Enabled normalizes to false, while keeping item in list
        var single = new ComparisonSettings(Enabled: true, Engines: [ComparisonEngineRef.ForProfile("p-only")]).Normalize();
        True(!single.Enabled && !single.IsComparisonActive, "single engine must disable comparison");
        Equal(1, single.Engines!.Count, "single item itself stays normalized");

        var cmpTencent = ComparisonEngineRef.TryNormalize(ComparisonEngineKind.FreeProvider, "tencent");
        var cmpVolc = ComparisonEngineRef.TryNormalize(ComparisonEngineKind.FreeProvider, "volcengine");
        True(cmpTencent is not null && cmpTencent.CanonicalKey == "FreeProvider:tencent", "Tencent must be selectable in comparison");
        True(cmpVolc is not null && cmpVolc.CanonicalKey == "FreeProvider:volcengine", "Volcengine must be selectable in comparison");

        // 4. Round-trip save -> load and backup v2 round-trip (preserving order & zero credentials)
        var settingsToSave = ShellSettings.Default with { TranslationComparison = normalized };
        ShellSettingsStore.Save(settingsToSave, path);
        var reloaded = ShellSettingsStore.Load(path);
        var loadedCmp = ComparisonSettings.NormalizeOrEmpty(reloaded.TranslationComparison);
        True(loadedCmp.IsComparisonActive, "persisted 6-engine group must stay active");
        Equal(ComparisonSettings.MaxEngines, loadedCmp.Engines!.Count);
        Equal("Profile:p-1", loadedCmp.Engines[2].CanonicalKey);

        var history = new HistoryStore(Path.Combine(dir, "history.json"));
        var vocab = new VocabularyStore(Path.Combine(dir, "vocab.json"));
        var backup = UserDataBackupService.CreateBackup(history, vocab, reloaded);
        var backupJson = UserDataBackupService.SerializeBackup(backup);
        True(!backupJson.Contains("sk-", StringComparison.Ordinal), "backup JSON must never contain credentials");
        var diff = UserDataBackupService.AnalyzeDifferences(backup, history, vocab);
        True(diff.SummaryText.Contains("多引擎对比组（6 个成员，已启用）", StringComparison.Ordinal),
            $"backup diff summary should mention comparison group: {diff.SummaryText}");

        var validated = UserDataBackupService.ValidateBackup(backupJson);
        True(validated.Status == BackupValidationStatus.Valid && validated.Package is not null, "backup must validate");
        ShellSettings? restored = null;
        UserDataBackupService.RestoreBackup(validated.Package!, history, vocab, s => restored = s);
        True(restored is not null, "restore must apply shell settings");
        var restoredCmp = ComparisonSettings.NormalizeOrEmpty(restored!.TranslationComparison);
        Equal(ComparisonSettings.MaxEngines, restoredCmp.Engines!.Count, "backup restore must preserve comparison member count");
        Equal("CustomApi:ca-1", restoredCmp.Engines[3].CanonicalKey, "backup restore must preserve comparison order");
    }

    public static void ComparisonEngineIdentityAndOrdering(string root)
    {
        var prevProfilePath = ProfileManager.ConfigPathOverride;
        var prevLiveSettings = OutboundPolicy.LiveSettingsLoader;
        try
        {
            var dir = Path.Combine(root, $"cmp-id-{Guid.NewGuid():N}");
            Directory.CreateDirectory(dir);
            ProfileManager.ConfigPathOverride = Path.Combine(dir, "profiles.json");
            ProfileManager.ResetForTests();

            var cred1 = "PopGlot/test/cmp-1";
            var cred2 = "PopGlot/test/cmp-2";
            var cred3 = "PopGlot/test/cmp-3";
            CredentialStore.SaveApiKey("test-key-1", cred1);
            CredentialStore.SaveApiKey("test-key-2", cred2);
            CredentialStore.SaveApiKey("test-key-3", cred3);

            var p1 = new ProviderProfile
            {
                Id = "p-openai-1",
                Name = "OpenAI (官方)",
                ProviderType = ProviderType.OpenAiCompatible,
                ApiBaseUrl = "https://api.openai.com/v1",
                TextModel = "gpt-4o-mini",
                CredentialTarget = cred1,
                SupportsText = true,
                IsEnabled = true,
            };
            var p2 = new ProviderProfile
            {
                Id = "p-openai-2",
                Name = "OpenAI (官方)",
                ProviderType = ProviderType.OpenAiCompatible,
                ApiBaseUrl = "https://api.openai.com/v1",
                TextModel = "gpt-4.1",
                CredentialTarget = cred2,
                SupportsText = true,
                IsEnabled = true,
            };
            var p3 = new ProviderProfile
            {
                Id = "p-openai-dup",
                Name = "备用一号",
                ProviderType = ProviderType.OpenAiCompatible,
                ApiBaseUrl = "https://api.openai.com/v1",
                TextModel = "gpt-4o-mini",
                CredentialTarget = cred3,
                SupportsText = true,
                IsEnabled = true,
            };
            ProfileManager.Save(new CoreProductConfig
            {
                ActiveProfileId = p1.Id,
                Profiles = [p1, p2, p3],
            });

            var liveSettings = new ProviderSettings(
                1, ProviderType.OpenAiCompatible, "https://api.openai.com/v1", "/chat/completions", "/chat/completions",
                "gpt-4o-mini", "", new Dictionary<string, string>(), "2023-06-01",
                true, false, true, TranslationMode.Auto, false, false, false, false, false,
                LanguageCatalog.Auto, "zh-CN", true, true);
            OutboundPolicy.LiveSettingsLoader = () => liveSettings;
            var coordinator = new TranslationCoordinator(executor: new PureResolutionExecutor(liveSettings));

            var cmp = new ComparisonSettings(true,
            [
                ComparisonEngineRef.ForProfile(p1.Id),
                ComparisonEngineRef.ForProfile(p2.Id),
                ComparisonEngineRef.ForProfile("does-not-exist"),
                ComparisonEngineRef.ForCustomApi("removed-custom"),
            ]);
            var resolved = coordinator.ResolveComparisonRoutes(cmp);
            Equal(4, resolved.Count);
            True(resolved[0].DisplayName != resolved[1].DisplayName,
                $"same provider short names must disambiguate: '{resolved[0].DisplayName}' vs '{resolved[1].DisplayName}'");
            True(resolved[0].DisplayName.Contains("gpt-4o-mini", StringComparison.Ordinal) &&
                 resolved[1].DisplayName.Contains("gpt-4.1", StringComparison.Ordinal),
                "disambiguated tabs should include compact model names");
            True(resolved[2].IsMissing && resolved[2].BlockError is not null, "missing profile must surface honest block error");
            True(resolved[3].IsMissing && resolved[3].BlockError is not null, "missing custom API must surface honest block error");
        }
        finally
        {
            ProfileManager.ConfigPathOverride = prevProfilePath;
            ProfileManager.ResetForTests();
            OutboundPolicy.LiveSettingsLoader = prevLiveSettings;
        }
    }

    public static async Task ComparisonProgressAndPreRegistrationCancelAsync()
    {
        // Verify pre-registration cancellation retry settles request once registered.
        using var cts = new CancellationTokenSource();
        var cancelCalls = 0;
        var registered = 0;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var workTask = CoreBridge.RunCancellableWithProbeAsync<string>(
            () =>
            {
                started.TrySetResult();
                Thread.Sleep(25);
                Volatile.Write(ref registered, 1);
                Thread.Sleep(25);
                return "done";
            },
            "req-race-test",
            tryCancel: _ =>
            {
                Interlocked.Increment(ref cancelCalls);
                return Volatile.Read(ref registered) == 1;
            },
            cts.Token);

        await started.Task;
        cts.Cancel();

        var threwCancel = false;
        try
        {
            await workTask;
        }
        catch (OperationCanceledException)
        {
            threwCancel = true;
        }
        True(threwCancel, "RunCancellableWithProbeAsync must surface OperationCanceledException");
        True(Volatile.Read(ref cancelCalls) >= 2 && Volatile.Read(ref registered) == 1,
            $"expected retry loop to catch late registration, calls={cancelCalls}");
    }

    private sealed class PureResolutionExecutor(ProviderSettings settings) : ITranslationExecutor
    {
        public ProviderSettings GetSettings() => settings;
        public (ProviderRoute? Text, ProviderRoute? Vision) ResolveRoutes() => ProfileManager.ResolveRoutes();
        public ResolvedRoute ResolveScreenshotRoute(ProviderSettings s, bool ocr) => ProfileManager.ResolveRoute(s, ocr);
        public string? LoadApiKey(string target) => CredentialStore.LoadApiKey(target);
        public bool IsOcrSupported => false;
        public Task<string> RecognizeOcrTextAsync(byte[] b, string sl, CancellationToken ct) => Task.FromResult(string.Empty);
        public TranslationStreamSession StreamText(string? k, string s, string sl, string tl, string sid, long ep, CancellationToken ct) =>
            throw new NotSupportedException();
        public TranslationStreamSession StreamTextDraft(ProviderSettings d, string k, string s, string sl, string tl, string sid, long ep, CancellationToken ct) =>
            throw new NotSupportedException();
        public TranslationStreamSession StreamVisionDraft(ProviderSettings d, string tk, string vk, byte[] img, string sl, string tl, string sid, long ep, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<TranslationResponse> TranslateFreeAsync(string s, string sl, string tl, FreeEngineAuthorization auth, CancellationToken ct) =>
            throw new NotSupportedException();
        public IReadOnlyList<CustomTranslationApiOptions> LoadCustomApis() => [];
    }
}
