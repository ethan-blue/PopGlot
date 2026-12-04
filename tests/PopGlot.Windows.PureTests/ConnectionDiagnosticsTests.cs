using PopGlot.Windows.Services;

namespace PopGlot.Windows.PureTests;

/// <summary>
/// The engines page "test connection" outcome drives the toast, the row chip
/// and the persisted verification mark. The old WPF-bound tests for this were
/// deleted with the workbench, so the classifier is pinned here directly.
/// </summary>
internal static class ConnectionDiagnosticsTests
{
    private static void True(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    private static void Equal<T>(T expected, T actual, string message = "")
    {
        if (!Equals(expected, actual)) throw new InvalidOperationException($"{message} (expected {expected}, got {actual})");
    }

    public static void ClassifyUsesTypedKindsAndPolicyRefusals()
    {
        // The core's typed reason code is authoritative.
        Equal(ConnectionTestDiagnostics.OfflineOutcome,
            ConnectionTestDiagnostics.Classify(new TranslationErrorException(
                TranslationErrorKind.OfflineOnly, "安全离线模式已开启；未发送任何远程模型请求。")),
            "a safe-offline refusal is an offline outcome, never unreachable");
        Equal(ConnectionTestDiagnostics.PermissionOutcome,
            ConnectionTestDiagnostics.Classify(new TranslationErrorException(
                TranslationErrorKind.NetworkDisabled, "该服务位于局域网的另一台设备；需在设置中单独允许局域网模型后才会发送内容。")),
            "a LAN refusal is a permission outcome");
        Equal("auth", ConnectionTestDiagnostics.Classify(new TranslationErrorException(TranslationErrorKind.Unauthorized, "x")));
        Equal("rate", ConnectionTestDiagnostics.Classify(new TranslationErrorException(TranslationErrorKind.RateLimited, "x")));
        Equal("timeout", ConnectionTestDiagnostics.Classify(new TranslationErrorException(TranslationErrorKind.Timeout, "x")));
        Equal("unreachable", ConnectionTestDiagnostics.Classify(new TranslationErrorException(TranslationErrorKind.Transport, "x")));
        Equal("protocol", ConnectionTestDiagnostics.Classify(new TranslationErrorException(TranslationErrorKind.ParseError, "x")));
        Equal("cancel", ConnectionTestDiagnostics.Classify(new TranslationErrorException(TranslationErrorKind.Cancelled, "x")));
        Equal("fail", ConnectionTestDiagnostics.Classify(new TranslationErrorException(TranslationErrorKind.Configuration, "请求 ID 为空或过长。")),
            "an unhandled typed kind falls back to the text rules");

        // Text fallbacks cover exceptions raised outside the core.
        Equal(ConnectionTestDiagnostics.OfflineOutcome,
            ConnectionTestDiagnostics.Classify(new InvalidOperationException("网络访问未启用；未发送任何远程服务请求。请在设置中允许联网翻译。")),
            "the core's network-disabled wording is an offline outcome");
        Equal(ConnectionTestDiagnostics.OfflineOutcome,
            ConnectionTestDiagnostics.Classify(new InvalidOperationException("已开启安全离线模式或网络翻译已关闭；未发送任何请求。")),
            "the coordinator's offline wording is an offline outcome");
        Equal(ConnectionTestDiagnostics.PermissionOutcome,
            ConnectionTestDiagnostics.Classify(new InvalidOperationException("该服务位于局域网的另一台设备；需在设置中单独允许局域网模型后才会发送内容。")),
            "the LAN wording is a permission outcome");
        Equal("auth", ConnectionTestDiagnostics.Classify(new InvalidOperationException("Provider 鉴权失败（HTTP 401）。")));
        Equal("auth", ConnectionTestDiagnostics.Classify(new InvalidOperationException("未配置 API Key；请先在设置中填入对应服务的 API Key 或使用本地模型。")));
        Equal("rate", ConnectionTestDiagnostics.Classify(new InvalidOperationException("HTTP 429")));
        Equal("endpoint", ConnectionTestDiagnostics.Classify(new InvalidOperationException("HTTP 404")));
        Equal("model", ConnectionTestDiagnostics.Classify(new InvalidOperationException("HTTP 404：模型不存在")));
        Equal("timeout", ConnectionTestDiagnostics.Classify(new InvalidOperationException("请求超时")));
        Equal("unreachable", ConnectionTestDiagnostics.Classify(new InvalidOperationException("SSL handshake failed")));
        Equal("fail", ConnectionTestDiagnostics.Classify(new InvalidOperationException("奇怪错误")));
        Equal("fail", ConnectionTestDiagnostics.Classify(new InvalidOperationException("截图识别失败")),
            "an OCR screenshot failure is not a permission refusal");

        // Descriptions: a policy refusal must say that nothing was sent and
        // must not tell the user to check a network that was never used.
        var offlineText = ConnectionTestRunner.DescribeFailureOutcome(ConnectionTestDiagnostics.OfflineOutcome);
        True(offlineText.Contains("未发送", StringComparison.Ordinal), offlineText);
        True(!offlineText.Contains("代理", StringComparison.Ordinal), "offline must not blame the proxy");
        True(ConnectionTestRunner.DescribeFailureOutcome(ConnectionTestDiagnostics.PermissionOutcome).Contains("未发送", StringComparison.Ordinal),
            "permission must also say nothing was sent");

        Equal("离线未发送", ConnectionTestDiagnostics.ShortLabel(ConnectionTestDiagnostics.OfflineOutcome));
        Equal("需先允许", ConnectionTestDiagnostics.ShortLabel(ConnectionTestDiagnostics.PermissionOutcome));
        Equal("连接失败", ConnectionTestDiagnostics.ShortLabel("unreachable"));
        Equal("超时", ConnectionTestDiagnostics.ShortLabel("timeout"));
        Equal("测试失败", ConnectionTestDiagnostics.ShortLabel(null));
        Equal("测试已取消", ConnectionTestRunner.DescribeFailureOutcome("cancel"), "a cancel must read as cancelled, not as a generic failure");
        True(!ConnectionTestDiagnostics.ShouldRecordEvidence("cancel"), "a cancel must not replace recorded evidence");
        True(ConnectionTestDiagnostics.ShouldRecordEvidence("fail") && ConnectionTestDiagnostics.ShouldRecordEvidence("auth"),
            "real failures are recorded");

        // Managed backends author their own guidance; it stays in the detail while the toast keeps the fixed sentence.
        var guidance = new InvalidOperationException("Codex 模型 codex-1 不支持关闭思考（none；支持：low）；请改用自动。");
        Equal(guidance.Message, ConnectionTestDiagnostics.DescribeBackendDetail(guidance, "fail"), "managed guidance is kept");
        Equal(ConnectionTestRunner.DescribeFailureOutcome("fail"), ConnectionTestDiagnostics.DescribeBackendSummary(guidance, "fail"),
            "the managed toast keeps the fixed sentence");
        var lan = new InvalidOperationException("该服务位于局域网的另一台设备；需在设置中单独允许局域网模型后才会发送内容。");
        Equal(lan.Message, ConnectionTestDiagnostics.DescribeBackendSummary(lan, ConnectionTestDiagnostics.PermissionOutcome),
            "a policy refusal keeps the core's wording in the toast too");

        // Detail keeps the core's own switch-naming wording only for policy
        // refusals; every other outcome uses the fixed sentence.
        var offline = new TranslationErrorException(
            TranslationErrorKind.OfflineOnly,
            "安全离线模式已开启；未发送任何远程模型请求。可使用本机 (localhost) 模型，或关闭安全离线模式。");
        Equal(offline.Message, ConnectionTestDiagnostics.DescribeDetail(offline, ConnectionTestDiagnostics.OfflineOutcome),
            "offline keeps the core's wording");
        var auth = new InvalidOperationException("Provider 鉴权失败（HTTP 401）。sk-ABCDEFGHIJKLMNOPQRSTUVWXYZ0123");
        Equal(ConnectionTestRunner.DescribeFailureOutcome("auth"), ConnectionTestDiagnostics.DescribeDetail(auth, "auth"),
            "auth uses the fixed sentence so upstream text never leaks");
    }
}
