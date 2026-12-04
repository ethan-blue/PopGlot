using System;
using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PopGlot.Windows.Services;

/// <summary>
/// Frame-throttled incremental text stream coalescer (~55 ms cadence).
/// Accumulates contiguous incoming deltas in a StringBuilder so neither the
/// stream pump nor intermediate flush ticks materialize full-document snapshots.
/// Only emits a full snapshot on reset, offset gap, or explicit resync request.
/// </summary>
internal sealed class IncrementalStreamCoalescer : IDisposable
{
    private readonly Action<Action> _dispatch;
    private readonly Action<object> _send;
    private readonly double _intervalMs;
    private readonly object _gate = new();
    private readonly StringBuilder _pendingDelta = new();
    private readonly CancellationTokenSource _cts;
    private readonly CancellationToken _token;

    private bool _disposed;
    private bool _flushScheduled;
    private bool _hasPending;
    private bool _pendingSnapshot;
    private bool _metadataSent;
    private long _sentOffset;
    private long _expectedInputOffset;
    private long _seq;
    private long _lastDispatchTicks;
    private Func<string>? _snapshotTextFactory;
    private Func<bool, long, string, long, object>? _snapshotMessageFactory;
    private Func<string, long, long, long, bool, object>? _deltaMessageFactory;
    private bool _pendingRunning = true;

    public IncrementalStreamCoalescer(
        Action<Action> dispatch,
        Action<object> send,
        CancellationToken cancellationToken,
        double intervalMs = 55)
    {
        _dispatch = dispatch;
        _send = send;
        _intervalMs = intervalMs;
        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _token = _cts.Token;
    }

    internal long SnapshotBuildCount { get; private set; }
    internal long DeltaFlushCount { get; private set; }

    public void EnqueueDelta(
        string delta,
        long startOffset,
        Func<string> snapshotTextFactory,
        Func<string, long, long, long, bool, object> deltaMessageFactory,
        Func<bool, long, string, long, object> snapshotMessageFactory,
        bool running = true)
    {
        if (string.IsNullOrEmpty(delta))
        {
            return;
        }

        object? payloadToDispatch = null;
        var scheduleFlush = false;
        long delayMs = 0;

        lock (_gate)
        {
            if (_disposed || _cts.IsCancellationRequested)
            {
                return;
            }

            _snapshotTextFactory = snapshotTextFactory;
            _deltaMessageFactory = deltaMessageFactory;
            _snapshotMessageFactory = snapshotMessageFactory;
            _pendingRunning = running;

            if (!_pendingSnapshot && startOffset == _expectedInputOffset)
            {
                _pendingDelta.Append(delta);
                _expectedInputOffset += delta.Length;
            }
            else
            {
                // Offset discontinuity (e.g., segment separator or reset): fall back
                // once to an authoritative snapshot so the receiver realigns cleanly.
                _pendingDelta.Clear();
                _pendingSnapshot = true;
                _expectedInputOffset = startOffset + delta.Length;
            }

            _hasPending = true;
            PrepareFlushLocked(immediate: false, out payloadToDispatch, out scheduleFlush, out delayMs);
        }

        CompleteEnqueue(payloadToDispatch, scheduleFlush, delayMs);
    }

    public void FlushImmediateSnapshot(
        string fullText,
        bool running,
        Func<bool, long, string, long, object> snapshotMessageFactory)
    {
        object? payloadToDispatch;
        lock (_gate)
        {
            if (_disposed || _cts.IsCancellationRequested)
            {
                return;
            }

            var safeText = fullText ?? string.Empty;
            _pendingDelta.Clear();
            _pendingSnapshot = true;
            _pendingRunning = running;
            _expectedInputOffset = safeText.Length;
            _snapshotTextFactory = () => safeText;
            _snapshotMessageFactory = snapshotMessageFactory;
            _hasPending = true;
            PrepareFlushLocked(immediate: true, out payloadToDispatch, out _, out _);
        }

        if (payloadToDispatch is not null)
        {
            DispatchPayload(payloadToDispatch);
        }
    }

    public void RequestResync()
    {
        object? payloadToDispatch;
        lock (_gate)
        {
            if (_disposed || _cts.IsCancellationRequested ||
                _snapshotTextFactory is null || _snapshotMessageFactory is null)
            {
                return;
            }

            _pendingDelta.Clear();
            _pendingSnapshot = true;
            _hasPending = true;
            PrepareFlushLocked(immediate: true, out payloadToDispatch, out _, out _);
        }

        if (payloadToDispatch is not null)
        {
            DispatchPayload(payloadToDispatch);
        }
    }

    public void Complete()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _hasPending = false;
            _pendingDelta.Clear();
            _pendingSnapshot = false;
            _flushScheduled = false;
            try { _cts.Cancel(); } catch (ObjectDisposedException) { }
            _cts.Dispose();
        }
    }

    public void Dispose() => Complete();

    private void PrepareFlushLocked(
        bool immediate,
        out object? payloadToDispatch,
        out bool scheduleFlush,
        out long delayMs)
    {
        payloadToDispatch = null;
        scheduleFlush = false;
        delayMs = 0;

        var now = Stopwatch.GetTimestamp();
        var elapsedMs = _lastDispatchTicks == 0
            ? _intervalMs
            : Stopwatch.GetElapsedTime(_lastDispatchTicks, now).TotalMilliseconds;

        if (immediate || (!_flushScheduled && elapsedMs >= _intervalMs))
        {
            _lastDispatchTicks = now;
            payloadToDispatch = BuildPendingPayloadLocked();
            return;
        }

        if (!_flushScheduled)
        {
            _flushScheduled = true;
            scheduleFlush = true;
            delayMs = Math.Max(10, (long)Math.Ceiling(_intervalMs - Math.Max(0, elapsedMs)));
        }
    }

    private object? BuildPendingPayloadLocked()
    {
        if (!_hasPending)
        {
            return null;
        }
        _hasPending = false;

        if (_pendingSnapshot)
        {
            _pendingSnapshot = false;
            _pendingDelta.Clear();
            var fullText = _snapshotTextFactory?.Invoke() ?? string.Empty;
            var seq = ++_seq;
            _sentOffset = fullText.Length;
            _expectedInputOffset = fullText.Length;
            _metadataSent = true;
            SnapshotBuildCount++;
            return _snapshotMessageFactory?.Invoke(_pendingRunning, seq, fullText, _sentOffset);
        }

        if (_pendingDelta.Length == 0 || _deltaMessageFactory is null)
        {
            return null;
        }

        var delta = _pendingDelta.ToString();
        _pendingDelta.Clear();
        var offset = _sentOffset;
        _sentOffset += delta.Length;
        var nextSeq = ++_seq;
        var includeMeta = !_metadataSent;
        _metadataSent = true;
        DeltaFlushCount++;
        return _deltaMessageFactory(delta, offset, _sentOffset, nextSeq, includeMeta);
    }

    private void CompleteEnqueue(object? payloadToDispatch, bool scheduleFlush, long delayMs)
    {
        if (payloadToDispatch is not null)
        {
            DispatchPayload(payloadToDispatch);
            return;
        }

        if (!scheduleFlush)
        {
            return;
        }

        var token = _token;
        _ = Task.Delay((int)delayMs, token).ContinueWith(_ =>
        {
            object? toSend = null;
            lock (_gate)
            {
                _flushScheduled = false;
                if (!_disposed && !token.IsCancellationRequested && _hasPending)
                {
                    _lastDispatchTicks = Stopwatch.GetTimestamp();
                    toSend = BuildPendingPayloadLocked();
                }
            }
            if (toSend is not null)
            {
                DispatchPayload(toSend);
            }
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private void DispatchPayload(object payload)
    {
        if (_cts.IsCancellationRequested) return;
        _dispatch(() =>
        {
            if (!_cts.IsCancellationRequested)
            {
                _send(payload);
            }
        });
    }
}
