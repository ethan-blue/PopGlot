using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text;
using PopGlot.Windows;
using PopGlot.Windows.Services;

namespace PopGlot.Windows.PureTests;

/// <summary>
/// Wave 1B: zero-IO settings/credentials, UIA fast-path selection, persistent
/// STA clipboard worker, dedicated hook thread, event-driven streaming,
/// direct-bitmap OCR and storage hardening.
///
/// Host rules respected: no Credential Manager (a read-through seam stands in
/// for CredReadW), no clipboard API (the STA worker runs pure actions), no
/// system-wide hook (the hook host is driven through its disable/ack protocol
/// only), no UIA provider (a read override stands in).
/// </summary>
internal static partial class Program
{
    // =============================================================== ShellSettings.Current

    /// <summary>
    /// Current must serve the cached snapshot with zero filesystem work, stay
    /// coherent with Save/InvalidateCache, follow a moved default path, and be
    /// invalidated by the FileSystemWatcher on external rewrite/delete — while
    /// Load keeps its byte-identity contract and never poisons the hot snapshot
    /// on a transient failure.
    /// </summary>
    private static async Task ShellSettingsCurrentIsZeroIoAndWatcherInvalidated()
    {
        var testRoot = root();
        var previousRoot = StoragePaths.RootOverride;
        var dir = Path.Combine(testRoot, $"w1b-shell-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            StoragePaths.RootOverride = dir;
            ShellSettingsStore.InvalidateCache();
            var path = StoragePaths.ShellSettings;

            // 1. Cold read of a missing file: Default, then clean under a live watcher.
            True(!ShellSettingsStore.IsHotPathCacheClean, "an invalidated cache must start dirty");
            var cold = ShellSettingsStore.Current;
            Equal(ShellSettings.Default, cold, "a missing settings file must yield Default");
            True(ShellSettingsStore.IsHotPathCacheClean, "a completed read under a live watcher must go clean");
            True(ReferenceEquals(cold, ShellSettingsStore.Current), "a clean Current must serve the same snapshot instance");

            // 2. Save refreshes the snapshot synchronously (Update returns the
            //    normalized instance the store cached).
            var saved = ShellSettingsStore.Update(_ => ShellSettings.Default with
            {
                Theme = ThemePreference.Dark,
                CopyTranslationAutomatically = true,
            });
            True(ReferenceEquals(saved, ShellSettingsStore.Current), "Current must serve the Save snapshot synchronously");

            // 3. ZERO-IO proof: an exclusively locked file makes every real read
            //    fail (Load falls back to Default). Current must keep answering
            //    from memory — and survive a Load that did hit the lock.
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                for (var i = 0; i < 1_000; i++)
                {
                    True(ReferenceEquals(saved, ShellSettingsStore.Current), $"Current touched the disk on iteration {i}");
                }
                Equal(ShellSettings.Default, ShellSettingsStore.Load(), "sanity: Load reads the file and falls back while it is locked");
                True(ReferenceEquals(saved, ShellSettingsStore.Current), "a transient Load failure must not evict the hot snapshot");
            }

            // 4. PopGlot's own write echoes through the watcher; that echo must
            //    not re-dirty the hot path.
            var invalidationsBeforeEcho = ShellSettingsStore.HotPathInvalidationCount;
            await Task.Delay(300);
            True(ShellSettingsStore.IsHotPathCacheClean, "the watcher echo of our own Save must not re-dirty the hot path");
            Equal(invalidationsBeforeEcho, ShellSettingsStore.HotPathInvalidationCount, "our own write is not an invalidation");

            // 5. External rewrite → watcher marks dirty → Current re-reads
            //    (Load still enforces byte identity underneath).
            var json = File.ReadAllText(path);
            const string darkTheme = "\"Theme\": \"Dark\"";
            const string lightTheme = "\"Theme\": \"Light\"";
            True(json.Contains(darkTheme, StringComparison.Ordinal), "fixture: the saved file must carry the Dark theme");
            File.WriteAllText(path, json.Replace(darkTheme, lightTheme, StringComparison.Ordinal));
            var beforeExternal = ShellSettingsStore.HotPathInvalidationCount;
            True(SpinWait.SpinUntil(() => ShellSettingsStore.HotPathInvalidationCount > beforeExternal, TimeSpan.FromSeconds(3)),
                "the watcher must mark the hot path dirty after an external rewrite");
            Equal(ThemePreference.Light, ShellSettingsStore.Current.Theme, "Current must re-read once the watcher fired");
            True(ShellSettingsStore.IsHotPathCacheClean, "and go clean again after the re-read");

            // 6. External delete → Default.
            File.Delete(path);
            var beforeDelete = ShellSettingsStore.HotPathInvalidationCount;
            True(SpinWait.SpinUntil(() => ShellSettingsStore.HotPathInvalidationCount > beforeDelete, TimeSpan.FromSeconds(3)),
                "the watcher must mark the hot path dirty after an external delete");
            Equal(ShellSettings.Default, ShellSettingsStore.Current, "a deleted settings file must yield Default");

            // 7. A moved default path (root override swap) is caught by path
            //    identity, never by the watcher, and never serves the old dir.
            ShellSettingsStore.Save(ShellSettings.Default with { Theme = ThemePreference.Dark });
            var other = Path.Combine(testRoot, $"w1b-shell-other-{Guid.NewGuid():N}");
            Directory.CreateDirectory(other);
            try
            {
                StoragePaths.RootOverride = other;
                Equal(ShellSettings.Default, ShellSettingsStore.Current, "a moved default path must never serve the previous directory's snapshot");
                StoragePaths.RootOverride = dir;
                Equal(ThemePreference.Dark, ShellSettingsStore.Current.Theme, "moving back must re-read the original directory");
            }
            finally
            {
                StoragePaths.RootOverride = dir;
                try { Directory.Delete(other, recursive: true); } catch { }
            }

            // 8. InvalidateCache forces the next Current to re-read.
            ShellSettingsStore.InvalidateCache();
            True(!ShellSettingsStore.IsHotPathCacheClean, "InvalidateCache must dirty the hot path");
            Equal(ThemePreference.Dark, ShellSettingsStore.Current.Theme, "Current after InvalidateCache must re-read the file");
            True(ShellSettingsStore.IsHotPathCacheClean, "and be clean again");

            // 9. ProxyConfig.FromCurrentSettings rides the same zero-IO path and
            //    reflects the persisted proxy mode.
            ShellSettingsStore.Save(ShellSettings.Default with
            {
                NetworkProxyMode = NetworkProxyMode.Custom,
                CustomProxyUrl = "http://127.0.0.1:7897",
            });
            var proxy = ProxyConfig.FromCurrentSettings();
            Equal(NetworkProxyMode.Custom, proxy.Mode, "FromCurrentSettings must read the live snapshot");
            Equal("http://127.0.0.1:7897", proxy.CustomProxyUrl, "FromCurrentSettings must normalise the proxy url");
        }
        finally
        {
            StoragePaths.RootOverride = previousRoot;
            ShellSettingsStore.InvalidateCache();
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    // =============================================================== CredentialStore cache

    /// <summary>
    /// With OverrideVault installed the cache is bypassed (the vault's truth
    /// always wins). Without it, a read-through seam proves repeated reads are
    /// served from the process-local cache, absences are tombstoned, a
    /// HasApiKey-first read is decoded once, and ClearCacheForTests forces a
    /// fresh read.
    /// </summary>
    private static void CredentialStoreReadCacheBypassAndConsistency()
    {
        var previousVault = CredentialStore.OverrideVault;
        var previousOverride = CredentialStore.ReadThroughOverrideForTest;
        try
        {
            // A. Vault installed (the pure host's normal state): bypassed.
            var vault = new PureCredentialVault();
            CredentialStore.OverrideVault = vault;
            CredentialStore.ClearCacheForTests();
            vault.SaveCredential("vault-key-1", "w1b/vault");
            Equal("vault-key-1", CredentialStore.LoadApiKey("w1b/vault"), "the vault answers the first read");
            vault.SaveCredential("vault-key-2", "w1b/vault"); // mutated behind the store's back
            Equal("vault-key-2", CredentialStore.LoadApiKey("w1b/vault"), "OverrideVault must bypass the cache: the vault's truth wins");
            True(CredentialStore.HasApiKey("w1b/vault"), "HasApiKey must consult the vault");
            True(!CredentialStore.HasApiKey("w1b/absent"), "an absent vault entry is absent");
            Equal(0L, CredentialStore.CacheHitCount, "no cache hits may be counted while the vault is installed");

            // B. Vaultless read-through: the cache serves repeats. The read
            //    override is installed BEFORE the vault is cleared so no code
            //    path can ever reach the real Credential Manager.
            var reads = 0;
            CredentialStore.ReadThroughOverrideForTest = target =>
            {
                Interlocked.Increment(ref reads);
                return target switch
                {
                    "w1b/present" => "secret-value",
                    "w1b/other" => "other-value",
                    _ => null,
                };
            };
            CredentialStore.ClearCacheForTests();
            CredentialStore.OverrideVault = null;
            try
            {
                Equal("secret-value", CredentialStore.LoadApiKey("w1b/present"));
                Equal(1, reads, "the first LoadApiKey must read the store once");
                Equal("secret-value", CredentialStore.LoadApiKey("w1b/present"));
                Equal("secret-value", CredentialStore.LoadApiKey("w1b/present"));
                True(CredentialStore.HasApiKey("w1b/present"), "HasApiKey must see the cached key");
                Equal(1, reads, "repeated LoadApiKey/HasApiKey must be served from the cache");
                True(CredentialStore.CacheHitCount >= 3, "cache hits must be counted");

                True(CredentialStore.LoadApiKey("w1b/absent") is null, "an absent credential loads as null");
                True(!CredentialStore.HasApiKey("w1b/absent"), "an absent credential has no key");
                Equal(2, reads, "an absent answer must be tombstoned, not re-read");

                True(CredentialStore.HasApiKey("w1b/other"), "present, blob not yet decoded");
                Equal(3, reads, "HasApiKey-first costs exactly one read");
                Equal("other-value", CredentialStore.LoadApiKey("w1b/other"), "the first LoadApiKey decodes the blob");
                Equal(4, reads, "decoding costs exactly one more read");
                True(CredentialStore.HasApiKey("w1b/other"), "HasApiKey is free once decoded");
                Equal("other-value", CredentialStore.LoadApiKey("w1b/other"), "LoadApiKey is free once decoded");
                Equal(4, reads, "after decoding both calls are free");

                CredentialStore.ClearCacheForTests();
                Equal("secret-value", CredentialStore.LoadApiKey("w1b/present"));
                Equal(5, reads, "ClearCacheForTests must force a fresh read");
            }
            finally
            {
                // Restore the vault FIRST, then drop the seam.
                CredentialStore.OverrideVault = vault;
                CredentialStore.ReadThroughOverrideForTest = null;
            }
        }
        finally
        {
            CredentialStore.OverrideVault = previousVault;
            CredentialStore.ReadThroughOverrideForTest = previousOverride;
            CredentialStore.ClearCacheForTests();
        }
    }

    // =============================================================== TranslationStreamBuffer

    private static async Task TranslationStreamBufferWaitForDataOrEndWakesImmediately()
    {
        using var buffer = new TranslationStreamBuffer("s1", "r1", epoch: 3);

        // Pending data completes synchronously.
        True(buffer.TryAppend("a"), "append must succeed");
        var immediate = buffer.WaitForDataOrEndAsync(CancellationToken.None);
        True(immediate.IsCompletedSuccessfully && immediate.Result, "pending data must complete the wait synchronously");
        True(buffer.TryDrain(out var drained), "drain must return the appended text");
        Equal("a", drained, "drain must return the appended text");

        // Empty + active parks; an append wakes it immediately (no 40 ms tick).
        var wait = buffer.WaitForDataOrEndAsync(CancellationToken.None);
        True(!wait.IsCompleted, "an empty active buffer must park the waiter");
        long appendTimestamp = 0;
        _ = Task.Run(() =>
        {
            Thread.Sleep(15);
            appendTimestamp = Stopwatch.GetTimestamp();
            buffer.TryAppendUtf8("b"u8);
        });
        var woke = await wait;
        True(woke, "the buffer must report the wake-up as its own");
        var wakeLatencyMs = Stopwatch.GetElapsedTime(appendTimestamp).TotalMilliseconds;
        True(wakeLatencyMs < 30, $"an append must wake the pump immediately, not on a poll tick (latency {wakeLatencyMs:F1} ms)");

        // Every terminal transition wakes a parked waiter.
        var terminations = new (string Name, Action<TranslationStreamBuffer> Act)[]
        {
            ("Complete", static b => b.Complete()),
            ("Abort", static b => b.Abort("stopped")),
            ("Dispose", static b => b.Dispose()),
            ("Reset", static b => b.Reset()),
            ("HardLimitAbort", static b => b.TryAppend("exceeds the 2-char cap")),
        };
        foreach (var (name, act) in terminations)
        {
            using var term = new TranslationStreamBuffer("s-" + name, maxChars: 2);
            var parked = term.WaitForDataOrEndAsync(CancellationToken.None);
            True(!parked.IsCompleted, $"{name}: setup — the waiter must park first");
            act(term);
            True(parked.IsCompletedSuccessfully && parked.Result, $"{name} must wake a parked waiter");
            if (term.State != TranslationStreamState.Active)
            {
                var again = term.WaitForDataOrEndAsync(CancellationToken.None);
                True(again.IsCompletedSuccessfully && again.Result, $"{name}: a terminal buffer must answer at once");
            }
        }
        using (var limited = new TranslationStreamBuffer("s-limit", maxChars: 2))
        {
            True(!limited.TryAppend("abc"), "exceeding the hard limit must refuse the append");
            Equal(TranslationStreamState.Aborted, limited.State, "exceeding the hard limit must abort");
        }

        // Cancellation unparks with false; a pre-cancelled token answers false at once.
        using (var cts = new CancellationTokenSource())
        {
            using var cancellable = new TranslationStreamBuffer("s-cancel");
            var parked = cancellable.WaitForDataOrEndAsync(cts.Token);
            True(!parked.IsCompleted, "a cancellable waiter must park while the buffer is empty");
            cts.Cancel();
            Equal(false, await parked, "cancellation must report false, not a buffer wake-up");
        }
        using (var pre = new CancellationTokenSource())
        {
            pre.Cancel();
            using var cancelledBuffer = new TranslationStreamBuffer("s-pre");
            Equal(false, await cancelledBuffer.WaitForDataOrEndAsync(pre.Token), "a pre-cancelled token must answer false at once");
        }

        // Coalescing: every waiter observes the same append.
        using var coalesced = new TranslationStreamBuffer("s-coal");
        var w1 = coalesced.WaitForDataOrEndAsync(CancellationToken.None);
        var w2 = coalesced.WaitForDataOrEndAsync(CancellationToken.None);
        True(!w1.IsCompleted && !w2.IsCompleted, "both waiters must park");
        True(coalesced.TryAppend("z"), "the append that wakes both waiters must succeed");
        Equal(true, await w1, "waiter 1 must wake");
        Equal(true, await w2, "waiter 2 must wake");
        Equal("z", coalesced.DrainText(), "the text is still there to drain once");
    }

    // =============================================================== LowLevelHookHost

    /// <summary>
    /// Drives the host's thread + request/acknowledge protocol without ever
    /// installing a system-wide hook (pure-host rule): enable(false) still
    /// starts the dedicated thread, is applied ON that thread, is acknowledged,
    /// and Dispose posts WM_QUIT so the thread exits. The real
    /// SetWindowsHookEx path is exercised when Wave 2 wires the host into App.
    /// </summary>
    private static void LowLevelHookHostLifecycleOnDedicatedThread()
    {
        True(!LowLevelHookHost.IsMouseButtonMessage(0x0200), "WM_MOUSEMOVE is not a button message");
        True(LowLevelHookHost.IsMouseButtonMessage(0x0201) && LowLevelHookHost.IsMouseButtonMessage(0x0202), "left down/up are button messages");
        True(LowLevelHookHost.IsMouseButtonMessage(0x020B), "X-button down is a button message");
        True(LowLevelHookHost.IsDismissMouseMessage(0x0204) && LowLevelHookHost.IsDismissMouseMessage(0x0207), "right/middle down dismiss floating trigger");
        True(LowLevelHookHost.IsDismissMouseMessage(0x020A) && LowLevelHookHost.IsDismissMouseMessage(0x020E), "wheel messages dismiss floating trigger");
        True(!LowLevelHookHost.IsDismissMouseMessage(0x0201) && !LowLevelHookHost.IsDismissMouseMessage(0x0200), "left down and mousemove are not dismiss messages");

        var host = new LowLevelHookHost();
        try
        {
            Equal(0u, host.HookThreadId, "the hook thread must not start before it is needed");
            True(!host.IsThreadAlive, "no thread before first use");
            True(!host.IsMouseHookInstalled && !host.IsKeyboardHookInstalled, "nothing installed");

            // First request lazily starts the thread and is applied there.
            True(host.SetMouseHookEnabled(false), "disabling an uninstalled hook succeeds");
            True(host.IsThreadAlive, "the dedicated thread must be running");
            True(host.HookThreadId != 0, "the thread must have published its Win32 id");
            True(host.HookThreadId != Wave1BNativeProbe.GetCurrentThreadId(),
                "hooks must never run on the caller's (UI) thread");
            True(!host.IsMouseHookInstalled, "enable(false) must not install anything");
            True(!host.IsKeyboardHookInstalled, "the keyboard hook is on-demand only");

            // Further toggles are acknowledged by the SAME thread (no respawn).
            var firstThreadId = host.HookThreadId;
            True(host.SetKeyboardDismissHookEnabled(false), "disabling the keyboard hook succeeds");
            host.SetTriggerArmed(true);
            host.SetTriggerArmed(false);
            Equal(firstThreadId, host.HookThreadId, "the dedicated thread must be reused, not respawned");

            // Callbacks are plain fields; nothing fires while no hook is installed.
            var fired = new int[1];
            host.OnMouseButton = (_, _, _) => Interlocked.Increment(ref fired[0]);
            host.OnDismissInput = () => Interlocked.Increment(ref fired[0]);
            Thread.Sleep(30);
            Equal(0, fired[0], "no hook installed means no callbacks");
            Equal(0L, host.DeliveredMouseCallbacks, "no deliveries without a hook");
        }
        finally
        {
            host.Dispose();
        }

        True(!host.IsThreadAlive || SpinWait.SpinUntil(() => !host.IsThreadAlive, TimeSpan.FromSeconds(3)),
            "Dispose must post WM_QUIT so the hook thread exits promptly");
        True(!host.IsMouseHookInstalled && !host.IsKeyboardHookInstalled, "Dispose must leave nothing installed");
        Throws<ObjectDisposedException>(() => host.SetMouseHookEnabled(false));
        Throws<ObjectDisposedException>(() => host.SetKeyboardDismissHookEnabled(true));
        host.Dispose(); // idempotent
    }

    /// <summary>Minimal Win32 probe for the hook-thread identity assertion (no desktop input APIs).</summary>
    private static partial class Wave1BNativeProbe
    {
        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        internal static extern uint GetCurrentThreadId();
    }

    // =============================================================== STA clipboard worker

    /// <summary>
    /// The clipboard OLE worker is ONE persistent STA thread: a burst of
    /// operations runs on the same thread, with no thread-per-call. (Pure
    /// actions only — the pure host never touches the clipboard itself.)
    /// </summary>
    private static async Task ClipboardStaWorkerIsSinglePersistentThread()
    {
        var startsBefore = WindowsSelectionClipboardAdapter.WorkerStartCount;
        var threadIds = new List<int>(25);
        for (var i = 0; i < 25; i++)
        {
            var apartment = await WindowsSelectionClipboardAdapter.RunInStaAsync(
                () =>
                {
                    threadIds.Add(Environment.CurrentManagedThreadId);
                    return Thread.CurrentThread.GetApartmentState();
                },
                TimeSpan.FromSeconds(2));
            Equal(ApartmentState.STA, apartment, "clipboard work must run on an STA thread");
        }
        Equal(25, threadIds.Count, "every operation must have run exactly once");
        True(threadIds.All(id => id == threadIds[0]), "all operations must run on the single persistent STA worker");
        Equal(startsBefore + 1, WindowsSelectionClipboardAdapter.WorkerStartCount,
            "25 operations must start exactly one worker, not one thread per call");
        True(WindowsSelectionClipboardAdapter.IsWorkerAlive, "the worker stays alive for the next hotkey");
    }

    // =============================================================== UIA fast path

    /// <summary>
    /// The UI Automation reader returns trimmed text from a fast provider,
    /// yields null for empty/unsupported answers (falling through to the
    /// clipboard path), raises the clipboard path's exact errors for NUL and
    /// oversize, and never lets a frozen provider hang the hotkey: the deadline
    /// returns null, the single-slot gate stays held, concurrent reads skip
    /// UIA, and the gate opens once the provider finally answers.
    /// </summary>
    private static async Task UiAutomationSelectionReaderDeadlineAndGate()
    {
        var previous = UiAutomationSelectionReader.ReadOverrideForTest;
        try
        {
            UiAutomationSelectionReader.ReadOverrideForTest = () => "  hello from UIA  \n";
            Equal("hello from UIA", await UiAutomationSelectionReader.TryReadAsync(CancellationToken.None), "fast provider text must be returned trimmed");
            True(!UiAutomationSelectionReader.IsBusy, "the gate must be free after a completed read");

            UiAutomationSelectionReader.ReadOverrideForTest = static () => "   ";
            True(await UiAutomationSelectionReader.TryReadAsync(CancellationToken.None) is null, "whitespace-only is not a selection");
            UiAutomationSelectionReader.ReadOverrideForTest = static () => null;
            True(await UiAutomationSelectionReader.TryReadAsync(CancellationToken.None) is null, "no TextPattern → null (clipboard path)");

            UiAutomationSelectionReader.ReadOverrideForTest = static () => "a\0b";
            var nul = await CaptureAsync<InvalidOperationException>(() => UiAutomationSelectionReader.TryReadAsync(CancellationToken.None));
            True(nul.Message.Contains("NUL", StringComparison.Ordinal), "NUL must surface the clipboard path's error text");

            UiAutomationSelectionReader.ReadOverrideForTest = static () => new string('x', ClipboardSelectionService.MaxSelectedCharacters + 1);
            var big = await CaptureAsync<InvalidOperationException>(() => UiAutomationSelectionReader.TryReadAsync(CancellationToken.None));
            True(big.Message.Contains("64 KiB", StringComparison.Ordinal), "oversize must surface the clipboard path's error text");

            // Frozen provider: deadline → null; gate held; concurrent skip;
            // released when the provider answers.
            using var release = new ManualResetEventSlim(false);
            var entered = new int[1];
            UiAutomationSelectionReader.ReadOverrideForTest = () =>
            {
                Interlocked.Increment(ref entered[0]);
                release.Wait();
                return "late";
            };
            var stopwatch = Stopwatch.StartNew();
            True(await UiAutomationSelectionReader.TryReadAsync(CancellationToken.None) is null,
                "a frozen provider must yield null at the deadline");
            stopwatch.Stop();
            var deadlineMs = UiAutomationSelectionReader.Deadline.TotalMilliseconds;
            True(stopwatch.ElapsedMilliseconds >= deadlineMs - 5 && stopwatch.ElapsedMilliseconds < deadlineMs + 400,
                $"the read must give up at the {deadlineMs} ms deadline (took {stopwatch.ElapsedMilliseconds} ms)");
            Equal(1, entered[0], "exactly one provider call must have been made");
            True(UiAutomationSelectionReader.IsBusy, "the stuck worker must keep the gate");
            var skipWatch = Stopwatch.StartNew();
            True(await UiAutomationSelectionReader.TryReadAsync(CancellationToken.None) is null,
                "a concurrent read must skip UIA while the worker is stuck");
            skipWatch.Stop();
            True(skipWatch.ElapsedMilliseconds < 20, "the skipped read must return immediately");
            Equal(1, entered[0], "the skipped read must not start a second provider call");

            release.Set();
            True(SpinWait.SpinUntil(() => !UiAutomationSelectionReader.IsBusy, TimeSpan.FromSeconds(3)),
                "the gate must open once the provider answers");
            UiAutomationSelectionReader.ReadOverrideForTest = static () => "recovered";
            Equal("recovered", await UiAutomationSelectionReader.TryReadAsync(CancellationToken.None), "UIA works again after recovery");

            // A pre-cancelled caller never starts a provider read.
            using (var pre = new CancellationTokenSource())
            {
                pre.Cancel();
                UiAutomationSelectionReader.ReadOverrideForTest = static () => "never";
                await ThrowsAsync<OperationCanceledException>(() => UiAutomationSelectionReader.TryReadAsync(pre.Token));
                True(!UiAutomationSelectionReader.IsBusy, "a cancelled caller must not leave the gate held");
            }
        }
        finally
        {
            UiAutomationSelectionReader.ReadOverrideForTest = previous;
        }
    }

    // =============================================================== Direct-bitmap OCR input

    /// <summary>
    /// CropBitmap hands back the exact pixels of the requested region as a
    /// 32bppPARGB bitmap — no PNG in between — and leaves the frozen snapshot
    /// usable for further crops.
    /// </summary>
    private static void ScreenCaptureCropBitmapReturnsPixelsWithoutPng()
    {
        var virtualBounds = new System.Windows.Rect(100, 50, 40, 20);
        using var desktop = new Bitmap(40, 20, PixelFormat.Format32bppRgb);
        using (var g = Graphics.FromImage(desktop))
        {
            g.Clear(System.Drawing.Color.CornflowerBlue);
            using var red = new SolidBrush(System.Drawing.Color.Red);
            g.FillRectangle(red, 10, 4, 8, 6);
        }
        using var snapshot = new FrozenDesktopSnapshot(virtualBounds, desktop, previewSource: null);

        // pixelBounds are in virtual-desktop coordinates; the crop is relative to the snapshot.
        using var crop = ScreenCaptureService.CropBitmap(snapshot, new System.Windows.Rect(108, 52, 14, 10));
        Equal(14, crop.Width, "crop width");
        Equal(10, crop.Height, "crop height");
        Equal(PixelFormat.Format32bppPArgb, crop.PixelFormat, "direct crops are 32bpp PARGB for GDI+ scaling parity");
        Equal(System.Drawing.Color.Red.ToArgb(), crop.GetPixel(4, 4).ToArgb(), "the red block lands where the source had it");
        Equal(System.Drawing.Color.CornflowerBlue.ToArgb(), crop.GetPixel(0, 0).ToArgb(), "the background lands where the source had it");

        // The same region through the PNG path decodes to identical pixels.
        using var viaPng = new Bitmap(new MemoryStream(ScreenCaptureService.CropPng(snapshot, new System.Windows.Rect(108, 52, 14, 10))));
        for (var y = 0; y < 10; y++)
        {
            for (var x = 0; x < 14; x++)
            {
                Equal(crop.GetPixel(x, y).ToArgb(), viaPng.GetPixel(x, y).ToArgb(), $"pixel ({x},{y}) must match the PNG path");
            }
        }

        // The snapshot is still alive for another crop (the caller owns the crop, not the snapshot).
        using var again = ScreenCaptureService.CropBitmap(snapshot, new System.Windows.Rect(100, 50, 40, 20));
        Equal(40, again.Width, "full snapshot crop width");
        Equal(20, again.Height, "full snapshot crop height");

        // Validation is shared with the PNG path.
        Throws<InvalidOperationException>(() => ScreenCaptureService.CropBitmap(snapshot, new System.Windows.Rect(100, 50, 2, 2)));
    }

    // =============================================================== Storage hardening

    /// <summary>
    /// VocabularyStore: a UTF-16 BOM (Notepad "Unicode") is a declared
    /// encoding, not corruption — same contract as ShellSettingsStore. The
    /// same corrupt bytes are quarantined exactly once across many store
    /// instances, the reused copy is what the store points at, and a
    /// different corrupt payload gets its own file (never overwrites).
    /// </summary>
    private static void VocabularyStoreUtf16BomAndQuarantineDedupe()
    {
        var dir = Path.Combine(root(), $"w1b-vocab-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var entry = new VocabularyWord(Guid.NewGuid(), DateTimeOffset.UtcNow, "BOM", "字节序标记", "", "", "en", "zh-CN", []);
            var json = System.Text.Json.JsonSerializer.Serialize(new[] { entry });

            foreach (var encoding in new Encoding[]
                     {
                         new UnicodeEncoding(bigEndian: false, byteOrderMark: true),
                         new UnicodeEncoding(bigEndian: true, byteOrderMark: true),
                         new UTF8Encoding(encoderShouldEmitUTF8Identifier: true),
                     })
            {
                var path = Path.Combine(dir, $"enc-{Guid.NewGuid():N}.json");
                File.WriteAllText(path, json, encoding);
                var store = new VocabularyStore(path);
                Equal(VocabularyLoadState.Ok, store.LoadState, $"{encoding.EncodingName} must load cleanly");
                Equal(1, store.GetAll().Count, $"{encoding.EncodingName}: the entry must survive");
                True(!Directory.EnumerateFiles(dir, Path.GetFileName(path) + ".corrupt-*").Any(),
                    $"{encoding.EncodingName} must never be quarantined");
            }

            // Garbage under a UTF-16 BOM is still corruption (strict decode).
            var bad = Path.Combine(dir, $"bad-{Guid.NewGuid():N}.json");
            File.WriteAllBytes(bad, [0xFF, 0xFE, 0x00, 0xD8, 0x00, 0x00, 0x5B, 0x00, 0x5D]); // lone high surrogate
            Equal(VocabularyLoadState.Corrupt, new VocabularyStore(bad).LoadState, "an unpaired surrogate under a UTF-16 BOM is corruption");

            // Identical corrupt bytes → exactly one quarantine file, across
            // many instances (what used to pile up on every start).
            var corrupt = Path.Combine(dir, $"corrupt-{Guid.NewGuid():N}.json");
            File.WriteAllText(corrupt, "{ definitely invalid JSON }");
            var pattern = Path.GetFileName(corrupt) + ".corrupt-*";
            for (var i = 0; i < 6; i++)
            {
                var store = new VocabularyStore(corrupt);
                Equal(VocabularyLoadState.Corrupt, store.LoadState, "instance " + i);
                True(store.QuarantinedSafely, "every instance must see a verified quarantine (reused or fresh)");
                if (i == 0)
                {
                    True(!store.RetryLoad(), "a retry on a corrupt file must report failure");
                }
            }
            var backups = Directory.EnumerateFiles(dir, pattern).ToList();
            Equal(1, backups.Count, "the same corrupt payload needs exactly one verified backup");
            Equal("{ definitely invalid JSON }", File.ReadAllText(backups[0]), "the quarantine keeps the original bytes");

            // A DIFFERENT corrupt payload must get its own file, never overwrite.
            File.WriteAllText(corrupt, "{ another invalid payload }");
            _ = new VocabularyStore(corrupt);
            backups = Directory.EnumerateFiles(dir, pattern).OrderBy(File.GetLastWriteTimeUtc).ToList();
            Equal(2, backups.Count, "a different payload needs its own backup");
            True(File.ReadAllText(backups[0]) == "{ definitely invalid JSON }", "the first backup must survive untouched");
            True(File.ReadAllText(backups[1]) == "{ another invalid payload }", "the second backup must hold the new bytes");
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    /// <summary>
    /// HistoryStore: the same corrupt bytes are quarantined exactly once
    /// across instances, LastQuarantinePath points at the (reused) copy with
    /// the original bytes, and the next save never touches it.
    /// </summary>
    private static void HistoryStoreQuarantineDedupe()
    {
        var dir = Path.Combine(root(), $"w1b-hist-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, $"history-{Guid.NewGuid():N}.json");
            File.WriteAllText(path, "{ not json at all");
            var pattern = Path.GetFileName(path) + ".corrupt-*";

            HistoryStore? first = null;
            for (var i = 0; i < 5; i++)
            {
                var store = new HistoryStore(path);
                first ??= store;
                Equal(0, store.Load().Count, "a corrupt history loads empty");
                True(store.LastQuarantinePath is not null && File.Exists(store.LastQuarantinePath),
                    "every instance must see a quarantine (fresh or reused)");
                Equal("{ not json at all", File.ReadAllText(store.LastQuarantinePath!), "the quarantine keeps the original bytes");
            }
            var backups = Directory.EnumerateFiles(dir, pattern).ToList();
            Equal(1, backups.Count, "the same corrupt payload needs exactly one backup");

            True(first!.TryAdd(new TranslationHistoryEntry(
                Guid.NewGuid(), DateTimeOffset.UtcNow, "Manual", "fresh after corrupt", "损坏后的新条目", "", []), enabled: true)
                is HistoryAddResult.Stored, "history still works after a corrupt load");
            Equal(1, Directory.EnumerateFiles(dir, pattern).Count(), "a later save must not add or remove quarantines");
            True(File.Exists(first.LastQuarantinePath!), "the quarantine survives the next save");

            // A different corrupt payload gets its own file.
            File.WriteAllText(path, "{ yet another broken payload");
            var second = new HistoryStore(path);
            True(second.LastQuarantinePath is not null && second.LastQuarantinePath != first.LastQuarantinePath,
                "a different payload must get its own quarantine file");
            Equal(2, Directory.EnumerateFiles(dir, pattern).Count(), "two distinct payloads → two backups");
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }
}
