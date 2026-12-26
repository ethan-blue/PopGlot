using System.Runtime.InteropServices;

namespace PopGlot.Windows.Services;

/// <summary>
/// Runs the global <c>WH_MOUSE_LL</c> (always, while enabled) and the
/// on-demand <c>WH_KEYBOARD_LL</c> dismiss hook on their OWN dedicated Win32
/// message-loop thread — never on the WPF UI thread.
/// </summary>
/// <remarks>
/// <para>
/// Why a dedicated thread: Windows delivers every low-level hook callback on
/// the thread that installed the hook, synchronously, for every mouse move and
/// key press system-wide. On the dispatcher thread that meant the UI's
/// layout/render work delayed (and was delayed by) input for the whole desktop,
/// and Windows silently removes any hook whose callback takes longer than
/// <c>LowLevelHooksTimeout</c> (~300 ms) — a UI stall literally unhooked the
/// trigger. A small, otherwise idle <c>GetMessageW</c> thread at AboveNormal
/// priority answers each callback in microseconds and cannot be starved by UI
/// work.
/// </para>
/// <para>
/// Zero-work invariant: <see cref="SetTriggerArmed"/> is a volatile flag checked
/// first in both callbacks. While disarmed — the normal state whenever the
/// floating trigger is not showing — every system-wide mouse and keyboard event
/// costs one volatile read plus <c>CallNextHookEx</c>, nothing else.
/// </para>
/// <para>
/// Thread-safety: every public member may be called from any thread. Hook
/// handles are owned by the hook thread (Windows requires installation from
/// the thread that pumps messages), so enable/disable requests are posted to
/// that thread and acknowledged through a completion source; the caller waits
/// a bounded time for the result and never blocks the hook thread itself.
/// </para>
/// <para>
/// Wave 1B provides the host only; wiring into <c>App</c> happens in Wave 2.
/// </para>
/// </remarks>
internal sealed partial class LowLevelHookHost : IDisposable
{
    private const int WhKeyboardLl = 13;
    private const int WhMouseLl = 14;

    private const uint WmQuit = 0x0012;
    private const uint WmAppApplyState = 0x8000 + 0x4C; // WM_APP + 'L'
    private const uint PmNoRemove = 0x0000;

    private const int WmKeyDown = 0x0100;
    private const int WmKeyUp = 0x0101;
    private const int WmSysKeyDown = 0x0104;
    private const int WmSysKeyUp = 0x0105;

    private static readonly TimeSpan ApplyTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan ShutdownJoinTimeout = TimeSpan.FromSeconds(3);

    /// <summary>Mouse button message (WM_LBUTTONDOWN … WM_MBUTTONUP), screen x, screen y.</summary>
    public Action<int, int, int>? OnMouseButton;

    /// <summary>Raised on a key down/up while the dismiss hook is enabled and the trigger is armed.</summary>
    public Action? OnDismissInput;

    // Volatile so the hook callbacks can read them lock-free.
    private volatile bool _triggerArmed;
    private volatile bool _mouseEnabled;
    private volatile bool _keyboardEnabled;
    private volatile bool _disposed;

    private readonly object _stateGate = new();
    private readonly ManualResetEventSlim _threadReady = new(false);
    private readonly List<TaskCompletionSource<bool>> _pendingApply = new();
    private Thread? _thread;
    private uint _threadId;
    private Exception? _threadStartError;
    private nint _mouseHook;
    private nint _keyboardHook;

    // Keep the marshalled delegates referenced for the hook's lifetime: a
    // collected delegate would leave Windows calling a freed thunk.
    private NativeMethods.LowLevelHookProc? _mouseProc;
    private NativeMethods.LowLevelHookProc? _keyboardProc;

    /// <summary>True once the hook thread is pumping messages (hooks may be installed).</summary>
    public bool IsThreadAlive => _thread is { IsAlive: true } && _threadReady.IsSet;

    /// <summary>Win32 id of the hook thread (0 before start). Test/diagnostic seam.</summary>
    public uint HookThreadId => Volatile.Read(ref _threadId);

    /// <summary>True when the mouse hook is currently installed.</summary>
    public bool IsMouseHookInstalled => Volatile.Read(ref _mouseHook) != 0;

    /// <summary>True when the keyboard dismiss hook is currently installed.</summary>
    public bool IsKeyboardHookInstalled => Volatile.Read(ref _keyboardHook) != 0;

    /// <summary>Last error that prevented the hook thread from starting, if any.</summary>
    public Exception? ThreadStartError => _threadStartError;

    /// <summary>How many mouse callbacks reached <see cref="OnMouseButton"/> (test seam).</summary>
    public long DeliveredMouseCallbacks => Interlocked.Read(ref _deliveredMouseCallbacks);

    /// <summary>How many keyboard callbacks reached <see cref="OnDismissInput"/> (test seam).</summary>
    public long DeliveredDismissCallbacks => Interlocked.Read(ref _deliveredDismissCallbacks);

    private long _deliveredMouseCallbacks;
    private long _deliveredDismissCallbacks;

    /// <summary>
    /// Arms or disarms the callbacks. Disarmed (the default) both hooks do
    /// zero work beyond forwarding the event to the next hook in the chain.
    /// </summary>
    public void SetTriggerArmed(bool armed) => _triggerArmed = armed;

    /// <summary>
    /// Installs or removes the global low-level mouse hook. Blocks the caller
    /// for at most a few seconds while the hook thread applies the change.
    /// Returns the resulting installed state, or false when the hook thread
    /// could not be started or did not answer in time.
    /// </summary>
    public bool SetMouseHookEnabled(bool enabled)
    {
        _mouseEnabled = enabled;
        return RequestApply();
    }

    /// <summary>
    /// Installs or removes the on-demand low-level keyboard dismiss hook.
    /// Same contract as <see cref="SetMouseHookEnabled"/>.
    /// </summary>
    public bool SetKeyboardDismissHookEnabled(bool enabled)
    {
        _keyboardEnabled = enabled;
        return RequestApply();
    }

    private bool RequestApply()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!EnsureThreadStarted())
        {
            // Thread could not start: nothing can be installed. Report the
            // desired state honestly (a disabled hook is "applied").
            return !_mouseEnabled && !_keyboardEnabled;
        }

        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_stateGate)
        {
            if (_disposed)
            {
                return false;
            }
            _pendingApply.Add(completion);
        }
        var threadId = Volatile.Read(ref _threadId);
        if (threadId == 0 || !NativeMethods.PostThreadMessageW(threadId, WmAppApplyState, 0, 0))
        {
            // Thread died or disposed between the liveness check and the post.
            lock (_stateGate)
            {
                _pendingApply.Remove(completion);
            }
            return !_mouseEnabled && !_keyboardEnabled;
        }
        return completion.Task.Wait(ApplyTimeout) && completion.Task.Result;
    }

    private bool EnsureThreadStarted()
    {
        if (_disposed)
        {
            return false;
        }

        var thread = _thread;
        if (thread is { IsAlive: true })
        {
            return !_disposed && _threadReady.Wait(ApplyTimeout) && _threadStartError is null && !_disposed;
        }

        lock (_stateGate)
        {
            if (_disposed)
            {
                return false;
            }
            thread = _thread;
            if (thread is { IsAlive: true })
            {
                return _threadReady.Wait(ApplyTimeout) && _threadStartError is null && !_disposed;
            }
            _threadStartError = null;
            _threadReady.Reset();
            var candidate = new Thread(HookThreadMain)
            {
                IsBackground = true,
                Name = "PopGlot-LowLevelHook",
            };
            _thread = candidate;
            candidate.Start();
        }
        return _threadReady.Wait(ApplyTimeout) && _threadStartError is null && !_disposed;
    }

    // ---------------------------------------------------------------- hook thread

    private void HookThreadMain()
    {
        try
        {
            // Low-level hook callbacks are time-critical system-wide: keep the
            // pumping thread ahead of normal-priority UI and worker threads.
            Thread.CurrentThread.Priority = System.Threading.ThreadPriority.AboveNormal;
            // Force Win32 to materialize this thread's message queue BEFORE
            // signalling _threadReady; otherwise an immediate PostThreadMessageW
            // from the caller can race ahead of GetMessageW and fail with
            // ERROR_INVALID_THREAD_ID.
            _ = NativeMethods.PeekMessageW(out _, 0, 0, 0, PmNoRemove);
            Volatile.Write(ref _threadId, NativeMethods.GetCurrentThreadId());
            // Dekker fence paired with Dispose(): guarantees either Dispose()
            // observes non-zero _threadId and posts WM_QUIT, OR we observe
            // _disposed == true right below and exit before GetMessageW.
            Thread.MemoryBarrier();
            _mouseProc = LowLevelMouseCallback;
            _keyboardProc = LowLevelKeyboardCallback;
        }
        catch (Exception exception)
        {
            _threadStartError = exception;
            _threadReady.Set();
            return;
        }
        _threadReady.Set();

        if (_disposed)
        {
            RemoveHook(ref _mouseHook);
            RemoveHook(ref _keyboardHook);
            FailPendingApplies();
            Volatile.Write(ref _threadId, 0);
            return;
        }

        // Hooks require a message loop on the installing thread; WM_QUIT ends it.
        while (!_disposed)
        {
            var result = NativeMethods.GetMessageW(out var message, 0, 0, 0);
            if (result == 0 || result == -1)
            {
                break;
            }
            if (message.Message == WmAppApplyState)
            {
                ApplyPendingState();
                continue;
            }
            _ = NativeMethods.TranslateMessage(in message);
            _ = NativeMethods.DispatchMessageW(in message);
        }

        // Owning thread removes its own hooks before exiting.
        RemoveHook(ref _mouseHook);
        RemoveHook(ref _keyboardHook);
        FailPendingApplies();
        Volatile.Write(ref _threadId, 0);
    }

    private void ApplyPendingState()
    {
        var wantMouse = !_disposed && _mouseEnabled;
        var wantKeyboard = !_disposed && _keyboardEnabled;
        var ok = true;
        ok &= ApplyHook(ref _mouseHook, WhMouseLl, _mouseProc, wantMouse);
        ok &= ApplyHook(ref _keyboardHook, WhKeyboardLl, _keyboardProc, wantKeyboard);

        List<TaskCompletionSource<bool>> toComplete;
        lock (_stateGate)
        {
            toComplete = new List<TaskCompletionSource<bool>>(_pendingApply);
            _pendingApply.Clear();
        }
        foreach (var completion in toComplete)
        {
            completion.TrySetResult(ok);
        }
    }

    private void FailPendingApplies()
    {
        List<TaskCompletionSource<bool>> toComplete;
        lock (_stateGate)
        {
            toComplete = new List<TaskCompletionSource<bool>>(_pendingApply);
            _pendingApply.Clear();
        }
        foreach (var completion in toComplete)
        {
            completion.TrySetResult(false);
        }
    }

    private static bool ApplyHook(ref nint handle, int hookType, NativeMethods.LowLevelHookProc? proc, bool enabled)
    {
        if (!enabled)
        {
            RemoveHook(ref handle);
            return true;
        }
        if (handle != 0 || proc is null)
        {
            return handle != 0;
        }
        var module = NativeMethods.GetModuleHandleW(null);
        var installed = NativeMethods.SetWindowsHookExW(hookType, proc, module, 0);
        Interlocked.Exchange(ref handle, installed);
        return installed != 0;
    }

    private static void RemoveHook(ref nint handle)
    {
        // Atomic claim: the hook thread's own shutdown and a Dispose fallback
        // may race to remove the same hook; exactly one of them wins.
        var claimed = Interlocked.Exchange(ref handle, 0);
        if (claimed == 0)
        {
            return;
        }
        try
        {
            _ = NativeMethods.UnhookWindowsHookEx(claimed);
        }
        catch (Exception exception) when (exception is InvalidOperationException or COMException)
        {
            // Already removed (thread exiting / Windows dropped it): nothing to do.
        }
    }

    // ------------------------------------------------------------------- callbacks

    private const int WmLButtonDown = 0x0201;
    private const int WmLButtonUp = 0x0202;
    private const int WmRButtonDown = 0x0204;
    private const int WmMButtonDown = 0x0207;
    private const int WmMouseWheel = 0x020A;
    private const int WmMouseHWheel = 0x020E;

    private nint LowLevelMouseCallback(int nCode, nint wParam, nint lParam)
    {
        if (nCode >= 0 && lParam != 0)
        {
            var message = (int)wParam;
            if (message is WmLButtonDown or WmLButtonUp)
            {
                if (OnMouseButton is { } handler)
                {
                    try
                    {
                        var x = Marshal.ReadInt32(lParam, 0);
                        var y = Marshal.ReadInt32(lParam, 4);
                        Interlocked.Increment(ref _deliveredMouseCallbacks);
                        handler(message, x, y);
                    }
                    catch (Exception exception)
                    {
                        // A hook procedure must never throw into the system chain.
                        DiagnosticsLog.Log(exception, DiagnosticsLog.DiagnosticsStage.Clipboard);
                    }
                }
            }
            else if (_triggerArmed && IsDismissMouseMessage(message) && OnDismissInput is { } dismiss)
            {
                try
                {
                    Interlocked.Increment(ref _deliveredDismissCallbacks);
                    dismiss();
                }
                catch (Exception exception)
                {
                    DiagnosticsLog.Log(exception, DiagnosticsLog.DiagnosticsStage.Clipboard);
                }
            }
        }
        return NativeMethods.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    private nint LowLevelKeyboardCallback(int nCode, nint wParam, nint lParam)
    {
        if (nCode >= 0 && _triggerArmed && OnDismissInput is { } handler)
        {
            var message = (int)wParam;
            if (message is WmKeyDown or WmSysKeyDown)
            {
                try
                {
                    Interlocked.Increment(ref _deliveredDismissCallbacks);
                    handler();
                }
                catch (Exception exception)
                {
                    DiagnosticsLog.Log(exception, DiagnosticsLog.DiagnosticsStage.Clipboard);
                }
            }
        }
        return NativeMethods.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
    }

    internal static bool IsDismissMouseMessage(int message) => message is
        WmRButtonDown or WmMButtonDown or WmMouseWheel or WmMouseHWheel;

    internal static bool IsMouseButtonMessage(int message) => message is
        0x0201 or 0x0202 or // WM_LBUTTONDOWN / WM_LBUTTONUP
        0x0204 or 0x0205 or // WM_RBUTTONDOWN / WM_RBUTTONUP
        0x0207 or 0x0208 or // WM_MBUTTONDOWN / WM_MBUTTONUP
        0x020B or 0x020C;   // WM_XBUTTONDOWN / WM_XBUTTONUP

    // --------------------------------------------------------------------- dispose

    public void Dispose()
    {
        Thread? thread;
        lock (_stateGate)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            _triggerArmed = false;
            _mouseEnabled = false;
            _keyboardEnabled = false;
            OnMouseButton = null;
            OnDismissInput = null;
            thread = _thread;
        }

        // Dekker fence paired with HookThreadMain(): see comment there.
        Thread.MemoryBarrier();

        if (thread is { IsAlive: true })
        {
            var threadId = Volatile.Read(ref _threadId);
            if (threadId != 0)
            {
                _ = NativeMethods.PostThreadMessageW(threadId, WmQuit, 0, 0);
            }
            // A callback that disposes from the hook thread itself cannot join
            // itself; the thread's own epilogue unhooks in that case.
            // Even when threadId was 0 (thread still starting), join so its
            // early-exit path completes before Dispose() returns.
            if (thread != Thread.CurrentThread && !thread.Join(ShutdownJoinTimeout))
            {
                var lateThreadId = Volatile.Read(ref _threadId);
                if (lateThreadId != 0 && lateThreadId != threadId)
                {
                    _ = NativeMethods.PostThreadMessageW(lateThreadId, WmQuit, 0, 0);
                    _ = thread.Join(TimeSpan.FromMilliseconds(500));
                }
                // Last resort: remove the hooks from here so no callback can
                // reach a disposed host even if the thread is wedged.
                // UnhookWindowsHookEx is legal from any thread.
                RemoveHook(ref _mouseHook);
                RemoveHook(ref _keyboardHook);
            }
        }
        FailPendingApplies();
        _threadReady.Set();
    }

    private static partial class NativeMethods
    {
        internal delegate nint LowLevelHookProc(int nCode, nint wParam, nint lParam);

        [StructLayout(LayoutKind.Sequential)]
        internal struct MsllHookStruct
        {
            public int X;
            public int Y;
            public uint MouseData;
            public uint Flags;
            public uint Time;
            public nint ExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct NativeMessage
        {
            public nint Hwnd;
            public uint Message;
            public nint WParam;
            public nint LParam;
            public uint Time;
            public int X;
            public int Y;
        }

        // SetWindowsHookEx takes a callback: keep the classic DllImport form
        // (the same proven signature App.xaml.cs uses for its own hooks).
        #pragma warning disable SYSLIB1054
        [DllImport("user32.dll", EntryPoint = "SetWindowsHookExW", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern nint SetWindowsHookExW(int idHook, LowLevelHookProc lpfn, nint hMod, uint dwThreadId);

        [DllImport("user32.dll", EntryPoint = "GetMessageW", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern int GetMessageW(out NativeMessage lpMsg, nint hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

        [DllImport("user32.dll", EntryPoint = "PeekMessageW", CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool PeekMessageW(out NativeMessage lpMsg, nint hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);

        [DllImport("user32.dll", EntryPoint = "DispatchMessageW", CharSet = CharSet.Unicode)]
        internal static extern nint DispatchMessageW(in NativeMessage lpMsg);
        #pragma warning restore SYSLIB1054

        [LibraryImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool UnhookWindowsHookEx(nint hhk);

        [LibraryImport("user32.dll")]
        internal static partial nint CallNextHookEx(nint hhk, int nCode, nint wParam, nint lParam);

        [LibraryImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool PostThreadMessageW(uint idThread, uint msg, nint wParam, nint lParam);

        [LibraryImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool TranslateMessage(in NativeMessage lpMsg);

        [LibraryImport("kernel32.dll")]
        internal static partial uint GetCurrentThreadId();

        [LibraryImport("kernel32.dll", EntryPoint = "GetModuleHandleW", StringMarshalling = StringMarshalling.Utf16)]
        internal static partial nint GetModuleHandleW(string? lpModuleName);
    }
}
