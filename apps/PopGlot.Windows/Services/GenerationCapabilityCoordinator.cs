using System.Text;

namespace PopGlot.Windows.Services;

/// <summary>
/// Unified capability, effective wire semantics, budget conflict assessment,
/// and connection-test presentation shared across Web UI, save validation, and
/// test execution. Capability resolution delegates directly to the Rust
/// <c>generation_policy</c> engine.
/// </summary>
internal static class GenerationCapabilityCoordinator
{
    internal static GenerationPolicyAssessmentDto AssessProfile(
        ProviderProfile profile,
        ProviderSettings coreSettings,
        Func<ProviderSettings, bool, GenerationPolicyAssessmentDto>? assessOverride = null,
        bool forVision = false)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(coreSettings);
        return AssessHttp(profile.ToProviderSettings(coreSettings), assessOverride, forVision);
    }

    internal static GenerationPolicyAssessmentDto AssessHttp(
        ProviderSettings settings,
        Func<ProviderSettings, bool, GenerationPolicyAssessmentDto>? assessOverride = null,
        bool forVision = false)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return assessOverride is not null
            ? assessOverride(settings, forVision)
            : CoreBridge.AssessGenerationPolicy(settings, forVision);
    }

    internal static string DescribeProtocolName(ProviderType providerType) => providerType switch
    {
        ProviderType.OpenAiCompatible => "OpenAI Chat",
        ProviderType.OpenAiResponses => "OpenAI Responses",
        ProviderType.AnthropicMessages => "Anthropic Messages",
        ProviderType.GeminiGenerateContent => "Gemini generateContent",
        _ => providerType.ToString(),
    };

    internal static (string ProtocolLabel, string ModelId, string EffectiveReasoning, bool HasBody, bool UpstreamConfirmed, string? FinishReason, ushort? StatusCode, string Detail)
        SummarizeTestOutcome(
            ProviderProfile? profile,
            ProviderSettings? draftSettings,
            TranslationResponse response)
    {
        var diag = response.Diagnostics;
        var protocol = DescribeProtocolName(diag?.ProviderType ?? draftSettings?.ProviderType ?? profile?.ProviderType ?? ProviderType.OpenAiCompatible);
        var model = !string.IsNullOrWhiteSpace(diag?.ModelId)
            ? diag.ModelId
            : (!string.IsNullOrWhiteSpace(draftSettings?.TextModel) ? draftSettings.TextModel : profile?.TextModel)
              ?? string.Empty;
        var effectiveReasoning = diag?.EffectiveReasoning ?? "auto";
        var hasBody = diag?.HasResponseBody ?? !string.IsNullOrWhiteSpace(response.Result.TranslatedText);
        var upstreamConfirmed = (diag?.UpstreamConfirmed ?? (!response.Result.IsPartial && hasBody))
            && !response.Result.IsPartial;
        var finishReason = diag?.FinishReason;
        ushort? statusCode = diag is { StatusCode: > 0 } ? diag.StatusCode : null;

        var sb = new StringBuilder();
        sb.Append($"协议 {protocol}");
        if (!string.IsNullOrWhiteSpace(model))
        {
            sb.Append($" · 模型 {model}");
        }
        sb.Append($" · 思考 {effectiveReasoning}");
        sb.Append(hasBody ? " · 有正文" : " · 无正文");
        sb.Append(upstreamConfirmed ? " · 已发送且上游已确认" : " · 请求已发送但上游未确认完整完成");
        if (!string.IsNullOrWhiteSpace(finishReason))
        {
            sb.Append($"（finish={finishReason}）");
        }
        if (statusCode is { } code)
        {
            sb.Append($" · HTTP {code}");
        }
        if (diag is { ResponseHeadersMs: > 0 })
        {
            sb.Append($" · 首包头 {diag.ResponseHeadersMs}ms");
        }

        return (protocol, model, effectiveReasoning, hasBody, upstreamConfirmed, finishReason, statusCode, sb.ToString());
    }

    internal static EngineCapabilitySummaryDto ToCapabilitySummary(GenerationPolicyAssessmentDto dto) =>
        new(
            EffectiveCapabilityMode: dto.EffectiveCapabilityMode.ToString(),
            CapabilitySource: dto.CapabilitySource,
            CapabilityLabel: dto.CapabilityLabel,
            SupportsThinkingControl: dto.SupportsThinkingControl,
            SupportsOff: dto.SupportsOff,
            SupportedLevels: dto.SupportedLevels,
            OmitsReasoningControl: dto.OmitsReasoningControl,
            EffectiveLevelLabel: dto.EffectiveLevelLabel,
            WireControlPreview: dto.WireControlPreview,
            OutputCapField: dto.OutputCapField,
            SharesOutputBudget: dto.SharesOutputBudget,
            UsesManualBudget: dto.UsesManualBudget,
            ManualThinkingBudget: dto.ManualThinkingBudget,
            MinRequiredOutputTokens: dto.MinRequiredOutputTokens,
            IsValid: dto.IsValid,
            ConflictReason: dto.ConflictReason,
            Notes: dto.Notes);
}
