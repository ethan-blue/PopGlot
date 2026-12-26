using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using PopGlot.Windows;
using PopGlot.Windows.Services;

namespace PopGlot.Windows.PureTests;

/// <summary>
/// Regression tests for Phase 2 reliability, storage resilience, concurrency,
/// clipboard write-back safety, and network timeout fixes.
/// </summary>
internal static class ReliabilityRegressionTests
{
    public static void ProfileManagerCorruptQuarantineAndLockNoWipe(string root)
    {
        var dir = Path.Combine(root, $"rel-profile-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var configPath = Path.Combine(dir, "product-config.json");
        var previousOverride = ProfileManager.ConfigPathOverride;
        try
        {
            ProfileManager.ResetForTests();
            ProfileManager.ConfigPathOverride = configPath;

            var seedProfile = new ProviderProfile
            {
                Id = "prof-1",
                Name = "Seed Engine",
                ProviderType = ProviderType.OpenAiCompatible,
                ApiBaseUrl = "https://api.deepseek.com/v1",
                TextEndpoint = "/chat/completions",
                TextModel = "deepseek-chat",
                SupportsText = true,
                IsEnabled = true,
            };
            var saved = ProfileManager.SaveApiProfile(seedProfile, editingId: null);
            Program.Equal(1, saved.Profiles.Count, "seed profile should persist cleanly");
            Program.True(!ProfileManager.LoadBlockedByAccess, "healthy save clears access-block flag");

            // 1. Transient exclusive file lock must block writes, never quarantine, and recover cleanly.
            ProfileManager.ResetForTests();
            ProfileManager.ConfigPathOverride = configPath;
            using (var fileLock = new FileStream(configPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var whileLocked = ProfileManager.Load();
                Program.Equal(0, whileLocked.Profiles.Count, "locked load returns uncached empty fallback");
                Program.True(ProfileManager.LoadBlockedByAccess, "locked load marks LoadBlockedByAccess");
                Program.True(
                    !Directory.EnumerateFiles(dir, "product-config.json.corrupt-*").Any(),
                    "locked product-config.json must never be quarantined as corrupt");

                Program.Throws<IOException>(() => ProfileManager.Save(new CoreProductConfig()));
                Program.Throws<IOException>(() => ProfileManager.SaveApiProfile(
                    new ProviderProfile
                    {
                        Id = "prof-2",
                        Name = "Blocked Engine",
                        ProviderType = ProviderType.OpenAiCompatible,
                        ApiBaseUrl = "https://api.openai.com/v1",
                        TextEndpoint = "/chat/completions",
                        TextModel = "gpt-4o-mini",
                        SupportsText = true,
                        IsEnabled = true,
                    },
                    editingId: null));
                Program.True(
                    !ProfileManager.TrySwitchActiveProfile("prof-1", out var switchErr) &&
                    !string.IsNullOrWhiteSpace(switchErr),
                    "switching profile while config is locked must fail without wiping config");
            }

            // Once unlocked, empty fallback was NOT cached so Load recovers the original profile.
            var recovered = ProfileManager.Load();
            Program.True(!ProfileManager.LoadBlockedByAccess, "unlocked load clears LoadBlockedByAccess");
            Program.Equal(1, recovered.Profiles.Count, "original profile must survive transient file lock");
            Program.Equal("prof-1", recovered.Profiles[0].Id, "recovered profile id matches");

            // 2. Corrupt JSON must be quarantined byte-identically (SHA-256 deduped) and allow recovery.
            const string corruptPayload = "{ \"SchemaVersion\": 7, \"Profiles\": [ broken";
            File.WriteAllText(configPath, corruptPayload, new UTF8Encoding(false));
            ProfileManager.ResetForTests();
            ProfileManager.ConfigPathOverride = configPath;

            var afterCorrupt1 = ProfileManager.Load();
            Program.Equal(0, afterCorrupt1.Profiles.Count, "corrupt load returns empty fallback");
            Program.True(!ProfileManager.LoadBlockedByAccess, "corrupt JSON does not mark access lock");
            Program.True(
                !string.IsNullOrWhiteSpace(ProfileManager.LastQuarantinePath) &&
                File.Exists(ProfileManager.LastQuarantinePath),
                "corrupt product-config.json must be quarantined");
            Program.Equal(
                corruptPayload,
                File.ReadAllText(ProfileManager.LastQuarantinePath!),
                "quarantined backup must be byte-identical to corrupt file");

            // Re-reading identical corrupt bytes must reuse the existing quarantine file.
            _ = ProfileManager.Load();
            var quarantineFiles = Directory.EnumerateFiles(dir, "product-config.json.corrupt-*").ToList();
            Program.Equal(1, quarantineFiles.Count, "identical corrupt product-config.json must be quarantined once");

            // Subsequent intentional save recovers cleanly.
            var recoveredSave = ProfileManager.SaveApiProfile(
                new ProviderProfile
                {
                    Id = "prof-recovered",
                    Name = "Recovered Engine",
                    ProviderType = ProviderType.OpenAiCompatible,
                    ApiBaseUrl = "https://api.deepseek.com/v1",
                    TextEndpoint = "/chat/completions",
                    TextModel = "deepseek-chat",
                    SupportsText = true,
                    IsEnabled = true,
                },
                editingId: null);
            Program.Equal(1, recoveredSave.Profiles.Count, "save after corrupt quarantine must succeed");
            ProfileManager.ResetForTests();
            ProfileManager.ConfigPathOverride = configPath;
            var reloaded = ProfileManager.Load();
            Program.Equal(1, reloaded.Profiles.Count, "recovered config must round-trip cleanly");
            Program.Equal("prof-recovered", reloaded.Profiles[0].Id, "recovered profile id persisted");
        }
        finally
        {
            ProfileManager.ResetForTests();
            ProfileManager.ConfigPathOverride = previousOverride;
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    public static void CustomTranslationApiStrictMutationGuardAndCorruptQuarantine(string root)
    {
        var dir = Path.Combine(root, $"rel-custom-api-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var previousRoot = StoragePaths.RootOverride;
        try
        {
            StoragePaths.RootOverride = dir;
            CustomTranslationApi.InvalidateCacheForTests();

            var api1 = new CustomTranslationApiOptions(
                Name: "Seed Custom",
                Endpoint: "https://translate.example.com/v1/seed",
                Id: "api-1",
                IsEnabled: true);
            _ = CustomTranslationApi.SaveEntry(api1, setActive: true);
            var listPath = Path.Combine(StoragePaths.CoreConfigDirectory, "custom-translation-api-list.json");
            Program.True(File.Exists(listPath), "custom-translation-api-list.json must exist after SaveEntry");

            // 1. Exclusive lock: mutations MUST throw IOException instead of wiping existing entries.
            CustomTranslationApi.InvalidateCacheForTests();
            using (var fileLock = new FileStream(listPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Program.Throws<IOException>(() => CustomTranslationApi.SaveEntry(
                    new CustomTranslationApiOptions(
                        Name: "Blocked",
                        Endpoint: "https://translate.example.com/v1/blocked",
                        Id: "api-2")));
                Program.Throws<IOException>(() => CustomTranslationApi.SetEnabled("api-1", false));
                Program.Throws<IOException>(() => CustomTranslationApi.DeleteEntry("api-1"));
                Program.True(
                    !Directory.EnumerateFiles(StoragePaths.CoreConfigDirectory, "*.corrupt-*").Any(),
                    "locked custom API file must never be quarantined");
            }

            // Unlocked: original entry survived untouched.
            var afterUnlock = CustomTranslationApi.LoadStore();
            Program.Equal(1, afterUnlock.Items.Count, "seed custom API must survive locked mutation attempts");
            Program.Equal("api-1", afterUnlock.Items[0].Id, "seed custom API id preserved");

            // 2. Corrupt JSON: LoadStoreStrict still throws, LoadStore quarantines once, SaveEntry recovers.
            const string corruptJson = "{ \"ActiveId\": \"api-1\", \"Items\": [ malformed";
            File.WriteAllText(listPath, corruptJson, new UTF8Encoding(false));
            CustomTranslationApi.InvalidateCacheForTests();

            Program.Throws<JsonException>(() => CustomTranslationApi.LoadStoreStrict());

            var fallback = CustomTranslationApi.LoadStore();
            Program.Equal(0, fallback.Items.Count, "corrupt LoadStore returns empty fallback");
            Program.True(
                !string.IsNullOrWhiteSpace(CustomTranslationApi.LastQuarantinePath) &&
                File.Exists(CustomTranslationApi.LastQuarantinePath),
                "corrupt custom API file must be quarantined");
            Program.Equal(
                corruptJson,
                File.ReadAllText(CustomTranslationApi.LastQuarantinePath!),
                "quarantined custom API backup must match original bytes");

            _ = CustomTranslationApi.LoadStore();
            var quarantines = Directory.EnumerateFiles(
                StoragePaths.CoreConfigDirectory,
                "custom-translation-api-list.json.corrupt-*").ToList();
            Program.Equal(1, quarantines.Count, "identical corrupt custom API bytes must be quarantined once");

            var apiRecovered = new CustomTranslationApiOptions(
                Name: "Recovered Custom",
                Endpoint: "https://translate.example.com/v1/recovered",
                Id: "api-recovered");
            _ = CustomTranslationApi.SaveEntry(apiRecovered, setActive: true);
            CustomTranslationApi.InvalidateCacheForTests();
            var reloaded = CustomTranslationApi.LoadStoreStrict();
            Program.Equal(1, reloaded.Items.Count, "SaveEntry must recover cleanly after corrupt quarantine");
            Program.Equal("api-recovered", reloaded.Items[0].Id, "recovered custom API persisted");
        }
        finally
        {
            StoragePaths.RootOverride = previousRoot;
            CustomTranslationApi.InvalidateCacheForTests();
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    public static void GlossaryStoreCorruptQuarantineAndRecovery(string root)
    {
        var dir = Path.Combine(root, $"rel-glossary-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var previousRoot = StoragePaths.RootOverride;
        try
        {
            StoragePaths.RootOverride = dir;
            GlossaryStore.InvalidateCacheForTests();
            Directory.CreateDirectory(Path.GetDirectoryName(GlossaryStore.FilePath)!);

            const string corruptJson = "[{ \"SourceTerm\": \"GPU\", broken";
            File.WriteAllText(GlossaryStore.FilePath, corruptJson, new UTF8Encoding(false));

            // Strict export read must still throw JsonException AND quarantine the corrupt payload.
            Program.Throws<JsonException>(() => GlossaryStore.ReadEntries(strict: true));
            Program.True(
                !string.IsNullOrWhiteSpace(GlossaryStore.LastQuarantinePath) &&
                File.Exists(GlossaryStore.LastQuarantinePath),
                "corrupt glossary.json must be quarantined");
            Program.Equal(
                corruptJson,
                File.ReadAllText(GlossaryStore.LastQuarantinePath!),
                "quarantined glossary backup must be byte-identical");

            // Non-strict Load returns empty and deduplicates the quarantine file.
            var loaded = GlossaryStore.Load();
            Program.Equal(0, loaded.Count, "corrupt glossary load returns empty list");
            var quarantines = Directory.EnumerateFiles(
                Path.GetDirectoryName(GlossaryStore.FilePath)!,
                "glossary.json.corrupt-*").ToList();
            Program.Equal(1, quarantines.Count, "identical corrupt glossary must be quarantined once");

            // Incremental partial edits (Upsert/Remove) must stay fail-closed on corrupt JSON
            // so a single edit cannot wipe unreadable user entries.
            Program.Throws<JsonException>(() => GlossaryStore.Upsert(new GlossaryEntry("GPU", "显卡", KeepOriginal: false, Enabled: true)));
            Program.Equal(corruptJson, File.ReadAllText(GlossaryStore.FilePath), "Upsert must leave corrupt file untouched");

            // Intentional full-table Save (e.g. backup restore) recovers cleanly after quarantine.
            GlossaryStore.Save([new GlossaryEntry("GPU", "显卡", KeepOriginal: false, Enabled: true)]);
            GlossaryStore.InvalidateCacheForTests();
            var recovered = GlossaryStore.ReadEntries(strict: true);
            Program.Equal(1, recovered.Count, "full Save after corrupt quarantine must persist cleanly");
            Program.Equal("GPU", recovered[0].SourceTerm, "recovered glossary source matches");
            Program.Equal("显卡", recovered[0].TargetTerm, "recovered glossary target matches");
        }
        finally
        {
            StoragePaths.RootOverride = previousRoot;
            GlossaryStore.InvalidateCacheForTests();
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    public static void VocabularyStoreSinglePassUtf8NoFakeStarAndRetryLoad(string root)
    {
        var dir = Path.Combine(root, $"rel-vocab-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var sampleWord = new VocabularyWord(
                Guid.NewGuid(),
                DateTimeOffset.UtcNow,
                "resilience",
                "弹性",
                "/rɪˈzɪliəns/",
                "ability to recover quickly",
                "en",
                "zh-CN",
                ["core"]);
            var arrayJson = JsonSerializer.Serialize(new List<VocabularyWord> { sampleWord });
            var legacyObjectJson = JsonSerializer.Serialize(sampleWord);

            // 1. Single-pass UTF-8 (no BOM, with UTF-8 BOM, UTF-16 LE BOM, and legacy object root).
            var utf8Path = Path.Combine(dir, "vocab-utf8.json");
            File.WriteAllBytes(utf8Path, Encoding.UTF8.GetBytes(arrayJson));
            var utf8Store = new VocabularyStore(utf8Path);
            Program.Equal(VocabularyLoadState.Ok, utf8Store.LoadState, "plain UTF-8 array loads cleanly");
            Program.Equal(1, utf8Store.GetAll().Count, "plain UTF-8 array restores entry");

            var utf8BomPath = Path.Combine(dir, "vocab-utf8bom.json");
            File.WriteAllBytes(utf8BomPath, [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(arrayJson)]);
            var utf8BomStore = new VocabularyStore(utf8BomPath);
            Program.Equal(VocabularyLoadState.Ok, utf8BomStore.LoadState, "UTF-8 BOM array loads cleanly");
            Program.Equal(1, utf8BomStore.GetAll().Count, "UTF-8 BOM array restores entry");

            var utf16LePath = Path.Combine(dir, "vocab-utf16le.json");
            File.WriteAllBytes(utf16LePath, [0xFF, 0xFE, .. Encoding.Unicode.GetBytes(arrayJson)]);
            var utf16LeStore = new VocabularyStore(utf16LePath);
            Program.Equal(VocabularyLoadState.Ok, utf16LeStore.LoadState, "UTF-16 LE BOM array loads cleanly");
            Program.Equal(1, utf16LeStore.GetAll().Count, "UTF-16 LE BOM array restores entry");

            var legacyPath = Path.Combine(dir, "vocab-legacy.json");
            File.WriteAllBytes(legacyPath, Encoding.UTF8.GetBytes(legacyObjectJson));
            var legacyStore = new VocabularyStore(legacyPath);
            Program.Equal(VocabularyLoadState.Ok, legacyStore.LoadState, "legacy single-object JSON loads cleanly");
            Program.Equal(1, legacyStore.GetAll().Count, "legacy single-object JSON restores entry");

            // 2. Commit-on-success: a failed disk write never exposes a fake star to concurrent readers.
            var failPath = Path.Combine(dir, "vocab-fail.json");
            var observedStarDuringWrite = false;
            VocabularyStore? failStore = null;
            failStore = new VocabularyStore(
                failPath,
                persistTimeout: TimeSpan.FromSeconds(2),
                writeBytesOverride: (_, _) =>
                {
                    observedStarDuringWrite = failStore!.IsStarred("ghost", "en", "zh-CN");
                    return false;
                });
            var failedToggle = failStore.ToggleStar("ghost", "幽灵", sourceLang: "en", targetLang: "zh-CN");
            Program.True(!failedToggle.Persisted, "failed write must report Persisted=false");
            Program.True(!failedToggle.Starred, "failed add must report Starred=false");
            Program.Equal(VocabularySaveStatus.WriteFailed, failedToggle.Status, "failed write reports WriteFailed");
            Program.True(!observedStarDuringWrite, "concurrent reader during in-flight write must never see uncommitted star");
            Program.True(!failStore.IsStarred("ghost", "en", "zh-CN"), "failed write must leave IsStarred false");
            Program.Equal(0, failStore.GetAll().Count, "failed write must leave store empty");

            // 3. Bounded persist timeout cancels / compensates instead of hanging caller indefinitely.
            var slowPath = Path.Combine(dir, "vocab-slow.json");
            using var gate = new ManualResetEventSlim(false);
            var slowStore = new VocabularyStore(
                slowPath,
                persistTimeout: TimeSpan.FromMilliseconds(80),
                writeBytesOverride: (path, bytes) =>
                {
                    gate.Wait(TimeSpan.FromSeconds(2));
                    File.WriteAllBytes(path, bytes);
                    return true;
                });
            // Ensure the background writer loop is already parked on the channel before timing out.
            slowStore.Flush(1000);
            var timedOut = slowStore.ToggleStar("timeout-word", "超时词", sourceLang: "en", targetLang: "zh-CN");
            Program.True(!timedOut.Persisted, "stalled write must time out with Persisted=false");
            Program.Equal(VocabularySaveStatus.WriteFailed, timedOut.Status, "timed-out write reports WriteFailed");
            gate.Set();
            slowStore.Flush(2000);
            var diskAfterCompensate = new VocabularyStore(slowPath);
            Program.Equal(
                slowStore.GetAll().Count,
                diskAfterCompensate.GetAll().Count,
                "after timeout compensation, in-memory and on-disk vocabulary snapshots must agree");

            // 4. RetryLoad recovers cleanly from transient lock without allocating a scratch store.
            var lockPath = Path.Combine(dir, "vocab-lock.json");
            File.WriteAllBytes(lockPath, Encoding.UTF8.GetBytes(arrayJson));
            VocabularyStore lockedStore;
            using (var fileLock = new FileStream(lockPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                lockedStore = new VocabularyStore(lockPath);
                Program.Equal(VocabularyLoadState.Locked, lockedStore.LoadState, "locked file enters Locked state");
                Program.True(!lockedStore.RetryLoad(), "RetryLoad while still locked returns false");
            }
            Program.True(lockedStore.RetryLoad(), "RetryLoad succeeds once file lock is released");
            Program.Equal(VocabularyLoadState.Ok, lockedStore.LoadState, "RetryLoad restores Ok state");
            Program.Equal(1, lockedStore.GetAll().Count, "RetryLoad loads persisted word");
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    public static async Task ClipboardWriteBackRestoreGuardOnFailureAsync()
    {
        var staCalls = 0;
        var restoreCalls = 0;
        uint sequence = 100;

        Task FakeRunInSta(Action action)
        {
            staCalls++;
            action();
            return Task.CompletedTask;
        }

        void FakeRestore() => restoreCalls++;

        // 1. Clipboard was never written (TryWriteTextAsync failed): must NOT touch clipboard.
        var restoredWhenUnwritten = await WindowsSelectionClipboardAdapter.RestoreOnFailedWriteBackAsync(
            wroteClipboard: false,
            () => sequence,
            writtenSequence: 100,
            FakeRunInSta,
            FakeRestore);
        Program.True(!restoredWhenUnwritten, "must not restore when clipboard was never overwritten");
        Program.Equal(0, staCalls, "no STA dispatch when clipboard was never overwritten");
        Program.Equal(0, restoreCalls, "restore callback must not run when unwritten");

        // 2. Clipboard was written, but user copied something newer (sequence advanced): must NOT clobber.
        sequence = 101;
        var restoredWhenChanged = await WindowsSelectionClipboardAdapter.RestoreOnFailedWriteBackAsync(
            wroteClipboard: true,
            () => sequence,
            writtenSequence: 100,
            FakeRunInSta,
            FakeRestore);
        Program.True(!restoredWhenChanged, "must not overwrite newer user clipboard copy");
        Program.Equal(0, staCalls, "no STA dispatch when sequence changed");
        Program.Equal(0, restoreCalls, "restore callback must not run when sequence changed");

        // 3. Clipboard was written and sequence still matches ours: MUST restore exactly once.
        sequence = 100;
        var restoredWhenMatching = await WindowsSelectionClipboardAdapter.RestoreOnFailedWriteBackAsync(
            wroteClipboard: true,
            () => sequence,
            writtenSequence: 100,
            FakeRunInSta,
            FakeRestore);
        Program.True(restoredWhenMatching, "must restore when we overwrote clipboard and sequence matches");
        Program.Equal(1, staCalls, "STA dispatch runs once on valid restore");
        Program.Equal(1, restoreCalls, "restore callback runs once on valid restore");
    }

    public static void UserDataBackupDefaultPromptApplierEqualityAcrossClasses()
    {
        // Calling from a separate class allocates a distinct delegate instance
        // pointing at UserDataBackupService.ApplyPromptTemplatesAsync; value
        // equality (not ReferenceEquals) must recognize it as the default applier.
        Func<IReadOnlyList<PromptTemplateDto>, Task<IReadOnlyList<PromptTemplateDto>>> crossClassDelegate =
            UserDataBackupService.ApplyPromptTemplatesAsync;
        Program.True(
            UserDataBackupService.IsDefaultPromptTemplatesApplier(crossClassDelegate),
            "cross-class delegate to ApplyPromptTemplatesAsync must match default applier");

        Func<IReadOnlyList<PromptTemplateDto>, Task<IReadOnlyList<PromptTemplateDto>>> customDelegate =
            templates => Task.FromResult(templates);
        Program.True(
            !UserDataBackupService.IsDefaultPromptTemplatesApplier(customDelegate),
            "custom delegate must not match default applier");
        Program.True(
            !UserDataBackupService.IsDefaultPromptTemplatesApplier(null),
            "null delegate must not match default applier");
    }

    public static async Task EdgeTtsAndModelCatalogTimeoutsThrowTimeoutExceptionAsync()
    {
        var previousFactory = EdgeTtsService.WebSocketFactory;
        try
        {
            // 1. EdgeTts connect hang must throw TimeoutException (not OperationCanceledException)
            // so TtsService falls back cleanly to offline Windows SAPI.
            EdgeTtsService.WebSocketFactory = async (_, ct) =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                return new HangingReceiveWebSocket();
            };
            await Program.ThrowsAsync<TimeoutException>(() => EdgeTtsService.SynthesizeToMp3FileAsync(
                "hello world",
                "en-US-JennyNeural",
                CancellationToken.None,
                connectTimeout: TimeSpan.FromMilliseconds(60),
                receiveIdleTimeout: TimeSpan.FromMilliseconds(60),
                totalTimeout: TimeSpan.FromMilliseconds(300)));

            // 2. EdgeTts receive-idle hang after open must throw TimeoutException.
            EdgeTtsService.WebSocketFactory = (_, _) => Task.FromResult<WebSocket>(new HangingReceiveWebSocket());
            await Program.ThrowsAsync<TimeoutException>(() => EdgeTtsService.SynthesizeToMp3FileAsync(
                "hello world",
                "en-US-JennyNeural",
                CancellationToken.None,
                connectTimeout: TimeSpan.FromSeconds(1),
                receiveIdleTimeout: TimeSpan.FromMilliseconds(60),
                totalTimeout: TimeSpan.FromMilliseconds(500)));

            // 3. Explicit caller cancellation must still propagate OperationCanceledException
            // (never TimeoutException) so Stop() never triggers offline SAPI fallback.
            using var callerCts = new CancellationTokenSource();
            callerCts.Cancel();
            await Program.ThrowsAsync<OperationCanceledException>(() => EdgeTtsService.SynthesizeToMp3FileAsync(
                "hello world",
                "en-US-JennyNeural",
                callerCts.Token,
                connectTimeout: TimeSpan.FromSeconds(1),
                receiveIdleTimeout: TimeSpan.FromSeconds(1),
                totalTimeout: TimeSpan.FromSeconds(2)));
        }
        finally
        {
            EdgeTtsService.WebSocketFactory = previousFactory;
        }

        // 4. ModelCatalogService slowloris body hang after HTTP 200 headers must throw TimeoutException.
        var loopbackSettings = new ProviderSettings(
            3, ProviderType.OpenAiCompatible, "http://127.0.0.1:11434/v1", "/chat/completions", "/chat/completions",
            "", "", new Dictionary<string, string>(), "2023-06-01", true, false, true,
            TranslationMode.Auto, false, false, false, false, false, "auto", "zh-CN", true, true);
        using var handler = new HangingBodyHttpHandler();
        await Program.ThrowsAsync<TimeoutException>(() => ModelCatalogService.FetchAsync(
            loopbackSettings,
            "test-key",
            CancellationToken.None,
            testHandler: handler,
            wholeRequestTimeout: TimeSpan.FromMilliseconds(80)));
    }

    public static void LowLevelHookHostRapidStartDisposeRace()
    {
        for (var i = 0; i < 8; i++)
        {
            var host = new LowLevelHookHost();
            using var startGate = new ManualResetEventSlim(false);
            var worker = Task.Run(() =>
            {
                startGate.Wait();
                try
                {
                    // enabled:false starts the dedicated message-loop thread without
                    // installing any OS-global hook, exercising the startup/dispose race safely.
                    _ = host.SetMouseHookEnabled(false);
                }
                catch (ObjectDisposedException)
                {
                }
            });

            startGate.Set();
            if ((i & 1) == 1)
            {
                Thread.SpinWait(500);
            }
            host.Dispose();
            Program.True(worker.Wait(TimeSpan.FromSeconds(4)), $"hook worker must not hang on iteration {i}");
            Program.True(!host.IsThreadAlive, $"hook thread must be stopped after Dispose on iteration {i}");
            Program.Throws<ObjectDisposedException>(() => host.SetMouseHookEnabled(false));
            // Idempotent Dispose.
            host.Dispose();
        }
    }

    private sealed class HangingReceiveWebSocket : WebSocket
    {
        private WebSocketState _state = WebSocketState.Open;

        public override WebSocketCloseStatus? CloseStatus => null;
        public override string? CloseStatusDescription => null;
        public override WebSocketState State => _state;
        public override string? SubProtocol => null;

        public override void Abort() => _state = WebSocketState.Aborted;

        public override Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
        {
            _state = WebSocketState.Closed;
            return Task.CompletedTask;
        }

        public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
        {
            _state = WebSocketState.CloseSent;
            return Task.CompletedTask;
        }

        public override void Dispose() => _state = WebSocketState.Closed;

        public override async Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new WebSocketReceiveResult(0, WebSocketMessageType.Close, endOfMessage: true);
        }

        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }
    }

    private sealed class HangingBodyHttpHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(new HangingReadStream()),
            };
            return Task.FromResult(response);
        }
    }

    private sealed class HangingReadStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
