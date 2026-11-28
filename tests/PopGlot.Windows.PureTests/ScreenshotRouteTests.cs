using System.IO;
using PopGlot.Windows;
using PopGlot.Windows.Services;

namespace PopGlot.Windows.PureTests;

/// <summary>
/// Screenshot route resolution rules that must hold with NO network and NO
/// native core: the vision leg is independent of the text leg. A user who
/// routes text through the built-in free engine (or a custom API) keeps the
/// screenshot vision service they configured; it never silently disappears
/// with the text route.
/// </summary>
internal static partial class Program
{
    private static ProviderProfile VisionCapableProfile(string id, bool internet = true) => new()
    {
        Id = id,
        Name = id,
        ProviderType = ProviderType.OpenAiCompatible,
        ApiBaseUrl = internet ? $"https://{id}.example/v1" : "http://127.0.0.1:11434/v1",
        TextEndpoint = "/chat/completions",
        VisionEndpoint = "/chat/completions",
        TextModel = "text-model",
        VisionModel = "vision-model",
        SupportsText = true,
        SupportsVision = true,
        CredentialTarget = $"PopGlot/provider/{id}",
    };

    private static ProviderProfile TextOnlyProfile(string id) => new()
    {
        Id = id,
        Name = id,
        ProviderType = ProviderType.OpenAiCompatible,
        ApiBaseUrl = $"https://{id}.example/v1",
        TextEndpoint = "/chat/completions",
        VisionEndpoint = "/chat/completions",
        TextModel = "text-model",
        VisionModel = string.Empty,
        SupportsText = true,
        SupportsVision = false,
        CredentialTarget = $"PopGlot/provider/{id}",
    };

    private static void ScreenshotVisionLegSurvivesFreeEnginePreference()
    {
        ProfileManager.ResetForTests();
        var vision = VisionCapableProfile("gemini-relay");
        CredentialVault.DeleteCredential(vision.CredentialTarget);
        CredentialVault.SaveCredential("pure-test-key", vision.CredentialTarget);

        // 1. Text on the free engine, one vision-capable configured engine:
        //    the vision leg still resolves to it; the HTTP text leg is empty.
        ProfileManager.Save(new CoreProductConfig
        {
            ActiveProfileId = vision.Id,
            VisionProfileId = null,
            PreferFreeEngine = true,
            Profiles = [vision],
        });
        var (text, visionRoute) = ProfileManager.ResolveRoutes();
        True(text is null, "the free engine must leave the HTTP text route empty");
        Equal(vision.Id, visionRoute?.Profile.Id, "the vision leg must keep following the configured default engine");
        // (The forced-vision-mode EXECUTION of this route is proven end to end in
        // LogicTests.ScreenshotPipelineE2ETests; ResolveRoute itself needs the
        // native decision table and does not belong in the pure host.)

        // 2. No key for an internet vision service: not ready, so no vision leg.
        CredentialVault.DeleteCredential(vision.CredentialTarget);
        (text, visionRoute) = ProfileManager.ResolveRoutes();
        True(visionRoute is null, "an internet vision service without a credential is not executable");
        CredentialVault.SaveCredential("pure-test-key", vision.CredentialTarget);

        // 3. An explicitly pinned vision profile wins over "follow the default".
        var other = VisionCapableProfile("other-vision");
        CredentialVault.SaveCredential("pure-test-key", other.CredentialTarget);
        ProfileManager.Save(new CoreProductConfig
        {
            ActiveProfileId = vision.Id,
            VisionProfileId = other.Id,
            PreferFreeEngine = true,
            Profiles = [vision, other],
        });
        (_, visionRoute) = ProfileManager.ResolveRoutes();
        Equal(other.Id, visionRoute?.Profile.Id, "an explicit VisionProfileId is honoured even when text is on the free engine");

        // 4. Unchanged rule: with a text profile active, "follow text" means
        //    follow THAT profile — a different vision-capable engine is NOT
        //    picked up implicitly.
        ProfileManager.Save(new CoreProductConfig
        {
            ActiveProfileId = "deepseek",
            VisionProfileId = null,
            PreferFreeEngine = false,
            Profiles = [TextOnlyProfile("deepseek"), vision],
        });
        (text, visionRoute) = ProfileManager.ResolveRoutes();
        Equal("deepseek", text?.Profile.Id);
        True(visionRoute is null, "a non-vision active profile keeps vision unavailable unless pinned explicitly");

        // 5. Nothing configured at all: both legs empty.
        ProfileManager.Save(new CoreProductConfig { Profiles = [] });
        (text, visionRoute) = ProfileManager.ResolveRoutes();
        True(text is null && visionRoute is null, "an empty config resolves no routes");

        CredentialVault.DeleteCredential(vision.CredentialTarget);
        CredentialVault.DeleteCredential(other.CredentialTarget);
    }

    /// <summary>
    /// The unavailable-route failure must produce a headline that names the
    /// real gap; it shares the OcrFailed kind with "OCR read nothing".
    /// </summary>
    private static void UnavailableScreenshotRouteHeadlineIsHonest()
    {
        Equal("截图翻译线路不可用",
            TranslationPanelWindow.FriendlyError("截图翻译方式设为「视觉模型直接翻译图片」，但当前没有可用的图片服务：未配置可用的图片服务，请先选择图片模型。", TranslationErrorKind.OcrFailed));
        Equal("截图翻译线路不可用",
            TranslationPanelWindow.FriendlyError("没有可用的截图翻译线路：本地 OCR 不可用，且没有可用的视觉线路。", TranslationErrorKind.OcrFailed));
        Equal("本地 OCR 没能识别出文字",
            TranslationPanelWindow.FriendlyError("本机 OCR 没有识别出文字。换个更清晰、字号更大的区域再试", TranslationErrorKind.OcrFailed));
        Equal("本地 OCR 没能识别出文字",
            TranslationPanelWindow.FriendlyError("系统未安装可用的 Windows OCR 语言包。", TranslationErrorKind.OcrFailed));
    }

    private static void UnavailableRouteCopyNamesModeAndGap()
    {
        var noVision = new ResolvedRoute(null, null, ScreenshotPipeline.Unavailable, false, "未配置可用的图片服务，请先选择图片模型。");
        var forcedVision = TranslationCoordinator.DescribeUnavailableScreenshotRoute(TranslationMode.VisionDirect, noVision, ocrAvailable: true);
        True(forcedVision.Contains("视觉模型直接翻译图片", StringComparison.Ordinal), forcedVision);
        True(forcedVision.Contains("未配置可用的图片服务", StringComparison.Ordinal), $"the Rust explanation must survive: {forcedVision}");
        var suggestion = TranslationCoordinator.SuggestForUnavailableScreenshotRoute(TranslationMode.VisionDirect, noVision, ocrAvailable: true);
        True(suggestion.Contains("自动选择", StringComparison.Ordinal), suggestion);
        True(suggestion.Contains("图片模型", StringComparison.Ordinal), suggestion);

        var withoutOcr = TranslationCoordinator.SuggestForUnavailableScreenshotRoute(TranslationMode.VisionDirect, noVision, ocrAvailable: false);
        True(withoutOcr.Contains("OCR 语言包", StringComparison.Ordinal), withoutOcr);
        True(!withoutOcr.Contains("用本机 OCR", StringComparison.Ordinal), "no OCR suggestion when there is no OCR engine");

        var forcedLocal = new ResolvedRoute(null, null, ScreenshotPipeline.Unavailable, false, "已指定本地 OCR，但系统没有可用的 OCR 语言包。");
        var localMessage = TranslationCoordinator.DescribeUnavailableScreenshotRoute(TranslationMode.LocalOcr, forcedLocal, ocrAvailable: false);
        True(localMessage.Contains("本机识别文字", StringComparison.Ordinal), localMessage);
        True(localMessage.Contains("OCR 语言包", StringComparison.Ordinal), localMessage);

        var auto = TranslationCoordinator.DescribeUnavailableScreenshotRoute(TranslationMode.Auto, new ResolvedRoute(null, null, ScreenshotPipeline.Unavailable, false, "本地 OCR 不可用，且没有可用的视觉线路：未配置可用的图片服务。"), ocrAvailable: false);
        True(auto.StartsWith("没有可用的截图翻译线路", StringComparison.Ordinal), auto);
        True(auto.Contains("本地 OCR 不可用", StringComparison.Ordinal), auto);

        // A vision service that exists but is blocked by policy is a different gap.
        var blocked = new ResolvedRoute(null, new ProviderRoute(VisionCapableProfile("v"), "PopGlot/provider/v"), ScreenshotPipeline.Unavailable, false, "所选图片服务为远程服务，但当前未允许截图离开设备。");
        var blockedMessage = TranslationCoordinator.DescribeUnavailableScreenshotRoute(TranslationMode.VisionDirect, blocked, ocrAvailable: true);
        True(blockedMessage.Contains("该图片服务当前不可用", StringComparison.Ordinal), blockedMessage);
        var blockedSuggestion = TranslationCoordinator.SuggestForUnavailableScreenshotRoute(TranslationMode.VisionDirect, blocked, ocrAvailable: true);
        True(blockedSuggestion.Contains("允许截图上传", StringComparison.Ordinal), blockedSuggestion);
    }
}

/// <summary>
/// Library list summaries are computed once per row: the virtualized list binds
/// each twice (text + tooltip) and the markdown-to-plain projection runs regexes.
/// </summary>
internal static partial class Program
{
    private static void LibraryRowSummariesAreComputedOnce()
    {
        var row = new PopGlot.Windows.Sections.LibraryRow(
            Guid.NewGuid(), "Title\nwith newline", "**bold** detail\n- item", "11-25 08:00", "2026-11-25 08:00", "划词",
            "英语 → 简体中文", "Title\nwith newline", "**bold** detail", "Explanation text", [], null, null);
        True(ReferenceEquals(row.TitleOneLine, row.TitleOneLine), "TitleOneLine must be cached (same string instance on repeat access)");
        True(ReferenceEquals(row.DetailOneLine, row.DetailOneLine), "DetailOneLine must be cached (same string instance on repeat access)");
        Equal("Title with newline", row.TitleOneLine);
        True(!row.DetailOneLine.Contains("**", StringComparison.Ordinal) && row.DetailOneLine.Contains("bold detail", StringComparison.Ordinal),
            "the one-line summary strips markdown and flattens lines: " + row.DetailOneLine);
    }
}
