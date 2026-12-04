using System.Security.Cryptography;
using System.Text;

namespace PopGlot.Windows.Services;

internal enum VerificationApplyResult
{
    Applied,
    Missing,
    Stale,
    Busy,
    Cancelled,
}

/// <summary>
/// Identity of one connection test. The credential slot is a revision counter,
/// never the key and never a hash of the key.
/// </summary>
internal readonly record struct VerificationLease(
    string ProfileId,
    string ConnectionVersion,
    int CredentialRevision,
    string EvidenceFingerprint);

/// <summary>
/// What a later save may keep after an editor test. Null fields mean the old
/// healthy mark must not be copied onto the new draft.
/// </summary>
internal readonly record struct EditorEvidenceDecision(
    string? Outcome,
    DateTime? TestedAtUtc,
    string? Fingerprint);

internal static class ProfileVerification
{
    public static string ConnectionVersion(ProviderProfile profile)
    {
        var material = string.Join('\n',
            profile.ProviderType,
            NormalizeBase(profile.ApiBaseUrl),
            (profile.TextEndpoint ?? string.Empty).Trim(),
            (profile.TextModel ?? string.Empty).Trim(),
            HeaderText(profile.ExtraHeaders),
            (profile.AnthropicVersion ?? string.Empty).Trim(),
            profile.AllowInsecureTls,
            ServiceDraftCoordinator.NormalizeReasoningLevel(profile.ReasoningLevel),
            profile.CapabilityMode.ToString(),
            (profile.CompatibleModelId ?? string.Empty).Trim(),
            profile.ContextTokens.ToString(System.Globalization.CultureInfo.InvariantCulture),
            profile.OutputTokens.ToString(System.Globalization.CultureInfo.InvariantCulture),

            // P05: the execution dimension changes what a "connection test"
            // means — evidence for an API route must never cover a CLI route
            // or vice versa, and a CLI connection change (path/version/model)
            // invalidates it the same way an address change does.
            (profile.ExecutionKind ?? string.Empty).Trim(),
            profile.DirectConnection is { } direct ? $"{direct.AccountId}\n{direct.ModelId}\n{direct.Enabled}" : "",
            profile.CliConnection is { } cli
                ? string.Join('\n',
                    cli.ExecutablePath.Trim(),
                    cli.ExpectedVersion.Trim(),
                    cli.ModelId.Trim(),
                    cli.UpstreamProviderId?.Trim() ?? string.Empty,
                    cli.Enabled)
                : string.Empty);
        return Hash(material);
    }

    /// <summary>
    /// Evidence binding for the connection and credential revision that were
    /// actually tested. Changing the model, address, or credential revision
    /// produces a different value. The key itself is not an input.
    /// </summary>
    public static string EvidenceFingerprint(ProviderProfile profile, bool credentialAvailable) =>
        Hash(string.Join('\n',
            ConnectionVersion(profile),
            profile.CredentialRevision.ToString(System.Globalization.CultureInfo.InvariantCulture),
            credentialAvailable));

    public static VerificationLease Capture(ProviderProfile profile, bool credentialAvailable) =>
        new(
            profile.Id,
            ConnectionVersion(profile),
            profile.CredentialRevision,
            EvidenceFingerprint(profile, credentialAvailable));

    /// <summary>
    /// Lease for a key that is typed but not saved yet. The saved profile stays
    /// at its current revision, so applying this lease cannot stamp the old row.
    /// </summary>
    public static VerificationLease CaptureForProspectiveCredential(ProviderProfile profile)
    {
        var copy = profile.Clone();
        copy.CredentialRevision = profile.CredentialRevision + 1;
        return Capture(copy, credentialAvailable: true);
    }

    public static EditorEvidenceDecision Decide(
        VerificationLease? pending,
        string? pendingOutcome,
        DateTime? pendingTestedAtUtc,
        ProviderProfile? existing,
        ProviderProfile draft,
        bool keyWritten,
        bool credentialAvailable)
    {
        var fingerprint = EvidenceFingerprint(draft, credentialAvailable);
        if (pending is { } lease &&
            pendingTestedAtUtc is not null &&
            !string.IsNullOrWhiteSpace(pendingOutcome) &&
            string.Equals(lease.EvidenceFingerprint, fingerprint, StringComparison.Ordinal) &&
            lease.CredentialRevision == draft.CredentialRevision &&
            string.Equals(lease.ConnectionVersion, ConnectionVersion(draft), StringComparison.Ordinal))
        {
            return new EditorEvidenceDecision(pendingOutcome, pendingTestedAtUtc, lease.EvidenceFingerprint);
        }

        if (!keyWritten &&
            existing is not null &&
            string.Equals(existing.LastTestFingerprint, fingerprint, StringComparison.Ordinal))
        {
            return new EditorEvidenceDecision(
                existing.LastTestOutcome,
                existing.LastTestedAtUtc,
                existing.LastTestFingerprint);
        }

        return new EditorEvidenceDecision(null, null, null);
    }

    /// <summary>The saved-key mask is a placeholder, never a credential.</summary>
    public static bool IsMaskNotAKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return false;
        }

        foreach (var ch in key.Trim())
        {
            if (ch is not ('•' or '*' or '·' or '●'))
            {
                return false;
            }
        }

        return true;
    }

    public static bool CredentialAvailable(ProviderProfile profile)
    {
        if (profile.ExecutionFacts.IsManagedExecution || profile.CredentialCleared) return false;
        if (ProviderSettings.IsLocalBaseUrl(profile.ApiBaseUrl))
        {
            return true;
        }
        if (!CredentialOriginBinding.CanReuseStoredCredential(profile, profile.ApiBaseUrl))
        {
            return false;
        }

        try
        {
            var target = string.IsNullOrWhiteSpace(profile.CredentialTarget)
                ? $"PopGlot/provider/{profile.Id}"
                : profile.CredentialTarget;
            return CredentialStore.HasApiKey(target);
        }
        catch (Exception exception) when (
            exception is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private static string NormalizeBase(string? baseUrl)
    {
        var trimmed = (baseUrl ?? string.Empty).Trim();
        return Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) ? uri.AbsoluteUri : trimmed;
    }

    private static string HeaderText(IReadOnlyDictionary<string, string>? headers)
    {
        if (headers is null || headers.Count == 0)
        {
            return string.Empty;
        }

        return string.Join('\n', headers
            .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .Select(pair => $"{pair.Key.Trim().ToLowerInvariant()}:{pair.Value.Trim()}"));
    }

    private static string Hash(string material) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(material)));
}

/// <summary>
/// Outcome codes for a refusal that happens before any request leaves the
/// machine. These are policy outcomes, not connection failures, so they must
/// never read as "check your network or proxy".
/// </summary>
internal static class ConnectionTestDiagnostics
{
    public const string OfflineOutcome = "offline";
    public const string PermissionOutcome = "permission";

    public static string Classify(Exception exception)
    {
        if (exception is OperationCanceledException)
        {
            return "cancel";
        }

        // The core reports a typed reason code for every refusal it raises. It
        // is authoritative; the message text below is only a fallback for
        // exceptions raised outside the core (HttpClient, CLI backends).
        if (exception is TranslationErrorException typed && ClassifyKind(typed.Kind) is { } typedOutcome)
        {
            return typedOutcome;
        }

        var message = exception.Message ?? string.Empty;
        if (IsOfflineRefusal(message))
        {
            return OfflineOutcome;
        }

        if (IsPermissionRefusal(message))
        {
            return PermissionOutcome;
        }

        if (message.Contains("401", StringComparison.Ordinal) ||
            message.Contains("403", StringComparison.Ordinal) ||
            message.Contains("鉴权失败", StringComparison.Ordinal) ||
            message.Contains("密钥无效", StringComparison.Ordinal) ||
            message.Contains("API Key", StringComparison.Ordinal))
        {
            return "auth";
        }

        if (message.Contains("429", StringComparison.Ordinal) ||
            message.Contains("额度", StringComparison.Ordinal) ||
            message.Contains("限流", StringComparison.Ordinal))
        {
            return "rate";
        }

        if (message.Contains("404", StringComparison.Ordinal) &&
            message.Contains("模型", StringComparison.Ordinal))
        {
            return "model";
        }

        if (message.Contains("404", StringComparison.Ordinal))
        {
            return "endpoint";
        }

        if (message.Contains("超时", StringComparison.Ordinal) ||
            message.Contains("timeout", StringComparison.OrdinalIgnoreCase))
        {
            return "timeout";
        }

        if (message.Contains("未知的主机", StringComparison.Ordinal) ||
            message.Contains("No such host", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("getaddrinfo", StringComparison.OrdinalIgnoreCase))
        {
            return "endpoint";
        }

        if (message.Contains("SSE", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("text/event-stream", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("协议", StringComparison.Ordinal) ||
            (message.Contains("JSON", StringComparison.OrdinalIgnoreCase) &&
             message.Contains("流", StringComparison.Ordinal)))
        {
            return "protocol";
        }

        if (message.Contains("SSL", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("TLS", StringComparison.OrdinalIgnoreCase))
        {
            return "unreachable";
        }

        return "fail";
    }

    private static string? ClassifyKind(TranslationErrorKind kind) => kind switch
    {
        TranslationErrorKind.Cancelled => "cancel",
        TranslationErrorKind.OfflineOnly => OfflineOutcome,
        TranslationErrorKind.NetworkDisabled => PermissionOutcome,
        TranslationErrorKind.Unauthorized => "auth",
        TranslationErrorKind.RateLimited => "rate",
        TranslationErrorKind.Timeout => "timeout",
        TranslationErrorKind.Transport => "unreachable",
        TranslationErrorKind.ParseError => "protocol",
        _ => null,
    };

    private static bool IsOfflineRefusal(string message) =>
        message.Contains("安全离线模式", StringComparison.Ordinal) ||
        message.Contains("网络访问未启用", StringComparison.Ordinal) ||
        message.Contains("网络翻译已关闭", StringComparison.Ordinal) ||
        message.Contains("网络已关闭", StringComparison.Ordinal) ||
        message.Contains("离线模式", StringComparison.Ordinal);

    private static bool IsPermissionRefusal(string message) =>
        message.Contains("局域网", StringComparison.Ordinal) ||
        (message.Contains("未发送", StringComparison.Ordinal) &&
         (message.Contains("上传", StringComparison.Ordinal) ||
          message.Contains("截图", StringComparison.Ordinal)));

    /// <summary>
    /// The user-facing detail for one failed upstream HTTP test. Policy refusals
    /// keep the core's own wording because it names the exact switch to flip;
    /// every other outcome uses the fixed description so upstream text never leaks.
    /// </summary>
    public static string DescribeDetail(Exception exception, string outcome) =>
        outcome is OfflineOutcome or PermissionOutcome
            ? SecretRedactor.Redact(exception.Message)
            : ConnectionTestRunner.DescribeFailureOutcome(outcome);

    /// <summary>
    /// Detail for a failure raised by PopGlot's own managed backends (Codex
    /// app-server, OMP, ChatGPT direct). They author their own guidance — missing
    /// capability metadata, Bun not installed, login expired — which the fixed
    /// upstream sentences would throw away, so the message is shown redacted.
    /// A cancel keeps the fixed sentence: its message is harness text, not guidance.
    /// </summary>
    public static string DescribeBackendDetail(Exception exception, string outcome) =>
        outcome == "cancel"
            ? ConnectionTestRunner.DescribeFailureOutcome(outcome)
            : SecretRedactor.Redact(exception.Message);

    /// <summary>The toast line for a managed failure: the core's own wording for policy refusals, otherwise the fixed sentence.</summary>
    public static string DescribeBackendSummary(Exception exception, string outcome) =>
        outcome is OfflineOutcome or PermissionOutcome
            ? DescribeBackendDetail(exception, outcome)
            : ConnectionTestRunner.DescribeFailureOutcome(outcome);

    /// <summary>A cancel says nothing about the engine; it must never replace recorded evidence.</summary>
    public static bool ShouldRecordEvidence(string outcome) => outcome != "cancel";

    public static string ShortLabel(string? code) => code switch
    {
        "ok" => "上次成功",
        "auth" => "密钥无效",
        "model" => "模型不可用",
        "endpoint" => "地址错误",
        "rate" => "无额度/限流",
        "timeout" => "超时",
        "protocol" => "协议响应异常",
        "unreachable" => "连接失败",
        OfflineOutcome => "离线未发送",
        PermissionOutcome => "需先允许",
        "cancel" => "已取消",
        _ => "测试失败",
    };
}

internal static class ModelCatalogMessages
{
    public static string DescribeLoad(int count) =>
        count <= 0
            ? "未找到模型，可手动输入"
            : $"模型目录已更新 · {count} 个";
}
