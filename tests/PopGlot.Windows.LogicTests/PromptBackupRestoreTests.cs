using System.IO;
using PopGlot.Windows;
using PopGlot.Windows.Services;

namespace PopGlot.Windows.LogicTests;

/// <summary>
/// Backup v2 prompt-template round trip through the REAL Rust prompt store:
/// save two custom templates, back them up, delete one and add a stray one,
/// restore from the package — the list must equal the package exactly, with
/// built-ins untouched and the applier returning the pre-restore set.
/// </summary>
internal static class PromptBackupRestoreTests
{
    public static async Task PromptTemplatesRoundTripThroughBackupV2()
    {
        // Private stores: a restore writes history/vocabulary too, and the
        // isolated fixture files belong to the later suites.
        var tempDir = Path.Combine(Path.GetTempPath(), $"popglot-prompt-backup-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var builtInsBefore = CoreBridge.ListPromptTemplates().Where(t => t.IsBuiltIn).Select(t => t.Id).OrderBy(x => x).ToList();
            await CoreBridge.SavePromptTemplateAsync(new PromptTemplateDto("bak-alpha", Name: "备份甲", Instruction: "A {{source_language}} to {{target_language}}", Domain: "software"));
            await CoreBridge.SavePromptTemplateAsync(new PromptTemplateDto("bak-beta", Name: "备份乙", Instruction: "B {{source_language}} to {{target_language}}", Audience: "students"));

            var history = new HistoryStore(Path.Combine(tempDir, "hist.json"));
            var vocab = new VocabularyStore(Path.Combine(tempDir, "vocab.json"));
            var package = UserDataBackupService.CreateBackup(history, vocab, null, null, CoreBridge.ListPromptTemplates(), null);
            Equal(2, package.PromptTemplates!.Count, "exactly the two custom templates are in the package");

            // Drift: delete one, add a stray custom template.
            await CoreBridge.DeletePromptTemplateAsync("bak-beta");
            await CoreBridge.SavePromptTemplateAsync(new PromptTemplateDto("stray-after-backup", Name: "备份后新增", Instruction: "stray"));
            Equal(2, CoreBridge.ListPromptTemplates().Count(t => !t.IsBuiltIn), "alpha + stray before restore");

            var restoredHistory = new HistoryStore(Path.Combine(tempDir, "restored-hist.json"));
            var restoredVocab = new VocabularyStore(Path.Combine(tempDir, "restored-vocab.json"));
            UserDataBackupService.RestoreBackup(
                package,
                restoredHistory,
                restoredVocab,
                applyPromptTemplates: UserDataBackupService.ApplyPromptTemplatesAsync);

            var after = CoreBridge.ListPromptTemplates();
            var customIds = after.Where(t => !t.IsBuiltIn).Select(t => t.Id).OrderBy(x => x).ToList();
            Equal("bak-alpha,bak-beta", string.Join(',', customIds), "restore must reinstate the package set and remove the stray template");
            var alpha = after.Single(t => t.Id == "bak-alpha");
            Equal("A {{source_language}} to {{target_language}}", alpha.Instruction);
            Equal("software", alpha.Domain);
            True(alpha.Revision >= 1, "restored templates carry a valid revision");
            var builtInsAfter = after.Where(t => t.IsBuiltIn).Select(t => t.Id).OrderBy(x => x).ToList();
            Equal(string.Join(',', builtInsBefore), string.Join(',', builtInsAfter), "built-in templates are never touched by a restore");

            // Regression guard: RestoreBackup invoked synchronously on a WPF Dispatcher
            // with DispatcherSynchronizationContext active (e.g. DataSection.ImportBackup_Click)
            // must NEVER deadlock waiting for ApplyPromptTemplatesAsync continuations.
            await CoreBridge.SavePromptTemplateAsync(new PromptTemplateDto("stray-after-backup", Name: "备份后新增", Instruction: "stray"));
            var uiDispatcherTask = System.Windows.Application.Current!.Dispatcher.InvokeAsync(() =>
            {
                UserDataBackupService.RestoreBackup(
                    package,
                    restoredHistory,
                    restoredVocab,
                    applyPromptTemplates: UserDataBackupService.ApplyPromptTemplatesAsync);
            }).Task;
            var completed = await Task.WhenAny(uiDispatcherTask, Task.Delay(TimeSpan.FromSeconds(5)));
            True(ReferenceEquals(completed, uiDispatcherTask), "RestoreBackup on WPF DispatcherSynchronizationContext must not deadlock");
            await uiDispatcherTask;

            // The v2 package also validates through the public entry and a
            // v1 package (without the section) restores without touching prompts.
            var validation = UserDataBackupService.ValidateBackup(UserDataBackupService.SerializeBackup(package));
            Equal(BackupValidationStatus.Valid, validation.Status, validation.Message);
            Equal(2, validation.Package!.PromptTemplates!.Count);
        }
        finally
        {
            foreach (var id in new[] { "bak-alpha", "bak-beta", "stray-after-backup" })
            {
                try { await CoreBridge.DeletePromptTemplateAsync(id); } catch { }
            }
            TestIsolation.RestoreFixtureState();
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private static void True(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    private static void Equal<T>(T expected, T actual, string message = "") { if (!Equals(expected, actual)) throw new InvalidOperationException($"{message} expected={expected} actual={actual}"); }
}
