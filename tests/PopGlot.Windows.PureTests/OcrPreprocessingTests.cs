using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using PopGlot.Windows;

namespace PopGlot.Windows.PureTests;

internal static partial class Program
{
    private static void OcrCjkSpaceCollapse()
    {
        Equal("无法连接到远程服务器", WindowsOcrService.CollapseCjkAdjacentSpaces("无 法 连 接 到 远 程 服 务 器"),
            "engine-inserted spaces between CJK characters are removed");
        Equal("无法连接到远程服务器，请检查网络", WindowsOcrService.CollapseCjkAdjacentSpaces("无法连接到远程服务器 ， 请检查网络"),
            "spaces around CJK punctuation are removed when both neighbours are CJK");
        Equal("hello world", WindowsOcrService.CollapseCjkAdjacentSpaces("hello world"),
            "Latin word spacing survives");
        Equal("使用 GitHub Actions", WindowsOcrService.CollapseCjkAdjacentSpaces("使用 GitHub Actions"),
            "the CJK-Latin boundary space survives");
        Equal("第 2 行", WindowsOcrService.CollapseCjkAdjacentSpaces("第 2 行"),
            "spaces around digits survive");
        Equal(string.Empty, WindowsOcrService.CollapseCjkAdjacentSpaces(string.Empty), "empty stays empty");
        Equal(" 无法 ", WindowsOcrService.CollapseCjkAdjacentSpaces(" 无 法 "), "edge spaces are kept as-is (only inner pairs collapse)");
    }

    private static void OcrScaleCandidates()
    {
        Equal(Array.Empty<int>(), WindowsOcrService.ScaleCandidates(null, 800, 60),
            "no line structure means no upscaling");
        Equal(Array.Empty<int>(), WindowsOcrService.ScaleCandidates(30, 800, 60),
            "large lines are never upscaled");
        True(new[] { 2, 3 }.SequenceEqual(WindowsOcrService.ScaleCandidates(12, 800, 60)),
            "small lines try 2x and 3x");
        True(new[] { 2, 3 }.SequenceEqual(WindowsOcrService.ScaleCandidates(27, 800, 60)),
            "the boundary below SmallLineHeightPx still upscales");
        True(WindowsOcrService.ScaleCandidates(12, 50000, 100).Length == 0,
            "candidates that exceed the engine dimension cap are dropped");
    }

    private static void OcrScoreFunction()
    {
        Equal(0d, WindowsOcrService.Score(""), "empty text scores zero");
        Equal(0d, WindowsOcrService.Score("   "), "whitespace-only text scores zero");
        Equal(33d, WindowsOcrService.Score("The operation completed successfully"),
            "solid Latin text scores its glyph count");
        Equal(10d, WindowsOcrService.Score("无法连接到远程服务器"),
            "CJK text without spaces scores full glyph count");
        True(WindowsOcrService.Score("T h e r e i s n o t e x t") < WindowsOcrService.Score("There is no text"),
            "fragmented text scores below the same words unfragmented");
        Equal(0d, WindowsOcrService.Score("T h e r e i s n o t e x t"),
            "fully fragmented text scores like empty (all signal lost)");
    }

    /// <summary>
    /// Real Windows OCR output for one 14 px line at three scales (2026-11
    /// fixture, zh-Hans pack reading Latin text). The 1x read silently dropped
    /// "a" and "is"; the old per-word short-token rule then scored that lossy
    /// read ABOVE the complete 2x read because "a" and "is" look "fragmented".
    /// Fragmentation must be adjacent runs of short tokens, so the complete
    /// read wins and an over-upscaled "Th e" split still loses.
    /// </summary>
    private static void OcrScorePrefersCompleteReadOverLossyShorterOne()
    {
        const string lossy1x = "The build failed because required dependency missing. Please check the log";
        const string complete2x = "The build failed because a required dependency is missing. Please check the log";
        const string split3x = "Th e build failed because a required dependency is missing. PIease check the log.";
        True(WindowsOcrService.Score(complete2x) > WindowsOcrService.Score(lossy1x),
            $"the complete 2x read must outrank the 1x read that dropped words: {WindowsOcrService.Score(complete2x)} vs {WindowsOcrService.Score(lossy1x)}");
        True(WindowsOcrService.Score(complete2x) > WindowsOcrService.Score(split3x),
            $"a split word (Th e) must lose to the complete read: {WindowsOcrService.Score(complete2x)} vs {WindowsOcrService.Score(split3x)}");

        // 12 px code line: 1x and 3x are garbage, 2x is exact.
        const string garbage1x = "var result await engineRecognizeAsync(software3itmap) 3 〔 匚 0";
        const string exact2x = "var result = await engine.RecognizeAsync(softwareBitmap).AsTask(ct);";
        const string garbage3x = "姹 r result = awa it engine.RecognizeAsync(sofüareBitmap).AsTask(ct);";
        True(WindowsOcrService.Score(exact2x) > WindowsOcrService.Score(garbage1x), "the exact 2x code read must outrank the 1x garbage");
        True(WindowsOcrService.Score(exact2x) > WindowsOcrService.Score(garbage3x), "the exact 2x code read must outrank the 3x garbage");

        // Isolated short words are legitimate: no discount at all.
        Equal((double)WindowsOcrService.GlyphCount("There is a bug in it"),
            WindowsOcrService.Score("There is a bug in it"), "isolated 'is'/'a'/'in'/'it' are not fragmentation");
        Equal(2, WindowsOcrService.CountWordsInShortRuns(["Th", "e", "build", "is", "a", "fine", "to", "be", "here", "ok"]),
            "only the adjacent 'Th e' run counts; the other short words are ordinary English");
        Equal(2, WindowsOcrService.CountWordsInShortRuns(["3", "〔", "匚", "0", "var", "result", "await", "engine", "x"]),
            "lone CJK glyphs on a Latin-dominant line are a misread; digits and operators are not");
        Equal(3, WindowsOcrService.CountWordsInShortRuns(["a", "b", "c", "d"]), "'b c d' is a run of unknown single letters");
        Equal(3, WindowsOcrService.CountWordsInShortRuns(["a", "b", "c", "d"], latinDominant: true),
            "whitelisted 'a' breaks the run; the 'b c d' run still counts on its own");
        True(WindowsOcrService.CountWordsInShortRuns(["=", "+", "(", ")", "x"], latinDominant: true) == 0,
            "operators and brackets never count as fragments");
        Equal(0, WindowsOcrService.CountWordsInShortRuns(["我们", "是", "好", "朋友"], latinDominant: false),
            "CJK prose with engine-inserted spaces is not fragmentation");
        Equal(2, WindowsOcrService.CountWordsInShortRuns(["姹", "r", "result", "=", "awa", "it"], latinDominant: true),
            "'姹 r' on a Latin line is the zh-Hans pack misreading Latin text");
        // Whole-line scoring follows the same rules.
        Equal((double)WindowsOcrService.GlyphCount("There is a bug in it"),
            WindowsOcrService.Score("There is a bug in it"), "isolated 'is'/'a'/'in'/'it' are not fragmentation");
        Equal((double)WindowsOcrService.GlyphCount("我们 是 好 的 朋友"),
            WindowsOcrService.Score("我们 是 好 的 朋友"), "CJK prose scores full glyph count");

        // The short-circuit: a clean upscaled read that beats 1x ends the pass.
        True(WindowsOcrService.IsCleanRead(complete2x), "a complete clean read stops the upscale loop");
        True(!WindowsOcrService.IsCleanRead(split3x), "'Th e' is not clean, so the loop would continue");
        True(!WindowsOcrService.IsCleanRead(""), "empty is not a clean read");
        True(WindowsOcrService.IsCleanRead(garbage1x) == false, "a run of misread CJK glyphs is not clean");
        True(WindowsOcrService.IsCleanRead("var x = a + b;"), "operators and whitelisted words are clean code");
    }

    private static void BuiltInBilingualOcrReadsEnglishChineseMixedAndDarkMode()
    {
        True(WindowsOcrService.IsSupported, "built-in bilingual OCR must always be supported offline");
        True(WindowsOcrService.HasEnglishOcrInstalled(), "built-in bilingual OCR must satisfy English OCR readiness without Windows language packs");

        static byte[] RenderSamplePng(string text, bool darkMode, float fontSize = 18f)
        {
            using var bmp = new Bitmap(760, 88, PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(bmp);
            g.Clear(darkMode ? Color.FromArgb(24, 24, 28) : Color.White);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            using var font = new Font("Microsoft YaHei UI", fontSize, FontStyle.Regular, GraphicsUnit.Pixel);
            using var brush = new SolidBrush(darkMode ? Color.FromArgb(238, 240, 244) : Color.FromArgb(20, 20, 24));
            g.DrawString(text, font, brush, new PointF(16, 26));
            using var ms = new MemoryStream();
            bmp.Save(ms, ImageFormat.Png);
            return ms.ToArray();
        }

        var cases = new[]
        {
            (Label: "English", Png: RenderSamplePng("The build failed because a required dependency is missing.", darkMode: false), MustContain: new[] { "build", "failed", "dependency", "missing" }),
            (Label: "Chinese", Png: RenderSamplePng("网络连接超时，请检查代理配置后重试。", darkMode: false), MustContain: new[] { "网络连接超时", "代理配置", "重试" }),
            (Label: "Mixed CN+EN", Png: RenderSamplePng("使用 GitHub Actions 自动构建 Release 安装包", darkMode: false), MustContain: new[] { "GitHub", "Actions", "自动构建", "Release", "安装包" }),
            (Label: "Dark mode EN", Png: RenderSamplePng("Settings Privacy Local OCR Ready", darkMode: true, fontSize: 15f), MustContain: new[] { "Settings", "Privacy", "OCR", "Ready" }),
        };

        foreach (var item in cases)
        {
            var (recognized, trace) = WindowsOcrService.RecognizeTracedAsync(item.Png, "auto").GetAwaiter().GetResult();
            Console.WriteLine($"  [ocr-bilingual] {item.Label}: engine={trace.EngineTag} scale={trace.ScaleFactor}x {trace.ElapsedMs}ms -> {recognized}");
            Equal("paddle-v6-tiny", trace.EngineTag, $"{item.Label} must use built-in bilingual PP-OCRv6");
            foreach (var needle in item.MustContain)
            {
                True(recognized.Contains(needle, StringComparison.OrdinalIgnoreCase),
                    $"{item.Label} OCR expected '{needle}' in '{recognized}'");
            }
        }
    }
}
