using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Text;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace PopGlot.Windows;

/// <summary>One recognition run: engine used, preprocessing applied, outcome.</summary>
internal sealed record OcrRunTrace(
    string EngineTag,
    bool FellBackFromPreferred,
    int ScaleFactor,
    int Attempts,
    double? EstimatedLineHeightPx,
    int RecognizedLines,
    int ElapsedMs);

/// <summary>
/// Offline recognition through the OCR engine shipped with Windows 10/11.
/// </summary>
/// <remarks>
/// Small text needs help: stock Chinese Windows ships only a zh-Hans pack, and
/// that engine returns nothing for 12-16 px Latin text unless the image is
/// upscaled first (measured: 0% at 1x, 56-100% at 3x). Line height is estimated
/// per capture so multi-line regions are handled correctly, and upscaling never
/// touches captures whose lines are already large — enlarging those makes
/// accuracy worse, not better. Chinese results get their engine-inserted
/// inter-character spaces collapsed; a missing language pack falls back to the
/// profile engine instead of failing the whole request.
/// </remarks>
internal static class WindowsOcrService
{
    /// <summary>Lines below this height (px) benefit from upscaling; above it they do not.</summary>
    internal const double SmallLineHeightPx = 28;

    /// <summary>Upscale target line height; the factor is ceil(target/line) clamped to [1,4].</summary>
    internal const double TargetLineHeightPx = 40;

    internal const int MaxScaleFactor = 4;

    private sealed class TraceHolder
    {
        public OcrRunTrace? Value;
    }

    private static readonly AsyncLocal<TraceHolder?> LastTraceFlow = new();
    private static OcrRunTrace? _lastTraceGlobal;

    /// <summary>Trace of the most recent recognition on this async flow; null before the first run.</summary>
    internal static OcrRunTrace? LastTrace => LastTraceFlow.Value?.Value ?? Volatile.Read(ref _lastTraceGlobal);

    public static bool IsSupported =>
        Services.LocalPaddleOcrService.IsAvailable || OcrEngine.AvailableRecognizerLanguages.Count > 0;

    internal static bool HasEnglishOcrInstalled() =>
        Services.LocalPaddleOcrService.IsAvailable ||
        OcrEngine.AvailableRecognizerLanguages.Any(language =>
            language.LanguageTag.Equals("en", StringComparison.OrdinalIgnoreCase) ||
            language.LanguageTag.StartsWith("en-", StringComparison.OrdinalIgnoreCase) ||
            language.LanguageTag.StartsWith("en_", StringComparison.OrdinalIgnoreCase));

    private static bool HasChineseOcrInstalled() =>
        OcrEngine.AvailableRecognizerLanguages.Any(language =>
            language.LanguageTag.Equals("zh", StringComparison.OrdinalIgnoreCase) ||
            language.LanguageTag.StartsWith("zh-", StringComparison.OrdinalIgnoreCase) ||
            language.LanguageTag.StartsWith("zh_", StringComparison.OrdinalIgnoreCase));

    public static IReadOnlyList<string> AvailableLanguageTags =>
        OcrEngine.AvailableRecognizerLanguages.Select(language => language.LanguageTag).ToList();

    /// <summary>Installed packs as "简体中文 (zh-Hans-CN)" for the settings list.</summary>
    public static IReadOnlyList<string> AvailableLanguageDescriptions =>
        OcrEngine.AvailableRecognizerLanguages
            .Select(language => $"{FriendlyName(language)}  ·  {language.LanguageTag}")
            .ToList();

    private static string FriendlyName(Language language)
    {
        if (!string.IsNullOrWhiteSpace(language.DisplayName))
        {
            return language.DisplayName;
        }
        try
        {
            return CultureInfo.GetCultureInfo(language.LanguageTag).NativeName;
        }
        catch (CultureNotFoundException)
        {
            return language.LanguageTag;
        }
    }

    /// <summary>
    /// Recognizes text with preprocessing sized to the actual line height of
    /// the capture, preferring an engine that matches the source language and
    /// falling back to the profile engine when that pack is not installed.
    /// </summary>
    /// <param name="imageBytes">Encoded image (PNG from the capture path).</param>
    /// <param name="sourceLanguageTag">The user's chosen source language, or "auto".</param>
    public static Task<string> RecognizeTextAsync(
        byte[] imageBytes,
        string? sourceLanguageTag = null,
        CancellationToken cancellationToken = default)
    {
        var holder = EnsureTraceHolder();
        return RecognizeTextFromHolderAsync(imageBytes, sourceLanguageTag, holder, cancellationToken);
    }

    /// <summary>
    /// Same recognition as <see cref="RecognizeTextAsync(byte[], string?, CancellationToken)"/>
    /// for an already-decoded bitmap — the direct output of
    /// <c>ScreenCaptureService.CropBitmap</c>. The built-in Paddle engine and
    /// the line-height probe read the pixels as-is, so the common path does
    /// ZERO PNG encode/decode; a PNG is encoded only if the run has to fall
    /// back to a Windows WinRT OCR language pack (which decodes from a stream).
    /// The caller owns and disposes <paramref name="source"/>.
    /// </summary>
    public static Task<string> RecognizeBitmapAsync(
        Bitmap source,
        string sourceLanguage,
        CancellationToken cancellationToken = default)
    {
        var holder = EnsureTraceHolder();
        return RecognizeBitmapFromHolderAsync(source, sourceLanguage, holder, cancellationToken);
    }

    private static async Task<string> RecognizeBitmapFromHolderAsync(
        Bitmap source,
        string? sourceLanguageTag,
        TraceHolder holder,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        var input = OcrImageInput.FromBitmap(source);
        // Language resolution, the row scan and Paddle may all execute before
        // the first WinRT await: keep that work off the caller's dispatcher.
        var (text, _) = await Task.Run(
            () => RecognizeTracedCoreAsync(input, sourceLanguageTag, holder, cancellationToken),
            cancellationToken).ConfigureAwait(false);
        return text;
    }

    /// <summary>Traced variant of <see cref="RecognizeBitmapAsync"/> for diagnostics.</summary>
    internal static Task<(string Text, OcrRunTrace Trace)> RecognizeBitmapTracedAsync(
        Bitmap source,
        string? sourceLanguageTag = null,
        CancellationToken cancellationToken = default)
    {
        var holder = EnsureTraceHolder();
        ArgumentNullException.ThrowIfNull(source);
        var input = OcrImageInput.FromBitmap(source);
        return Task.Run(
            () => RecognizeTracedCoreAsync(input, sourceLanguageTag, holder, cancellationToken),
            cancellationToken);
    }

    private static async Task<string> RecognizeTextFromHolderAsync(
        byte[] imageBytes,
        string? sourceLanguageTag,
        TraceHolder holder,
        CancellationToken cancellationToken)
    {
        // Language resolution, image decoding and the row scan may all execute
        // before the first WinRT await. Keep that work off the caller's dispatcher.
        var (text, _) = await Task.Run(
            () => RecognizeTracedCoreAsync(imageBytes, sourceLanguageTag, holder, cancellationToken),
            cancellationToken).ConfigureAwait(false);
        return text;
    }

    /// <summary>Same recognition, returning the run trace for diagnostics.</summary>
    internal static Task<(string Text, OcrRunTrace Trace)> RecognizeTracedAsync(
        byte[] imageBytes,
        string? sourceLanguageTag = null,
        CancellationToken cancellationToken = default)
    {
        var holder = EnsureTraceHolder();
        return Task.Run(
            () => RecognizeTracedCoreAsync(imageBytes, sourceLanguageTag, holder, cancellationToken),
            cancellationToken);
    }

    private static TraceHolder EnsureTraceHolder()
    {
        var holder = LastTraceFlow.Value;
        if (holder is null)
        {
            holder = new TraceHolder();
            LastTraceFlow.Value = holder;
        }
        return holder;
    }

    private static async Task<(string Text, OcrRunTrace Trace)> RecognizeTracedCoreAsync(
        byte[] imageBytes,
        string? sourceLanguageTag,
        TraceHolder holder,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(imageBytes);
        if (imageBytes.Length == 0)
        {
            throw new ArgumentException("Image bytes cannot be empty.", nameof(imageBytes));
        }
        return await RecognizeTracedCoreAsync(
            OcrImageInput.FromEncodedBytes(imageBytes), sourceLanguageTag, holder, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The pixel source of one recognition run. Lets the encoded (PNG bytes)
    /// and direct (<see cref="Bitmap"/>) entry points share one orchestration:
    /// line-height probe, Paddle-first, Windows-pack upscale/fallback. The PNG
    /// for the WinRT decoder is produced lazily so the direct path never pays
    /// for an encode it does not need.
    /// </summary>
    private sealed class OcrImageInput(
        Func<(double? LineHeight, uint Width, uint Height)> probe,
        Func<double?, CancellationToken, Task<(string Text, int UsedScale, int Attempts, int ElapsedMs)?>> paddle,
        Lazy<byte[]> png)
    {
        public static OcrImageInput FromEncodedBytes(byte[] imageBytes) => new(
            probe: () =>
            {
                var lineHeight = EstimateLineHeightPx(imageBytes, out var width, out var height);
                return (lineHeight, width, height);
            },
            paddle: (lineHeight, ct) => Services.LocalPaddleOcrService.TryRecognizeAsync(imageBytes, lineHeight, ct),
            // Already encoded: hand the bytes straight to the WinRT decoder.
            png: new Lazy<byte[]>(() => imageBytes, LazyThreadSafetyMode.ExecutionAndPublication));

        public static OcrImageInput FromBitmap(Bitmap source) => new(
            probe: () =>
            {
                var lineHeight = EstimateLineHeightPx(source, out var width, out var height);
                return (lineHeight, width, height);
            },
            paddle: (lineHeight, ct) => Services.LocalPaddleOcrService.TryRecognizeBitmapAsync(source, lineHeight, ct),
            // Encoded ONLY when a Windows OCR pack has to read the image.
            png: new Lazy<byte[]>(() => EncodePng(source), LazyThreadSafetyMode.ExecutionAndPublication));

        public (double? LineHeight, uint Width, uint Height) ProbeLineHeight() => probe();

        public Task<(string Text, int UsedScale, int Attempts, int ElapsedMs)?> RecognizeWithPaddleAsync(
            double? lineHeight, CancellationToken cancellationToken) => paddle(lineHeight, cancellationToken);

        public byte[] EncodePngForWindowsDecoder() => png.Value;

        private static byte[] EncodePng(Bitmap bitmap)
        {
            using var stream = new MemoryStream();
            bitmap.Save(stream, ImageFormat.Png);
            return stream.ToArray();
        }
    }

    private static async Task<(string Text, OcrRunTrace Trace)> RecognizeTracedCoreAsync(
        OcrImageInput input,
        string? sourceLanguageTag,
        TraceHolder holder,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var normalized = LanguageCatalog.Normalize(sourceLanguageTag);

        double? lineHeight = null;
        var (width, height) = (0u, 0u);
        try
        {
            (lineHeight, width, height) = input.ProbeLineHeight();
        }
        catch (Exception exception) when (exception is ArgumentException or OutOfMemoryException)
        {
            // Analysis is best-effort: an unreadable bitmap runs pass 1 at 1x.
        }

        // Primary path: built-in offline PP-OCRv6 bilingual (CN + EN + JP + Latin) engine.
        // Requires zero Windows OCR language packs and handles mixed Chinese/English natively.
        var preferWindowsPackFirst =
            Services.LocalPaddleOcrService.PrefersWindowsPackForSource(normalized) &&
            TryCreateForTag(normalized) is not null;

        if (!preferWindowsPackFirst && Services.LocalPaddleOcrService.IsAvailable)
        {
            var paddle = await input.RecognizeWithPaddleAsync(lineHeight, cancellationToken).ConfigureAwait(false);
            if (paddle is { } p && !string.IsNullOrWhiteSpace(p.Text))
            {
                stopwatch.Stop();
                var paddleNormalized = MergeUnnaturalLineBreaks(CollapseCjkAdjacentSpaces(p.Text));
                var paddleTrace = new OcrRunTrace(
                    "paddle-v6-tiny",
                    FellBackFromPreferred: false,
                    p.UsedScale,
                    p.Attempts,
                    lineHeight,
                    CountLines(paddleNormalized),
                    (int)stopwatch.Elapsed.TotalMilliseconds);
                holder.Value = paddleTrace;
                Volatile.Write(ref _lastTraceGlobal, paddleTrace);
                return (paddleNormalized, paddleTrace);
            }
        }

        var (engine, fellBack) = ResolveEngine(sourceLanguageTag);
        if (engine is null)
        {
            if (Services.LocalPaddleOcrService.IsAvailable)
            {
                stopwatch.Stop();
                var emptyTrace = new OcrRunTrace(
                    "paddle-v6-tiny",
                    FellBackFromPreferred: false,
                    1,
                    1,
                    lineHeight,
                    0,
                    (int)stopwatch.Elapsed.TotalMilliseconds);
                holder.Value = emptyTrace;
                Volatile.Write(ref _lastTraceGlobal, emptyTrace);
                return (string.Empty, emptyTrace);
            }
            throw new InvalidOperationException(
                "本机 OCR 引擎未就绪。请检查系统语言包，或在设置中开启截图走视觉模型。");
        }

        var candidates = ScaleCandidates(lineHeight, width, height);
        // Lazy: for the direct-bitmap input this is the one and only PNG
        // encode on the whole path, paid solely because a Windows pack needs a
        // stream to decode.
        using var bitmapPool = new OcrBitmapPool(input.EncodePngForWindowsDecoder());
        var (bestText, usedScale, attempts) = await RunEngineWithUpscaleAsync(
            engine, bitmapPool, candidates, lineHeight, cancellationToken).ConfigureAwait(false);
        var usedEngineTag = engine.RecognizerLanguage.LanguageTag;
        var bestScore = Score(bestText);

        // When source is auto and both Chinese and English OCR packs are installed,
        // retry with English OCR if the primary result looks empty, too short, or
        // contains fragmented/garbled Latin misreads while the image shows text bands.
        if (normalized == LanguageCatalog.Auto &&
            !IsEnglishTag(usedEngineTag) &&
            ShouldTryEnglishOcr(bestText, bestScore, lineHeight) &&
            HasChineseOcrInstalled() &&
            HasEnglishOcrInstalled())
        {
            var enEngine = TryCreateForTag("en");
            if (enEngine is not null &&
                !string.Equals(enEngine.RecognizerLanguage.LanguageTag, usedEngineTag, StringComparison.OrdinalIgnoreCase))
            {
                var (enText, enScale, enAttempts) = await RunEngineWithUpscaleAsync(
                    enEngine, bitmapPool, candidates, lineHeight, cancellationToken).ConfigureAwait(false);
                attempts += enAttempts;
                var enScore = Score(enText);
                if (IsCandidateBetter(enText, enScore, bestText, bestScore))
                {
                    bestText = enText;
                    bestScore = enScore;
                    usedScale = enScale;
                    usedEngineTag = enEngine.RecognizerLanguage.LanguageTag;
                }
            }
        }
        else if (normalized != LanguageCatalog.Auto &&
                 ShouldFallbackForExplicitSource(bestText, bestScore, lineHeight))
        {
            foreach (var fallbackEngine in EnumerateFallbackEngines(usedEngineTag))
            {
                if (cancellationToken.IsCancellationRequested) break;
                var (altText, altScale, altAttempts) = await RunEngineWithUpscaleAsync(
                    fallbackEngine, bitmapPool, candidates, lineHeight, cancellationToken).ConfigureAwait(false);
                attempts += altAttempts;
                var altScore = Score(altText);
                if (IsCandidateBetter(altText, altScore, bestText, bestScore))
                {
                    bestText = altText;
                    bestScore = altScore;
                    usedScale = altScale;
                    usedEngineTag = fallbackEngine.RecognizerLanguage.LanguageTag;
                    fellBack = true;
                    if (IsCleanRead(altText) && altScore >= 6)
                    {
                        break;
                    }
                }
            }
        }

        stopwatch.Stop();
        var collapsed = CollapseCjkAdjacentSpaces(bestText);
        var normalizedText = MergeUnnaturalLineBreaks(collapsed);
        var trace = new OcrRunTrace(
            usedEngineTag,
            fellBack,
            usedScale,
            attempts,
            lineHeight,
            CountLines(normalizedText),
            (int)stopwatch.Elapsed.TotalMilliseconds);
        holder.Value = trace;
        Volatile.Write(ref _lastTraceGlobal, trace);
        return (normalizedText, trace);
    }

    private static async Task<(string Text, int UsedScale, int Attempts)> RunEngineWithUpscaleAsync(
        OcrEngine engine,
        OcrBitmapPool bitmapPool,
        int[] candidates,
        double? lineHeight,
        CancellationToken cancellationToken)
    {
        var attempts = 0;
        var usedScale = 1;

        // Pass 1: original scale (decoded once via WinRT BitmapDecoder).
        var baseBitmap = await bitmapPool.GetScaledBitmapAsync(1, cancellationToken).ConfigureAwait(false);
        var text = await RecognizeBitmapAsync(engine, baseBitmap, cancellationToken).ConfigureAwait(false);
        attempts++;

        if (string.IsNullOrWhiteSpace(text))
        {
            // Empty at 1x: first non-empty upscaled attempt wins.
            foreach (var factor in candidates)
            {
                if (cancellationToken.IsCancellationRequested) break;
                var scaledBitmap = await bitmapPool.GetScaledBitmapAsync(factor, cancellationToken).ConfigureAwait(false);
                text = await RecognizeBitmapAsync(engine, scaledBitmap, cancellationToken).ConfigureAwait(false);
                attempts++;
                usedScale = factor;
                if (!string.IsNullOrWhiteSpace(text)) break;
            }
            return (text, usedScale, attempts);
        }

        // Non-empty at 1x: upscaled runs can still read more (small Latin is
        // often invisible to the engine at 1x-but-not-empty, and ClearType
        // fringing fragments mid-size text). Score by recognized glyph count
        // discounted by fragmentation; the 1x result wins ties so a solid
        // capture is never displaced by noise of similar length.
        var bestText = text;
        var bestScore = Score(text);
        foreach (var factor in candidates)
        {
            if (cancellationToken.IsCancellationRequested) break;
            var scaledBitmap = await bitmapPool.GetScaledBitmapAsync(factor, cancellationToken).ConfigureAwait(false);
            var attempt = await RecognizeBitmapAsync(engine, scaledBitmap, cancellationToken).ConfigureAwait(false);
            attempts++;
            // Two matching clean reads of a near-normal-size line are enough.
            // Small or fragmented text still gets the full recovery sequence.
            if (lineHeight >= 24 && string.Equals(attempt, text, StringComparison.Ordinal) && IsCleanRead(text))
            {
                break;
            }
            var score = Score(attempt);
            if (score > bestScore)
            {
                bestScore = score;
                bestText = attempt;
                usedScale = factor;
                if (IsCleanRead(attempt))
                {
                    break;
                }
            }
        }
        return (bestText, usedScale, attempts);
    }

    /// <summary>
    /// Decodes a PNG once via WinRT <see cref="BitmapDecoder"/> and caches
    /// cubic-scaled <see cref="SoftwareBitmap"/> instances across scale factors
    /// and multi-language OCR retries, eliminating GDI+ upscaling and intermediate
    /// PNG re-compression.
    /// </summary>
    internal sealed class OcrBitmapPool(byte[] imageBytes) : IDisposable
    {
        private readonly byte[] _imageBytes = imageBytes;
        private IRandomAccessStream? _stream;
        private BitmapDecoder? _decoder;
        private readonly Dictionary<int, SoftwareBitmap> _cache = new();
        private bool _disposed;

        internal int DecodeCount { get; private set; }

        internal async Task<SoftwareBitmap> GetScaledBitmapAsync(int factor, CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var normalizedFactor = Math.Max(1, factor);
            if (_cache.TryGetValue(normalizedFactor, out var cached))
            {
                return cached;
            }

            if (_decoder is null)
            {
                _stream ??= new MemoryStream(_imageBytes, writable: false).AsRandomAccessStream();
                _stream.Seek(0);
                _decoder = await BitmapDecoder.CreateAsync(_stream).AsTask(cancellationToken).ConfigureAwait(false);
            }

            var targetW = (ulong)_decoder.PixelWidth * (ulong)normalizedFactor;
            var targetH = (ulong)_decoder.PixelHeight * (ulong)normalizedFactor;
            var clampedW = (uint)Math.Min(targetW, uint.MaxValue);
            var clampedH = (uint)Math.Min(targetH, uint.MaxValue);
            var size = FitDimensions(clampedW, clampedH, OcrEngine.MaxImageDimension);

            var transform = new BitmapTransform
            {
                ScaledWidth = size.Width,
                ScaledHeight = size.Height,
                InterpolationMode = normalizedFactor > 1
                    ? BitmapInterpolationMode.Cubic
                    : BitmapInterpolationMode.Fant,
            };
            var bitmap = await _decoder.GetSoftwareBitmapAsync(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Premultiplied,
                transform,
                ExifOrientationMode.IgnoreExifOrientation,
                ColorManagementMode.DoNotColorManage).AsTask(cancellationToken).ConfigureAwait(false);
            DecodeCount++;
            _cache[normalizedFactor] = bitmap;
            return bitmap;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var bitmap in _cache.Values)
            {
                try { bitmap.Dispose(); } catch { }
            }
            _cache.Clear();
            _decoder = null;
            if (_stream is not null)
            {
                try { _stream.Dispose(); } catch { }
                _stream = null;
            }
        }
    }

    private static async Task<string> RecognizeBitmapAsync(
        OcrEngine engine,
        SoftwareBitmap softwareBitmap,
        CancellationToken cancellationToken)
    {
        var result = await engine.RecognizeAsync(softwareBitmap).AsTask(cancellationToken).ConfigureAwait(false);
        if (result is null || result.Lines.Count == 0)
        {
            return string.Empty;
        }

        var builder = new StringBuilder();
        foreach (var line in result.Lines)
        {
            var lineText = line.Text.Trim();
            if (lineText.Length > 0)
            {
                builder.AppendLine(lineText);
            }
        }
        return builder.ToString().TrimEnd();
    }

    private static bool IsEnglishTag(string tag) =>
        tag.Equals("en", StringComparison.OrdinalIgnoreCase) ||
        tag.StartsWith("en-", StringComparison.OrdinalIgnoreCase) ||
        tag.StartsWith("en_", StringComparison.OrdinalIgnoreCase);

    private static bool ShouldTryEnglishOcr(string primaryText, double primaryScore, double? lineHeight)
    {
        if (string.IsNullOrWhiteSpace(primaryText))
        {
            return lineHeight is not null;
        }
        var glyphs = GlyphCount(primaryText);
        if (lineHeight is not null && glyphs <= 6)
        {
            return true;
        }
        if (!IsCleanRead(primaryText))
        {
            return true;
        }
        if (glyphs > 0 && primaryScore < glyphs * 0.85)
        {
            return true;
        }
        // Check for mixed CJK misreads alongside ASCII letters (e.g. zh-Hans misreading English words as CJK chars).
        var hasAscii = primaryText.Any(ch => ch is >= 'a' and <= 'z' or >= 'A' and <= 'Z');
        if (hasAscii)
        {
            var words = primaryText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length > 0 && words.Any(w => w.Length <= 2 && w.Any(IsCjk)))
            {
                return true;
            }
        }
        return false;
    }

    private static bool ShouldFallbackForExplicitSource(string primaryText, double primaryScore, double? lineHeight) =>
        string.IsNullOrWhiteSpace(primaryText) ||
        primaryScore < 3 ||
        (lineHeight is not null && GlyphCount(primaryText) <= 3);

    private static bool IsCandidateBetter(string candidateText, double candidateScore, string currentText, double currentScore)
    {
        if (string.IsNullOrWhiteSpace(candidateText))
        {
            return false;
        }
        if (string.IsNullOrWhiteSpace(currentText))
        {
            return true;
        }
        if (IsCleanRead(candidateText) && !IsCleanRead(currentText) && candidateScore >= currentScore * 0.8)
        {
            return true;
        }
        return candidateScore > currentScore;
    }

    private static IEnumerable<OcrEngine> EnumerateFallbackEngines(string alreadyTriedTag)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { alreadyTriedTag };
        var profile = OcrEngine.TryCreateFromUserProfileLanguages();
        if (profile is not null && seen.Add(profile.RecognizerLanguage.LanguageTag))
        {
            yield return profile;
        }
        foreach (var tag in new[] { "en", "zh-CN", "zh-TW" })
        {
            var engine = TryCreateForTag(tag);
            if (engine is not null && seen.Add(engine.RecognizerLanguage.LanguageTag))
            {
                yield return engine;
            }
        }
        foreach (var lang in OcrEngine.AvailableRecognizerLanguages)
        {
            if (!seen.Add(lang.LanguageTag)) continue;
            var engine = OcrEngine.TryCreateFromLanguage(lang);
            if (engine is not null)
            {
                yield return engine;
                break;
            }
        }
    }


    /// <summary>Decodes, scales to OCR limits and runs the engine over one PNG payload.</summary>
    private static async Task<string> RecognizeCoreAsync(OcrEngine engine, byte[] imageBytes, CancellationToken cancellationToken)
    {
        using var memoryStream = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(memoryStream))
        {
            writer.WriteBytes(imageBytes);
            await writer.StoreAsync().AsTask(cancellationToken);
            await writer.FlushAsync().AsTask(cancellationToken);
            writer.DetachStream();
        }

        memoryStream.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(memoryStream).AsTask(cancellationToken);
        var size = FitDimensions(decoder.PixelWidth, decoder.PixelHeight, OcrEngine.MaxImageDimension);
        using var softwareBitmap = await decoder.GetSoftwareBitmapAsync(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Premultiplied,
            new BitmapTransform { ScaledWidth = size.Width, ScaledHeight = size.Height },
            ExifOrientationMode.IgnoreExifOrientation,
            ColorManagementMode.DoNotColorManage).AsTask(cancellationToken);

        var result = await engine.RecognizeAsync(softwareBitmap).AsTask(cancellationToken);
        if (result is null || result.Lines.Count == 0)
        {
            return string.Empty;
        }

        var builder = new StringBuilder();
        foreach (var line in result.Lines)
        {
            var lineText = line.Text.Trim();
            if (lineText.Length > 0)
            {
                builder.AppendLine(lineText);
            }
        }
        return builder.ToString().TrimEnd();
    }

    internal static (uint Width, uint Height) FitDimensions(uint width, uint height, uint maximum)
    {
        if (width == 0 || height == 0 || maximum == 0)
            throw new ArgumentOutOfRangeException(nameof(width), "OCR 图片尺寸必须大于零。");
        var scale = Math.Min(1d, (double)maximum / Math.Max(width, height));
        return (Math.Max(1u, (uint)(width * scale)), Math.Max(1u, (uint)(height * scale)));
    }

    private static bool FitsMaxDimension(uint width, uint height, int factor) =>
        Math.Max(width, height) * factor <= OcrEngine.MaxImageDimension;

    /// <summary>
    /// Upscale factors worth trying for a measured line height: large lines get
    /// none (enlarging them hurts), small lines get 2x and 3x — 2x is the sweet
    /// spot for ClearType 12 px text; 3x covers 15-27 px lines. Factors that
    /// would exceed the engine's dimension cap are dropped.
    /// </summary>
    internal static int[] ScaleCandidates(double? estimatedLineHeightPx, uint width, uint height)
    {
        if (estimatedLineHeightPx is null or >= SmallLineHeightPx)
        {
            return [];
        }
        var candidates = new List<int>();
        foreach (var factor in new[] { 2, 3 })
        {
            if (FitsMaxDimension(width, height, factor))
            {
                candidates.Add(factor);
            }
        }
        return candidates.ToArray();
    }

    /// <summary>
    /// Recognition quality score: glyph count discounted by fragmentation.
    /// Fragmentation is the share of words that sit in an ADJACENT RUN of two
    /// or more SUSPICIOUS short tokens — the signature of a word split by
    /// upscaling or ClearType fringing: "Th e", "awa it", "姹 r", "3 〔 匚 0".
    /// A short token is suspicious unless it is ordinary English ("is a",
    /// "in it", "to be" are real prose, not fragments), an isolated operator
    /// ("=", "+") or a number; a lone CJK character counts only on a
    /// Latin-dominant line, where the zh-Hans pack reading English is the
    /// common misread. The old per-word rule let a clean 1x read that had
    /// silently DROPPED "a" and "is" outrank the complete 2x read of the
    /// same line (measured on a 14 px fixture), so users translated a lossy
    /// transcription. CJK text without spaces scores its full glyph count.
    /// </summary>
    internal static double Score(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return 0;
        }
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length <= 3)
        {
            return GlyphCount(text);
        }
        var latinDominant = words.Count(ContainsAsciiLetter) * 2 > words.Length;
        var fragmented = CountWordsInShortRuns(words, latinDominant);
        var fragmentation = (double)fragmented / words.Length;
        return GlyphCount(text) * (1 - fragmentation);
    }

    /// <summary>Number of words that belong to a run of 2+ consecutive suspicious short tokens (see <see cref="Score"/>).</summary>
    internal static int CountWordsInShortRuns(string[] words, bool latinDominant = true)
    {
        var fragmented = 0;
        var run = 0;
        foreach (var word in words)
        {
            if (IsSuspiciousShortToken(word, latinDominant))
            {
                run++;
                continue;
            }
            if (run >= 2)
            {
                fragmented += run;
            }
            run = 0;
        }
        if (run >= 2)
        {
            fragmented += run;
        }
        return fragmented;
    }

    /// <summary>A read with no fragmented runs of short tokens (see <see cref="Score"/>).</summary>
    internal static bool IsCleanRead(string text) =>
        !string.IsNullOrWhiteSpace(text) &&
        CountWordsInShortRuns(text.Split(' ', StringSplitOptions.RemoveEmptyEntries), latinDominant: true) == 0;

    private static bool ContainsAsciiLetter(string token) => token.Any(character => character is >= 'a' and <= 'z' or >= 'A' and <= 'Z');

    /// <summary>
    /// Two-letter English words and common abbreviations. Anything else of
    /// one or two characters that is not punctuation or a number is treated
    /// as a fragment candidate.
    /// </summary>
    private static readonly HashSet<string> CommonShortWords = new(StringComparer.OrdinalIgnoreCase)
    {
        // English function words and very common short words.
        "a", "an", "as", "at", "am", "be", "by", "do", "go", "he", "hi", "if", "in", "is", "it",
        "me", "my", "no", "of", "oh", "on", "or", "so", "to", "up", "us", "we", "ok", "vs", "ex",
        "re", "ii", "vi", "mr", "ms", "dr", "st", "mt",
        // Units, country codes and tech abbreviations seen in real screenshots.
        "kg", "km", "mb", "gb", "kb", "cm", "mm", "db", "ft", "id", "ip", "ui", "ai", "os", "io",
        "tv", "pc", "uk", "un", "eu", "cn", "jp", "de", "fr", "es", "ru",
    };

    internal static bool IsSuspiciousShortToken(string token, bool latinDominant)
    {
        if (token.Length > 2)
        {
            return false;
        }
        if (token.Any(IsCjk))
        {
            // CJK words (and fullwidth/CJK punctuation such as 〔) are
            // naturally short; a lone CJK glyph only signals a misread when
            // the rest of the line is Latin — the zh-Hans pack reading an
            // English screenshot.
            return latinDominant;
        }
        if (token.All(character => !char.IsLetterOrDigit(character)))
        {
            // Isolated ASCII operators and punctuation are normal code, not a split word.
            return false;
        }
        if (token.All(char.IsDigit))
        {
            return false;
        }
        if (token.TrimEnd('.', ',', ';', ':', '!', '?') is { Length: <= 2 } bare && CommonShortWords.Contains(bare))
        {
            return false;
        }
        return true;
    }


    /// <summary>
    /// Estimates text line height from row contrast bands: rows containing
    /// text have a luminance spread; runs of such rows separated by quiet
    /// gaps are lines. Returns null when no banded structure is found
    /// (photos, blank captures) — those stay at 1x.
    /// </summary>
    internal static unsafe double? EstimateLineHeightPx(byte[] png, out uint width, out uint height)
    {
        using var stream = new MemoryStream(png, writable: false);
        using var bitmap = new Bitmap(stream, useIcm: false);
        return EstimateLineHeightPx(bitmap, out width, out height);
    }

    /// <summary>
    /// Pixel-level form of <see cref="EstimateLineHeightPx(byte[], out uint, out uint)"/>
    /// for an already-decoded bitmap, so the direct (PNG-free) path never
    /// re-decodes just to measure.
    /// </summary>
    internal static unsafe double? EstimateLineHeightPx(Bitmap bitmap, out uint width, out uint height)
    {
        width = (uint)bitmap.Width;
        height = (uint)bitmap.Height;
        if (width < 6 || height < 6)
        {
            return null;
        }

        var data = bitmap.LockBits(
            new System.Drawing.Rectangle(0, 0, bitmap.Width, bitmap.Height),
            ImageLockMode.ReadOnly,
            PixelFormat.Format24bppRgb);
        var stride = data.Stride;
        var runs = new List<int>();
        var runStart = -1;
        var prev = false;
        try
        {
            for (var y = 0; y < data.Height; y++)
            {
                var rowBytes = (byte*)data.Scan0 + y * stride;
                byte min = 255, max = 0;
                for (var x = 0; x < data.Width; x++)
                {
                    var offset = x * 3;
                    var luminance = (byte)((rowBytes[offset] * 30 + rowBytes[offset + 1] * 59 + rowBytes[offset + 2] * 11) / 100);
                    if (luminance < min) min = luminance;
                    if (luminance > max) max = luminance;
                    if (max - min > 60) break;
                }
                var isTextRow = max - min > 60;
                if (isTextRow && !prev)
                {
                    runStart = y;
                }
                else if (!isTextRow && prev)
                {
                    var runHeight = y - runStart;
                    if (runHeight >= 4)
                    {
                        runs.Add(runHeight);
                    }
                    runStart = -1;
                }
                prev = isTextRow;
            }
            if (prev && runStart >= 0)
            {
                var runHeight = data.Height - runStart;
                if (runHeight >= 4)
                {
                    runs.Add(runHeight);
                }
            }
        }
        finally
        {
            bitmap.UnlockBits(data);
        }

        if (runs.Count == 0)
        {
            return null;
        }
        runs.Sort();
        // Median, not mean: a stray underline or cursor must not drag the
        // estimate up and silently disable upscaling.
        return runs[runs.Count / 2];
    }

    /// <summary>
    /// Removes spaces the engine inserts between CJK characters ("无 法 连
    /// 接" → "无法连接"). Spaces between Latin words, and between Latin and
    /// CJK runs, are kept.
    /// </summary>
    internal static string CollapseCjkAdjacentSpaces(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }
        var builder = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch is ' ' or '　' && i > 0 && i < text.Length - 1)
            {
                var previous = builder.Length > 0 ? builder[builder.Length - 1] : '\0';
                var next = text[i + 1];
                if (IsCjk(previous) && IsCjk(next))
                {
                    continue;
                }
            }
            builder.Append(ch);
        }
        return builder.ToString();
    }

    /// <summary>
    /// Merges unnatural Western/Latin hard line breaks inside OCR paragraphs while
    /// preserving blank lines, list items, indentation, and code lines.
    /// </summary>
    internal static string MergeUnnaturalLineBreaks(string text)
    {
        if (string.IsNullOrEmpty(text) || (!text.Contains('\n') && !text.Contains('\r')))
        {
            return text;
        }

        var rawLines = text.Replace("\r\n", "\n", StringComparison.Ordinal)
                           .Replace('\r', '\n')
                           .Split('\n');
        var result = new List<string>(rawLines.Length);
        foreach (var rawLine in rawLines)
        {
            var line = rawLine.TrimEnd();
            if (string.IsNullOrWhiteSpace(line))
            {
                result.Add(string.Empty);
                continue;
            }

            if (result.Count > 0 &&
                !string.IsNullOrWhiteSpace(result[^1]) &&
                ShouldMergeOcrLines(result[^1], line))
            {
                result[^1] = result[^1] + " " + line.TrimStart();
            }
            else
            {
                result.Add(line);
            }
        }
        return string.Join("\n", result);
    }

    private static bool ShouldMergeOcrLines(string prev, string curr)
    {
        if (curr.Length > 0 && char.IsWhiteSpace(curr[0]))
        {
            return false; // Indented line (code / block)
        }
        if (IsListItemLine(prev) || IsListItemLine(curr) ||
            LooksLikeCodeLine(prev) || LooksLikeCodeLine(curr))
        {
            return false;
        }

        var prevTrimmed = prev.TrimEnd();
        var currTrimmed = curr.TrimStart();
        if (prevTrimmed.Length == 0 || currTrimmed.Length == 0)
        {
            return false;
        }

        var lastChar = prevTrimmed[^1];
        if (lastChar is '.' or '!' or '?' or ':' or ';' or '。' or '！' or '？' or '：' or '；' or '…')
        {
            return false;
        }

        var firstChar = currTrimmed[0];
        var prevEndsLatinContinuation = IsAsciiLetterOrDigit(lastChar) || lastChar is ',' or '-' or ')' or '"' or '\'';
        var currStartsLatinWord = IsAsciiLetterOrDigit(firstChar) || firstChar is '(' or '"' or '\'';
        if (!prevEndsLatinContinuation || !currStartsLatinWord)
        {
            return false;
        }

        // Avoid merging independent 1-word UI labels/headings unless the next word starts lowercase or prev ends with comma/hyphen.
        var prevHasSpace = prevTrimmed.Contains(' ');
        var currStartsLower = firstChar is >= 'a' and <= 'z';
        return prevHasSpace || currStartsLower || lastChar is ',' or '-';
    }

    private static bool IsListItemLine(string line)
    {
        var trimmed = line.TrimStart();
        if (trimmed.Length < 2)
        {
            return false;
        }
        if (trimmed[0] is '-' or '*' or '+' or '•' or '·' && char.IsWhiteSpace(trimmed[1]))
        {
            return true;
        }
        var digits = 0;
        while (digits < trimmed.Length && char.IsDigit(trimmed[digits]))
        {
            digits++;
        }
        if (digits > 0 && digits + 1 < trimmed.Length &&
            trimmed[digits] is '.' or ')' &&
            char.IsWhiteSpace(trimmed[digits + 1]))
        {
            return true;
        }
        return false;
    }

    private static bool LooksLikeCodeLine(string line)
    {
        var trimmed = line.Trim();
        if (trimmed.Length == 0)
        {
            return false;
        }
        if (trimmed.StartsWith("//", StringComparison.Ordinal) ||
            trimmed.StartsWith("/*", StringComparison.Ordinal) ||
            trimmed.StartsWith("#", StringComparison.Ordinal) ||
            trimmed.StartsWith("@", StringComparison.Ordinal))
        {
            return true;
        }
        var last = trimmed[^1];
        if (last is '{' or '}' or ';')
        {
            return true;
        }
        return trimmed.Contains("=>", StringComparison.Ordinal) ||
               trimmed.Contains("::", StringComparison.Ordinal) ||
               trimmed.Contains("==", StringComparison.Ordinal) ||
               trimmed.Contains("!=", StringComparison.Ordinal);
    }

    private static bool IsAsciiLetterOrDigit(char ch) =>
        ch is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9');

    internal static bool IsCjk(char c) =>
        c is >= '⺀' and <= '鿿'      // CJK blocks, Kangxi radicals, kana
            or >= '豈' and <= '﫿'    // CJK compatibility ideographs
            or >= '＀' and <= '￯'    // fullwidth forms
            or >= '　' and <= '〿';   // CJK punctuation

    /// <summary>Non-whitespace character count — the dual-pass tiebreaker.</summary>
    internal static int GlyphCount(string text) => text.Count(ch => !char.IsWhiteSpace(ch));

    private static int CountLines(string text) =>
        string.IsNullOrWhiteSpace(text) ? 0 : text.Split('\n').Length;

    /// <summary>
    /// Engine resolution with fallback: exact tag, then same primary subtag
    /// (zh-CN → zh-Hans-*), then the user profile, then any installed pack.
    /// A missing preferred pack degrades to a fallback engine instead of
    /// throwing — a wrong-script engine still reads Latin text; an exception
    /// reads nothing. The bool reports the substitution so callers can
    /// surface it.
    /// </summary>
    private static (OcrEngine? Engine, bool FellBackFromPreferred) ResolveEngine(string? sourceLanguageTag)
    {
        var normalized = LanguageCatalog.Normalize(sourceLanguageTag);
        if (normalized != LanguageCatalog.Auto)
        {
            var preferred = TryCreateForTag(normalized);
            if (preferred is not null)
            {
                return (preferred, false);
            }
        }

        var profile = OcrEngine.TryCreateFromUserProfileLanguages();
        if (profile is not null)
        {
            return (profile, normalized != LanguageCatalog.Auto);
        }
        if (OcrEngine.AvailableRecognizerLanguages.Count > 0)
        {
            var any = OcrEngine.TryCreateFromLanguage(OcrEngine.AvailableRecognizerLanguages[0]);
            return (any, normalized != LanguageCatalog.Auto);
        }
        return (null, false);
    }

    private static OcrEngine? TryCreateForTag(string tag)
    {
        try
        {
            var language = new Language(tag);
            if (OcrEngine.IsLanguageSupported(language))
            {
                return OcrEngine.TryCreateFromLanguage(language);
            }
        }
        catch (ArgumentException)
        {
            // Not a well-formed BCP-47 tag for this machine; fall through.
        }

        // `zh-CN` will not match an installed `zh-Hans-CN` pack by exact tag, so
        // also accept any installed recognizer sharing the primary subtag.
        var primary = tag.Split('-')[0];
        var chineseScript = tag is "zh-CN" ? "zh-Hans" : tag is "zh-TW" ? "zh-Hant" : null;
        var match = OcrEngine.AvailableRecognizerLanguages.FirstOrDefault(language =>
            chineseScript is not null
                ? language.LanguageTag.Equals(chineseScript, StringComparison.OrdinalIgnoreCase) ||
                  language.LanguageTag.StartsWith(chineseScript + "-", StringComparison.OrdinalIgnoreCase)
                : language.LanguageTag.Equals(primary, StringComparison.OrdinalIgnoreCase) ||
                  language.LanguageTag.StartsWith(primary + "-", StringComparison.OrdinalIgnoreCase));
        return match is null ? null : OcrEngine.TryCreateFromLanguage(match);
    }

    /// <summary>High-quality bicubic upscale, re-encoded as PNG for the OCR decoder.</summary>
    /// <summary>Diagnostic seams for the LiveChecks OCR probe; never used by production code.</summary>
    internal static byte[] UpscaleForProbe(byte[] png, int factor) => Upscale(png, factor);

    internal static Task<string> RecognizeCoreForProbe(global::Windows.Media.Ocr.OcrEngine engine, byte[] imageBytes) =>
        RecognizeCoreAsync(engine, imageBytes, CancellationToken.None);

    internal static global::Windows.Media.Ocr.OcrEngine? EngineForProbe(string tag) => TryCreateForTag(tag);

    private static byte[] Upscale(byte[] png, int factor)
    {
        using var source = new Bitmap(new MemoryStream(png), useIcm: false);
        using var scaled = new Bitmap(source.Width * factor, source.Height * factor, PixelFormat.Format32bppPArgb);
        using var graphics = Graphics.FromImage(scaled);
        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        graphics.SmoothingMode = SmoothingMode.HighQuality;
        graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
        graphics.DrawImage(source, 0, 0, scaled.Width, scaled.Height);
        using var stream = new MemoryStream();
        scaled.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }
}
