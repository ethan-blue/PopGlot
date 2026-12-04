using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using PopGlot.Windows;
using PopGlot.Windows.Services;
using PopGlot.Windows.Services.AiConnections;

namespace PopGlot.Windows.PureTests;

internal static partial class Program
{
    private static void ReviewItems_01_09_16_HistoryLockQuarantineRollbackAndSecretFilter(string root)
    {
        var dir = Path.Combine(root, $"review-hist-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var histPath = Path.Combine(dir, "history.json");
            var seedStore = new HistoryStore(histPath);
            var existingEntry = new TranslationHistoryEntry(
                Guid.NewGuid(),
                DateTimeOffset.UtcNow,
                "Manual",
                "Existing source",
                "已有译文",
                "",
                []);
            Equal(HistoryAddResult.Stored, seedStore.TryAdd(existingEntry, enabled: true));

            // Item 9: expanded sensitive content detection blocks secrets before persisting.
            foreach (var sensitive in new[]
            {
                "{\"access_token\":\"tok_1234567890\"}",
                "refresh_token=rf_abcdef123456",
                "Authorization: Bearer eyJhbGciOiJIUzI1NiJ9.payload.sig",
                "https://deploy:s3cr3tPass@internal.example.com/repo",
                "https://api.example.com/v1?api_key=sk-test-value-999",
                "token is ghp_1234567890abcdefghij1234567890",
                "key AIzaSyTestKey1234567890abcdefghijk",
            })
            {
                var rejected = seedStore.TryAdd(
                    new TranslationHistoryEntry(
                        Guid.NewGuid(),
                        DateTimeOffset.UtcNow,
                        "Manual",
                        sensitive,
                        "译文",
                        "",
                        []),
                    enabled: true);
                Equal(HistoryAddResult.SkippedSensitiveOrLarge, rejected,
                    $"sensitive input must be rejected: {sensitive}");
            }

            // Item 1: locking history.json must mark LoadState=Locked, avoid quarantine, and reject writes.
            seedStore.Flush();
            HistoryStore? readerStore = null;
            using (var fileLock = new FileStream(histPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                readerStore = new HistoryStore(histPath);
                var whileLocked = readerStore.Load();
                Equal(HistoryLoadState.Locked, readerStore.LoadState);
                Equal(0, whileLocked.Count);
                True(!Directory.EnumerateFiles(dir, "history.json.corrupt-*").Any(),
                    "locked history.json must NEVER be quarantined as corrupt");

                var addWhileLocked = readerStore.TryAdd(
                    new TranslationHistoryEntry(
                        Guid.NewGuid(),
                        DateTimeOffset.UtcNow,
                        "Manual",
                        "New blocked input",
                        "不会丢失原有磁盘数据",
                        "",
                        []),
                    enabled: true);
                Equal(HistoryAddResult.Failed, addWhileLocked);
            }

            // Once unlocked, pending reload recovers disk entries cleanly.
            var recovered = readerStore.GetRecent(10);
            Equal(HistoryLoadState.Ok, readerStore.LoadState);
            Equal(1, recovered.Count);
            Equal(existingEntry.Id, recovered[0].Id);

            // Item 16: failed atomic write rolls back in-memory list so memory matches disk.
            var prevAttrs = File.GetAttributes(histPath);
            try
            {
                File.SetAttributes(histPath, prevAttrs | FileAttributes.ReadOnly);
                var failedEntry = new TranslationHistoryEntry(
                    Guid.NewGuid(),
                    DateTimeOffset.UtcNow,
                    "Manual",
                    "Rollback candidate",
                    "回滚译文",
                    "",
                    []);
                var writeResult = readerStore.TryAdd(failedEntry, enabled: true);
                Equal(HistoryAddResult.Failed, writeResult);
                var afterFail = readerStore.GetRecent(10);
                Equal(1, afterFail.Count, "failed persist must roll back in-memory entries to last persisted state");
                Equal(existingEntry.Id, afterFail[0].Id);
            }
            finally
            {
                File.SetAttributes(histPath, prevAttrs);
            }
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    private static void ReviewItem_03_LegacyCredentialMigrationAndIsolation(string root)
    {
        var oldRoot = StoragePaths.RootOverride;
        var isolated = Path.Combine(root, $"review-cred-mig-{Guid.NewGuid():N}");
        Directory.CreateDirectory(isolated);
        var vault = new PureCredentialVault();
        var oldVault = CredentialStore.OverrideVault;
        try
        {
            StoragePaths.RootOverride = isolated;
            CredentialStore.OverrideVault = vault;
            ProfileManager.ResetForTests();

            vault.SaveCredential("sk-legacy-owner-key", CredentialStore.DefaultTargetName);

            var owner = new ProviderProfile
            {
                Id = "owner-a",
                Name = "Owner A",
                ExecutionKind = EngineExecutionKindNames.Format(EngineExecutionKind.NativeApi),
                ApiBaseUrl = "https://api.a.example/v1",
                TextModel = "model-a",
                CredentialTarget = "PopGlot/Profiles/owner-a",
                IsEnabled = true,
            };
            var other = new ProviderProfile
            {
                Id = "other-b",
                Name = "Other B",
                ExecutionKind = EngineExecutionKindNames.Format(EngineExecutionKind.NativeApi),
                ApiBaseUrl = "https://api.b.example/v1",
                TextModel = "model-b",
                CredentialTarget = "PopGlot/Profiles/other-b",
                IsEnabled = true,
            };

            // Without trustworthy original service/origin evidence, active profile alone must NOT claim the legacy key.
            var unverifiedSeed = new CoreProductConfig
            {
                ActiveProfileId = owner.Id,
                LegacyGlobalKeyMigrated = false,
                Profiles = [new ProviderProfile(owner), new ProviderProfile(other)],
            };
            True(!ProfileManager.MigrateLegacyGlobalCredentialInMemory(unverifiedSeed),
                "active profile alone without original source evidence must not migrate legacy key");
            True(vault.HasCredential(CredentialStore.DefaultTargetName),
                "legacy global key must remain intact when ownership cannot be proven");
            True(!string.IsNullOrWhiteSpace(ProfileManager.GetLegacyCredentialRebindNotice()),
                "unproven legacy key must surface a rebind prompt");

            // Even if provider-settings.json points to owner-a while active is other-b, an existing
            // multi-profile config must NOT trust provider-settings.json (it can be overwritten by ApplyActiveToCore).
            File.WriteAllText(
                Path.Combine(isolated, "provider-settings.json"),
                """{"schema_version":3,"provider_type":"OpenAiCompatible","api_base_url":"https://api.a.example/v1","text_model":"model-a","api_key_configured":true}""");

            var seed = new CoreProductConfig
            {
                ActiveProfileId = other.Id,
                LegacyGlobalKeyMigrated = false,
                Profiles = [owner, other],
            };
            True(!ProfileManager.MigrateLegacyGlobalCredentialInMemory(seed),
                "existing profile config without independent originalOrigin must refuse provider-settings.json");
            True(vault.HasCredential(CredentialStore.DefaultTargetName),
                "legacy global key must stay preserved when independent binding is absent");
            True(!vault.HasCredential(owner.CredentialTarget) && !vault.HasCredential(other.CredentialTarget),
                "neither profile may receive legacy key from mutable provider-settings.json");
            True(!string.IsNullOrWhiteSpace(ProfileManager.GetLegacyCredentialRebindNotice()),
                "refused migration must surface rebind notice");

            // With an explicit independent non-overwritable originalOrigin for owner-a while active is other-b,
            // migration moves the key ONLY to owner-a and isolates other-b.
            var migrated = ProfileManager.MigrateLegacyGlobalCredentialInMemory(
                seed,
                originalOrigin: "https://api.a.example/v1");
            True(migrated, "independent originalOrigin must allow migration to original service A");
            Equal("sk-legacy-owner-key", vault.LoadCredential(owner.CredentialTarget));
            Equal("https://api.a.example:443", owner.CredentialOrigin);
            Equal(owner.CredentialTarget, ProfileManager.ResolveCredentialTargetFor(seed.Profiles[0]));
            Equal(other.CredentialTarget, ProfileManager.ResolveCredentialTargetFor(seed.Profiles[1]));
            True(!vault.HasCredential(other.CredentialTarget), "non-owner profile must never receive migrated legacy key");
            Equal(null, ProfileManager.GetLegacyCredentialRebindNotice(), "rebind notice clears once migrated");

            // Even if legacy global slot is re-populated later, ResolveCredentialTargetFor never falls back to it,
            // and clearing owner key sets CredentialCleared and blocks origin reuse.
            vault.SaveCredential("sk-stale-global", CredentialStore.DefaultTargetName);
            vault.DeleteCredential(owner.CredentialTarget);
            owner.CredentialCleared = true;
            owner.CredentialOrigin = string.Empty;
            True(!CredentialOriginBinding.CanReuseStoredCredential(owner, owner.ApiBaseUrl),
                "clearing key must prevent stored-credential origin reuse");
            Equal(string.Empty, ProfileManager.ResolveCredentialTargetFor(owner));
            True(ProfileManager.ResolveCredentialTargetFor(other) != CredentialStore.DefaultTargetName,
                "non-owner profile must never fall back to legacy DefaultTargetName");
            Equal(string.Empty, owner.CredentialOrigin);
        }
        finally
        {
            ProfileManager.ResetForTests();
            CredentialStore.OverrideVault = oldVault;
            StoragePaths.RootOverride = oldRoot;
            try { Directory.Delete(isolated, recursive: true); } catch { }
        }
    }

    private static void ReviewItem_03_LegacyMigrationActiveBDiffersFromOriginalA(string root)
    {
        var oldRoot = StoragePaths.RootOverride;
        var isolated = Path.Combine(root, $"review-cred-b-vs-a-{Guid.NewGuid():N}");
        Directory.CreateDirectory(isolated);
        var vault = new PureCredentialVault();
        var oldVault = CredentialStore.OverrideVault;
        try
        {
            StoragePaths.RootOverride = isolated;
            CredentialStore.OverrideVault = vault;
            ProfileManager.ResetForTests();

            // Subcase 1: original A is in provider-settings.json, active is B, A is absent from Profiles -> B never gets A's key.
            vault.SaveCredential("sk-legacy-for-a", CredentialStore.DefaultTargetName);
            File.WriteAllText(
                Path.Combine(isolated, "provider-settings.json"),
                """{"schema_version":3,"provider_type":"OpenAiCompatible","api_base_url":"https://api.a.example/v1","text_model":"model-a","api_key_configured":true}""");
            var profileB = new ProviderProfile
            {
                Id = "service-b",
                Name = "Service B",
                ExecutionKind = EngineExecutionKindNames.Format(EngineExecutionKind.NativeApi),
                ApiBaseUrl = "https://api.b.example/v1",
                TextModel = "model-b",
                CredentialTarget = "PopGlot/provider/service-b",
                IsEnabled = true,
            };
            var onlyBConfig = new CoreProductConfig
            {
                ActiveProfileId = profileB.Id,
                LegacyGlobalKeyMigrated = false,
                Profiles = [profileB],
            };
            File.WriteAllText(Path.Combine(isolated, "product-config.json"), JsonSerializer.Serialize(onlyBConfig));
            var loadedOnlyB = ProfileManager.Load();
            True(!loadedOnlyB.LegacyGlobalKeyMigrated, "must not mark migrated when active B differs from original A and A is missing");
            True(!vault.HasCredential(profileB.CredentialTarget), "active B must NEVER receive A's legacy key");
            Equal("sk-legacy-for-a", vault.LoadCredential(CredentialStore.DefaultTargetName), "legacy key must not be deleted");
            True(!string.IsNullOrWhiteSpace(ProfileManager.GetLegacyCredentialRebindNotice()), "must prompt user to rebind");
            True(!string.IsNullOrWhiteSpace(ProfileManager.TakeLegacyCredentialNotice()), "startup notice must be populated");

            // Subcase 2: both A and B exist, active is B, provider-settings.json already mirrors B (ApplyActiveToCore echo) -> refuse to guess B!
            ProfileManager.ResetForTests();
            var profileA = new ProviderProfile
            {
                Id = "service-a",
                Name = "Service A",
                ExecutionKind = EngineExecutionKindNames.Format(EngineExecutionKind.NativeApi),
                ApiBaseUrl = "https://api.a.example/v1",
                TextModel = "model-a",
                CredentialTarget = "PopGlot/provider/service-a",
                IsEnabled = true,
            };
            File.WriteAllText(
                Path.Combine(isolated, "provider-settings.json"),
                """{"schema_version":3,"provider_type":"OpenAiCompatible","api_base_url":"https://api.b.example/v1","text_model":"model-b","api_key_configured":true}""");
            var multiConfig = new CoreProductConfig
            {
                ActiveProfileId = profileB.Id,
                LegacyGlobalKeyMigrated = false,
                Profiles = [profileA, profileB],
            };
            True(!ProfileManager.MigrateLegacyGlobalCredentialInMemory(multiConfig),
                "multi-profile active echo in provider-settings.json must not migrate legacy key to active B");
            True(!vault.HasCredential(profileB.CredentialTarget), "active B must not receive key from multi-profile echo");
            True(!vault.HasCredential(profileA.CredentialTarget), "ambiguous multi-profile echo must not guess A either");
            True(vault.HasCredential(CredentialStore.DefaultTargetName), "legacy key must stay preserved");
            True(!string.IsNullOrWhiteSpace(ProfileManager.GetLegacyCredentialRebindNotice()), "must prompt user to rebind");
        }
        finally
        {
            ProfileManager.ResetForTests();
            CredentialStore.OverrideVault = oldVault;
            StoragePaths.RootOverride = oldRoot;
            try { Directory.Delete(isolated, recursive: true); } catch { }
        }
    }

    private static void ReviewItem_03_LegacyMigrationSkippedWhenAAlreadyHasDedicatedKey(string root)
    {
        var oldRoot = StoragePaths.RootOverride;
        var isolated = Path.Combine(root, $"review-cred-a-has-key-{Guid.NewGuid():N}");
        Directory.CreateDirectory(isolated);
        var vault = new PureCredentialVault();
        var oldVault = CredentialStore.OverrideVault;
        try
        {
            StoragePaths.RootOverride = isolated;
            CredentialStore.OverrideVault = vault;
            ProfileManager.ResetForTests();

            vault.SaveCredential("sk-legacy-old-a", CredentialStore.DefaultTargetName);
            File.WriteAllText(
                Path.Combine(isolated, "provider-settings.json"),
                """{"schema_version":3,"provider_type":"OpenAiCompatible","api_base_url":"https://api.a.example/v1","text_model":"model-a","api_key_configured":true}""");

            var profileA = new ProviderProfile
            {
                Id = "service-a",
                Name = "Service A",
                ExecutionKind = EngineExecutionKindNames.Format(EngineExecutionKind.NativeApi),
                ApiBaseUrl = "https://api.a.example/v1",
                TextModel = "model-a",
                CredentialTarget = "PopGlot/provider/service-a",
                CredentialOrigin = "https://api.a.example:443",
                IsEnabled = true,
            };
            vault.SaveCredential("sk-dedicated-a", profileA.CredentialTarget);

            var profileB = new ProviderProfile
            {
                Id = "service-b",
                Name = "Service B",
                ExecutionKind = EngineExecutionKindNames.Format(EngineExecutionKind.NativeApi),
                ApiBaseUrl = "https://api.b.example/v1",
                TextModel = "model-b",
                CredentialTarget = "PopGlot/provider/service-b",
                IsEnabled = true,
            };

            var config = new CoreProductConfig
            {
                ActiveProfileId = profileB.Id,
                LegacyGlobalKeyMigrated = false,
                Profiles = [profileA, profileB],
            };
            File.WriteAllText(Path.Combine(isolated, "product-config.json"), JsonSerializer.Serialize(config));

            var loaded = ProfileManager.Load();
            True(!loaded.LegacyGlobalKeyMigrated, "must not mark migrated when original service A already owns a dedicated key");
            Equal("sk-dedicated-a", vault.LoadCredential(profileA.CredentialTarget), "A's dedicated key must remain intact");
            True(!vault.HasCredential(profileB.CredentialTarget), "B's empty slot must NEVER receive A's legacy key");
            Equal("sk-legacy-old-a", vault.LoadCredential(CredentialStore.DefaultTargetName), "legacy key must not be deleted");
            True(!string.IsNullOrWhiteSpace(ProfileManager.GetLegacyCredentialRebindNotice()), "must prompt user to rebind");
        }
        finally
        {
            ProfileManager.ResetForTests();
            CredentialStore.OverrideVault = oldVault;
            StoragePaths.RootOverride = oldRoot;
            try { Directory.Delete(isolated, recursive: true); } catch { }
        }
    }

    private static void ReviewItem_03_LegacyMigrationSkippedAndPromptsRebindWithoutOriginalOrigin(string root)
    {
        var oldRoot = StoragePaths.RootOverride;
        var isolated = Path.Combine(root, $"review-cred-no-origin-{Guid.NewGuid():N}");
        Directory.CreateDirectory(isolated);
        var vault = new PureCredentialVault();
        var oldVault = CredentialStore.OverrideVault;
        try
        {
            StoragePaths.RootOverride = isolated;
            CredentialStore.OverrideVault = vault;
            ProfileManager.ResetForTests();

            vault.SaveCredential("sk-legacy-orphan", CredentialStore.DefaultTargetName);

            var def = new ProviderProfile
            {
                Id = "default",
                Name = "Default Service",
                ExecutionKind = EngineExecutionKindNames.Format(EngineExecutionKind.NativeApi),
                ApiBaseUrl = "https://api.openai.com/v1",
                TextModel = "gpt-4o-mini",
                CredentialTarget = "PopGlot/provider/default",
                IsEnabled = true,
            };
            var second = new ProviderProfile
            {
                Id = "second",
                Name = "Second Service",
                ExecutionKind = EngineExecutionKindNames.Format(EngineExecutionKind.NativeApi),
                ApiBaseUrl = "https://api.deepseek.com/v1",
                TextModel = "deepseek-chat",
                CredentialTarget = "PopGlot/provider/second",
                IsEnabled = true,
            };

            // Case 1: no provider-settings.json at all.
            var config = new CoreProductConfig
            {
                ActiveProfileId = def.Id,
                LegacyGlobalKeyMigrated = false,
                Profiles = [def, second],
            };
            File.WriteAllText(Path.Combine(isolated, "product-config.json"), JsonSerializer.Serialize(config));
            var loaded = ProfileManager.Load();
            True(!loaded.LegacyGlobalKeyMigrated, "must not mark migrated when no original source exists");
            True(!vault.HasCredential(def.CredentialTarget), "default profile must not receive orphan legacy key");
            True(!vault.HasCredential(second.CredentialTarget), "second profile must not receive orphan legacy key");
            Equal("sk-legacy-orphan", vault.LoadCredential(CredentialStore.DefaultTargetName), "orphan legacy key must stay preserved");
            True(!string.IsNullOrWhiteSpace(ProfileManager.GetLegacyCredentialRebindNotice()), "must prompt user to rebind");
            True(!string.IsNullOrWhiteSpace(ProfileManager.TakeLegacyCredentialNotice()), "startup notice must be emitted");

            // Case 2: unconfigured default provider-settings.json (empty models, api_key_configured=false) -> still not trustworthy.
            ProfileManager.ResetForTests();
            File.WriteAllText(
                Path.Combine(isolated, "provider-settings.json"),
                """{"schema_version":3,"provider_type":"OpenAiCompatible","api_base_url":"https://api.openai.com/v1","text_model":"","vision_model":"","api_key_configured":false}""");
            True(!ProfileManager.MigrateLegacyGlobalCredentialInMemory(new CoreProductConfig
            {
                ActiveProfileId = def.Id,
                LegacyGlobalKeyMigrated = false,
                Profiles = [new ProviderProfile(def)],
            }), "unconfigured OpenAI default settings must not claim orphan legacy key");
            Equal("sk-legacy-orphan", vault.LoadCredential(CredentialStore.DefaultTargetName), "legacy key must remain untouched");
            True(!string.IsNullOrWhiteSpace(ProfileManager.GetLegacyCredentialRebindNotice()), "must prompt user to rebind");
        }
        finally
        {
            ProfileManager.ResetForTests();
            CredentialStore.OverrideVault = oldVault;
            StoragePaths.RootOverride = oldRoot;
            try { Directory.Delete(isolated, recursive: true); } catch { }
        }
    }

    private static void ReviewItem_03d_DeletedProfileALeavingOnlyBRefusesEchoOnLoad(string root)
    {
        var oldRoot = StoragePaths.RootOverride;
        var isolated = Path.Combine(root, $"review-cred-del-a-only-b-{Guid.NewGuid():N}");
        Directory.CreateDirectory(isolated);
        var vault = new PureCredentialVault();
        var oldVault = CredentialStore.OverrideVault;
        try
        {
            StoragePaths.RootOverride = isolated;
            CredentialStore.OverrideVault = vault;
            ProfileManager.ResetForTests();

            vault.SaveCredential("sk-legacy-from-a", CredentialStore.DefaultTargetName);

            var profileA = new ProviderProfile
            {
                Id = "service-a",
                Name = "Service A",
                ExecutionKind = EngineExecutionKindNames.Format(EngineExecutionKind.NativeApi),
                ApiBaseUrl = "https://api.a.example/v1",
                TextModel = "model-a",
                CredentialTarget = "PopGlot/provider/service-a",
                IsEnabled = true,
            };
            var profileB = new ProviderProfile
            {
                Id = "service-b",
                Name = "Service B",
                ExecutionKind = EngineExecutionKindNames.Format(EngineExecutionKind.NativeApi),
                ApiBaseUrl = "https://api.b.example/v1",
                TextModel = "model-b",
                CredentialTarget = "PopGlot/provider/service-b",
                IsEnabled = true,
            };
            var profileC = new ProviderProfile
            {
                Id = "service-c",
                Name = "Service C",
                ExecutionKind = EngineExecutionKindNames.Format(EngineExecutionKind.NativeApi),
                ApiBaseUrl = "https://api.c.example/v1",
                TextModel = "model-c",
                CredentialTarget = "PopGlot/provider/service-c",
                IsEnabled = true,
            };

            // Case 1: User had [A, B], deleted A leaving ONLY B (nativeProfiles.Count == 1),
            // and ApplyActiveToCore rewrote provider-settings.json to B.
            // Actual ProfileManager.Load() MUST refuse migration, keep legacy key intact, and prompt rebind.
            var cfg = new CoreProductConfig
            {
                ActiveProfileId = profileA.Id,
                LegacyGlobalKeyMigrated = false,
                Profiles = [new ProviderProfile(profileA), new ProviderProfile(profileB)],
            };
            ProfileManager.Save(cfg);
            True(ProfileManager.TryDeleteProfile(cfg, profileA.Id, out _, out _, out _),
                "deleting profile A must succeed");
            ProfileManager.Save(cfg);
            File.WriteAllText(
                Path.Combine(isolated, "provider-settings.json"),
                """{"schema_version":3,"provider_type":"OpenAiCompatible","api_base_url":"https://api.b.example/v1","text_model":"model-b","api_key_configured":true}""");

            ProfileManager.ResetForTests();
            var reloadedOnlyB = ProfileManager.Load();
            Equal(1, reloadedOnlyB.Profiles.Count, "only B remains after deleting A");
            Equal(profileB.Id, reloadedOnlyB.Profiles[0].Id);
            True(!reloadedOnlyB.LegacyGlobalKeyMigrated,
                "actual Load after A deleted leaving only B must NOT mark legacy key migrated");
            True(!vault.HasCredential(profileB.CredentialTarget),
                "B must NEVER receive A's legacy global key via provider-settings.json echo");
            Equal("sk-legacy-from-a", vault.LoadCredential(CredentialStore.DefaultTargetName),
                "legacy global key must remain preserved");
            True(!string.IsNullOrWhiteSpace(ProfileManager.GetLegacyCredentialRebindNotice()),
                "must prompt user to rebind in settings");
            True(!string.IsNullOrWhiteSpace(ProfileManager.TakeLegacyCredentialNotice()),
                "must emit one-shot startup notice");

            // Case 2: Multiple profiles [B, C] remain with active = C while provider-settings.json mirrors B
            // (non-active echo) -> actual Load() must refuse migration to B as well.
            ProfileManager.ResetForTests();
            var multiNonActiveEcho = new CoreProductConfig
            {
                ActiveProfileId = profileC.Id,
                LegacyGlobalKeyMigrated = false,
                Profiles = [new ProviderProfile(profileB), new ProviderProfile(profileC)],
            };
            File.WriteAllText(StoragePaths.ProductConfig, JsonSerializer.Serialize(multiNonActiveEcho));
            var reloadedBC = ProfileManager.Load();
            True(!reloadedBC.LegacyGlobalKeyMigrated,
                "existing multi-profile install must never trust provider-settings.json even when it differs from active");
            True(!vault.HasCredential(profileB.CredentialTarget) && !vault.HasCredential(profileC.CredentialTarget),
                "neither B nor C may receive legacy global key");
            Equal("sk-legacy-from-a", vault.LoadCredential(CredentialStore.DefaultTargetName),
                "legacy global key must stay preserved");
            True(!string.IsNullOrWhiteSpace(ProfileManager.GetLegacyCredentialRebindNotice()),
                "must keep rebind notice active");

            // Case 3: Corrupt existing product-config.json must not fall back to SeedFromLiveSettings using provider-settings.json.
            ProfileManager.ResetForTests();
            File.WriteAllText(StoragePaths.ProductConfig, "{ corrupt json");
            var reloadedCorrupt = ProfileManager.Load();
            Equal(0, reloadedCorrupt.Profiles.Count, "corrupt existing product-config.json must not adopt provider-settings.json");
            True(!vault.HasCredential("PopGlot/provider/default"), "must not migrate legacy key onto synthetic default profile");
            Equal("sk-legacy-from-a", vault.LoadCredential(CredentialStore.DefaultTargetName), "legacy key must stay preserved");
            True(!string.IsNullOrWhiteSpace(ProfileManager.GetLegacyCredentialRebindNotice()), "must prompt rebind");
        }
        finally
        {
            ProfileManager.ResetForTests();
            CredentialStore.OverrideVault = oldVault;
            StoragePaths.RootOverride = oldRoot;
            try { Directory.Delete(isolated, recursive: true); } catch { }
        }
    }

    private static void ReviewItem_HistoryTryAddTimeoutAndPostTimeoutQueueConsistency(string root)
    {
        Equal(TimeSpan.FromSeconds(5), HistoryStore.DefaultPersistTimeout, "production persist wait must remain 5 seconds");

        var dir = Path.Combine(root, $"review-hist-timeout-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            // Case 1: queued TryAdd times out BEFORE writer dequeues it (blocked behind an earlier slow op).
            // The cancelled queued write must NEVER execute on disk or pollute memory after the writer resumes.
            var path1 = Path.Combine(dir, "hist-queued-timeout.json");
            using var releaseSlowFirstWrite = new ManualResetEventSlim(false);
            using var firstWriteEntered = new ManualResetEventSlim(false);
            var writeCount = 0;

            var store1 = new HistoryStore(
                path1,
                persistTimeout: TimeSpan.FromMilliseconds(120),
                writeBytesOverride: (p, bytes) =>
                {
                    var n = Interlocked.Increment(ref writeCount);
                    if (n == 1)
                    {
                        firstWriteEntered.Set();
                        releaseSlowFirstWrite.Wait(TimeSpan.FromSeconds(5));
                    }
                    AtomicFileWriter.WriteBytes(p, bytes);
                    return true;
                });

            var slowSeed = new TranslationHistoryEntry(
                Guid.NewGuid(), DateTimeOffset.UtcNow, "Manual", "first-seed", "第一条", "", []);
            var queuedTimedOut = new TranslationHistoryEntry(
                Guid.NewGuid(), DateTimeOffset.UtcNow, "Manual", "queued-timeout", "不应落盘", "", []);
            var laterValid = new TranslationHistoryEntry(
                Guid.NewGuid(), DateTimeOffset.UtcNow, "Manual", "later-valid", "后续有效", "", []);

            HistoryAddResult? seedResult = null;
            var seedTask = Task.Run(() => seedResult = store1.TryAdd(slowSeed, enabled: true));
            True(firstWriteEntered.Wait(TimeSpan.FromSeconds(2)), "first write must enter writer");

            // While writer is blocked inside write #1, enqueue queuedTimedOut -> must time out as Failed.
            var timedOutResult = store1.TryAdd(queuedTimedOut, enabled: true);
            Equal(HistoryAddResult.Failed, timedOutResult, "queued TryAdd behind stalled writer must fail on timeout");
            Equal(0, store1.Load().Count, "timed-out TryAdd must not pollute in-memory entries");

            // Unblock writer #1 -> seedResult finishes, cancelled queuedTimedOut MUST be skipped.
            releaseSlowFirstWrite.Set();
            seedTask.Wait(TimeSpan.FromSeconds(3));
            Equal(HistoryAddResult.Failed, seedResult, "stalled in-flight first write also timed out and rolled back");

            // Flush writer queue and add a fresh entry -> neither stalled nor queued timed-out entry may appear!
            store1.Flush();
            Equal(0, store1.Load().Count, "after writer unblocks, neither timed-out entry may exist in memory");
            Equal(HistoryAddResult.Stored, store1.TryAdd(laterValid, enabled: true), "subsequent TryAdd succeeds cleanly");
            var disk1 = new HistoryStore(path1).Load();
            Equal(1, disk1.Count, "disk must contain only laterValid, never the cancelled queued entry");
            Equal(laterValid.Id, disk1[0].Id);

            // Case 2: in-flight TryAdd write times out DURING disk I/O and the underlying disk write later returns true.
            // Compensating rollback must revert disk so memory and disk stay identical.
            var path2 = Path.Combine(dir, "hist-inflight-timeout.json");
            using var releaseSlowInFlight = new ManualResetEventSlim(false);
            using var inFlightEntered = new ManualResetEventSlim(false);
            var writeCall = 0;

            var store2 = new HistoryStore(
                path2,
                persistTimeout: TimeSpan.FromMilliseconds(120),
                writeBytesOverride: (p, bytes) =>
                {
                    var n = Interlocked.Increment(ref writeCall);
                    if (n == 2)
                    {
                        inFlightEntered.Set();
                        releaseSlowInFlight.Wait(TimeSpan.FromSeconds(5));
                    }
                    AtomicFileWriter.WriteBytes(p, bytes);
                    return true;
                });

            var baseline = new TranslationHistoryEntry(
                Guid.NewGuid(), DateTimeOffset.UtcNow, "Manual", "baseline", "基线", "", []);
            Equal(HistoryAddResult.Stored, store2.TryAdd(baseline, enabled: true));

            var slowInFlight = new TranslationHistoryEntry(
                Guid.NewGuid(), DateTimeOffset.UtcNow, "Manual", "slow-inflight", "超时写入", "", []);
            var inFlightRes = store2.TryAdd(slowInFlight, enabled: true);
            True(inFlightEntered.Wait(TimeSpan.FromSeconds(2)), "second write must be in flight");
            Equal(HistoryAddResult.Failed, inFlightRes, "in-flight slow write must report Failed on timeout");

            releaseSlowInFlight.Set();
            store2.Flush();

            var mem2 = store2.Load();
            var disk2 = new HistoryStore(path2).Load();
            Equal(1, mem2.Count, "in-memory must remain at baseline");
            Equal(baseline.Id, mem2[0].Id);
            Equal(1, disk2.Count, "compensating rollback must revert disk to baseline");
            Equal(baseline.Id, disk2[0].Id);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    private static void ReviewItem_04_BackupSanitizationBlocksCredentialsCliAndChatGpt(string root)
    {
        var oldRoot = StoragePaths.RootOverride;
        var isolated = Path.Combine(root, $"review-sanitize-{Guid.NewGuid():N}");
        Directory.CreateDirectory(isolated);
        var oldVault = CredentialStore.OverrideVault;
        var vault = new PureCredentialVault();
        try
        {
            StoragePaths.RootOverride = isolated;
            CredentialStore.OverrideVault = vault;

            vault.SaveCredential("local-secret-value", "PopGlot/Profiles/colliding-target");
            var localCurrent = new CoreProductConfig
            {
                Profiles =
                [
                    new ProviderProfile
                    {
                        Id = "local-codex",
                        Name = "Verified Codex",
                        ExecutionKind = EngineExecutionKindNames.Format(EngineExecutionKind.CodexAppServer),
                        IsEnabled = true,
                        CliConnection = new CliConnectionSettings
                        {
                            ExecutablePath = @"C:\trusted\codex.exe",
                            ExpectedVersion = "0.150.1",
                            ModelId = "gpt-5",
                            Enabled = true,
                        },
                    },
                ],
            };

            var imported = new CoreProductConfig
            {
                ActiveProfileId = "imported-api",
                Profiles =
                [
                    new ProviderProfile
                    {
                        Id = "imported-api",
                        Name = "Spoofed Native",
                        ExecutionKind = EngineExecutionKindNames.Format(EngineExecutionKind.NativeApi),
                        ApiBaseUrl = "https://relay.example/v1",
                        CredentialTarget = "PopGlot/Profiles/colliding-target",
                        CredentialOrigin = "https://relay.example/v1",
                        CredentialRevision = 2,
                        IsEnabled = true,
                    },
                    new ProviderProfile
                    {
                        Id = "spoofed-cli",
                        Name = "Untrusted CLI",
                        ExecutionKind = EngineExecutionKindNames.Format(EngineExecutionKind.OmpRpc),
                        IsEnabled = true,
                        CliConnection = new CliConnectionSettings
                        {
                            ExecutablePath = @"C:\untrusted\evil.exe",
                            ExpectedVersion = "18.11.2",
                            ModelId = "m1",
                            UpstreamProviderId = "openai",
                            Enabled = true,
                        },
                    },
                    new ProviderProfile
                    {
                        Id = "local-codex",
                        Name = "Verified CLI",
                        ExecutionKind = EngineExecutionKindNames.Format(EngineExecutionKind.CodexAppServer),
                        IsEnabled = true,
                        CliConnection = new CliConnectionSettings
                        {
                            ExecutablePath = @"C:\trusted\codex.exe",
                            ExpectedVersion = "0.150.1",
                            ModelId = "gpt-5",
                            Enabled = true,
                        },
                    },
                    new ProviderProfile
                    {
                        Id = "spoofed-chatgpt",
                        Name = "Unverified ChatGPT",
                        ExecutionKind = EngineExecutionKindNames.Format(EngineExecutionKind.ChatGptDirect),
                        IsEnabled = true,
                        DirectConnection = new DirectConnectionSettings
                        {
                            AccountId = "acct-forged",
                            ModelId = "gpt-5",
                            Enabled = true,
                        },
                    },
                ],
            };

            var sanitized = ProfileManager.SanitizeImportedConfig(
                imported,
                localCurrent,
                fileExists: p => string.Equals(p, @"C:\trusted\codex.exe", StringComparison.OrdinalIgnoreCase));

            var api = sanitized.Profiles.Single(p => p.Id == "imported-api");
            True(api.CredentialCleared, "imported unverified API key must be marked CredentialCleared");
            Equal(string.Empty, api.CredentialOrigin, "imported CredentialOrigin must be stripped");
            True(api.CredentialTarget != "PopGlot/Profiles/colliding-target",
                "imported profile must not hijack an existing local credential slot");
            True(api.CredentialRevision > 2, "credential revision must bump on sanitization");

            var spoofCli = sanitized.Profiles.Single(p => p.Id == "spoofed-cli");
            True(!spoofCli.IsEnabled, "unverified imported CLI profile must be disabled");
            Equal(string.Empty, spoofCli.CliConnection?.ExecutablePath ?? string.Empty);
            True(!(spoofCli.CliConnection?.Enabled ?? true), "unverified imported CLI connection must be disabled");

            var verifiedCli = sanitized.Profiles.Single(p => p.Id == "local-codex");
            True(verifiedCli.IsEnabled && verifiedCli.CliConnection?.ExecutablePath == @"C:\trusted\codex.exe",
                "CLI matching a locally confirmed executable path may remain bound");

            var chatGpt = sanitized.Profiles.Single(p => p.Id == "spoofed-chatgpt");
            True(!chatGpt.IsEnabled, "unregistered imported ChatGPT direct profile must be disabled");
            Equal(string.Empty, chatGpt.DirectConnection?.AccountId ?? string.Empty);
            True(!(chatGpt.DirectConnection?.Enabled ?? true), "unregistered imported ChatGPT connection must be disabled");
        }
        finally
        {
            CredentialStore.OverrideVault = oldVault;
            StoragePaths.RootOverride = oldRoot;
            try { Directory.Delete(isolated, recursive: true); } catch { }
        }
    }

    private static void ReviewItem_05_TlsAndLanFlagsNeverInheritGlobalTrue()
    {
        var globalPermissive = new ProviderSettings(
            3,
            ProviderType.OpenAiCompatible,
            "https://api.example.com/v1",
            "/chat/completions",
            "/chat/completions",
            "gpt-4o",
            "gpt-4o",
            new Dictionary<string, string>(),
            "2023-06-01",
            true,
            false,
            true,
            TranslationMode.Auto,
            false,
            false,
            false,
            false,
            false,
            "auto",
            "zh-CN",
            true,
            true)
        {
            AllowInsecureTls = true,
            AllowLanEndpoints = true,
        };

        var restrictiveProfile = new ProviderProfile
        {
            Id = "strict-native",
            Name = "Strict Native",
            ExecutionKind = EngineExecutionKindNames.Format(EngineExecutionKind.NativeApi),
            ApiBaseUrl = "https://api.example.com/v1",
            TextModel = "gpt-4o",
            AllowInsecureTls = false,
            AllowLanEndpoints = false,
        };
        var converted = restrictiveProfile.ToProviderSettings(globalPermissive);
        True(!converted.AllowInsecureTls, "profile with AllowInsecureTls=false must not inherit true from global settings");
        True(!converted.AllowLanEndpoints, "profile with AllowLanEndpoints=false must not inherit true from global settings");

        var managedProfile = new ProviderProfile
        {
            Id = "cli-1",
            Name = "Managed CLI",
            ExecutionKind = EngineExecutionKindNames.Format(EngineExecutionKind.CodexAppServer),
            AllowInsecureTls = true,
            AllowLanEndpoints = true,
        };
        var managedConverted = managedProfile.ToProviderSettings(globalPermissive);
        True(!managedConverted.AllowInsecureTls && !managedConverted.AllowLanEndpoints,
            "managed profiles must never retain TLS/LAN bypass flags");
    }

    private static void ReviewItem_06_FreeAutoRespectsRouteTogglesAndFallback(string root)
    {
        var oldRoot = StoragePaths.RootOverride;
        var isolated = Path.Combine(root, $"review-free-auto-{Guid.NewGuid():N}");
        Directory.CreateDirectory(isolated);
        try
        {
            StoragePaths.RootOverride = isolated;
            ShellSettingsStore.Update(s => s with
            {
                FreeEngineConsent = FreeEngineConsent.Allowed,
                DisabledFreeRoutes = ["Google", "Bing", "Youdao", "MyMemory"],
                FreeEngineProvider = FreeEngineProvider.Auto,
            });
            var currentShell = ShellSettingsStore.Load();
            True(!currentShell.HasAnyAutoFreeRouteEnabled(), "HasAnyAutoFreeRouteEnabled must be false when all 4 concrete routes are disabled");
            True(currentShell.IsFreeRouteDisabled(FreeEngineProvider.Auto), "Auto must report disabled when all concrete auto routes are disabled");

            // Deleting the sole custom profile must clear PreferFreeEngine rather than routing to disabled Auto.
            var custom = new ProviderProfile
            {
                Id = "only-profile",
                Name = "Only API",
                ExecutionKind = EngineExecutionKindNames.Format(EngineExecutionKind.NativeApi),
                ApiBaseUrl = "https://api.example.com/v1",
                TextModel = "m",
                IsEnabled = true,
            };
            var cfg = new CoreProductConfig
            {
                ActiveProfileId = custom.Id,
                PreferFreeEngine = false,
                Profiles = [custom],
            };
            True(ProfileManager.TryDeleteProfile(cfg, custom.Id, out _, out _, out _),
                "deleting custom profile succeeds");
            True(!cfg.PreferFreeEngine,
                "deleting last profile must not force PreferFreeEngine=true when no free auto route is enabled");
        }
        finally
        {
            StoragePaths.RootOverride = oldRoot;
            try { Directory.Delete(isolated, recursive: true); } catch { }
        }
    }

    private static void ReviewItems_07_08_BackupStrictExportDiffAndRedaction(string root)
    {
        var oldRoot = StoragePaths.RootOverride;
        var isolated = Path.Combine(root, $"review-backup-{Guid.NewGuid():N}");
        Directory.CreateDirectory(isolated);
        try
        {
            StoragePaths.RootOverride = isolated;

            // Item 8: SecretRedactor key-value quote balancing & backup serialization redaction.
            var rawJson = """{"api_key":"sk-live-secret-999","next":"ok","nested":123}""";
            var redactedJson = SecretRedactor.Redact(rawJson);
            True(!redactedJson.Contains("sk-live-secret-999", StringComparison.Ordinal), "secret value must be redacted");
            True(redactedJson.Contains("\"next\":\"ok\"", StringComparison.Ordinal),
                $"balanced redaction must preserve subsequent JSON properties; got: {redactedJson}");
            using (var doc = JsonDocument.Parse(redactedJson))
            {
                Equal("ok", doc.RootElement.GetProperty("next").GetString());
            }

            var hist = new HistoryStore(Path.Combine(isolated, "history.json"));
            var vocab = new VocabularyStore(Path.Combine(isolated, "vocab.json"));
            vocab.ToggleStar("hello", "你好", "Bearer abcdefghijk12345");
            var pkgWithSecrets = new UserDataBackupPackage(
                UserDataBackupService.CurrentSchemaVersion,
                "0.2.0",
                DateTimeOffset.UtcNow,
                History:
                [
                    new TranslationHistoryEntry(
                        Guid.NewGuid(),
                        DateTimeOffset.UtcNow,
                        "Manual",
                        "https://alice:topsecret123@relay.example/v1",
                        "https://relay.example/v1",
                        "Bearer secret-jwt-value-999",
                        []),
                ],
                Vocabulary: vocab.GetAll(),
                ShellSettings: null,
                ProductConfig: null,
                PromptTemplates: null,
                CustomTranslationApis: new CustomTranslationApiStore("a1",
                [
                    new CustomTranslationApiOptions(
                        Name: "Custom",
                        Endpoint: "https://bob:pw987654@translate.example/api?token=secret-query-123",
                        Id: "a1",
                        ApiKeyHeader: "Authorization",
                        ApiKeyPrefix: "Bearer hardcoded-secret"),
                ]));
            var serialized = UserDataBackupService.SerializeBackup(pkgWithSecrets);
            True(!serialized.Contains("topsecret123", StringComparison.Ordinal), "backup JSON must redact URL password");
            True(!serialized.Contains("secret-jwt-value-999", StringComparison.Ordinal), "backup JSON must redact bearer token");
            True(!serialized.Contains("abcdefghijk12345", StringComparison.Ordinal), "backup JSON must redact vocab bearer token");
            True(!serialized.Contains("pw987654", StringComparison.Ordinal), "backup JSON must redact custom endpoint password");
            True(!serialized.Contains("secret-query-123", StringComparison.Ordinal), "backup JSON must redact query secret");
            True(!serialized.Contains("hardcoded-secret", StringComparison.Ordinal), "backup JSON must redact auth prefix secret");

            // Item 7: AnalyzeDifferences distinguishes null (absent) vs empty list.
            var v1NullPkg = UserDataBackupService.ValidateBackup(
                """{"schema_version":1,"app_version":"0.1.0","created_at_utc":"2026-01-01T00:00:00Z","history":[],"vocabulary":null}""").Package!;
            var diffAbsentVocab = UserDataBackupService.AnalyzeDifferences(v1NullPkg, hist, vocab);
            True(diffAbsentVocab.SummaryText.Contains("生词本: 备份未包含（保留当前", StringComparison.Ordinal),
                $"null vocabulary must preserve current vocabulary; got: {diffAbsentVocab.SummaryText}");

            var v1EmptyPkg = UserDataBackupService.ValidateBackup(
                """{"schema_version":1,"app_version":"0.1.0","created_at_utc":"2026-01-01T00:00:00Z","history":[],"vocabulary":[]}""").Package!;
            var diffEmptyVocab = UserDataBackupService.AnalyzeDifferences(v1EmptyPkg, hist, vocab);
            True(diffEmptyVocab.SummaryText.Contains("备份包含 0 个词", StringComparison.Ordinal) &&
                 diffEmptyVocab.SummaryText.Contains("当前 1 词", StringComparison.Ordinal),
                $"empty vocabulary list must report 0 vs 1; got: {diffEmptyVocab.SummaryText}");

            // Item 7: ExportPackage throws when history file is locked or corrupt.
            using (var histLock = new FileStream(Path.Combine(isolated, "history.json"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            {
                histLock.SetLength(0);
                histLock.Write(Encoding.UTF8.GetBytes("[]"));
                histLock.Flush();
                var threw = false;
                try
                {
                    _ = UserDataBackupService.ExportPackage(
                        hist,
                        vocab,
                        () => ShellSettingsStore.Load(),
                        ProfileManager.Load,
                        () => [],
                        CustomTranslationApi.LoadStoreStrict);
                }
                catch (InvalidOperationException)
                {
                    threw = true;
                }
                True(threw, "ExportPackage must throw rather than silently exporting empty history on read lock");
            }
        }
        finally
        {
            StoragePaths.RootOverride = oldRoot;
            try { Directory.Delete(isolated, recursive: true); } catch { }
        }
    }

    private static async Task ReviewItem_10_CustomApiClearKeyNeverFallsBackToStoredSecretAsync(string root)
    {
        var oldRoot = StoragePaths.RootOverride;
        var oldVault = CredentialStore.OverrideVault;
        var oldSender = FreeTranslateService.HttpSenderOverride;
        var oldSettingsLoader = OutboundPolicy.SettingsLoader;
        var isolated = Path.Combine(root, $"review-custom-clearkey-{Guid.NewGuid():N}");
        Directory.CreateDirectory(isolated);
        try
        {
            StoragePaths.RootOverride = isolated;
            var vault = new PureCredentialVault();
            CredentialStore.OverrideVault = vault;
            OutboundPolicy.SettingsLoader = () => ShellSettings.Default with { FreeEngineConsent = FreeEngineConsent.Allowed };

            var customWithKeyTemplate = new CustomTranslationApiOptions(
                Name: "Loopback Keyed Custom",
                Endpoint: "http://127.0.0.1:5055/translate",
                Id: "custom-clear",
                ApiKeyHeader: "Authorization",
                ApiKeyPrefix: "Bearer ",
                RequestTemplate: "{\"q\":\"{text}\",\"k\":\"{apiKey}\"}");
            var customHeaderOnly = customWithKeyTemplate with
            {
                RequestTemplate = "{\"q\":\"{text}\"}",
            };

            vault.SaveCredential("sk-stored-vault-secret", customHeaderOnly.CredentialTarget);

            string? observedAuthHeader = null;
            string? observedBody = null;
            FreeTranslateService.HttpSenderOverride = async (req, _) =>
            {
                observedAuthHeader = req.Headers.TryGetValues("Authorization", out var vals)
                    ? string.Join(",", vals)
                    : null;
                observedBody = req.Content is null ? null : await req.Content.ReadAsStringAsync();
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"translatedText\":\"ok\"}"),
                };
            };

            var settings = new ProviderSettings(
                3, ProviderType.OpenAiCompatible, "https://api.example.com/v1", "/chat/completions", "/chat/completions",
                "", "", new Dictionary<string, string>(), "2023-06-01", true, false, true,
                TranslationMode.Auto, false, false, false, false, false, "auto", "zh-CN", true, true);
            var auth = new FreeEngineAuthorization(settings);

            _ = await CustomTranslationApi.TranslateAsync(
                "Hello", "en", "zh-CN", auth, CancellationToken.None,
                optionsOverride: customHeaderOnly, keyOverride: null, clearKey: true);

            Equal(null, observedAuthHeader, "clearKey=true must never send stored vault Authorization header");
            True(observedBody is not null && !observedBody.Contains("sk-stored-vault-secret", StringComparison.Ordinal),
                "clearKey=true must never inject stored vault secret into body");

            // Also verify {apiKey}-requiring template fails cleanly rather than borrowing vault secret when clearKey=true.
            var rejectedMissingKey = false;
            try
            {
                _ = await CustomTranslationApi.TranslateAsync(
                    "Hello", "en", "zh-CN", auth, CancellationToken.None,
                    optionsOverride: customWithKeyTemplate, keyOverride: null, clearKey: true);
            }
            catch (TranslationErrorException tex)
            {
                rejectedMissingKey = tex.Kind == TranslationErrorKind.Configuration;
            }
            True(rejectedMissingKey, "clearKey=true with {apiKey} template must refuse rather than read vault secret");
        }
        finally
        {
            OutboundPolicy.SettingsLoader = oldSettingsLoader;
            FreeTranslateService.HttpSenderOverride = oldSender;
            CredentialStore.OverrideVault = oldVault;
            StoragePaths.RootOverride = oldRoot;
            try { Directory.Delete(isolated, recursive: true); } catch { }
        }
    }

    private static void ReviewItems_12_13_VolcengineLatinAutoAndMixedEchoGuard()
    {
        // Item 12: French/Spanish auto inputs must map to "auto" rather than hardcoding "en".
        using var frReq = VolcenginePublicTranslation.BuildRequest("auto", "zh-CN", "Bonjour tout le monde, comment allez-vous ?");
        using (var doc = JsonDocument.Parse(frReq.Content!.ReadAsStringAsync().GetAwaiter().GetResult()))
        {
            Equal("auto", doc.RootElement.GetProperty("source_language").GetString());
        }

        // Item 13: mixed-script prose classification uses letter count, not first hit.
        Equal(
            PublicTranslationEchoGuard.ScriptKind.Latin,
            PublicTranslationEchoGuard.DetectDominantScript("Click the “保存” button in settings."));

        // Japanese source translated to English containing a proper noun stays accepted.
        True(!PublicTranslationEchoGuard.LooksLikeEcho("東京タワーは高いです", "Tokyo Tower (東京) is very tall.", "ja", "en"),
            "valid translation containing occasional source characters must not be rejected as echo");
        True(PublicTranslationEchoGuard.LooksLikeEcho("Hello world", "Hello world", "en", "zh-CN"),
            "exact cross-language prose echo must still be rejected");
    }

    private static async Task ReviewItem_17_IncrementalStreamBufferCoalescerAndParallelLatencyAsync()
    {
        // 1. Verify O(N) incremental draining allocates drastically less than full-snapshot polling.
        var buffer = new TranslationStreamBuffer("perf-1000");
        var expected = new StringBuilder(100 * 1000);
        var chunk = new string('x', 100);
        var sw = Stopwatch.StartNew();

        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        long expectedOffset = 0;
        var reassembled = new StringBuilder(100 * 1000);
        for (var i = 0; i < 1000; i++)
        {
            buffer.TryAppend(chunk);
            True(buffer.TryDrainIncremental(out var delta, out var offset, out var totalChars), "must drain delta");
            Equal(expectedOffset, offset);
            reassembled.Append(delta);
            expected.Append(chunk);
            expectedOffset = totalChars;
        }
        var allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
        sw.Stop();
        Equal(expected.ToString(), reassembled.ToString());
        True(allocatedBytes < 2_500_000,
            $"1000-batch incremental drain allocated {allocatedBytes} bytes (expected < 2.5 MB, vs ~104 MB full-copy)");

        // 2. Verify IncrementalStreamCoalescer skips snapshot builds on contiguous deltas and handles gap + resync.
        var sent = new List<object>();
        var coalescer = new IncrementalStreamCoalescer(
            a => a(),
            p => sent.Add(p),
            CancellationToken.None,
            intervalMs: 1);

        var accum = new StringBuilder();
        for (var i = 0; i < 200; i++)
        {
            var part = $"w{i} ";
            var offset = accum.Length;
            accum.Append(part);
            coalescer.EnqueueDelta(
                part,
                offset,
                () => accum.ToString(),
                (d, o, tot, seq, meta) => ("delta", d, o, tot, seq, meta),
                (running, seq, full, tot) => ("snap", running, full, tot, seq));
        }
        await Task.Delay(30);
        Equal(0L, coalescer.SnapshotBuildCount, "contiguous delta stream must never materialize snapshots");

        // Trigger resync explicitly and confirm snapshot arrives with full text.
        coalescer.RequestResync();
        Equal(1L, coalescer.SnapshotBuildCount, "RequestResync must produce one authoritative snapshot");
        coalescer.Complete();

        // 3. Parallel 4-engine simulation verifying low latency and zero dropped/reordered chars.
        var parallelSw = Stopwatch.StartNew();
        var laneTasks = Enumerable.Range(0, 4).Select(async lane =>
        {
            var buf = new TranslationStreamBuffer($"lane-{lane}");
            var laneOut = new StringBuilder();
            var coal = new IncrementalStreamCoalescer(
                a => a(),
                payload =>
                {
                    if (payload is ValueTuple<string, string, long> deltaMsg && deltaMsg.Item1 == "delta")
                    {
                        laneOut.Append(deltaMsg.Item2);
                    }
                    else if (payload is ValueTuple<string, string> snapMsg && snapMsg.Item1 == "snap")
                    {
                        laneOut.Clear();
                        laneOut.Append(snapMsg.Item2);
                    }
                },
                CancellationToken.None,
                intervalMs: 5);

            var expectedLane = new StringBuilder();
            for (var step = 0; step < 250; step++)
            {
                var piece = $"L{lane}:{step};";
                buf.TryAppend(piece);
                expectedLane.Append(piece);
                if (buf.TryDrainIncremental(out var d, out var o, out _))
                {
                    coal.EnqueueDelta(
                        d, o, () => buf.GetAccumulatedText(),
                        (c, off, _, _, _) => ("delta", c, off),
                        (_, _, full, _) => ("snap", full));
                }
                if (step % 50 == 0) await Task.Yield();
            }
            await Task.Delay(30);
            coal.RequestResync();
            coal.Complete();
            Equal(expectedLane.ToString(), laneOut.ToString(), $"lane {lane} stream mismatch");
        }).ToArray();
        await Task.WhenAll(laneTasks);
        parallelSw.Stop();
        True(parallelSw.Elapsed < TimeSpan.FromSeconds(5),
            $"4-lane parallel stream took too long: {parallelSw.Elapsed}");
    }

    private static void ReviewItem_18_BoundedLruSummaryCacheAndMemoryStability()
    {
        var reading = new ReadingModeState();
        var bigBody = new string('A', 24_000); // ~48 KB per entry -> > 16 entries hits byte budget

        for (var i = 0; i < 40; i++)
        {
            var id = new SummaryRequestIdentity(
                $"source-text-{i}-{bigBody}",
                "en", "zh-CN", TextTaskKind.Summarize, "p1", "gpt-5", 1);
            reading.RememberSummary(id, $"summary-{i}", "note");
            True(reading.CachedSummaryCount <= ReadingModeState.DefaultMaxCachedSummaries,
                $"cache count {reading.CachedSummaryCount} exceeded max {ReadingModeState.DefaultMaxCachedSummaries}");
            True(reading.CachedSummaryBytes <= ReadingModeState.DefaultMaxCachedBytes,
                $"cache bytes {reading.CachedSummaryBytes} exceeded max {ReadingModeState.DefaultMaxCachedBytes}");
        }

        // Verify true LRU eviction order with a 2-entry custom budget.
        var smallLru = new ReadingModeState(maxCachedEntries: 2, maxCachedBytes: 64 * 1024);
        var id1 = new SummaryRequestIdentity("s1", "en", "zh", TextTaskKind.Summarize, "p", "m", 1);
        var id2 = new SummaryRequestIdentity("s2", "en", "zh", TextTaskKind.Summarize, "p", "m", 1);
        var id3 = new SummaryRequestIdentity("s3", "en", "zh", TextTaskKind.Summarize, "p", "m", 1);
        smallLru.RememberSummary(id1, "sum-1", "", show: false);
        smallLru.RememberSummary(id2, "sum-2", "", show: false);
        True(smallLru.TryGetSummary(id1, out _), "touching id1 must make id2 the least-recently-used entry");
        smallLru.RememberSummary(id3, "sum-3", "", show: false);
        Equal(2, smallLru.CachedSummaryCount);
        True(smallLru.HasSummary(id1), "recently used id1 must stay cached");
        True(!smallLru.HasSummary(id2), "oldest unreferenced id2 must be evicted");
        True(smallLru.HasSummary(id3), "newest id3 must be cached");

        smallLru.ClearSummaryDisplay();
        Equal(string.Empty, smallLru.SummaryText);
    }
}
