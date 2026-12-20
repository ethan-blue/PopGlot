using System;
using System.Buffers;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace PopGlot.Windows.Services;

/// <summary>
/// Stream state lifecycle for translation streaming sessions.
/// </summary>
public enum TranslationStreamState
{
    Active = 0,
    Completed = 1,
    Aborted = 2,
    Reset = 3,
    Disposed = 4,
}

/// <summary>
/// Event types emitted or tracked by the translation streaming buffer.
/// </summary>
public enum TranslationStreamEventType
{
    TextDelta = 0,
    Reset = 1,
    Completed = 2,
    Aborted = 3,
    Error = 4,
}

/// <summary>
/// A lightweight representation of a stream event.
/// </summary>
public readonly record struct TranslationStreamEvent(
    TranslationStreamEventType Type,
    string? Text = null,
    string? ErrorMessage = null,
    long DeltaIndex = 0);

/// <summary>
/// Snapshot result returned when draining pending delta chunks.
/// </summary>
public readonly record struct TranslationStreamDrainBatch(
    string Text,
    long DeltaCount,
    long AccumulatedCharCount,
    long FlushIndex,
    TranslationStreamState State,
    bool HasMore);

/// <summary>
/// Thread-safe, bounded streaming buffer and session event component for translation deltas.
/// <para>
/// Complexity contract (T16: stated honestly against input size):
/// - TryAppend / TryAppendUtf8 append to a pending StringBuilder under a short
///   lock. Appending k characters costs O(k) work and allocates as the builder
///   grows — "O(1)" only in the amortized per-call sense for small deltas, not
///   in bytes copied.
/// - Drain copies the pending text out (O(pending) allocation per drain); the
///   accumulated-text cache is rebuilt whenever pending is merged, so total
///   work over a stream is quadratic in the number of merge points, not O(1).
///   Callers drain when <see cref="WaitForDataOrEndAsync"/> wakes them and
///   coalesce bursts on a frame cadence instead of draining per-delta.
/// - Lock hold times are bounded by one append or one copy — no long
///   critical sections — but this is a lock-based structure, not lock-free.
/// - Never drops characters silently; hard character/byte limits with abort
///   return values for native backpressure signaling.
/// - Consumer can periodically and atomically Drain pending deltas; final drain guarantees zero tail loss.
/// - SessionId, RequestId, and Epoch fencing to prevent stale stream pollution.
/// - High-precision metrics: delta count, char count, byte count, flush count, first-delta timestamp / TTFT calculation.
/// - Idempotent Complete / Abort / Reset / Dispose lifecycle.
/// </para>
/// </summary>
public sealed class TranslationStreamBuffer : IDisposable
{
    public const long DefaultMaxChars = 1_000_000;
    public const long DefaultMaxBytes = 4 * 1024 * 1024; // 4MB

    private readonly object _lock = new();
    private readonly StringBuilder _pendingBuilder;
    private readonly StringBuilder _accumulatedBuilder;
    private string? _accumulatedCache;

    private TranslationStreamState _state = TranslationStreamState.Active;
    private string? _abortReason;

    private long _deltaCount;
    private long _charCount;
    private long _byteCount;
    private long _flushCount;
    private long _drainedCharCount;
    private long _firstDeltaTimestampTicks;

    // ---- Event-driven wake-up (Wave 1B) -----------------------------------
    // The coordinator used to poll this buffer every 40 ms; a delta landing
    // 1 ms after a tick waited 39 ms to be shown. Waiters now register one
    // coalesced TaskCompletionSource; every state change (append, terminal)
    // completes it under the same lock, so the pump wakes immediately.
    // RunContinuationsAsynchronously keeps the woken pump off the appending
    // (native callback) thread. Drain does NOT signal: it never makes new
    // text visible. Reset does signal, because it invalidates what a parked
    // waiter was waiting for (the waiter re-evaluates and parks again).
    private TaskCompletionSource<bool>? _dataSignal;

    /// <summary>
    /// Completes when the buffer has pending text or has left the Active
    /// state (Completed / Aborted / Reset / Disposed), or when
    /// <paramref name="cancellationToken"/> fires. Returns true when the
    /// wake-up came from the buffer, false on cancellation. Never throws for
    /// a terminal-state buffer: a waiter on a finished buffer returns at once
    /// so the caller can fall through to its completion await.
    /// </summary>
    /// <remarks>
    /// Callers must still drain and re-check state after the await: this is a
    /// signal, not a delivery guarantee. Multiple waiters all observe the same
    /// completion (coalesced); a waiter that arrives after the change returns
    /// synchronously-completed.
    /// </remarks>
    public Task<bool> WaitForDataOrEndAsync(CancellationToken cancellationToken)
    {
        Task<bool> waitTask;
        lock (_lock)
        {
            if (_state != TranslationStreamState.Active || _pendingBuilder.Length > 0)
            {
                return Task.FromResult(true);
            }
            _dataSignal ??= new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            waitTask = _dataSignal.Task;
        }
        if (!cancellationToken.CanBeCanceled)
        {
            return waitTask;
        }
        return WaitWithCancellationAsync(waitTask, cancellationToken);
    }

    private static async Task<bool> WaitWithCancellationAsync(Task<bool> waitTask, CancellationToken cancellationToken)
    {
        var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using (cancellationToken.Register(static state => ((TaskCompletionSource<bool>)state!).TrySetResult(true), cancelled))
        {
            // Observe a faulted buffer signal so it can never surface as an
            // UnobservedTaskException; the boolean tells the two apart.
            var completed = await Task.WhenAny(waitTask, cancelled.Task).ConfigureAwait(false);
            return completed == waitTask && waitTask.Status == TaskStatus.RanToCompletion;
        }
    }

    /// <summary>Completes the pending signal (if any) and clears it. Caller holds <see cref="_lock"/>.</summary>
    private void SignalDataOrEndUnlocked()
    {
        var signal = _dataSignal;
        if (signal is not null)
        {
            _dataSignal = null;
            signal.TrySetResult(true);
        }
    }

    public string SessionId { get; }
    public string RequestId { get; }
    public long Epoch { get; }
    public long MaxChars { get; }
    public long MaxBytes { get; }

    public TranslationStreamBuffer(
        string sessionId,
        string? requestId = null,
        long epoch = 0,
        long maxChars = DefaultMaxChars,
        long maxBytes = DefaultMaxBytes)
    {
        SessionId = sessionId ?? string.Empty;
        RequestId = requestId ?? string.Empty;
        Epoch = epoch;
        MaxChars = maxChars > 0 ? maxChars : DefaultMaxChars;
        MaxBytes = maxBytes > 0 ? maxBytes : DefaultMaxBytes;

        _pendingBuilder = new StringBuilder(256);
        _accumulatedBuilder = new StringBuilder(256);
    }

    public TranslationStreamState State
    {
        get { lock (_lock) return _state; }
    }

    public string? AbortReason
    {
        get { lock (_lock) return _abortReason; }
    }

    public bool IsActive
    {
        get { lock (_lock) return _state == TranslationStreamState.Active; }
    }

    public bool IsCompleted
    {
        get { lock (_lock) return _state == TranslationStreamState.Completed; }
    }

    public bool IsAborted
    {
        get { lock (_lock) return _state == TranslationStreamState.Aborted; }
    }

    public bool IsDisposed
    {
        get { lock (_lock) return _state == TranslationStreamState.Disposed; }
    }

    public long DeltaCount
    {
        get { lock (_lock) return _deltaCount; }
    }

    public long CharCount
    {
        get { lock (_lock) return _charCount; }
    }

    public long ByteCount
    {
        get { lock (_lock) return _byteCount; }
    }

    public long FlushCount
    {
        get { lock (_lock) return _flushCount; }
    }

    public bool HasFirstDelta
    {
        get { lock (_lock) return _firstDeltaTimestampTicks > 0; }
    }

    public long FirstDeltaTimestampTicks
    {
        get { lock (_lock) return _firstDeltaTimestampTicks; }
    }

    public int PendingCharCount
    {
        get { lock (_lock) return _pendingBuilder.Length; }
    }

    public bool HasPending
    {
        get { lock (_lock) return _pendingBuilder.Length > 0; }
    }

    /// <summary>
    /// Checks whether this buffer matches the specified session and epoch fence.
    /// </summary>
    public bool IsSessionMatch(string sessionId, long epoch)
    {
        return string.Equals(SessionId, sessionId, StringComparison.Ordinal) && Epoch == epoch;
    }

    /// <summary>
    /// Synchronously appends string delta. Returns false if stream is closed or hard limits are exceeded.
    /// Safe for native callback invocation: the lock is held only for this
    /// append (O(delta length) work, allocation as the builder grows).
    /// </summary>
    public bool TryAppend(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            lock (_lock)
            {
                return _state == TranslationStreamState.Active;
            }
        }

        return TryAppend(text.AsSpan());
    }

    /// <summary>
    /// Synchronously appends character span. Returns false if stream is closed or hard limits are exceeded.
    /// The call itself allocates nothing; the underlying builder still grows
    /// by the appended length under a short lock.
    /// </summary>
    public bool TryAppend(ReadOnlySpan<char> chars)
    {
        if (chars.IsEmpty)
        {
            lock (_lock)
            {
                return _state == TranslationStreamState.Active;
            }
        }

        int byteCount = Encoding.UTF8.GetByteCount(chars);
        return TryAppendCore(chars, byteCount);
    }

    /// <summary>
    /// Synchronously appends UTF-8 bytes span directly. Returns false if stream is closed or hard limits are exceeded.
    /// Small conversions use stackalloc; the lock is held only for the
    /// append itself.
    /// </summary>
    public bool TryAppendUtf8(ReadOnlySpan<byte> utf8)
    {
        if (utf8.IsEmpty)
        {
            lock (_lock)
            {
                return _state == TranslationStreamState.Active;
            }
        }

        int charCount = Encoding.UTF8.GetCharCount(utf8);
        if (charCount <= 256)
        {
            Span<char> chars = stackalloc char[charCount];
            Encoding.UTF8.GetChars(utf8, chars);
            return TryAppendCore(chars, utf8.Length);
        }
        else
        {
            char[] rented = ArrayPool<char>.Shared.Rent(charCount);
            try
            {
                int written = Encoding.UTF8.GetChars(utf8, rented);
                return TryAppendCore(rented.AsSpan(0, written), utf8.Length);
            }
            finally
            {
                ArrayPool<char>.Shared.Return(rented);
            }
        }
    }

    /// <summary>
    /// Synchronously appends UTF-8 bytes from native unmanaged pointer.
    /// Safe for direct FFI callback usage.
    /// </summary>
    public unsafe bool TryAppendUtf8(IntPtr utf8Ptr, int byteLen)
    {
        if (utf8Ptr == IntPtr.Zero || byteLen <= 0)
        {
            lock (_lock)
            {
                return _state == TranslationStreamState.Active;
            }
        }

        var span = new ReadOnlySpan<byte>((void*)utf8Ptr, byteLen);
        return TryAppendUtf8(span);
    }

    private bool TryAppendCore(ReadOnlySpan<char> chars, int byteCount)
    {
        lock (_lock)
        {
            if (_state != TranslationStreamState.Active)
            {
                return false;
            }

            if (_charCount + chars.Length > MaxChars || _byteCount + byteCount > MaxBytes)
            {
                _state = TranslationStreamState.Aborted;
                _abortReason = $"Hard limit exceeded (maxChars={MaxChars}, maxBytes={MaxBytes})";
                SignalDataOrEndUnlocked();
                return false;
            }

            if (_firstDeltaTimestampTicks == 0)
            {
                _firstDeltaTimestampTicks = Stopwatch.GetTimestamp();
            }

            _pendingBuilder.Append(chars);
            _accumulatedBuilder.Append(chars);
            // Invalidate the lazy snapshot so GetAccumulatedText rebuilds it.
            _accumulatedCache = null;
            _deltaCount++;
            _charCount += chars.Length;
            _byteCount += byteCount;
            SignalDataOrEndUnlocked();
            return true;
        }
    }

    /// <summary>
    /// Atomically drains and clears all pending text accumulated since last drain.
    /// Returns string.Empty if no new text is pending.
    /// </summary>
    public string DrainText()
    {
        lock (_lock)
        {
            if (_pendingBuilder.Length == 0)
            {
                return string.Empty;
            }

            string text = _pendingBuilder.ToString();
            _pendingBuilder.Clear();
            _flushCount++;
            return text;
        }
    }

    /// <summary>
    /// Tries to drain pending text atomically. Returns true if pending text was present.
    /// </summary>
    public bool TryDrain(out string text)
    {
        return TryDrainIncremental(out text, out _, out _);
    }

    /// <summary>
    /// Atomically drains pending delta text along with its starting UTF-16 character
    /// offset and the resulting total drained character count, without materializing
    /// an accumulated full-text snapshot.
    /// </summary>
    public bool TryDrainIncremental(out string delta, out long startCharOffset, out long totalCharCount)
    {
        lock (_lock)
        {
            if (_pendingBuilder.Length == 0)
            {
                delta = string.Empty;
                startCharOffset = _drainedCharCount;
                totalCharCount = _charCount;
                return false;
            }

            startCharOffset = _drainedCharCount;
            delta = _pendingBuilder.ToString();
            _pendingBuilder.Clear();
            _flushCount++;
            _drainedCharCount += delta.Length;
            totalCharCount = _drainedCharCount;
            return true;
        }
    }

    /// <summary>
    /// Drains pending text and returns full batch metadata.
    /// </summary>
    public TranslationStreamDrainBatch DrainBatch()
    {
        lock (_lock)
        {
            string text = _pendingBuilder.Length > 0 ? _pendingBuilder.ToString() : string.Empty;
            if (text.Length > 0)
            {
                _pendingBuilder.Clear();
                _flushCount++;
            }

            return new TranslationStreamDrainBatch(
                Text: text,
                DeltaCount: _deltaCount,
                AccumulatedCharCount: _charCount,
                FlushIndex: _flushCount,
                State: _state,
                HasMore: _state == TranslationStreamState.Active || _pendingBuilder.Length > 0);
        }
    }

    /// <summary>
    /// Returns the full accumulated text received so far across all deltas in this session.
    /// </summary>
    internal string GetAccumulatedPrefix(long length)
    {
        lock (_lock) return _accumulatedBuilder.ToString(0, checked((int)length));
    }

    public string GetAccumulatedText()
    {
        lock (_lock)
        {
            // The 40ms pump calls this every tick even when nothing new
            // arrived; rebuild only after an append instead of copying the
            // full accumulated string (up to MaxChars) under the lock.
            return _accumulatedCache ??= _accumulatedBuilder.ToString();
        }
    }

    /// <summary>
    /// Calculates Time-To-First-Token (TTFT) duration from caller's request start timestamp (Stopwatch ticks).
    /// Returns null if no delta has arrived yet.
    /// </summary>
    public TimeSpan? GetTtft(long startTimestampTicks)
    {
        lock (_lock)
        {
            if (_firstDeltaTimestampTicks <= 0 || startTimestampTicks <= 0)
            {
                return null;
            }

            if (_firstDeltaTimestampTicks < startTimestampTicks)
            {
                return TimeSpan.Zero;
            }

            return Stopwatch.GetElapsedTime(startTimestampTicks, _firstDeltaTimestampTicks);
        }
    }

    /// <summary>
    /// Calculates Time-To-First-Token (TTFT) in milliseconds from caller's request start timestamp.
    /// </summary>
    public double? GetTtftMilliseconds(long startTimestampTicks)
    {
        lock (_lock)
        {
            if (_firstDeltaTimestampTicks <= 0 || startTimestampTicks <= 0)
            {
                return null;
            }

            if (_firstDeltaTimestampTicks < startTimestampTicks)
            {
                return 0.0;
            }

            return (_firstDeltaTimestampTicks - startTimestampTicks) * 1000.0 / Stopwatch.Frequency;
        }
    }

    /// <summary>
    /// Marks the stream as successfully completed.
    /// Idempotent. Un-drained pending deltas remain intact for final drain.
    /// </summary>
    public bool Complete()
    {
        lock (_lock)
        {
            if (_state == TranslationStreamState.Active)
            {
                _state = TranslationStreamState.Completed;
                SignalDataOrEndUnlocked();
                return true;
            }

            return false;
        }
    }

    /// <summary>
    /// Marks the stream as aborted with an optional reason.
    /// Idempotent. Pending deltas are retained for partial inspection.
    /// </summary>
    public bool Abort(string? reason = null)
    {
        lock (_lock)
        {
            if (_state is TranslationStreamState.Active or TranslationStreamState.Reset)
            {
                _state = TranslationStreamState.Aborted;
                _abortReason = reason ?? "Stream aborted";
                SignalDataOrEndUnlocked();
                return true;
            }

            return false;
        }
    }

    /// <summary>
    /// Resets the buffer back to Active state and clears all buffers and metrics.
    /// Used for clean state reuse during fallback before delta emission.
    /// </summary>
    public void Reset()
    {
        lock (_lock)
        {
            if (_state == TranslationStreamState.Disposed)
            {
                return;
            }

            // A waiter parked on the previous session must wake: its text is
            // gone and it needs to re-evaluate. (It will find nothing pending
            // and the state Active again, and simply park on a fresh signal.)
            SignalDataOrEndUnlocked();
            _state = TranslationStreamState.Active;
            _abortReason = null;
            _pendingBuilder.Clear();
            _accumulatedBuilder.Clear();
            _accumulatedCache = null;
            _deltaCount = 0;
            _charCount = 0;
            _byteCount = 0;
            _flushCount = 0;
            _drainedCharCount = 0;
            _firstDeltaTimestampTicks = 0;
        }
    }

    /// <summary>
    /// Disposes and cleans up the buffer. Idempotent.
    /// </summary>
    public void Dispose()
    {
        lock (_lock)
        {
            if (_state == TranslationStreamState.Disposed)
            {
                return;
            }

            _state = TranslationStreamState.Disposed;
            SignalDataOrEndUnlocked();
            _pendingBuilder.Clear();
            _accumulatedBuilder.Clear();
            _accumulatedCache = null;
        }
    }
}
