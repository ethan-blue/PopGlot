using System.Collections.Concurrent;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using System.Windows.Media.Imaging;

namespace PopGlot.Windows;

internal interface IClipboardSnapshot : IDisposable;

internal interface ISelectionClipboardAdapter
{
    uint SequenceNumber { get; }
    Task<IClipboardSnapshot> CaptureAsync();
    Task SendCopyAsync(CancellationToken cancellationToken);
    Task<string?> ReadTextAsync(uint expectedSequence);
    Task RestoreAsync(IClipboardSnapshot snapshot, uint expectedSequence);
}

internal sealed class ClipboardSelectionService
{
    internal const int MaxSelectedCharacters = 64 * 1024;

    // Wave 1B: 600 ms is enough for every browser / Electron / Office build
    // measured (they flush the copy within ~150-300 ms); the previous 1000 ms
    // only prolonged the wait before an empty selection fell back to Quick
    // Search. Slow targets that exceed it still surface the same "nothing to
    // copy" message — one frame earlier.
    private static readonly TimeSpan CopyTimeout = TimeSpan.FromMilliseconds(600);
    private static readonly object ClipboardSignalGate = new();
    private static TaskCompletionSource<bool> _clipboardChangedSignal =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ISelectionClipboardAdapter _clipboard;

    internal static void NotifyClipboardChanged()
    {
        TaskCompletionSource<bool> previous;
        lock (ClipboardSignalGate)
        {
            previous = _clipboardChangedSignal;
            _clipboardChangedSignal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        previous.TrySetResult(true);
    }

    internal static Task WaitForClipboardChangedAsync()
    {
        lock (ClipboardSignalGate)
        {
            return _clipboardChangedSignal.Task;
        }
    }

    public ClipboardSelectionService(ISelectionClipboardAdapter clipboard)
    {
        _clipboard = clipboard;
    }

    public async Task<string> ReadSelectionAsync(CancellationToken cancellationToken, nint targetWindow = 0)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var isWindowsAdapter = _clipboard is WindowsSelectionClipboardAdapter;
        if (_clipboard is WindowsSelectionClipboardAdapter winAdapter)
        {
            winAdapter.TargetWindow = targetWindow;
        }

        // ---- UI Automation fast path (Wave 1B) -------------------------
        // Ask the focused element for its selection directly: ~5-15 ms, no
        // clipboard snapshot, no synthetic Ctrl+C, no restore, and nothing
        // for a clipboard manager to observe. Runs off-thread under a hard
        // deadline so a frozen target can never hang the hotkey; on timeout
        // or an unsupported control we simply fall through to the clipboard
        // transaction below. Pure-test fakes (any other adapter) skip it.
        if (isWindowsAdapter)
        {
            var uiaText = await UiAutomationSelectionReader.TryReadAsync(cancellationToken).ConfigureAwait(false);
            if (uiaText is not null)
            {
                return uiaText;
            }
        }

        using var snapshot = await _clipboard.CaptureAsync();
        // Checkpoint AFTER the (potentially retried) capture and BEFORE the
        // synthetic Ctrl+C: once the caller's budget has expired, the attempt
        // must abort here so a late, unobserved read can never send a copy
        // keystroke to the user's previous foreground window.
        cancellationToken.ThrowIfCancellationRequested();
        var sequenceBeforeCopy = _clipboard.SequenceNumber;
        uint? copiedSequence = null;
        var cancellationRequested = false;
        var hasSelectionText = false;
        var failedInTry = false;
        if (isWindowsAdapter)
        {
            WindowsSelectionClipboardAdapter.BeginInternalClipboardOperation();
        }
        try
        {
            await _clipboard.SendCopyAsync(cancellationToken);
            var deadline = DateTime.UtcNow + CopyTimeout;
            while (DateTime.UtcNow < deadline)
            {
                var signalTask = isWindowsAdapter ? WaitForClipboardChangedAsync() : null;
                if (_clipboard.SequenceNumber != sequenceBeforeCopy)
                {
                    copiedSequence = _clipboard.SequenceNumber;
                    break;
                }
                cancellationRequested |= cancellationToken.IsCancellationRequested;
                // Once Ctrl+C was sent, finish observing the bounded clipboard
                // transaction even after cancellation so a delayed copy cannot
                // escape restoration.
                if (signalTask is not null)
                {
                    await Task.WhenAny(signalTask, Task.Delay(15));
                }
                else
                {
                    await Task.Delay(15);
                }
            }

            if (copiedSequence is null)
            {
                if (cancellationRequested || cancellationToken.IsCancellationRequested)
                {
                    throw new OperationCanceledException(cancellationToken);
                }
                throw new InvalidOperationException("未检测到可复制的选中文本。请先选中文字再按划词键；若当前应用（如终端或受限文档）不支持快捷键复制，可直接在浮窗中粘贴。");
            }

            cancellationToken.ThrowIfCancellationRequested();

            var text = (await _clipboard.ReadTextAsync(copiedSequence.Value))?.Trim();
            if (_clipboard.SequenceNumber != copiedSequence.Value)
            {
                throw new OperationCanceledException("剪贴板内容在读取期间已发生变化，已取消本次划词翻译。");
            }
            if (string.IsNullOrWhiteSpace(text))
            {
                throw new InvalidOperationException("选区没有可用文本，或当前应用禁止复制。");
            }
            if (Encoding.UTF8.GetByteCount(text) > MaxSelectedCharacters)
            {
                throw new InvalidOperationException("选中文本超过 64 KiB，请缩小选区。");
            }
            if (text.Contains('\0'))
            {
                throw new InvalidOperationException("选中文本包含不支持的 NUL 字符。");
            }
            cancellationToken.ThrowIfCancellationRequested();
            hasSelectionText = true;
            return text;
        }
        catch
        {
            failedInTry = true;
            throw;
        }
        finally
        {
            try
            {
                // Restore only if our synthetic copy is still the newest clipboard
                // write. A real user write during the transaction always wins.
                if (copiedSequence is not null && _clipboard.SequenceNumber == copiedSequence.Value)
                {
                    try
                    {
                        await _clipboard.RestoreAsync(snapshot, copiedSequence.Value);
                    }
                    catch (Exception ex) when (hasSelectionText || failedInTry)
                    {
                        // Do not discard already-captured selection text or mask a
                        // primary failure when a third-party clipboard manager locks restore.
                        DiagnosticsLog.Log(ex, DiagnosticsLog.DiagnosticsStage.Clipboard);
                    }
                }
            }
            finally
            {
                if (isWindowsAdapter)
                {
                    WindowsSelectionClipboardAdapter.EndInternalClipboardOperation();
                }
            }
        }
    }

    internal static Task<bool> WriteTextBackToWindowAsync(nint targetWindow, string? text) =>
        WindowsSelectionClipboardAdapter.WriteTextBackToWindowAsync(targetWindow, text);
}

/// <summary>
/// Reads the focused element's selected text through UI Automation
/// (<c>AutomationElement.FocusedElement</c> → <c>TextPattern</c> →
/// <c>GetSelection()</c>). This is the fastest way to learn what the user
/// selected — typically 5-15 ms and zero clipboard traffic — so it runs before
/// the synthetic Ctrl+C transaction. It is strictly best-effort: any timeout,
/// unsupported control, or provider fault yields <c>null</c> and the caller
/// falls through to the clipboard path unchanged.
/// </summary>
/// <remarks>
/// Every UIA call is a cross-process COM round trip to the target
/// application. A hung target therefore hangs the caller, which is why the
/// read runs on a worker under a hard deadline and behind a single-slot gate:
/// at most ONE thread can ever be stuck in a frozen provider, and while it is,
/// further hotkeys skip UIA immediately instead of piling up more blocked
/// threads. The stuck worker releases the gate whenever the provider finally
/// answers (or the target process exits).
/// </remarks>
internal static class UiAutomationSelectionReader
{
    /// <summary>Hard deadline for one UIA read. Below one 60 Hz frame budget for two frames.</summary>
    internal static readonly TimeSpan Deadline = TimeSpan.FromMilliseconds(60);

    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>
    /// Test seam: replaces the UIA provider read. Production leaves it null
    /// and <see cref="TryReadFocusedSelectionText"/> runs. A blocking override
    /// lets a test reproduce a frozen target deterministically.
    /// </summary>
    internal static Func<string?>? ReadOverrideForTest;

    /// <summary>True when a previous read is still blocked in a provider (diagnostic seam).</summary>
    internal static bool IsBusy => Gate.CurrentCount == 0;

    /// <summary>
    /// Returns the trimmed selection, or <c>null</c> when UIA could not
    /// produce usable text within <see cref="Deadline"/>. Oversized or
    /// NUL-containing results throw the same user-facing errors as the
    /// clipboard path so the message is identical either way.
    /// </summary>
    internal static async Task<string?> TryReadAsync(CancellationToken cancellationToken)
    {
        if (!await Gate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            // A previous read is still stuck in a frozen provider: skip UIA.
            return null;
        }

        var release = true;
        try
        {
            // The worker never throws and ignores the caller's token on
            // purpose: a cancellation must not abandon a COM call mid-flight,
            // and the gate must only be released once the call really returned.
            var read = ReadOverrideForTest ?? TryReadFocusedSelectionText;
            var worker = Task.Run(read, CancellationToken.None);
            var completed = await Task.WhenAny(worker, Task.Delay(Deadline, cancellationToken)).ConfigureAwait(false);
            if (completed != worker)
            {
                // Timed out (or the caller cancelled): hand the gate to the
                // worker so it is released exactly when the provider answers.
                release = false;
                _ = ReleaseWhenDoneAsync(worker);
                cancellationToken.ThrowIfCancellationRequested();
                return null;
            }
            var text = worker.Status == TaskStatus.RanToCompletion ? worker.Result : null;
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }
            text = text.Trim();
            if (string.IsNullOrEmpty(text))
            {
                return null;
            }
            if (text.Contains('\0'))
            {
                throw new InvalidOperationException("选中文本包含不支持的 NUL 字符。");
            }
            if (Encoding.UTF8.GetByteCount(text) > ClipboardSelectionService.MaxSelectedCharacters)
            {
                throw new InvalidOperationException("选中文本超过 64 KiB，请缩小选区。");
            }
            return text;
        }
        finally
        {
            if (release)
            {
                Gate.Release();
            }
        }
    }

    private static async Task ReleaseWhenDoneAsync(Task<string?> worker)
    {
        try
        {
            await worker.ConfigureAwait(false);
        }
        catch
        {
            // Observing a faulted worker is enough; the gate must still open.
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>
    /// Synchronous UIA read. Never throws: every failure mode maps to
    /// <c>null</c> so the worker task always completes cleanly.
    /// </summary>
    internal static string? TryReadFocusedSelectionText()
    {
        try
        {
            var focused = AutomationElement.FocusedElement;
            if (focused is null)
            {
                return null;
            }
            if (!focused.TryGetCurrentPattern(TextPattern.Pattern, out var pattern) ||
                pattern is not TextPattern textPattern)
            {
                return null;
            }

            TextPatternRange[]? selection;
            try
            {
                selection = textPattern.GetSelection();
            }
            catch (InvalidOperationException)
            {
                // Provider advertises TextPattern but cannot answer for this state.
                return null;
            }
            if (selection is null || selection.Length == 0)
            {
                return null;
            }

            // A degenerate (caret-only) range yields no text; some providers
            // return one empty range instead of none.
            var builder = new StringBuilder();
            foreach (var range in selection)
            {
                string? part = null;
                try
                {
                    part = range.GetText(-1);
                }
                catch (InvalidOperationException)
                {
                    // Skip an unreadable range; keep whatever the others gave.
                }
                if (!string.IsNullOrEmpty(part))
                {
                    builder.Append(part);
                }
            }
            var text = builder.ToString();
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }
        catch (Exception exception) when (exception is
            InvalidOperationException or
            System.Runtime.InteropServices.COMException or
            ElementNotAvailableException or
            ElementNotEnabledException or
            TimeoutException or
            UnauthorizedAccessException or
            NotSupportedException)
        {
            return null;
        }
    }
}

internal sealed partial class WindowsSelectionClipboardAdapter : ISelectionClipboardAdapter
{
    private const uint KeyeventfKeyup = 0x0002;
    private const ushort VkShift = 0x10;
    private const ushort VkControl = 0x11;
    private const ushort VkMenu = 0x12;
    private const ushort VkLWin = 0x5B;
    private const ushort VkRWin = 0x5C;
    private const ushort VkC = 0x43;
    private const ushort VkV = 0x56;
    private const int SwRestore = 9;
    private const int ClipboardAttempts = 6;

    private static readonly TimeSpan ClipboardOperationTimeout = TimeSpan.FromMilliseconds(1000);
    private static readonly SemaphoreSlim ClipboardWorkerGate = new(1, 1);
    private static int _activeInternalClipboardOps;
    private static long _lastInternalClipboardTick;

    internal static void BeginInternalClipboardOperation()
    {
        Interlocked.Increment(ref _activeInternalClipboardOps);
        Interlocked.Exchange(ref _lastInternalClipboardTick, Environment.TickCount64);
    }

    internal static void EndInternalClipboardOperation()
    {
        Interlocked.Exchange(ref _lastInternalClipboardTick, Environment.TickCount64);
        if (Interlocked.Decrement(ref _activeInternalClipboardOps) < 0)
        {
            Interlocked.Exchange(ref _activeInternalClipboardOps, 0);
        }
    }

    internal static bool ShouldSuppressClipboardListener() =>
        Volatile.Read(ref _activeInternalClipboardOps) > 0 ||
        (Environment.TickCount64 - Interlocked.Read(ref _lastInternalClipboardTick)) < 450;

    /// <summary>
    /// Hardened clipboard write for UI copy buttons: runs on the dedicated STA
    /// worker behind the same gate/timeout as selection capture, so a clipboard
    /// hogged by another app can never freeze the UI thread. Returns false on
    /// timeout or exhaustion (caller surfaces the failure), never throws.
    /// </summary>
    internal static async Task<bool> TryWriteTextAsync(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }
        BeginInternalClipboardOperation();
        try
        {
            await RetryClipboardAsync(() => RunInStaAsync(() =>
            {
                Clipboard.SetDataObject(text, copy: true);
                return true;
            }, ClipboardOperationTimeout)).ConfigureAwait(false);
            return true;
        }
        catch (Exception exception) when (exception is TimeoutException
                                              or COMException
                                              or ExternalException
                                              or InvalidOperationException)
        {
            return false;
        }
        finally
        {
            EndInternalClipboardOperation();
        }
    }

    internal static async Task<string?> TryReadTextAsync()
    {
        try
        {
            return await RetryClipboardAsync(() => RunInStaAsync(() =>
            {
                if (!Clipboard.ContainsText(TextDataFormat.UnicodeText))
                {
                    return null;
                }
                var text = Clipboard.GetText(TextDataFormat.UnicodeText)?.Trim();
                return string.IsNullOrWhiteSpace(text) ? null : text;
            }, ClipboardOperationTimeout)).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is TimeoutException
                                              or COMException
                                              or ExternalException
                                              or InvalidOperationException)
        {
            return null;
        }
    }

    internal static async Task<bool> WriteTextBackToWindowAsync(nint targetWindow, string? text)
    {
        if (string.IsNullOrEmpty(text) || targetWindow == 0 || !NativeMethods.IsWindow(targetWindow))
        {
            return false;
        }
        _ = NativeMethods.GetWindowThreadProcessId(targetWindow, out var pid);
        if (pid == 0 || pid == (uint)Environment.ProcessId)
        {
            return false;
        }

        ClipboardSnapshot? snapshot = null;
        var restoreScheduled = false;
        var wroteClipboard = false;
        uint writtenSequence = 0;
        BeginInternalClipboardOperation();
        try
        {
            try
            {
                snapshot = await RetryClipboardAsync(() => RunInStaAsync(
                    ClipboardSnapshot.Capture,
                    ClipboardOperationTimeout)).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is TimeoutException or COMException or ExternalException or InvalidOperationException)
            {
                DiagnosticsLog.Log(ex, DiagnosticsLog.DiagnosticsStage.Clipboard);
                snapshot = null;
            }

            if (!await TryWriteTextAsync(text).ConfigureAwait(false))
            {
                return false;
            }
            wroteClipboard = true;
            writtenSequence = NativeMethods.GetClipboardSequenceNumber();

            if (NativeMethods.IsIconic(targetWindow))
            {
                _ = NativeMethods.ShowWindow(targetWindow, SwRestore);
            }
            _ = NativeMethods.SetForegroundWindow(targetWindow);
            await Task.Delay(50).ConfigureAwait(false);
            if (NativeMethods.GetForegroundWindow() != targetWindow)
            {
                await Task.Delay(40).ConfigureAwait(false);
            }

            var inputs = new List<NativeInput>(8);
            foreach (var modifier in CaptureModifiersToRelease())
            {
                inputs.Add(KeyboardInput(modifier, KeyeventfKeyup));
            }
            inputs.Add(KeyboardInput(VkControl, 0));
            inputs.Add(KeyboardInput(VkV, 0));
            inputs.Add(KeyboardInput(VkV, KeyeventfKeyup));
            inputs.Add(KeyboardInput(VkControl, KeyeventfKeyup));

            try
            {
                _ = SendViaSendInput(inputs);
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
            {
                DiagnosticsLog.Log(ex, DiagnosticsLog.DiagnosticsStage.Clipboard);
                return false;
            }

            if (snapshot is not null)
            {
                var captured = snapshot;
                snapshot = null;
                restoreScheduled = true;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await Task.Delay(320).ConfigureAwait(false);
                        if (NativeMethods.GetClipboardSequenceNumber() == writtenSequence)
                        {
                            await RestoreCoreAsync(
                                NativeMethods.GetClipboardSequenceNumber,
                                writtenSequence,
                                action => RunInStaAsync(() =>
                                {
                                    action();
                                    return true;
                                }, ClipboardOperationTimeout),
                                captured.Restore).ConfigureAwait(false);
                        }
                    }
                    catch (Exception ex)
                    {
                        DiagnosticsLog.Log(ex, DiagnosticsLog.DiagnosticsStage.Clipboard);
                    }
                    finally
                    {
                        captured.Dispose();
                        EndInternalClipboardOperation();
                    }
                });
            }
            return true;
        }
        finally
        {
            if (snapshot is not null)
            {
                try
                {
                    _ = await RestoreOnFailedWriteBackAsync(
                        wroteClipboard,
                        NativeMethods.GetClipboardSequenceNumber,
                        writtenSequence,
                        action => RunInStaAsync(() =>
                        {
                            action();
                            return true;
                        }, ClipboardOperationTimeout),
                        snapshot.Restore).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    DiagnosticsLog.Log(ex, DiagnosticsLog.DiagnosticsStage.Clipboard);
                }
                finally
                {
                    snapshot.Dispose();
                }
            }
            if (!restoreScheduled)
            {
                EndInternalClipboardOperation();
            }
        }
    }

    /// <summary>
    /// Failed write-back recovery guard: restores the captured clipboard snapshot
    /// ONLY if we actually overwrote the clipboard AND nobody else has modified
    /// it since <paramref name="writtenSequence"/>.
    /// </summary>
    internal static async Task<bool> RestoreOnFailedWriteBackAsync(
        bool wroteClipboard,
        Func<uint> getSequence,
        uint writtenSequence,
        Func<Action, Task> runInStaAsync,
        Action restoreAction)
    {
        if (!wroteClipboard || getSequence() != writtenSequence)
        {
            return false;
        }

        await RestoreCoreAsync(getSequence, writtenSequence, runInStaAsync, restoreAction)
            .ConfigureAwait(false);
        return true;
    }

    internal static int InputStructureSize => Marshal.SizeOf<NativeInput>();

    public uint SequenceNumber => NativeMethods.GetClipboardSequenceNumber();

    internal nint TargetWindow { get; set; }

    public Task<IClipboardSnapshot> CaptureAsync() => RetryClipboardAsync(() =>
        RunInStaAsync<IClipboardSnapshot>(ClipboardSnapshot.Capture, ClipboardOperationTimeout));

    public Task SendCopyAsync(CancellationToken cancellationToken) => SendCopyCoreAsync(
        TargetWindow,
        cancellationToken,
        NativeMethods.GetForegroundWindow,
        static target => NativeMethods.SetForegroundWindow(target),
        IsAnyModifierPhysicallyDown,
        CaptureModifiersToRelease,
        SendViaSendInput,
        ForegroundSettleDelay,
        ModifierPollDelay);

    private static readonly TimeSpan ForegroundSettleDelay = TimeSpan.FromMilliseconds(15);
    // Wave 1B: SendCopyCoreAsync already synthesizes KeyUp for any Alt /
    // Shift / Win still held right before Ctrl+C, so the only thing the wait
    // buys is a clean physical release for apps that reject a synthetic KeyUp
    // of a key the user is still holding. 120 ms × 5 ms polls covers a normal
    // release (~60-90 ms after the hotkey) at a quarter of the old cost.
    private static readonly TimeSpan ModifierPollDelay = TimeSpan.FromMilliseconds(5);
    private const int ModifierWaitBudgetMilliseconds = 120;

    /// <summary>
    /// Deterministic core of the synthetic Ctrl+C. EVERY wait and decision
    /// checkpoint honours <paramref name="cancellationToken"/>: once the
    /// pre-read budget has expired, the attempt aborts before the target
    /// application receives any keystroke — and the keystrokes are sent at
    /// most once per attempt, never retried. The environment primitives are
    /// injected so the checkpoint ladder is testable without a real keyboard,
    /// window station or clipboard.
    /// </summary>
    internal static async Task SendCopyCoreAsync(
        nint targetWindow,
        CancellationToken cancellationToken,
        Func<nint> getForegroundWindow,
        Action<nint> setForegroundWindow,
        Func<bool> anyModifierDown,
        Func<IReadOnlyList<ushort>> captureModifiersToRelease,
        Func<List<NativeInput>, uint> sendInputs,
        TimeSpan foregroundSettleDelay,
        TimeSpan modifierPollDelay)
    {
        // Checkpoint 1: entry — before any activation attempt.
        cancellationToken.ThrowIfCancellationRequested();

        if (targetWindow != 0)
        {
            var currentForeground = getForegroundWindow();
            if (currentForeground != 0 && currentForeground != targetWindow)
            {
                setForegroundWindow(targetWindow);
                // Checkpoint 2: after activation, before settling.
                cancellationToken.ThrowIfCancellationRequested();
                await Task.Delay(foregroundSettleDelay, cancellationToken);
            }
        }

        // The user may still be physically holding Ctrl/Alt from the hotkey
        // that triggered this copy: sending C while they are held produces
        // Ctrl+Alt+C, which most applications ignore. Wait briefly for the
        // modifiers to come up; every poll is a cancellation checkpoint so a
        // budget expiring mid-wait still stops before the keystrokes.
        var deadline = Environment.TickCount64 + ModifierWaitBudgetMilliseconds;
        while (Environment.TickCount64 < deadline)
        {
            // Checkpoint 3: each modifier-release poll.
            cancellationToken.ThrowIfCancellationRequested();
            if (!anyModifierDown())
            {
                break;
            }
            await Task.Delay(modifierPollDelay, cancellationToken);
        }

        // Checkpoint 4: immediately before the keystrokes leave the process.
        cancellationToken.ThrowIfCancellationRequested();

        var inputs = new List<NativeInput>(8);
        // Synthesize KeyUp for any modifier keys still physically held down
        // (especially Alt from Ctrl+Alt+W, or Shift/Win), so the target
        // application receives a pure Ctrl+C rather than Ctrl+Alt+C or
        // Ctrl+Shift+C. Ctrl itself is deliberately absent: it is re-sent
        // fresh as part of the combo below.
        foreach (var modifier in captureModifiersToRelease())
        {
            inputs.Add(KeyboardInput(modifier, KeyeventfKeyup));
        }

        inputs.Add(KeyboardInput(VkControl, 0));
        inputs.Add(KeyboardInput(VkC, 0));
        inputs.Add(KeyboardInput(VkC, KeyeventfKeyup));
        inputs.Add(KeyboardInput(VkControl, KeyeventfKeyup));

        _ = sendInputs(inputs);
    }

    private static bool IsAnyModifierPhysicallyDown() =>
        (NativeMethods.GetAsyncKeyState(VkShift) & 0x8000) != 0 ||
        (NativeMethods.GetAsyncKeyState(VkControl) & 0x8000) != 0 ||
        (NativeMethods.GetAsyncKeyState(VkMenu) & 0x8000) != 0 ||
        (NativeMethods.GetAsyncKeyState(VkLWin) & 0x8000) != 0 ||
        (NativeMethods.GetAsyncKeyState(VkRWin) & 0x8000) != 0;

    private static IReadOnlyList<ushort> CaptureModifiersToRelease()
    {
        var held = new List<ushort>(4);
        if ((NativeMethods.GetAsyncKeyState(VkMenu) & 0x8000) != 0)
        {
            held.Add(VkMenu);
        }
        if ((NativeMethods.GetAsyncKeyState(VkShift) & 0x8000) != 0)
        {
            held.Add(VkShift);
        }
        if ((NativeMethods.GetAsyncKeyState(VkLWin) & 0x8000) != 0)
        {
            held.Add(VkLWin);
        }
        if ((NativeMethods.GetAsyncKeyState(VkRWin) & 0x8000) != 0)
        {
            held.Add(VkRWin);
        }
        return held;
    }

    private static uint SendViaSendInput(List<NativeInput> inputs)
    {
        var inputArray = inputs.ToArray();
        var sent = NativeMethods.SendInput(
            (uint)inputArray.Length,
            inputArray,
            InputStructureSize);

        if (sent != inputArray.Length)
        {
            var error = Marshal.GetLastWin32Error();
            if (error == 5) // ERROR_ACCESS_DENIED (UIPI isolation)
            {
                throw new InvalidOperationException("无法向当前应用发送复制指令：目标窗口以管理员权限运行（受 Windows UIPI 权限隔离保护）。请以管理员身份运行 PopGlot，或手动复制后在浮窗中粘贴。");
            }
            throw new Win32Exception(error, "无法向当前应用发送复制快捷键。");
        }
        return sent;
    }

    public Task<string?> ReadTextAsync(uint expectedSequence) => RetryClipboardAsync(() =>
    {
        if (SequenceNumber != expectedSequence)
        {
            throw new OperationCanceledException("剪贴板内容在读取前已发生变化，已取消本次划词翻译。");
        }
        return RunInStaAsync(() =>
        {
            if (NativeMethods.GetClipboardSequenceNumber() != expectedSequence)
            {
                throw new OperationCanceledException("剪贴板内容在读取前已发生变化，已取消本次划词翻译。");
            }
            var text = Clipboard.ContainsText(TextDataFormat.UnicodeText)
                ? Clipboard.GetText(TextDataFormat.UnicodeText)
                : null;
            if (NativeMethods.GetClipboardSequenceNumber() != expectedSequence)
            {
                throw new OperationCanceledException("剪贴板内容在读取期间已发生变化，已取消本次划词翻译。");
            }
            return text;
        }, ClipboardOperationTimeout);
    });

    public Task RestoreAsync(IClipboardSnapshot snapshot, uint expectedSequence)
    {
        if (snapshot is not ClipboardSnapshot clipboardSnapshot)
        {
            throw new ArgumentException("Unsupported clipboard snapshot.", nameof(snapshot));
        }
        return RestoreCoreAsync(
            () => SequenceNumber,
            expectedSequence,
            action => RunInStaAsync(() =>
            {
                action();
                return true;
            }, ClipboardOperationTimeout),
            clipboardSnapshot.Restore);
    }

    internal static Task RestoreCoreAsync(
        Func<uint> getSequence,
        uint expectedSequence,
        Func<Action, Task> runInStaAsync,
        Action restoreAction) =>
        RetryClipboardAsync(async () =>
        {
            if (getSequence() != expectedSequence)
            {
                return false;
            }
            await runInStaAsync(() =>
            {
                if (getSequence() != expectedSequence)
                {
                    return;
                }
                restoreAction();
            }).ConfigureAwait(false);
            return true;
        });

    internal static async Task<T> RunInStaAsync<T>(Func<T> action, TimeSpan timeout)
    {
        // A timed-out OLE call cannot be cancelled safely in-process. Keep the
        // gate owned by the worker until the native call really returns so
        // repeated hotkeys can never accumulate abandoned STA threads: while
        // the gate is held, every later caller fails fast right here.
        if (!await ClipboardWorkerGate.WaitAsync(TimeSpan.FromMilliseconds(100)).ConfigureAwait(false))
        {
            throw new InvalidOperationException("上一次剪贴板操作仍未响应，已取消本次划词。请关闭占用剪贴板的程序后重试。");
        }

        var posted = false;
        try
        {
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            // If the caller has already timed out, still observe a later worker
            // fault so an abandoned OLE provider cannot surface as an
            // UnobservedTaskException during finalization.
            _ = tcs.Task.ContinueWith(
                static completed => _ = completed.Exception,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);

            // Wave 1B: one persistent STA worker serves every OLE call; a
            // thread is no longer spawned per clipboard operation (the old
            // design paid ~0.5-1 ms of thread start + apartment init on every
            // hotkey, and left a fresh STA to tear down each time).
            lock (WorkerGate)
            {
                EnsureWorkerLocked();
                _workerQueue!.Add(() =>
                {
                    try
                    {
                        tcs.TrySetResult(action());
                    }
                    catch (Exception ex)
                    {
                        tcs.TrySetException(ex);
                    }
                    finally
                    {
                        // Only the worker that actually ran the OLE call may
                        // release the clipboard gate.
                        ClipboardWorkerGate.Release();
                    }
                });
            }
            posted = true;

            using var cts = new CancellationTokenSource();
            var delayTask = Task.Delay(timeout, cts.Token);
            var completedTask = await Task.WhenAny(tcs.Task, delayTask).ConfigureAwait(false);

            if (completedTask == tcs.Task)
            {
                cts.Cancel();
                return await tcs.Task.ConfigureAwait(false);
            }

            // Hard timeout: the worker is stuck inside an uninterruptible OLE
            // call. Abandon THAT worker — it is detached from the queue and
            // exits as soon as its call returns (after releasing the gate) —
            // and respawn a fresh one for later work. The abandoned-thread
            // invariant holds: the gate stays held, so no caller can post to
            // the new worker until the stuck call has actually come back, and
            // there is never more than one abandoned thread.
            lock (WorkerGate)
            {
                AbandonAndRespawnWorkerLocked();
            }
            throw new TimeoutException($"剪贴板操作在 {timeout.TotalMilliseconds}ms 内未响应。可能由于其他应用（如远程桌面或 Office 延迟渲染）未响应。");
        }
        finally
        {
            // Once posted, only the worker may release the gate. Releasing it
            // on caller timeout would permit another permanently blocked STA.
            if (!posted)
            {
                ClipboardWorkerGate.Release();
            }
        }
    }

    // ---- Persistent STA worker -------------------------------------------

    private static readonly object WorkerGate = new();
    private static BlockingCollection<Action>? _workerQueue;
    private static Thread? _workerThread;
    private static int _workerGeneration;

    /// <summary>How many STA worker threads have been started so far (test seam: 1 until an OLE call is abandoned).</summary>
    internal static int WorkerStartCount => Volatile.Read(ref _workerStartCount);

    private static int _workerStartCount;

    /// <summary>True when the dedicated STA worker thread is alive and accepting work.</summary>
    internal static bool IsWorkerAlive => _workerThread is { IsAlive: true };

    /// <summary>Caller holds <see cref="WorkerGate"/>.</summary>
    private static void EnsureWorkerLocked()
    {
        if (_workerQueue is not null && _workerThread is { IsAlive: true })
        {
            return;
        }
        var queue = new BlockingCollection<Action>();
        var generation = ++_workerGeneration;
        var thread = new Thread(() => WorkerLoop(queue, generation))
        {
            IsBackground = true,
            Name = "PopGlot-Clipboard-Worker",
        };
        thread.SetApartmentState(ApartmentState.STA);
        _workerQueue = queue;
        _workerThread = thread;
        Interlocked.Increment(ref _workerStartCount);
        thread.Start();
    }

    /// <summary>Caller holds <see cref="WorkerGate"/>.</summary>
    private static void AbandonAndRespawnWorkerLocked()
    {
        var abandoned = _workerQueue;
        _workerQueue = null;
        _workerThread = null;
        if (abandoned is not null)
        {
            // Ends the abandoned worker's loop after its current (stuck) item.
            try
            {
                abandoned.CompleteAdding();
            }
            catch (ObjectDisposedException)
            {
            }
        }
        // Fresh worker for subsequent work; it idles on GetConsumingEnumerable
        // until the clipboard gate frees up, costing nothing.
        EnsureWorkerLocked();
    }

    private static void WorkerLoop(BlockingCollection<Action> queue, int generation)
    {
        try
        {
            foreach (var action in queue.GetConsumingEnumerable())
            {
                action();
            }
        }
        catch (ObjectDisposedException)
        {
            // Queue disposed during shutdown; nothing left to drain.
        }
        finally
        {
            // Only the CURRENT generation may clear the slot; an abandoned
            // worker has already been replaced and must not clobber it.
            lock (WorkerGate)
            {
                if (generation == _workerGeneration && ReferenceEquals(_workerQueue, queue))
                {
                    _workerQueue = null;
                    _workerThread = null;
                }
            }
        }
    }

    private static async Task<T> RetryClipboardAsync<T>(Func<Task<T>> operation)
    {
        Exception? lastError = null;
        for (var attempt = 0; attempt < ClipboardAttempts; attempt++)
        {
            try
            {
                return await operation().ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // Never retry on hard timeout: fail immediately to avoid stacking hung threads
                throw;
            }
            catch (Exception exception) when (
                exception is COMException or ExternalException)
            {
                lastError = exception;
                await Task.Delay(15 * (attempt + 1)).ConfigureAwait(false);
            }
        }
        throw new InvalidOperationException("剪贴板正被其他应用占用，请稍后重试。", lastError);
    }

    private static NativeInput KeyboardInput(ushort virtualKey, uint flags) => new()
    {
        Type = 1,
        Union = new NativeInputUnion
        {
            Keyboard = new NativeKeyboardInput
            {
                VirtualKey = virtualKey,
                Flags = flags,
            },
        },
    };

    // Structs are internal (not private) so the isolated LogicTests can drive
    // SendCopyCoreAsync's injected send seam and assert on the keystrokes.
    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeInput
    {
        public uint Type;
        public NativeInputUnion Union;
    }

    [StructLayout(LayoutKind.Explicit)]
    internal struct NativeInputUnion
    {
        [FieldOffset(0)] public NativeKeyboardInput Keyboard;
        [FieldOffset(0)] public NativeMouseInput Mouse;
        [FieldOffset(0)] public NativeHardwareInput Hardware;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeKeyboardInput
    {
        public ushort VirtualKey;
        public ushort ScanCode;
        public uint Flags;
        public uint Time;
        public nint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeMouseInput
    {
        public int X;
        public int Y;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public nint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeHardwareInput
    {
        public uint Message;
        public ushort ParameterLow;
        public ushort ParameterHigh;
    }

    private static partial class NativeMethods
    {
        [LibraryImport("user32.dll")]
        internal static partial uint GetClipboardSequenceNumber();

        [LibraryImport("user32.dll")]
        internal static partial short GetAsyncKeyState(int virtualKey);

        [LibraryImport("user32.dll", SetLastError = true)]
        internal static partial uint SendInput(uint inputCount, NativeInput[] inputs, int inputSize);

        [LibraryImport("user32.dll")]
        internal static partial nint GetForegroundWindow();

        [LibraryImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool SetForegroundWindow(nint hWnd);

        [LibraryImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool IsWindow(nint hWnd);

        [LibraryImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool IsIconic(nint hWnd);

        [LibraryImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool ShowWindow(nint hWnd, int nCmdShow);

        [LibraryImport("user32.dll")]
        internal static partial uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);
    }
}

internal sealed class ClipboardSnapshot : IClipboardSnapshot
{
    private readonly IReadOnlyList<(string Format, object Data)> _formats;
    private bool _disposed;

    private ClipboardSnapshot(IReadOnlyList<(string Format, object Data)> formats)
    {
        _formats = formats;
    }

    public static ClipboardSnapshot Capture()
    {
        // Fail-closed: Never swallow exceptions when inspecting the clipboard.
        // If GetDataObject or GetFormats fails, throw to abort selection translation
        // BEFORE sending synthetic Ctrl+C. Returning an empty snapshot on failure
        // would cause Restore() to call Clipboard.Clear(), wiping the user's data!
        var source = Clipboard.GetDataObject();
        if (source is null)
        {
            return new ClipboardSnapshot([]);
        }

        var formatNames = source.GetFormats(autoConvert: false);
        if (formatNames is null || formatNames.Length == 0)
        {
            return new ClipboardSnapshot([]);
        }

        var formats = new List<(string Format, object Data)>(formatNames.Length);
        foreach (var format in formatNames)
        {
            var data = source.GetData(format, autoConvert: false);
            if (data is null)
            {
                throw new InvalidOperationException(
                    $"剪贴板格式“{format}”无法完整读取；为保护原内容，本次划词已取消。");
            }
            formats.Add((format, CloneClipboardValue(data, format)));
        }
        return new ClipboardSnapshot(formats);
    }

    public void Restore()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_formats.Count == 0)
        {
            Clipboard.Clear();
            return;
        }
        var restored = new DataObject();
        foreach (var (format, data) in _formats)
        {
            restored.SetData(format, data, autoConvert: false);
        }
        Clipboard.SetDataObject(restored, copy: true);
    }

    private static object CloneClipboardValue(object data, string format) => data switch
    {
        string text => text,
        string[] paths => paths.ToArray(),
        byte[] bytes => bytes.ToArray(),
        MemoryStream stream => new MemoryStream(stream.ToArray(), writable: false),
        Drawing.Bitmap bitmap => bitmap.Clone(),
        BitmapSource image => CloneBitmapSource(image),
        _ when data.GetType().IsValueType => data,
        _ => throw new InvalidOperationException(
            $"剪贴板包含暂不支持安全复制的格式“{format}”；为保护原内容，本次划词已取消。"),
    };

    private static BitmapSource CloneBitmapSource(BitmapSource source)
    {
        var clone = new WriteableBitmap(source);
        clone.Freeze();
        return clone;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        foreach (var (_, data) in _formats)
        {
            if (data is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }
        _disposed = true;
    }
}
