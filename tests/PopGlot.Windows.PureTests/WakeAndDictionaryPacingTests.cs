using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using PopGlot.Windows.Services;

namespace PopGlot.Windows.PureTests;

internal static class WakeAndDictionaryPacingTests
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

    public static void WakeMeasureArgsAndDisabledWebView2Policy()
    {
        var parsedWarm = App.ReadWakeMeasureArgs(["--measure-wake", "marker.json", "data-root", "--scenario", "warm-wake", "--delay", "30", "--samples", "15"]);
        True(parsedWarm is not null, "valid warm-wake args must parse");
        Equal("marker.json", parsedWarm!.MarkerPath, "marker path");
        Equal("data-root", parsedWarm.DataDir, "explicit dataDir");
        Equal("warm-wake", parsedWarm.Scenario, "scenario");
        Equal(30, parsedWarm.DelaySeconds, "delay");
        Equal(15, parsedWarm.Samples, "samples");

        var parsedFirst = App.ReadWakeMeasureArgs(["--measure-wake", "first.json", "--scenario", "first-open", "--samples", "999", "--delay", "-5"]);
        True(parsedFirst is not null, "first-open without explicit dataDir must synthesize isolated temp path");
        Equal("first-open", parsedFirst!.Scenario, "first-open scenario");
        True(parsedFirst.DataDir.Contains("popglot-wake-", StringComparison.Ordinal), "default wake dataDir must stay isolated under temp");
        Equal(200, parsedFirst.Samples, "samples must clamp at 200");
        Equal(0, parsedFirst.DelaySeconds, "delay must clamp at 0");

        True(App.ReadWakeMeasureArgs(["--measure-wake", "m.json", "--scenario", "invalid"]) is null,
            "unknown scenario must be rejected");
        True(App.ReadWakeMeasureArgs(["--measure-wake"]) is null,
            "missing marker path must be rejected");

        var prevDisable = Environment.GetEnvironmentVariable("POPGLOT_DISABLE_WEBVIEW2");
        var prevEnable = Environment.GetEnvironmentVariable("POPGLOT_ENABLE_WEBVIEW2");
        try
        {
            Environment.SetEnvironmentVariable("POPGLOT_DISABLE_WEBVIEW2", "1");
            Environment.SetEnvironmentVariable("POPGLOT_ENABLE_WEBVIEW2", "1");
            True(CompactWebUiHost.IsDisabledByEnvironment(), "POPGLOT_DISABLE_WEBVIEW2=1 must disable WebView2");
            True(!CompactWebUiHost.ShouldAutoEnableByDefault(), "POPGLOT_DISABLE_WEBVIEW2=1 must prevent automatic WebView2 initialization");
        }
        finally
        {
            Environment.SetEnvironmentVariable("POPGLOT_DISABLE_WEBVIEW2", prevDisable);
            Environment.SetEnvironmentVariable("POPGLOT_ENABLE_WEBVIEW2", prevEnable);
        }
    }

    public static void IsolatedBigDictionaryStoreAndAdapterPacing(string root)
    {
        var previousRoot = StoragePaths.RootOverride;
        var dir = Path.Combine(root, $"pure-big-dict-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(dir, "core"));
        try
        {
            StoragePaths.RootOverride = dir;
            GlossaryStore.InvalidateCacheForTests();

            // 1. Seed 10,000 vocabulary words and measure VocabularyStore + LibraryAndEnginesAdapter projection.
            var vocabPath = Path.Combine(dir, "vocabulary.json");
            var historyPath = Path.Combine(dir, "history.json");
            var words = Enumerable.Range(0, VocabularyStore.MaxEntries)
                .Select(i => new VocabularyWord(
                    Guid.NewGuid(),
                    DateTimeOffset.UtcNow.AddSeconds(-i),
                    $"term-{i:D5}",
                    $"释义-{i}",
                    "/tɜːrm/",
                    $"解释-{i}",
                    "en",
                    "zh-CN",
                    ["dict"]))
                .ToList();
            File.WriteAllText(vocabPath, JsonSerializer.Serialize(words), new UTF8Encoding(false));

            var loadSw = Stopwatch.StartNew();
            var vocab = new VocabularyStore(vocabPath);
            var history = new HistoryStore(historyPath);
            var loadMs = Math.Round(loadSw.Elapsed.TotalMilliseconds, 2);
            Equal(VocabularyStore.MaxEntries, vocab.GetAll().Count, "10,000-entry vocabulary must load cleanly");

            var adapter = new LibraryAndEnginesAdapter(historyOverride: history, vocabularyOverride: vocab);
            var dtoSw = Stopwatch.StartNew();
            var state = adapter.GetLibraryState("pure-big-dict");
            var dtoMs = Math.Round(dtoSw.Elapsed.TotalMilliseconds, 2);
            Equal(VocabularyStore.MaxEntries, state.Counts.Vocab, "adapter must project all 10,000 vocabulary rows");

            // 2. Seed 1,000 glossary terms and verify cache hit stability + prompt match pacing.
            var glossaryEntries = Enumerable.Range(0, 1000)
                .Select(i => new GlossaryEntry($"dict_term_{i:D4}", $"词典译法_{i:D4}", KeepOriginal: false, Enabled: true))
                .ToArray();
            GlossaryStore.Save(glossaryEntries);
            var revAfterSave = GlossaryStore.Revision;
            var cached1 = GlossaryStore.Load();
            var cached2 = GlossaryStore.Load();
            Equal(1000, cached1.Count, "1,000 glossary terms must load");
            True(ReferenceEquals(cached1, cached2), "repeated GlossaryStore.Load must reuse cached list");
            Equal(revAfterSave, GlossaryStore.Revision, "cached load must not bump GlossaryStore.Revision");

            var matchSw = Stopwatch.StartNew();
            var constraint = GlossaryStore.BuildPromptInstructionForSource(
                "Source mentioning dict_term_0007 and dict_term_0998 for pacing verification.",
                cached1);
            var matchMs = Math.Round(matchSw.Elapsed.TotalMilliseconds, 2);
            True(constraint is not null && constraint.Contains("词典译法_0007", StringComparison.Ordinal) &&
                 constraint.Contains("词典译法_0998", StringComparison.Ordinal),
                "1,000-term glossary matcher must match exact boundary terms");

            Console.WriteLine(
                $"  [pure big-dict] vocab10kLoadMs={loadMs} adapterDtoMs={dtoMs} glossary1kMatchMs={matchMs}");
        }
        finally
        {
            StoragePaths.RootOverride = previousRoot;
            GlossaryStore.InvalidateCacheForTests();
        }
    }
}
