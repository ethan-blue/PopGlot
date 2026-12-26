using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Text;
using Sdcb.SimdPaddleOCR;
using Sdcb.SimdPaddleOCR.Models.ChineseV6Tiny;

namespace PopGlot.Windows.Services;

/// <summary>
/// Built-in offline bilingual OCR backed by pure .NET 10 SIMD PP-OCRv6
/// (Chinese Simplified/Traditional + English + Japanese + Latin + numbers).
/// Requires zero Windows OCR language packs and zero native binaries.
/// </summary>
internal static class LocalPaddleOcrService
{
    private const int PaddingPx = 16;
    private const int MaxUpscaledEdge = 2048;
    private const long LoadFailureCooldownMs = 60_000;

    private static readonly SemaphoreSlim EngineGate = new(1, 1);
    private static PaddleOcrAll? _engine;
    private static long _loadFailedUntilTick;
    private static long _lastUsedTick;

    private static bool IsInFailureCooldown =>
        Environment.TickCount64 < Volatile.Read(ref _loadFailedUntilTick);

    /// <summary>Built-in PP-OCRv6 model is embedded in the app assembly and always ready offline (auto-retries after transient load failure cooldown).</summary>
    public static bool IsAvailable => !IsInFailureCooldown;

    /// <summary>True when the PP-OCRv6 engine is currently resident in memory.</summary>
    internal static bool IsLoaded => Volatile.Read(ref _engine) is not null;

    /// <summary>
    /// Releases the cached PP-OCRv6 engine and ONNX buffers once it has been
    /// idle for at least <paramref name="idleThreshold"/>. Non-blocking: skips
    /// cleanly if recognition is currently running.
    /// </summary>
    internal static bool UnloadIfIdle(TimeSpan idleThreshold)
    {
        if (Volatile.Read(ref _engine) is null)
        {
            return false;
        }
        var thresholdMs = (long)Math.Max(0, idleThreshold.TotalMilliseconds);
        if (Environment.TickCount64 - Volatile.Read(ref _lastUsedTick) < thresholdMs)
        {
            return false;
        }
        if (!EngineGate.Wait(0))
        {
            return false;
        }
        try
        {
            var current = _engine;
            if (current is null)
            {
                return false;
            }
            if (Environment.TickCount64 - Volatile.Read(ref _lastUsedTick) < thresholdMs)
            {
                return false;
            }
            Volatile.Write(ref _engine, null);
            (current as IDisposable)?.Dispose();
            return true;
        }
        finally
        {
            EngineGate.Release();
        }
    }

    /// <summary>
    /// Languages natively covered by the embedded PP-OCRv6 Chinese+Latin+Japanese model.
    /// Scripts outside this set (e.g. Korean, Russian, Arabic) prefer an installed Windows
    /// OCR pack for that script when available, falling back here otherwise.
    /// </summary>
    public static bool PrefersWindowsPackForSource(string? normalizedSourceLanguage)
    {
        if (string.IsNullOrWhiteSpace(normalizedSourceLanguage) ||
            normalizedSourceLanguage == LanguageCatalog.Auto)
        {
            return false;
        }
        var primary = normalizedSourceLanguage.Split('-')[0].ToLowerInvariant();
        return primary is "ko" or "ru" or "ar" or "th" or "he" or "el" or "hi" or "uk";
    }

    public static async Task<(string Text, int UsedScale, int Attempts, int ElapsedMs)?> TryRecognizeAsync(
        byte[] imageBytes,
        double? estimatedLineHeightPx,
        CancellationToken cancellationToken)
    {
        if (IsInFailureCooldown || imageBytes is null || imageBytes.Length == 0)
        {
            return null;
        }

        var sw = System.Diagnostics.Stopwatch.StartNew();
        await EngineGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var engine = await EnsureEngineLoadedAsync(cancellationToken).ConfigureAwait(false);
            if (engine is null)
            {
                return null;
            }
            Volatile.Write(ref _lastUsedTick, Environment.TickCount64);

            return await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var ms = new MemoryStream(imageBytes, writable: false);
                using var source = new Bitmap(ms);
                return RecognizeCore(engine, source, estimatedLineHeightPx, sw, cancellationToken);
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            if (Volatile.Read(ref _engine) is not null)
            {
                Volatile.Write(ref _lastUsedTick, Environment.TickCount64);
            }
            EngineGate.Release();
        }
    }

    /// <summary>
    /// Same recognition as <see cref="TryRecognizeAsync(byte[], double?, CancellationToken)"/>
    /// but consumes a decoded <see cref="Bitmap"/> directly — the output of
    /// <c>ScreenCaptureService.CropBitmap</c> — so a screenshot translation
    /// through the built-in engine performs ZERO PNG encode/decode. The caller
    /// keeps ownership of <paramref name="source"/> and disposes it; it is
    /// only read, never mutated, so one crop can be shared with a parallel
    /// vision-model upload that still needs the PNG.
    /// </summary>
    public static async Task<(string Text, int UsedScale, int Attempts, int ElapsedMs)?> TryRecognizeBitmapAsync(
        Bitmap source,
        double? estimatedLineHeightPx,
        CancellationToken cancellationToken)
    {
        if (IsInFailureCooldown || source is null || source.Width <= 0 || source.Height <= 0)
        {
            return null;
        }

        var sw = System.Diagnostics.Stopwatch.StartNew();
        await EngineGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var engine = await EnsureEngineLoadedAsync(cancellationToken).ConfigureAwait(false);
            if (engine is null)
            {
                return null;
            }
            Volatile.Write(ref _lastUsedTick, Environment.TickCount64);

            return await Task.Run(() => RecognizeCore(engine, source, estimatedLineHeightPx, sw, cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            if (Volatile.Read(ref _engine) is not null)
            {
                Volatile.Write(ref _lastUsedTick, Environment.TickCount64);
            }
            EngineGate.Release();
        }
    }

    private static (string Text, int UsedScale, int Attempts, int ElapsedMs) RecognizeCore(
        PaddleOcrAll engine,
        Bitmap source,
        double? estimatedLineHeightPx,
        System.Diagnostics.Stopwatch sw,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var initialScale = ChooseInitialScale(source.Width, source.Height, estimatedLineHeightPx);
        var attempts = 1;
        var usedScale = initialScale;
        var text = RunOnPreparedBitmap(engine, source, initialScale);

        // If a tight or tiny-font capture yielded nothing at 1x, retry once at 2x.
        if (string.IsNullOrWhiteSpace(text) && initialScale == 1 &&
            CanScale(source.Width, source.Height, 2))
        {
            cancellationToken.ThrowIfCancellationRequested();
            attempts++;
            usedScale = 2;
            text = RunOnPreparedBitmap(engine, source, 2);
        }

        sw.Stop();
        return (text, usedScale, attempts, (int)sw.Elapsed.TotalMilliseconds);
    }

    private static async Task<PaddleOcrAll?> EnsureEngineLoadedAsync(CancellationToken cancellationToken)
    {
        if (_engine is not null)
        {
            return _engine;
        }
        if (IsInFailureCooldown)
        {
            return null;
        }
        try
        {
            var options = new PaddleOcrOptions
            {
                Detector = new PaddleOcrDetectorOptions
                {
                    Backend = OcrBackend.Cpu,
                    MaxPooledSessions = 0,
                },
                Classifier = new PaddleOcrClassifierOptions
                {
                    Backend = OcrBackend.Cpu,
                    MaxPooledSessions = 0,
                },
                Recognizer = new PaddleOcrRecognizerOptions
                {
                    Backend = OcrBackend.Cpu,
                    MaxPooledSessions = 0,
                },
                DetIntraOpThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4),
                LineWorkerCount = Math.Clamp(Environment.ProcessorCount / 2, 1, 2),
            };
            var loaded = await PaddleOcrAll
                .LoadAsync(ChineseV6TinyModels.Default, options, cancellationToken)
                .ConfigureAwait(false);
            Volatile.Write(ref _engine, loaded);
            Volatile.Write(ref _loadFailedUntilTick, 0);
            Volatile.Write(ref _lastUsedTick, Environment.TickCount64);
            return loaded;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            Volatile.Write(ref _loadFailedUntilTick, Environment.TickCount64 + LoadFailureCooldownMs);
            return null;
        }
    }

    internal static int ChooseInitialScale(int width, int height, double? estimatedLineHeightPx)
    {
        if (!CanScale(width, height, 2))
        {
            return 1;
        }
        if (height < 64 || (estimatedLineHeightPx is > 0 and < 18))
        {
            return 2;
        }
        return 1;
    }

    private static bool CanScale(int width, int height, int factor) =>
        width > 0 && height > 0 && Math.Max(width, height) * factor <= MaxUpscaledEdge;

    private static string RunOnPreparedBitmap(PaddleOcrAll engine, Bitmap source, int scale)
    {
        using var prepared = PrepareBitmapWithPadding(source, scale);
        var rect = new System.Drawing.Rectangle(0, 0, prepared.Width, prepared.Height);
        var data = prepared.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            unsafe
            {
                var span = new ReadOnlySpan<byte>((byte*)data.Scan0, data.Stride * prepared.Height);
                var result = engine.Run(
                    span,
                    prepared.Width,
                    prepared.Height,
                    data.Stride,
                    ImagePixelFormat.Bgra32);
                return FormatResultText(result);
            }
        }
        finally
        {
            prepared.UnlockBits(data);
        }
    }

    /// <summary>
    /// Renders the screenshot onto a 32bpp ARGB canvas with optional bicubic
    /// upscaling and edge-matched padding so DBNet never clips characters
    /// touching the screenshot border (light mode and dark mode alike).
    /// </summary>
    private static Bitmap PrepareBitmapWithPadding(Bitmap source, int scale)
    {
        var scaledW = Math.Max(1, source.Width * scale);
        var scaledH = Math.Max(1, source.Height * scale);
        var pad = PaddingPx;
        var borderColor = SampleBorderColor(source);

        var target = new Bitmap(scaledW + pad * 2, scaledH + pad * 2, PixelFormat.Format32bppArgb);
        using var graphics = Graphics.FromImage(target);
        graphics.Clear(borderColor);
        graphics.InterpolationMode = scale > 1
            ? InterpolationMode.HighQualityBicubic
            : InterpolationMode.NearestNeighbor;
        graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
        graphics.CompositingQuality = CompositingQuality.HighQuality;
        graphics.DrawImage(source, new System.Drawing.Rectangle(pad, pad, scaledW, scaledH));
        return target;
    }

    private static System.Drawing.Color SampleBorderColor(Bitmap bitmap)
    {
        var maxX = Math.Max(0, bitmap.Width - 1);
        var maxY = Math.Max(0, bitmap.Height - 1);
        var samples = new[]
        {
            bitmap.GetPixel(0, 0),
            bitmap.GetPixel(maxX, 0),
            bitmap.GetPixel(0, maxY),
            bitmap.GetPixel(maxX, maxY),
        };
        int r = 0, g = 0, b = 0;
        foreach (var c in samples)
        {
            r += c.R;
            g += c.G;
            b += c.B;
        }
        return System.Drawing.Color.FromArgb(255, r / samples.Length, g / samples.Length, b / samples.Length);
    }

    private static string FormatResultText(PaddleOcrResult result)
    {
        var lines = result.Lines;
        if (lines is null || lines.Length == 0)
        {
            return (result.Text ?? string.Empty).Trim();
        }

        // Preserve natural reading order: top-to-bottom rows, left-to-right within the same visual row.
        var items = new List<(string Text, double MinX, double MaxX, double CenterY, double Height)>(lines.Length);
        foreach (var line in lines)
        {
            var text = line.Text?.Trim();
            if (string.IsNullOrEmpty(text))
            {
                continue;
            }
            var box = line.Box;
            var minX = Math.Min(Math.Min(box.X1, box.X2), Math.Min(box.X3, box.X4));
            var maxX = Math.Max(Math.Max(box.X1, box.X2), Math.Max(box.X3, box.X4));
            var minY = Math.Min(Math.Min(box.Y1, box.Y2), Math.Min(box.Y3, box.Y4));
            var maxY = Math.Max(Math.Max(box.Y1, box.Y2), Math.Max(box.Y3, box.Y4));
            var height = Math.Max(1.0, maxY - minY);
            items.Add((text, minX, maxX, (minY + maxY) * 0.5, height));
        }

        if (items.Count == 0)
        {
            return string.Empty;
        }

        items.Sort((a, b) => a.CenterY.CompareTo(b.CenterY));

        var rows = new List<List<(string Text, double MinX, double MaxX, double CenterY, double Height)>>();
        foreach (var item in items)
        {
            if (rows.Count > 0)
            {
                var lastRow = rows[^1];
                var rowCenterY = lastRow.Average(x => x.CenterY);
                var rowHeight = lastRow.Average(x => x.Height);
                var tolerance = Math.Max(rowHeight, item.Height) * 0.55;
                if (Math.Abs(item.CenterY - rowCenterY) <= tolerance)
                {
                    lastRow.Add(item);
                    continue;
                }
            }
            rows.Add([item]);
        }

        var sb = new StringBuilder();
        for (var r = 0; r < rows.Count; r++)
        {
            var row = rows[r];
            row.Sort((a, b) => a.MinX.CompareTo(b.MinX));
            if (r > 0)
            {
                sb.Append('\n');
            }
            for (var c = 0; c < row.Count; c++)
            {
                var part = row[c].Text;
                if (c > 0 && sb.Length > 0)
                {
                    var prevChar = sb[^1];
                    var nextChar = part[0];
                    if (!WindowsOcrService.IsCjk(prevChar) || !WindowsOcrService.IsCjk(nextChar))
                    {
                        sb.Append(' ');
                    }
                }
                sb.Append(part);
            }
        }
        return sb.ToString().Trim();
    }
}
