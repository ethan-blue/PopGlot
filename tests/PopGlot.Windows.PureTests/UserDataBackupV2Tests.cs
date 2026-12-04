using System.IO;
using System.Text.Json;
using PopGlot.Windows;
using PopGlot.Windows.Services;

namespace PopGlot.Windows.PureTests;

/// <summary>
/// Backup schema v2: custom prompt templates and the custom translation API
/// list travel with the package (metadata only, zero credentials), a v1
/// package still validates, and a restore that cannot apply the v2 sections
/// refuses honestly instead of silently dropping them.
/// </summary>
internal static partial class Program
{
    private static void UserDataBackupV2CarriesPromptsAndCustomApis()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"popglot-r08-v2-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var before = CustomTranslationApi.LoadStore();
        try
        {
            var history = new HistoryStore(Path.Combine(tempDir, "hist.json"));
            var vocab = new VocabularyStore(Path.Combine(tempDir, "vocab.json"));

            var customPrompt = new PromptTemplateDto("custom-1", Name: "技术文档", Instruction: "Translate for engineers", Domain: "software");
            var builtIn = new PromptTemplateDto("faithful", Name: "忠实", Instruction: "x", IsBuiltIn: true);
            var apis = new CustomTranslationApiStore("deeplx",
            [
                new CustomTranslationApiOptions(Name: "DeepLX", Endpoint: "https://deeplx.example/translate", Id: "deeplx", RequestTemplate: """{"apiKey":"{apiKey}"}"""),
                new CustomTranslationApiOptions(Name: "Libre", Endpoint: "http://127.0.0.1:5000/translate", Id: "libre", IsEnabled: false),
            ]);

            var package = UserDataBackupService.CreateBackup(history, vocab, ShellSettingsStore.Load() with { CustomProxyUrl = "http://user:backup-test-password@localhost:8080" }, null, [customPrompt, builtIn], apis);

            Equal(2, UserDataBackupService.CurrentSchemaVersion, "v2 is the current schema");
            True(UserDataBackupService.CurrentAppVersion != "0.1.10", "the stale hardcoded version must be gone");
            Equal(typeof(UserDataBackupService).Assembly.GetName().Version!.ToString(3), UserDataBackupService.CurrentAppVersion,
                "the package records the running build's assembly version");
            Equal(1, package.PromptTemplates?.Count, "only user-authored templates travel; built-ins are filtered");
            Equal("custom-1", package.PromptTemplates![0].Id);
            Equal(2, package.CustomTranslationApis?.Items.Count, "the whole custom API list travels");
            Equal("deeplx", package.CustomTranslationApis!.ActiveId);

            var json = UserDataBackupService.SerializeBackup(package);
            True(!json.Contains("IsBuiltIn\": true"), "no built-in template inside the serialized package");
            var validation = UserDataBackupService.ValidateBackup(json);
            Equal(BackupValidationStatus.Valid, validation.Status, validation.Message);
            Equal(2, validation.Package!.SchemaVersion);
            True(!json.Contains("backup-test-password"), "proxy password must not travel in a backup");
            Equal(apis.Items[0].RequestTemplate, validation.Package.CustomTranslationApis!.Items[0].RequestTemplate);
            Equal(1, validation.Package.PromptTemplates?.Count);
            Equal(2, validation.Package.CustomTranslationApis?.Items.Count);
            var diff = UserDataBackupService.AnalyzeDifferences(validation.Package, history, vocab);
            True(diff.SummaryText.Contains("1 个自定义提示词模板", StringComparison.Ordinal), diff.SummaryText);
            True(diff.SummaryText.Contains("2 个自定义翻译 API", StringComparison.Ordinal), diff.SummaryText);

            var previousRoot = StoragePaths.RootOverride;
            try
            {
                StoragePaths.RootOverride = Path.Combine(tempDir, "source");
                GlossaryStore.Upsert(new GlossaryEntry("latency", "延迟"));
                var exported = UserDataBackupService.ExportPackage(history, vocab, () => ShellSettingsStore.Load(),
                    () => new CoreProductConfig(), () => [], () => apis);
                var imported = UserDataBackupService.ValidateBackup(UserDataBackupService.SerializeBackup(exported)).Package!;
                StoragePaths.RootOverride = Path.Combine(tempDir, "destination");
                UserDataBackupService.RestoreBackup(imported with { ProductConfig = null, PromptTemplates = null, CustomTranslationApis = null }, history, vocab);
                Equal("延迟", GlossaryStore.Load().Single().TargetTerm);
                File.WriteAllText(GlossaryStore.FilePath, "{broken");
                CaptureThrows<JsonException>(() => GlossaryStore.Upsert(new GlossaryEntry("next", "下一项")));
                Equal("{broken", File.ReadAllText(GlossaryStore.FilePath));
            }
            finally { StoragePaths.RootOverride = previousRoot; }
            // A v1 package (no v2 fields) still validates and restores as before.
            const string v1 = """
                {"schema_version":1,"app_version":"0.1.10","created_at_utc":"2026-01-01T00:00:00Z","history":[],"vocabulary":[],"shell_settings":null,"product_config":null}
                """;
            var v1Validation = UserDataBackupService.ValidateBackup(v1);
            Equal(BackupValidationStatus.Valid, v1Validation.Status, v1Validation.Message);
            True(v1Validation.Package!.PromptTemplates is null && v1Validation.Package.CustomTranslationApis is null,
                "absent v2 fields deserialize as null, never as empty lists that would wipe user data");

            // Honesty: a v2 package with no appliers refuses instead of dropping data.
            var restoredHistory = new HistoryStore(Path.Combine(tempDir, "target-hist.json"));
            var restoredVocab = new VocabularyStore(Path.Combine(tempDir, "target-vocab.json"));
            var noApplier = CaptureThrows<InvalidOperationException>(() =>
                UserDataBackupService.RestoreBackup(validation.Package, restoredHistory, restoredVocab));
            True(noApplier.Message.Contains("提示词模板", StringComparison.Ordinal), noApplier.Message);

            // With the custom-API applier only, the prompt guard still fires (prompt applier missing).
            var noPromptApplier = CaptureThrows<InvalidOperationException>(() =>
                UserDataBackupService.RestoreBackup(validation.Package, restoredHistory, restoredVocab,
                    applyCustomTranslationApis: store => CustomTranslationApi.RestoreStore(store)));
            True(noPromptApplier.Message.Contains("提示词模板", StringComparison.Ordinal), noPromptApplier.Message);

            // The custom API list really lands on disk through the real applier and survives a reload.
            var applied = CustomTranslationApi.RestoreStore(validation.Package.CustomTranslationApis!);
            Equal(2, applied.Items.Count);
            var reloaded = CustomTranslationApi.LoadStore();
            Equal(2, reloaded.Items.Count, "the restored list must round-trip through the isolated store");
            Equal("deeplx", reloaded.ActiveId);
            Equal("https://deeplx.example/translate", reloaded.Items[0].Endpoint);
            // The list carries header/prefix metadata only; there is no key field on
            // the record at all, so nothing secret can ever reach the file.
            var listJson = File.ReadAllText(Path.Combine(StoragePaths.CoreConfigDirectory, "custom-translation-api-list.json"));
            True(listJson.Contains("deeplx.example", StringComparison.Ordinal) && !listJson.Contains("ApiKey\":", StringComparison.Ordinal),
                "the list file holds endpoint metadata and no key material");
        }
        finally
        {
            try { CustomTranslationApi.RestoreStore(before); } catch { }
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }
}
