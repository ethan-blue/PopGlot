using System.IO;
using System.Text;
using PopGlot.Windows;
using PopGlot.Windows.Services;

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
            Check("settings field updates merge inside the queue and notify saved language", SettingsFieldUpdates);
            Check("profile editor commits preserve newer engines and route choices", ProfileCommitIsolation);
            Check("review 02: CoreBridge.ReplacePromptTemplatesAsync rollback preserves templates and active id", ReviewItem02AtomicPromptRestoreAsync);
            Check("review 03/06: end-to-end legacy credential migration isolation and disabled Auto refusal", ReviewItem03And06CoreProfileIsolationAsync);
            Check("review 14/17: Workbench summary lifecycle and incremental delta protocol", ReviewItem14And17WorkbenchSummaryAndIncrementalJsAsync);

            if (args.Contains("--ui-shots"))
            {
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
        finally
        {
            Environment.SetEnvironmentVariable("POPGLOT_DATA_ROOT", null);
        }
        Console.WriteLine($"RESULT {_passes} passed / {_failures} failed; isolated data: {root}");
        return _failures == 0 ? 0 : 1;
    }

    private static void Check(string name, Func<Task> test)
    {
        try { test().GetAwaiter().GetResult(); _passes++; Console.WriteLine($"PASS {name}"); }
        catch (Exception ex) { _failures++; Console.WriteLine($"FAIL {name}: {ex.GetType().Name}: {ex.Message}"); }
    }

    internal static void Assert(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
}
