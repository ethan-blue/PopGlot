using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using PopGlot.Windows;
using PopGlot.Windows.Services;

namespace PopGlot.Windows.LogicTests;

/// <summary>
/// Targeted regressions and pacing measurements for:
///  1. Cold vs warm WebWorkbenchWindow (WebView2) wake + editable input/bridge readiness
///     and process-tree memory attribution, plus explicit POPGLOT_DISABLE_WEBVIEW2=1 WebView2-disabled error;
///  2. Long-text high-frequency streaming pacing and zero-tail-loss DOM fidelity;
///  3. Isolated big-dictionary (1,000 / 10,000 vocabulary + 1,000 glossary) bridge, DOM, and filter pacing.
///
/// All runs execute strictly under TestIsolation (temp data root, in-memory credentials,
/// zero real user config or public network sends).
/// </summary>
internal static class WebShellPerfAndPacingTests
{
    private static void True(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Equal<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException($"{message}: expected <{expected}>, got <{actual}>.");
        }
    }

    public static async Task SettingsControlsUseHostStateAsync()
    {
        var originalShell = ShellSettingsStore.Load();
        var originalCore = CoreBridge.GetSettings();
        var rejectChanges = false;
        var selectionOpened = false;
        var recording = false;
        var executor = new PacingBenchExecutor();
        var workbench = new WebWorkbenchWindow(
            new TranslationCoordinator(new HistoryStore(), new VocabularyStore(), executor), _ => { })
        {
            ShowInTaskbar = false,
            ShowActivated = false,
            ForceClose = true,
            ApplyShellSettingsCallback = _ => rejectChanges
                ? ShellApplyOutcome.Failed(ShellApplyFailureKind.HotkeyConflictRestored, "fixture rejected settings")
                : ShellApplyOutcome.Ok(),
            SetHotkeysSuspendedCallback = value => recording = value,
            SelectFixedRegionCallback = _ => selectionOpened = true,
        };
        try
        {
            workbench.Show();
            var core = await RequireWebShellAsync(workbench);
            await core.ExecuteScriptAsync("""document.querySelector('[data-jump="settings"]').click()""");
            const string copySwitch = """document.querySelector('[data-gen-sw="copyTranslationAutomatically"]')""";
            await RequireDomAsync(core, $"!!{copySwitch}", "settings rail must open the inline settings editor");
            var initialCopy = ShellSettingsStore.Load().CopyTranslationAutomatically;
            await core.ExecuteScriptAsync($"{copySwitch}.click()");
            await RequireDomAsync(core,
                $"{copySwitch}.getAttribute('aria-checked') === '{(!initialCopy).ToString().ToLowerInvariant()}'",
                "copy switch must reflect the saved value");
            Equal(!initialCopy, ShellSettingsStore.Load().CopyTranslationAutomatically,
                "the settings view must persist the changed shell setting");

            rejectChanges = true;
            await core.ExecuteScriptAsync($"{copySwitch}.click()");
            await RequireDomAsync(core,
                """document.querySelector('#toastEl.show')?.textContent.includes('fixture rejected settings') === true""",
                "a failed settings write must be visible to the user");
            Equal(!initialCopy, ShellSettingsStore.Load().CopyTranslationAutomatically,
                "failed settings writes must preserve the previous value");
            await RequireDomAsync(core,
                $"{copySwitch}.getAttribute('aria-checked') === '{(!initialCopy).ToString().ToLowerInvariant()}'",
                "a failed settings write must restore the switch to the saved value");
            rejectChanges = false;

            await core.ExecuteScriptAsync("""document.querySelector('[data-set-tab="shortcuts"]').click()""");
            await RequireDomAsync(core, """!!document.querySelector('[data-hk-slot="fixedRegion"]')""",
                "shortcuts tab must expose a fixed region hotkey");
            await core.ExecuteScriptAsync("""document.querySelector('[data-fr-act="select"]').click()""");
            await SpinUntilAsync(() => Task.FromResult(selectionOpened), TimeSpan.FromSeconds(5),
                "fixed region action did not reach the host");
            await core.ExecuteScriptAsync("""document.querySelector('[data-hk-slot="fixedRegion"]').click()""");
            await SpinUntilAsync(() => Task.FromResult(recording), TimeSpan.FromSeconds(5),
                "recording must suspend the global hotkeys");
            await core.ExecuteScriptAsync("""
                document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Backspace', code: 'Backspace', bubbles: true }));
                """);
            await SpinUntilAsync(() => Task.FromResult(!recording && ShellSettingsStore.Load().FixedRegionHotkey.IsUnset),
                TimeSpan.FromSeconds(5), "Backspace must explicitly unbind the key and resume global hotkeys");

            await core.ExecuteScriptAsync("""document.querySelector('[data-set-tab="privacy"]').click()""");
            const string offlineSwitch = """document.querySelector('[data-priv-sw="offlineMode"]')""";
            await RequireDomAsync(core, $"!!{offlineSwitch}", "privacy tab must expose network policy");
            await CoreBridge.UpdateSettingsAsync(settings => settings with { SourceLanguage = "ja", TargetLanguage = "en" });
            var offlineBefore = await core.ExecuteScriptAsync($"{offlineSwitch}.getAttribute('aria-checked')") == "\"true\"";
            await core.ExecuteScriptAsync($"{offlineSwitch}.click()");
            await SpinUntilAsync(() => Task.FromResult(CoreBridge.GetSettings().SafeDevMode == !offlineBefore),
                TimeSpan.FromSeconds(5), "privacy toggle must persist the network policy");
            var savedCore = CoreBridge.GetSettings();
            Equal("ja", savedCore.SourceLanguage, "privacy edits must retain the latest source language");
            Equal("en", savedCore.TargetLanguage, "privacy edits must retain the latest target language");
            Equal(0, executor.Calls, "editing settings must not dispatch a translation");
        }
        finally
        {
            workbench.Close();
            CoreBridge.SaveSettings(originalCore);
            ShellSettingsStore.Save(originalShell);
        }
    }

    public static async Task WorkbenchHandoffDoesNotSendAsync()
    {
        var originalShell = ShellSettingsStore.Load();
        ShellSettingsStore.Save(originalShell with { TranslationComparison = ComparisonSettings.Empty });
        var executor = new PacingBenchExecutor();
        var workbench = new WebWorkbenchWindow(
            new TranslationCoordinator(new HistoryStore(), new VocabularyStore(), executor), _ => { })
        {
            ShowInTaskbar = false,
            ShowActivated = false,
            ForceClose = true,
        };
        try
        {
            workbench.Show();
            var core = await RequireWebShellAsync(workbench);
            True(!core.Settings.AreBrowserAcceleratorKeysEnabled,
                "browser accelerators must yield the digit shortcuts to the workbench");
            // Surface shortcuts follow the user-configured interface bindings
            // (default Alt+Shift+1 workbench, Alt+Shift+2 library). Synthetic
            // key events reach the same page keydown handler as real input;
            // CDP Input.dispatchKeyEvent is unreliable on CI's non-interactive
            // desktop (it timed out there in both the v0.2.1 and v0.2.2 runs).
            await core.ExecuteScriptAsync(
                """document.dispatchEvent(new KeyboardEvent('keydown', { key: '@', code: 'Digit2', altKey: true, shiftKey: true, cancelable: true, bubbles: true, keyCode: 50, which: 50 }))""");
            await RequireDomAsync(core, """!!document.querySelector('#pane-library.active')""",
                "Alt+Shift+2 must open the library from the workbench");
            await core.ExecuteScriptAsync(
                """document.dispatchEvent(new KeyboardEvent('keydown', { key: '!', code: 'Digit1', altKey: true, shiftKey: true, cancelable: true, bubbles: true, keyCode: 49, which: 49 }))""");
            await RequireDomAsync(core, """!!document.querySelector('#pane-workbench.active')""",
                "Alt+Shift+1 must return to the workbench");
            workbench.ShowSurface("settings", "privacy");
            await RequireDomAsync(core,
                """!!document.querySelector('#pane-settings.active [data-set-tab="privacy"].active')""",
                "opening settings from the host must select the requested tab");
            workbench.OpenWithText("Clipboard sample", "en", "zh-CN", translate: false, carriedTranslation: "已保存的译文");
            await RequireDomAsync(core, """
                document.querySelector('#pane-workbench.active #wbSrcInput')?.value === 'Clipboard sample' &&
                document.querySelector('#wbSingleTransText')?.textContent === '已保存的译文'
                """, "handoff must restore source and translation in the visible workbench");

            workbench.ShowSurface("settings", "general");
            await RequireDomAsync(core, "!!document.querySelector('#pane-settings.active')", "settings must be visible before comparison handoff");
            await core.ExecuteScriptAsync("""
                window.testHandoffAcknowledged = false;
                window.chrome.webview.addEventListener('message', event => {
                    if (event.data?.requestId === 'handoff-barrier') window.testHandoffAcknowledged = true;
                });
                """);
            workbench.OpenWithText("Comparison sample", "en", "zh-CN", translate: false, carriedComparisonItems:
            [
                new(ComparisonEngineRef.ForProfile("demo-text"), "Fixture model", null, "第一份译文", ComparisonSlotStage.Completed),
                new(ComparisonEngineRef.ForFreeProvider(FreeEngineProvider.Bing), "Bing", null, "", ComparisonSlotStage.Standby),
            ]);
            await RequireDomAsync(core, """
                document.querySelector('#pane-workbench.active #wbSrcInput')?.value === 'Comparison sample'
                """, "comparison handoff must display its source");
            await core.ExecuteScriptAsync("window.chrome.webview.postMessage({ action: 'settings:load', requestId: 'handoff-barrier' })");
            await RequireDomAsync(core, "window.testHandoffAcknowledged === true", "workbench bridge must remain responsive");
            await RequireDomAsync(core, """
                document.querySelector('#wbContentArea [data-lane="0"] .lane-text')?.textContent === '第一份译文' &&
                !!document.querySelector('#wbContentArea [data-lane="1"].is-standby')
                """, "the comparison handoff must retain both received lanes after the bridge processes pending messages");
            Equal(0, executor.Calls, "restoring an existing result must not dispatch a new translation");
        }
        finally
        {
            workbench.Close();
            ShellSettingsStore.Save(originalShell);
        }
    }

    public static async Task ComparisonSelectionRoundTripsAsync()
    {
        var originalShell = ShellSettingsStore.Load();
        var originalCore = CoreBridge.GetSettings();
        const string credentialTarget = "PopGlot/provider/demo-text";
        var originalCredential = TestIsolation.Vault.LoadCredential(credentialTarget);
        TestIsolation.Vault.SaveCredential("fixture-key", credentialTarget);
        var demo = ComparisonEngineRef.ForProfile("demo-text");
        var bing = ComparisonEngineRef.ForFreeProvider(FreeEngineProvider.Bing);
        ShellSettingsStore.Save(originalShell with
        {
            FreeEngineConsent = FreeEngineConsent.Allowed,
            TranslationComparison = new ComparisonSettings(true, [demo, bing]),
        });
        var executor = new PacingBenchExecutor();
        var workbench = new WebWorkbenchWindow(
            new TranslationCoordinator(new HistoryStore(), new VocabularyStore(), executor), _ => { })
        {
            ShowInTaskbar = false,
            ShowActivated = false,
            ForceClose = true,
        };
        try
        {
            workbench.Show();
            var core = await RequireWebShellAsync(workbench);
            await core.ExecuteScriptAsync("""
                document.querySelector('[data-jump="engines"]').click();
                document.querySelector('[data-eh-tab="comparison"]').click();
                """);
            await RequireDomAsync(core,
                """!!document.querySelector('#pane-engines.active [data-comp-grip="1"]:enabled')""",
                "the home sorting button must open the shared comparison editor");
            var dragPointsJson = await core.ExecuteScriptAsync("""
                ['[data-comp-grip="1"]', '[data-comp-grip="0"]'].map(selector => {
                    const grip = document.querySelector(selector);
                    grip.scrollIntoView({ block: 'nearest' });
                    const rect = grip.getBoundingClientRect();
                    return { x: rect.x + rect.width / 2, y: rect.y + rect.height / 2 };
                })
                """);
            using var dragPoints = JsonDocument.Parse(dragPointsJson);
            var from = dragPoints.RootElement[0];
            var to = dragPoints.RootElement[1];
            await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", JsonSerializer.Serialize(new
            {
                type = "mousePressed", x = from.GetProperty("x"), y = from.GetProperty("y"), button = "left", buttons = 1, clickCount = 1,
            }));
            await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", JsonSerializer.Serialize(new
            {
                type = "mouseMoved", x = to.GetProperty("x"), y = to.GetProperty("y"), button = "left", buttons = 1,
            }));
            await RequireDomAsync(core, "!!document.querySelector('.le-comp-row.drop-before')",
                "dragging toward the first row must show the insertion marker");
            await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", JsonSerializer.Serialize(new
            {
                type = "mouseReleased", x = to.GetProperty("x"), y = to.GetProperty("y"), button = "left", clickCount = 1,
            }));
            await RequireDomAsync(core, """
                document.querySelector('.le-comp-row .le-comp-name')?.textContent.includes('Bing') === true &&
                !!document.querySelector('[data-comp-standby="0"]:enabled')
                """, "dropping an engine must update the saved order");
            await core.ExecuteScriptAsync("""
                document.querySelector('[data-comp-grip="0"]').dispatchEvent(
                    new KeyboardEvent('keydown', { key: 'ArrowDown', bubbles: true, cancelable: true }));
                """);
            await RequireDomAsync(core, """
                document.querySelector('#ehCompSelected [data-comp-row="1"] .le-comp-name')?.textContent.includes('Bing') === true &&
                !!document.querySelector('[data-comp-grip="0"]:enabled')
                """, "the focused handle must also support keyboard reordering");
            await core.ExecuteScriptAsync("""
                document.querySelector('[data-comp-grip="1"]').click();
                document.querySelector('[data-comp-grip="0"]').click();
                """);
            await RequireDomAsync(core, """
                document.querySelector('#ehCompSelected [data-comp-row="0"] .le-comp-name')?.textContent.includes('Bing') === true &&
                !!document.querySelector('[data-comp-standby="0"]:enabled')
                """, "clicking source and target handles must reorder without dragging");
            await core.ExecuteScriptAsync("""
                window.__standbyNodeRef = document.querySelector('[data-comp-standby="0"]');
                document.querySelector('[data-comp-standby="0"]').click();
                """);
            await RequireDomAsync(core,
                """!!document.querySelector('[data-comp-standby="0"]:checked:enabled') && document.querySelector('[data-comp-standby="0"]') === window.__standbyNodeRef""",
                "the first comparison row must persist standby mode in place without rebuilding the list");
            await core.ExecuteScriptAsync("""document.querySelector('[data-eh-tab="gallery"]').click()""");
            await RequireDomAsync(core, """
                !!document.querySelector('[data-gallery-section="ai"] .brand-tile') &&
                !!document.querySelector('[data-gallery-section="api"] .brand-tile') &&
                !!document.querySelector('[data-gallery-section="custom"] .brand-tile') &&
                document.querySelectorAll('#pane-engines .brand-tile.selected').length === 0
                """, "gallery must separate AI, API, and custom sections without default selected highlight");
            await core.ExecuteScriptAsync("""document.querySelector('[data-jump="workbench"]').click()""");
            await RequireDomAsync(core, """
                document.querySelector('#engToggleStrip .eng-pill.on')?.dataset.engKey === 'FreeProvider:Bing' &&
                document.querySelector('#engToggleStrip .eng-pill.on')?.classList.contains('is-standby') === true
                """, "workbench engine pills must follow the editor order and standby mode");
            workbench.OpenWithText("Card reorder sample", "en", "zh-CN", translate: false, carriedComparisonItems:
            [
                new(bing, "Bing", null, "必应译文", ComparisonSlotStage.Completed),
                new(demo, "Fixture model", null, "模型译文", ComparisonSlotStage.Completed),
            ]);
            await RequireDomAsync(core, """
                document.querySelector('#wbContentArea [data-lane="0"] .lane-text')?.textContent === '必应译文' &&
                document.querySelector('#wbContentArea [data-lane="1"] .lane-text')?.textContent === '模型译文' &&
                !!document.querySelector('#wbContentArea [data-card-grip="1"]')
                """, "multi-route workbench must render reorderable result cards");
            await core.ExecuteScriptAsync("""
                document.querySelector('#wbContentArea [data-card-grip="1"]').dispatchEvent(
                    new KeyboardEvent('keydown', { key: 'ArrowUp', bubbles: true, cancelable: true }));
                """);
            await RequireDomAsync(core, """
                document.querySelector('#wbContentArea [data-lane="0"] .lane-text')?.textContent === '模型译文' &&
                document.querySelector('#wbContentArea [data-lane="1"] .lane-text')?.textContent === '必应译文' &&
                document.querySelector('#engToggleStrip .eng-pill.on')?.dataset.engKey === 'Profile:demo-text'
                """, "reordering workbench cards must keep translations intact and sync engine order");
            await SpinUntilAsync(() => Task.FromResult(
                ShellSettingsStore.Load().TranslationComparison is { Enabled: true, Engines.Count: 2 } reordered &&
                reordered.Engines[0].CanonicalKey == demo.CanonicalKey &&
                reordered.Engines[1].CanonicalKey == bing.CanonicalKey), TimeSpan.FromSeconds(5),
                "reordering workbench cards must persist the updated order");
            await core.ExecuteScriptAsync("""document.querySelector('[data-eng-key="FreeProvider:Bing"].on').click()""");
            await SpinUntilAsync(() => Task.FromResult(
                ShellSettingsStore.Load().TranslationComparison is { Enabled: false, Engines.Count: 1 } comparison &&
                comparison.Engines[0].CanonicalKey == demo.CanonicalKey), TimeSpan.FromSeconds(5),
                "removing a lane from the homepage must update the saved comparison list");
            await core.ExecuteScriptAsync("""
                document.querySelector('[data-jump="engines"]').click();
                document.querySelector('[data-eh-tab="comparison"]').click();
                """);
            await RequireDomAsync(core, """
                !!document.querySelector('#pane-engines.active #ehCompEnabledChk:disabled') &&
                document.querySelectorAll('[data-comp-remove]').length === 1
                """, "the engine editor must show the same one remaining engine");

            await core.ExecuteScriptAsync("""
                Array.from(document.querySelectorAll('[data-comp-add]'))
                  .find(button => button.closest('.le-comp-row').textContent.includes('Bing')).click();
                """);
            await RequireDomAsync(core, """
                !!document.querySelector('#ehCompEnabledChk:checked:enabled') &&
                document.querySelectorAll('[data-comp-remove]').length === 2
                """, "adding the second candidate must re-enable comparison");
            await core.ExecuteScriptAsync("document.querySelector('#ehCompEnabledChk').click()");
            await RequireDomAsync(core, """
                !!document.querySelector('#ehCompEnabledChk:not(:checked):enabled') &&
                document.querySelectorAll('[data-comp-remove]').length === 2
                """, "switching to single mode must preserve the saved comparison list");
            await core.ExecuteScriptAsync("""document.querySelector('[data-jump="workbench"]').click()""");
            await RequireDomAsync(core, """
                document.querySelectorAll('#engToggleStrip .eng-pill.on').length === 1 &&
                document.querySelector('#engToggleStrip .eng-pill.on')?.dataset.engKey === 'Profile:demo-text'
                """, "homepage must return to the single-route default when comparison is paused");
            await RequireDomAsync(core, """
                document.querySelectorAll('#engToggleStrip .eng-pill').length === 6 &&
                document.querySelector('#wbEngOverflowBtn').textContent ===
                    '+' + document.querySelectorAll('.eng-overflow-opt').length &&
                document.querySelectorAll('.eng-overflow-opt').length > 0
                """, "the strip must show six engines before counting the overflow");
            await core.ExecuteScriptAsync("""
                const source = document.querySelector('#wbSrcInput');
                source.value = '';
                source.dispatchEvent(new Event('input', { bubbles: true }));
                """);
            await core.ExecuteScriptAsync("""document.querySelector('[data-eng-key="FreeProvider:Bing"]').click()""");
            await SpinUntilAsync(() => Task.FromResult(
                ShellSettingsStore.Load().TranslationComparison is { Enabled: true, Engines.Count: 2 }),
                TimeSpan.FromSeconds(5), "adding a concrete lane must activate comparison");
            await core.ExecuteScriptAsync("""document.querySelector('[data-eng-key="FreeProvider:Auto"]').click()""");
            var auto = ComparisonEngineRef.ForFreeProvider(FreeEngineProvider.Auto);
            await SpinUntilAsync(() => Task.FromResult(
                ShellSettingsStore.Load().TranslationComparison is { Enabled: true, Engines.Count: 3 } withAuto &&
                withAuto.Engines.Select(engine => engine.CanonicalKey)
                    .SequenceEqual(new[] { demo.CanonicalKey, bing.CanonicalKey, auto.CanonicalKey })),
                TimeSpan.FromSeconds(5), "Auto must append one lane while preserving the existing selection");
            await RequireDomAsync(core, """
                document.querySelectorAll('#engToggleStrip .eng-pill.on').length === 3 &&
                !!document.querySelector('[data-eng-key="FreeProvider:Auto"].on')
                """, "Auto must remain selected after the host acknowledges the group");
            await core.ExecuteScriptAsync("""document.querySelector('[data-eng-key="FreeProvider:Auto"].on').click()""");
            await SpinUntilAsync(() => Task.FromResult(
                ShellSettingsStore.Load().TranslationComparison is { Enabled: true, Engines.Count: 2 } withoutAuto &&
                withoutAuto.Engines.All(engine => engine.CanonicalKey != auto.CanonicalKey)),
                TimeSpan.FromSeconds(5), "turning Auto off must leave the other two lanes enabled");
            Equal(0, executor.Calls, "engine setup must not send an empty draft");
        }
        finally
        {
            workbench.Close();
            if (originalCredential is null) TestIsolation.Vault.DeleteCredential(credentialTarget);
            else TestIsolation.Vault.SaveCredential(originalCredential, credentialTarget);
            TestIsolation.RestoreFixtureState();
            CoreBridge.SaveSettings(originalCore);
            ShellSettingsStore.Save(originalShell);
        }
    }

    private static async Task<CoreWebView2> RequireWebShellAsync(WebWorkbenchWindow workbench)
    {
        await SpinUntilAsync(() => Task.FromResult(workbench.IsUiReady), TimeSpan.FromSeconds(15),
            "the WebView2 workbench did not reach readiness");
        return FindVisualChild<WebView2>(workbench)?.CoreWebView2
            ?? throw new InvalidOperationException("the workbench has no WebView2 bridge");
    }

    private static Task RequireDomAsync(CoreWebView2 core, string expression, string message) =>
        SpinUntilAsync(async () => await core.ExecuteScriptAsync(expression) == "true", TimeSpan.FromSeconds(5), message);

    public static async Task SettingsBackupPreviewAndRestoreAsync()
    {
        var originalShell = ShellSettingsStore.Load();
        var directory = Path.Combine(TestIsolation.Root, $"web-settings-backup-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var history = new HistoryStore(Path.Combine(directory, "history.json"));
        var vocabulary = new VocabularyStore(Path.Combine(directory, "vocab.json"));
        var backupFile = Path.Combine(directory, "saved.popglot-backup.json");
        var restoreFile = backupFile;
        var applied = 0;
        var workbench = new WebWorkbenchWindow(
            new TranslationCoordinator(history, vocabulary, new PacingBenchExecutor()), _ => { })
        {
            ShowInTaskbar = false,
            ShowActivated = false,
            ForceClose = true,
            SettingsHistoryStore = history,
            SettingsVocabularyStore = vocabulary,
            BackupSavePathPicker = () => backupFile,
            BackupOpenPathPicker = () => restoreFile,
            ApplyShellSettingsCallback = _ =>
            {
                applied++;
                return ShellApplyOutcome.Ok();
            },
        };
        try
        {
            Equal(HistoryAddResult.Stored, history.TryAdd(new TranslationHistoryEntry(
                Guid.NewGuid(), DateTimeOffset.UtcNow, "workbench", "Source sample", "译文", "", []), enabled: true),
                "fixture must have a history row");
            workbench.ShowSurface("settings", "privacy");
            workbench.Show();
            var core = await RequireWebShellAsync(workbench);
            await RequireDomAsync(core, "!!document.querySelector('#setBackupExpBtn')", "privacy tab must show backup controls");
            await core.ExecuteScriptAsync("document.querySelector('#setBackupExpBtn').click()");
            await RequireDomAsync(core, "document.querySelector('#toastEl.show')?.textContent.includes('已导出备份') === true",
                "backup export must report completion");
            Equal(BackupValidationStatus.Valid, UserDataBackupService.ValidateBackup(File.ReadAllText(backupFile)).Status,
                "settings must export a real backup package");
            True(history.Clear(), "fixture must clear history before restore");

            await core.ExecuteScriptAsync("document.querySelector('#setBackupImpBtn').click()");
            await RequireDomAsync(core, "!!document.querySelector('#setBackupPreviewCard')", "restore must display a preview");
            Equal(0, history.Load().Count, "preview alone must not restore any data");
            Equal(0, applied, "preview alone must not apply settings");
            await core.ExecuteScriptAsync("document.querySelector('#setBackupCancelBtn').click()");
            await RequireDomAsync(core, "!document.querySelector('#setBackupPreviewCard')", "cancel must dismiss the preview");
            Equal(0, history.Load().Count, "cancelling preview must leave data untouched");

            await core.ExecuteScriptAsync("document.querySelector('#setBackupImpBtn').click()");
            await RequireDomAsync(core, "!!document.querySelector('#setBackupConfirmBtn:not(:disabled)')", "restore must allow explicit confirmation");
            await core.ExecuteScriptAsync("document.querySelector('#setBackupConfirmBtn').click()");
            await RequireDomAsync(core, "document.querySelector('#toastEl.show')?.textContent.includes('恢复备份数据') === true",
                "confirmed restore must report completion");
            Equal("Source sample", history.Load().Single().Source, "confirmed restore must restore the exported row");
            True(applied > 0, "confirmed restore must apply the settings from the backup");

            restoreFile = Path.Combine(directory, "corrupt.json");
            File.WriteAllText(restoreFile, "not a backup");
            await core.ExecuteScriptAsync("document.querySelector('#setBackupImpBtn').click()");
            await RequireDomAsync(core,
                """!!document.querySelector('#pane-settings [role="alert"]') && !document.querySelector('#setBackupPreviewCard')""",
                "invalid backup must show an error without a confirm action");
            Equal(1, history.Load().Count, "invalid backup must not change the history");
        }
        finally
        {
            workbench.Close();
            ShellSettingsStore.Save(originalShell);
            TestIsolation.RestoreFixtureState();
        }
    }

    public static async Task ColdWarmWebShellAndDisabledRuntimePacingAsync()
    {
        var previousDisable = Environment.GetEnvironmentVariable("POPGLOT_DISABLE_WEBVIEW2");
        var previousEnable = Environment.GetEnvironmentVariable("POPGLOT_ENABLE_WEBVIEW2");
        WebWorkbenchWindow? workbench = null;
        WebWorkbenchWindow? disabledWindow = null;

        try
        {
            Environment.SetEnvironmentVariable("POPGLOT_DISABLE_WEBVIEW2", null);
            Environment.SetEnvironmentVariable("POPGLOT_ENABLE_WEBVIEW2", "1");

            var executor = new PacingBenchExecutor();
            var coordinator = new TranslationCoordinator(new HistoryStore(), new VocabularyStore(), executor);

            var coldSw = Stopwatch.StartNew();
            workbench = new WebWorkbenchWindow(coordinator, _ => { })
            {
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStyle = WindowStyle.None,
                Width = 560,
                Height = 600,
                Left = 60,
                Top = 60,
                ForceClose = true,
            };
            workbench.Show();

            await SpinUntilAsync(() => Task.FromResult(workbench.IsUiReady), TimeSpan.FromSeconds(15),
                "cold WebWorkbenchWindow did not reach IsUiReady");
            var coldUiReadyMs = Math.Round(coldSw.Elapsed.TotalMilliseconds, 2);

            var view = FindVisualChild<WebView2>(workbench)
                ?? throw new InvalidOperationException("WebView2 visual is missing inside WebWorkbenchWindow.");
            var core = view.CoreWebView2
                ?? throw new InvalidOperationException("CoreWebView2 is null after IsUiReady.");

            await WaitForEditableWorkbenchInputAsync(core, TimeSpan.FromSeconds(5));
            var coldInputReadyMs = Math.Round(coldSw.Elapsed.TotalMilliseconds, 2);

            var (browserPid, procCount, browserWs, rendererWs) = SampleWebView2Tree(core);
            True(browserPid > 0, "WebView2 BrowserProcessId must be identifiable when WebView2 is active");
            True(procCount >= 2, $"expected at least Browser + Renderer processes in WebView2 tree, found {procCount}");

            // Warm hide -> show cycles (5 iterations).
            var warmInputMs = new List<double>(5);
            for (var i = 0; i < 5; i++)
            {
                workbench.Hide();
                await Task.Delay(120);

                var wakeSw = Stopwatch.StartNew();
                workbench.Show();
                await workbench.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
                await WaitForEditableWorkbenchInputAsync(core, TimeSpan.FromSeconds(5));
                warmInputMs.Add(Math.Round(wakeSw.Elapsed.TotalMilliseconds, 2));
            }

            Equal(0, executor.Calls, "cold/warm wake pacing must trigger zero translation requests");
            var warmMedianMs = warmInputMs.OrderBy(x => x).ElementAt(warmInputMs.Count / 2);
            True(warmMedianMs < coldInputReadyMs,
                $"warm input-ready median ({warmMedianMs:F2} ms) should be faster than cold open ({coldInputReadyMs:F2} ms)");

            workbench.ForceClose = true;
            workbench.Close();
            workbench = null;

            Environment.SetEnvironmentVariable("POPGLOT_DISABLE_WEBVIEW2", "1");
            disabledWindow = new WebWorkbenchWindow(coordinator, _ => { })
            {
                ShowInTaskbar = false,
                ShowActivated = false,
                ForceClose = true,
            };
            var rejected = false;
            disabledWindow.InitializationFailed += (_, _) => rejected = true;
            disabledWindow.Show();
            await SpinUntilAsync(() => Task.FromResult(rejected), TimeSpan.FromSeconds(5),
                "disabled WebView2 must report an initialization failure");
            True(!disabledWindow.IsUiReady && FindVisualChild<WebView2>(disabledWindow) is null,
                "disabled WebView2 must show the error state without a translation view");

            Console.WriteLine(
                $"  [perf-pacing cold/warm] wv2ColdUiReady={coldUiReadyMs}ms wv2ColdInputReady={coldInputReadyMs}ms " +
                $"wv2WarmMedian={warmMedianMs}ms (samples=[{string.Join(",", warmInputMs)}]) " +
                $"wv2Tree(procs={procCount},browserWs={browserWs / (1024 * 1024)}MB,rendererWs={rendererWs / (1024 * 1024)}MB)");
        }
        finally
        {
            if (workbench is not null)
            {
                workbench.ForceClose = true;
                workbench.Close();
            }
            disabledWindow?.Close();
            Environment.SetEnvironmentVariable("POPGLOT_DISABLE_WEBVIEW2", previousDisable);
            Environment.SetEnvironmentVariable("POPGLOT_ENABLE_WEBVIEW2", previousEnable);
            TestIsolation.RestoreFixtureState();
        }
    }

    public static async Task LongStreamingPacingAndTailFidelityAsync()
    {
        WebWorkbenchWindow? workbench = null;
        try
        {
            const int deltaCount = 240;
            const string chunk = "Streaming segment preserves UTF-8 & code tokens `foo_bar`. ";
            var expectedBuilder = new StringBuilder(deltaCount * chunk.Length);
            for (var i = 0; i < deltaCount; i++)
            {
                expectedBuilder.Append(chunk);
            }
            // Inline code is rendered as a code element, without its Markdown delimiters.
            var expectedFullText = expectedBuilder.ToString().Replace("`foo_bar`", "foo_bar");

            var executor = new PacingBenchExecutor
            {
                DeltaCount = deltaCount,
                DeltaChunk = chunk,
                DeltaIntervalMs = 4,
            };
            var coordinator = new TranslationCoordinator(new HistoryStore(), new VocabularyStore(), executor);

            workbench = new WebWorkbenchWindow(coordinator, _ => { })
            {
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStyle = WindowStyle.None,
                Width = 560,
                Height = 600,
                Left = 60,
                Top = 60,
                ForceClose = true,
            };
            workbench.Show();

            await SpinUntilAsync(() => Task.FromResult(workbench.IsUiReady), TimeSpan.FromSeconds(15),
                "WebWorkbenchWindow did not reach IsUiReady for streaming pacing test");

            var view = FindVisualChild<WebView2>(workbench)!;
            var core = view.CoreWebView2!;
            await WaitForEditableWorkbenchInputAsync(core, TimeSpan.FromSeconds(5));

            // Instrument JS bridge message counter before triggering translation.
            await core.ExecuteScriptAsync("""
                window.__benchStreamDeltas = 0;
                window.__benchStreamTerminal = 0;
                window.__benchStreamLastLen = 0;
                window.chrome.webview.addEventListener('message', e => {
                  const d = e.data;
                  if (d && Number.isInteger(d.Lane) && d.Running) {
                    window.__benchStreamDeltas++;
                    window.__benchStreamLastLen = (d.Result?.Text || '').length;
                  } else if (d && d.type === 'translationResult') {
                    window.__benchStreamTerminal++;
                  }
                });
                """);

            var streamSw = Stopwatch.StartNew();
            await core.ExecuteScriptAsync("""
                window.__popglotSetRoutes(1);
                const inp = document.getElementById('wbSrcInput');
                inp.value = 'Long streaming pacing input source paragraph.';
                inp.dispatchEvent(new Event('input', { bubbles: true }));
                document.getElementById('wbRunBtn').click();
                """);

            // Wait for terminal DOM text of exact length.
            await SpinUntilAsync(async () =>
            {
                var raw = await core.ExecuteScriptAsync("""
                    JSON.stringify({
                      terminal: window.__benchStreamTerminal || 0,
                      deltas: window.__benchStreamDeltas || 0,
                      textLen: (document.querySelector('#wbSingleTransText')?.textContent || '').length,
                      editable: !document.getElementById('wbSrcInput')?.disabled && !document.getElementById('wbSrcInput')?.readOnly
                    })
                    """);
                using var outer = JsonDocument.Parse(raw);
                var innerJson = outer.RootElement.GetString();
                if (string.IsNullOrEmpty(innerJson)) return false;
                using var stats = JsonDocument.Parse(innerJson);
                return stats.RootElement.GetProperty("terminal").GetInt32() >= 1 &&
                       stats.RootElement.GetProperty("textLen").GetInt32() == expectedFullText.Length;
            }, TimeSpan.FromSeconds(20), "long streaming did not finish with complete text in DOM");
            var streamElapsedMs = Math.Round(streamSw.Elapsed.TotalMilliseconds, 2);

            var domTextJson = await core.ExecuteScriptAsync("document.querySelector('#wbSingleTransText')?.textContent || ''");
            var domText = JsonSerializer.Deserialize<string>(domTextJson) ?? string.Empty;
            Equal(expectedFullText.Length, domText.Length, "DOM must receive 100% of streamed characters without tail loss");
            True(string.Equals(expectedFullText, domText, StringComparison.Ordinal),
                "DOM streamed content must match expected payload character-for-character");

            var deltaMsgs = int.Parse(await core.ExecuteScriptAsync("window.__benchStreamDeltas || 0"));
            var inputStillEditable = await core.ExecuteScriptAsync(
                "!document.getElementById('wbSrcInput')?.disabled && !document.getElementById('wbSrcInput')?.readOnly") == "true";

            True(deltaMsgs >= 2, $"expected progressive intermediate stream updates (>=2), saw {deltaMsgs}");
            True(deltaMsgs < deltaCount,
                $"streaming pacing must coalesce rapid deltas into fewer bridge posts ({deltaMsgs} < {deltaCount})");
            True(inputStillEditable, "source input must remain editable after long streaming");
            Equal(1, executor.StreamCalls, "single workbench stream run must invoke StreamText once");

            Console.WriteLine(
                $"  [perf-pacing long-streaming] rawDeltas={deltaCount} bridgeStreamPosts={deltaMsgs} " +
                $"chars={domText.Length} elapsedMs={streamElapsedMs} coalesceRatio={Math.Round((double)deltaCount / deltaMsgs, 2)}x");
        }
        finally
        {
            if (workbench is not null)
            {
                workbench.ForceClose = true;
                workbench.Close();
            }
            TestIsolation.RestoreFixtureState();
        }
    }

    public static async Task IsolatedBigDictionaryPacingAsync()
    {
        var previousRoot = StoragePaths.RootOverride;
        var dictRoot = Path.Combine(TestIsolation.Root, $"big-dict-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(dictRoot, "core"));
        WebWorkbenchWindow? workbench = null;

        try
        {
            StoragePaths.RootOverride = dictRoot;
            GlossaryStore.InvalidateCacheForTests();

            // Seed 1,000 glossary terms in isolated root and verify prompt + load pacing.
            var glossarySeed = Enumerable.Range(0, 1000)
                .Select(i => new GlossaryEntry($"term_key_{i:D4}", $"术语译法_{i:D4}", KeepOriginal: false, Enabled: true))
                .ToArray();
            var glossarySaveSw = Stopwatch.StartNew();
            GlossaryStore.Save(glossarySeed);
            var glossarySaveMs = Math.Round(glossarySaveSw.Elapsed.TotalMilliseconds, 2);

            var glossaryLoadSw = Stopwatch.StartNew();
            var loadedGlossary = GlossaryStore.Load();
            var glossaryLoadMs = Math.Round(glossaryLoadSw.Elapsed.TotalMilliseconds, 2);
            Equal(1000, loadedGlossary.Count, "isolated big glossary must load all 1,000 terms");

            var matchSw = Stopwatch.StartNew();
            var instruction = GlossaryStore.BuildPromptInstructionForSource(
                "Benchmark paragraph containing term_key_0042 and term_key_0999 inside source text.",
                loadedGlossary);
            var glossaryMatchMs = Math.Round(matchSw.Elapsed.TotalMilliseconds, 2);
            True(instruction is not null && instruction.Contains("术语译法_0042", StringComparison.Ordinal) &&
                 instruction.Contains("术语译法_0999", StringComparison.Ordinal),
                "glossary matcher must hit matching terms across 1,000 entries");

            var executor = new PacingBenchExecutor();
            var vocabPath = Path.Combine(dictRoot, "vocabulary.json");
            var historyStore = new HistoryStore(Path.Combine(dictRoot, "history.json"));

            // Seed 10,000 vocab items on disk BEFORE opening WebWorkbenchWindow so
            // real server-paged library:load + filter can be measured alongside full-payload virtualized DOM pacing.
            var fullVocabItems = Enumerable.Range(0, 10000)
                .Select(i => new VocabularyWord(
                    Guid.NewGuid(),
                    DateTimeOffset.UtcNow.AddSeconds(-i),
                    $"term-{i:D5}",
                    $"释义示例 {i}",
                    "/tɜːrm/",
                    $"说明文本 {i}",
                    "en",
                    "zh-CN",
                    ["bench"]))
                .ToList();
            File.WriteAllText(vocabPath, JsonSerializer.Serialize(fullVocabItems), new UTF8Encoding(false));
            var vocabStore = new VocabularyStore(vocabPath);
            var coordinator = new TranslationCoordinator(historyStore, vocabStore, executor);

            workbench = new WebWorkbenchWindow(coordinator, _ => { })
            {
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStyle = WindowStyle.None,
                Width = 560,
                Height = 600,
                Left = 60,
                Top = 60,
                ForceClose = true,
            };
            workbench.ShowSurface("library");
            workbench.Show();

            await SpinUntilAsync(() => Task.FromResult(workbench.IsUiReady), TimeSpan.FromSeconds(15),
                "WebWorkbenchWindow did not reach IsUiReady for big-dictionary pacing test");
            var core = FindVisualChild<WebView2>(workbench)!.CoreWebView2!;
            await core.ExecuteScriptAsync("document.querySelector('[data-lib=\"vocab\"]')?.click()");
            await SpinUntilAsync(async () =>
                await core.ExecuteScriptAsync("document.querySelector('[data-lib=\"vocab\"]')?.classList.contains('active') && document.getElementById('cntVocab')?.textContent?.trim() === '10000'") == "true",
                TimeSpan.FromSeconds(10), "library vocab tab did not load 10,000-entry count from real host");

            // Measure real server-paged load + pagination + filter on 10,000-entry VocabularyStore via #libFilterInput.
            await SpinUntilAsync(async () =>
                await core.ExecuteScriptAsync("document.querySelectorAll('[data-vocab-send]').length > 0 && !!document.getElementById('libLoadMoreBtn')") == "true",
                TimeSpan.FromSeconds(10), "server-paged 10k vocab tab did not render initial page and load-more button");
            var realPagedInitialRows = await core.ExecuteScriptAsync("document.querySelectorAll('[data-vocab-send]').length");

            await core.ExecuteScriptAsync("""
                (() => {
                  const fReal = document.getElementById('libFilterInput');
                  fReal.value = 'term-09999';
                  window.__benchRealFilterMs = null;
                  window.__benchRealFilterStart = performance.now();
                  new MutationObserver((_, observer) => {
                    const wrap = document.getElementById('libTableWrap');
                    if (wrap && wrap.textContent.includes('term-09999')) {
                      observer.disconnect();
                      wrap.getBoundingClientRect();
                      window.__benchRealFilterMs = Math.round(performance.now() - window.__benchRealFilterStart);
                    }
                  }).observe(document.getElementById('libTableWrap'), { childList: true, subtree: true });
                  fReal.dispatchEvent(new Event('input', { bubbles: true }));
                })()
                """);
            await SpinUntilAsync(async () =>
                await core.ExecuteScriptAsync("Number.isFinite(window.__benchRealFilterMs)") == "true",
                TimeSpan.FromSeconds(10), "real server-paged 10k filter did not converge on term-09999");
            var realPagedFilterMs = await core.ExecuteScriptAsync("window.__benchRealFilterMs");
            await core.ExecuteScriptAsync("""
                (() => {
                  const fClear = document.getElementById('libFilterInput');
                  fClear.value = '';
                  fClear.dispatchEvent(new Event('input', { bubbles: true }));
                })()
                """);
            await SpinUntilAsync(async () =>
                await core.ExecuteScriptAsync("document.querySelectorAll('[data-vocab-send]').length > 0 && document.getElementById('libTableWrap')?.textContent?.includes('term-00000')") == "true",
                TimeSpan.FromSeconds(10), "clearing server-paged filter did not restore vocab page");

            foreach (var size in new[] { 1000, 10000 })
            {
                var vocabItems = fullVocabItems.Take(size).ToList();
                File.WriteAllText(vocabPath, JsonSerializer.Serialize(vocabItems), new UTF8Encoding(false));

                var isolatedVocab = new VocabularyStore(vocabPath);
                var adapter = new LibraryAndEnginesAdapter(coordinator, historyStore, isolatedVocab);

                var dtoSw = Stopwatch.StartNew();
                var payload = adapter.GetLibraryState("bench-dict-load");
                var dtoMs = Math.Round(dtoSw.Elapsed.TotalMilliseconds, 2);
                Equal(size, payload.Counts.Vocab, $"LibraryAndEnginesAdapter must report exact {size} vocab count");

                var pagedDtoSw = Stopwatch.StartNew();
                var pagedPayload = adapter.GetLibraryState("bench-dict-paged", options: new LibraryQueryOptions(Tab: "vocab", Limit: 120, Offset: 0));
                var pagedDtoMs = Math.Round(pagedDtoSw.Elapsed.TotalMilliseconds, 2);
                Equal(120, pagedPayload.Vocab.Count, "paged vocab query must cap payload at 120 rows");
                True(pagedPayload.HasMore, "paged vocab query must report hasMore=true for big dictionary");

                // Compact vocab-only bridge payload keeps 10,000-row virtual-list DOM benchmark
                // under WebView2's single-frame PostWebMessageAsJson size limit (~1.9 MB vs ~4+ MB).
                var compactVocab = payload.Vocab
                    .Select(v => new { id = v.Id, word = v.Word, phonetic = v.Phonetic, translation = v.Translation, explanation = v.Explanation })
                    .ToArray();
                var jsonPayload = JsonSerializer.Serialize(new
                {
                    type = "library:state",
                    ok = true,
                    requestId = "bench-dict-virtual",
                    includedTab = "vocab",
                    hasMore = false,
                    counts = new { history = payload.Counts.History, vocab = size, glossary = payload.Counts.Glossary },
                    vocab = compactVocab,
                });

                await core.ExecuteScriptAsync($$"""
                    (() => {
                      window.__benchDictSize = {{size}};
                      window.__benchDictMs = null;
                      window.__benchDictStart = performance.now();
                      new MutationObserver((_, observer) => {
                        const cnt = document.getElementById('cntVocab')?.textContent?.trim();
                        const rendered = document.querySelectorAll('[data-vocab-send]').length;
                        const spacer = document.querySelector('#libVList .le-vspacer');
                        if (cnt === String(window.__benchDictSize) && rendered >= 1 && spacer) {
                          observer.disconnect();
                          document.getElementById('libTableWrap').getBoundingClientRect();
                          window.__benchDictMs = Math.round(performance.now() - window.__benchDictStart);
                          window.__benchRenderedCount = rendered;
                        }
                      }).observe(document.getElementById('libTableWrap'), { childList: true, subtree: true });
                    })()
                    """);

                core.PostWebMessageAsJson(jsonPayload);
                try
                {
                    await SpinUntilAsync(async () =>
                        await core.ExecuteScriptAsync("Number.isFinite(window.__benchDictMs)") == "true",
                        TimeSpan.FromSeconds(15), $"vocab {size} virtualized DOM render did not settle");
                }
                catch (TimeoutException ex)
                {
                    var diag = await core.ExecuteScriptAsync(
                        "JSON.stringify({ cnt: document.getElementById('cntVocab')?.textContent, rows: document.querySelectorAll('[data-vocab-send]').length, spacer: !!document.querySelector('#libVList .le-vspacer'), tab: document.querySelector('.seg-btn[data-lib].active')?.dataset.lib })");
                    throw new TimeoutException($"{ex.Message} (payloadBytes={jsonPayload.Length}, diag={diag})", ex);
                }

                var domMs = await core.ExecuteScriptAsync("window.__benchDictMs");
                var renderedCount = int.Parse(await core.ExecuteScriptAsync("window.__benchRenderedCount"));
                True(renderedCount < size && renderedCount <= 80,
                    $"virtualized vocab {size} DOM should stay bounded (rendered {renderedCount} nodes)");

                var targetWord = $"term-{size - 1:D5}";
                await core.ExecuteScriptAsync($$"""
                    (() => {
                      const f = document.getElementById('libFilterInput');
                      f.value = '{{targetWord}}';
                      window.__benchFilterMs = null;
                      window.__benchFilterStart = performance.now();
                      new MutationObserver((_, observer) => {
                        const wrap = document.getElementById('libTableWrap');
                        if (wrap && wrap.textContent.includes('{{targetWord}}')) {
                          observer.disconnect();
                          wrap.getBoundingClientRect();
                          window.__benchFilterMs = Math.round(performance.now() - window.__benchFilterStart);
                        }
                      }).observe(document.getElementById('libTableWrap'), { childList: true, subtree: true });
                      f.dispatchEvent(new Event('input', { bubbles: true }));
                    })()
                    """);

                await SpinUntilAsync(async () =>
                    await core.ExecuteScriptAsync("Number.isFinite(window.__benchFilterMs)") == "true",
                    TimeSpan.FromSeconds(10), $"vocab {size} filter did not converge on {targetWord}");
                var filterMs = await core.ExecuteScriptAsync("window.__benchFilterMs");

                // Clear filter cleanly before next size.
                await core.ExecuteScriptAsync("""
                    (() => {
                      const f = document.getElementById('libFilterInput');
                      f.value = '';
                      f.dispatchEvent(new Event('input', { bubbles: true }));
                    })()
                    """);

                Console.WriteLine(
                    $"  [perf-pacing big-dict size={size}] fullDtoMs={dtoMs} pagedDto120Ms={pagedDtoMs} " +
                    $"payloadBytes={jsonPayload.Length} bridgeVirtualDomLayoutMs={domMs} " +
                    $"renderedDomRows={renderedCount} filterWith80msDebounceMs={filterMs}");
            }

            Console.WriteLine(
                $"  [perf-pacing big-dict-real-paged size=10000] initialDomRows={realPagedInitialRows} " +
                $"serverPagedFilterMs={realPagedFilterMs} glossary1k(saveMs={glossarySaveMs},loadMs={glossaryLoadMs},promptMatchMs={glossaryMatchMs})");
        }
        finally
        {
            if (workbench is not null)
            {
                workbench.ForceClose = true;
                workbench.Close();
            }
            StoragePaths.RootOverride = previousRoot;
            GlossaryStore.InvalidateCacheForTests();
            TestIsolation.RestoreFixtureState();
            try { Directory.Delete(dictRoot, recursive: true); } catch { }
        }
    }

    private static async Task WaitForEditableWorkbenchInputAsync(CoreWebView2 core, TimeSpan budget)
    {
        const string script = """
            (() => {
              const bridge = Boolean(window.chrome && window.chrome.webview);
              const pane = document.getElementById('pane-workbench');
              const input = document.getElementById('wbSrcInput');
              if (!bridge || !pane || !pane.classList.contains('active') || !input) return false;
              const cs = getComputedStyle(input);
              const r = input.getBoundingClientRect();
              return input.tagName === 'TEXTAREA' && !input.disabled && !input.readOnly &&
                cs.display !== 'none' && cs.visibility !== 'hidden' && r.width > 0 && r.height > 0;
            })()
            """;
        await SpinUntilAsync(async () => await core.ExecuteScriptAsync(script) == "true",
            budget, "WebWorkbenchWindow #wbSrcInput did not become editable with bridge active");
    }

    private static (uint BrowserPid, int ProcessCount, long BrowserWs, long RendererWs) SampleWebView2Tree(CoreWebView2 core)
    {
        var browserPid = core.BrowserProcessId;
        var infos = core.Environment.GetProcessInfos();
        long browserWs = 0;
        long rendererWs = 0;
        foreach (var info in infos)
        {
            try
            {
                using var p = Process.GetProcessById(info.ProcessId);
                p.Refresh();
                if (info.Kind == CoreWebView2ProcessKind.Browser) browserWs += p.WorkingSet64;
                else if (info.Kind == CoreWebView2ProcessKind.Renderer) rendererWs += p.WorkingSet64;
            }
            catch
            {
            }
        }
        return (browserPid, infos.Count, browserWs, rendererWs);
    }

    private static T? FindVisualChild<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T match) return match;
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            if (FindVisualChild<T>(VisualTreeHelper.GetChild(root, i)) is { } found) return found;
        }
        return null;
    }

    private static async Task SpinUntilAsync(Func<Task<bool>> predicate, TimeSpan timeout, string failureMessage)
    {
        var deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
        while (Environment.TickCount64 <= deadline)
        {
            if (await predicate()) return;
            await Task.Delay(15);
        }
        throw new TimeoutException(failureMessage);
    }

    private sealed class PacingBenchExecutor : ITranslationExecutor
    {
        public int Calls;
        public int StreamCalls;
        public int DeltaCount = 1;
        public string DeltaChunk = "演示译文。";
        public int DeltaIntervalMs = 5;

        public ProviderSettings GetSettings() => CoreBridge.GetSettings() with
        {
            NetworkEnabled = true,
            SafeDevMode = false,
            ProtectCodeTokens = false,
        };

        public (ProviderRoute? Text, ProviderRoute? Vision) ResolveRoutes() =>
            ProfileManager.ResolveRoutes();

        public ResolvedRoute ResolveScreenshotRoute(ProviderSettings settings, bool ocrAvailable) =>
            throw new NotSupportedException();

        public string? LoadApiKey(string target) => null;
        public bool IsOcrSupported => false;

        public Task<string> RecognizeOcrTextAsync(byte[] imageBytes, string sourceLang, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public TranslationStreamSession StreamText(
            string? apiKey,
            string source,
            string sourceLang,
            string targetLang,
            string sessionId,
            long epoch,
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Calls);
            Interlocked.Increment(ref StreamCalls);
            var buffer = new TranslationStreamBuffer(sessionId, sessionId, epoch);
            var completion = Task.Run(async () =>
            {
                var full = new StringBuilder(DeltaCount * DeltaChunk.Length);
                for (var i = 0; i < DeltaCount; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    buffer.TryAppend(DeltaChunk);
                    full.Append(DeltaChunk);
                    if (DeltaIntervalMs > 0)
                    {
                        await Task.Delay(DeltaIntervalMs, cancellationToken);
                    }
                }
                buffer.Complete();
                var text = full.ToString();
                return new TranslationResponse(
                    new TranslationResult(text, string.Empty, string.Empty, [], []),
                    new ProviderDiagnostics("bench-stream", ProviderType.OpenAiCompatible, "http://127.0.0.1:9/v1", 1, 200, 10));
            }, cancellationToken);
            return new TranslationStreamSession(buffer, completion);
        }

        public TranslationStreamSession StreamTextDraft(
            ProviderSettings draftSettings,
            string apiKey,
            string source,
            string sourceLang,
            string targetLang,
            string sessionId,
            long epoch,
            CancellationToken cancellationToken) =>
            StreamText(apiKey, source, sourceLang, targetLang, sessionId, epoch, cancellationToken);

        public TranslationStreamSession StreamVisionDraft(
            ProviderSettings draftSettings,
            string textApiKey,
            string visionApiKey,
            byte[] image,
            string sourceLang,
            string targetLang,
            string sessionId,
            long epoch,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<TranslationResponse> TranslateFreeAsync(
            string source,
            string sourceLang,
            string targetLang,
            FreeEngineAuthorization authorization,
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult(new TranslationResponse(
                new TranslationResult("演示公共译文。", string.Empty, string.Empty, [], []),
                new ProviderDiagnostics("bench-free", ProviderType.OpenAiCompatible, "https://example.invalid", 1, 200, 5)));
        }
    }
}
