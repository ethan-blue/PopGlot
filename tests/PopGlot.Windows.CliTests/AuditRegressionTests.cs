using PopGlot.Windows;
using PopGlot.Windows.Services;

namespace PopGlot.Windows.CliTests;

internal static partial class Program
{
    private static async Task SettingsFieldUpdates()
    {
        var original = CoreBridge.GetSettings();
        var notified = 0;
        EventHandler handler = (_, _) => Interlocked.Increment(ref notified);
        CoreBridge.LanguagePairChanged += handler;
        try
        {
            // Block the first merge INSIDE the queue so both calls are pending
            // before either can finish. Each patch must see its predecessor.
            using var entered = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            var first = CoreBridge.UpdateSettingsAsync(settings =>
            {
                entered.Set();
                if (!release.Wait(TimeSpan.FromSeconds(5))) throw new InvalidOperationException("test queue timed out");
                return settings with { SourceLanguage = "ja", TargetLanguage = "en" };
            });
            Assert(entered.Wait(TimeSpan.FromSeconds(5)), "first update entered queue");
            var second = CoreBridge.UpdateSettingsAsync(settings => settings with { ProtectCodeTokens = !original.ProtectCodeTokens });
            release.Set();
            await Task.WhenAll(first, second);
            var saved = CoreBridge.GetSettings();
            Assert(saved.SourceLanguage == "ja" && saved.TargetLanguage == "en", "field patch retains latest language pair");
            Assert(saved.ProtectCodeTokens == !original.ProtectCodeTokens, "second patch is saved");
            Assert(notified == 1, "only a successful actual pair change notifies");
            await CoreBridge.UpdateSettingsAsync(settings => settings with { TargetLanguage = "zh-CN" });
            Assert(CoreBridge.GetSettings().SourceLanguage == "ja" && notified == 2, "language patch preserves other latest fields");
        }
        finally
        {
            CoreBridge.LanguagePairChanged -= handler;
            CoreBridge.SaveSettings(original);
        }
    }

    private static Task ProfileCommitIsolation()
    {
        var original = ProfileManager.Load();
        try
        {
            var first = new ProviderProfile { Id = "commit-first", Name = "first", ApiBaseUrl = "http://127.0.0.1:11434/v1", TextModel = "first" };
            ProfileManager.SaveApiProfile(first, null);
            var staleEdit = ProfileManager.Load().Profiles.Single(p => p.Id == first.Id).Clone();
            var second = new ProviderProfile { Id = "commit-second", Name = "second", ApiBaseUrl = "http://127.0.0.1:1234/v1", TextModel = "second" };
            ProfileManager.SaveApiProfile(second, null);
            Assert(ProfileManager.TrySwitchActiveProfile(second.Id, out _), "second profile can be selected without a health test");
            staleEdit.Name = "edited first";
            var merged = ProfileManager.SaveApiProfile(staleEdit, staleEdit.Id);
            Assert(merged.Profiles.Any(p => p.Id == second.Id) && merged.ActiveProfileId == second.Id,
                "an older editor commit preserves a newer profile and default-engine switch");
            Assert(merged.Profiles.Count(p => p.Id == first.Id) == 1 && merged.Profiles.Single(p => p.Id == first.Id).Name == "edited first",
                "editing replaces exactly one profile");
            merged.PreferFreeEngine = true;
            ProfileManager.Save(merged);
            var stillFree = ProfileManager.SaveApiProfile(second, second.Id);
            Assert(stillFree.PreferFreeEngine, "editing the remembered user engine does not silently replace the active free route");
        }
        finally { ProfileManager.Save(original); ProfileManager.ApplyActiveToCore(original); }
        return Task.CompletedTask;
    }
}
