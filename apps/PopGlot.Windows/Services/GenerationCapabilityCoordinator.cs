using System.Text;
using PopGlot.Windows.Services.AiConnections;

namespace PopGlot.Windows.Services;

/// <summary>
/// Unified capability, effective wire semantics, budget conflict assessment,
/// and connection-test presentation shared across Web UI, WPF editor, save
/// validation, and test execution. HTTP routes delegate capability resolution
/// directly to the Rust <c>generation_policy</c> engine; managed routes report
/// their actual protocol rules without silent downgrades.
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

        if (profile.ExecutionFacts.IsManagedExecution)
        {
            return AssessManaged(profile);
        }

        var settings = profile.ToProviderSettings(coreSettings);
        return AssessHttp(settings, assessOverride, forVision);
    }

    internal static GenerationPolicyAssessmentDto AssessHttp(
        ProviderSettings settings,
        Func<ProviderSettings, bool, GenerationPolicyAssessmentDto>? assessOverride = null,
        bool forVision = false)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (assessOverride is not null)
        {
            return assessOverride(settings, forVision);
        }
        return CoreBridge.AssessGenerationPolicy(settings, forVision);
    }

    internal static GenerationPolicyAssessmentDto AssessManaged(ProviderProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var level = ServiceDraftCoordinator.NormalizeReasoningLevel(profile.ReasoningLevel);
        var modelId = TextRouteMenu.ModelName(profile);
        var kind = profile.ResolvedExecutionKind;

        return kind switch
        {
            EngineExecutionKind.ChatGptDirect => AssessChatGptDirect(modelId, level),
            EngineExecutionKind.CodexAppServer => AssessCodex(profile, modelId, level),
            EngineExecutionKind.OmpRpc => AssessOmp(profile, modelId, level),
            _ => new GenerationPolicyAssessmentDto(
                ProviderType: ProviderType.OpenAiCompatible,
                RawModelId: modelId,
                EffectiveCapabilityMode: GenerationCapabilityMode.FollowModel,
                CapabilitySource: "unknown_managed",
                CapabilityLabel: "托管执行线路",
                SupportsThinkingControl: false,
                SupportsOff: false,
                SupportedLevels: ["auto"],
                OmitsReasoningControl: true,
                EffectiveLevelLabel: "跟随服务端默认",
                WireControlPreview: "omitted/follow-service",
                OutputCapField: "n/a",
                SharesOutputBudget: false,
                UsesManualBudget: false,
                ManualThinkingBudget: 0,
                ReservedThinkingTokens: 0,
                MinRequiredOutputTokens: 0,
                EffectiveOutputTokensPreview: 0,
                MaxSegmentChars: 6712,
                MaxSegments: CoreBridge.MaxSegments,
                IsValid: true,
                ConflictReason: null,
                Notes: []),
        };
    }

    private static GenerationPolicyAssessmentDto AssessChatGptDirect(string modelId, string level)
    {
        var supportsNone = ChatGptDirectBackend.SupportsNoneEffort(modelId);
        var supported = supportsNone
            ? new[] { "auto", "off", "low", "medium", "high" }
            : new[] { "auto", "low", "medium", "high" };

        string? conflict = level == "off" && !supportsNone
            ? $"模型 {modelId} 不支持关闭思考（none）；请改用自动或 low/medium/high，不会静默降为 minimal。"
            : null;
        var (omits, effectiveLabel, wirePreview) = level switch
        {
            "auto" => (true, "跟随 ChatGPT 默认（省略 reasoning）", "omitted/follow-service"),
            "off" when supportsNone => (false, "关闭思考（effort=none）", "reasoning.effort=none"),
            "off" => (true, "当前模型不支持关闭（none）", "unsupported:off"),
            _ => (false, $"推理强度 {level}", $"reasoning.effort={level}"),
        };

        return new GenerationPolicyAssessmentDto(
            ProviderType: ProviderType.OpenAiResponses,
            RawModelId: modelId,
            EffectiveCapabilityMode: supportsNone ? GenerationCapabilityMode.EffortWithNone : GenerationCapabilityMode.Effort,
            CapabilitySource: "managed_chatgpt_direct",
            CapabilityLabel: "ChatGPT 官方 Responses",
            SupportsThinkingControl: true,
            SupportsOff: supportsNone,
            SupportedLevels: supported,
            OmitsReasoningControl: omits,
            EffectiveLevelLabel: effectiveLabel,
            WireControlPreview: wirePreview,
            OutputCapField: "server_managed",
            SharesOutputBudget: true,
            UsesManualBudget: false,
            ManualThinkingBudget: 0,
            ReservedThinkingTokens: 0,
            MinRequiredOutputTokens: 0,
            EffectiveOutputTokensPreview: 0,
            MaxSegmentChars: 6712,
            MaxSegments: CoreBridge.MaxSegments,
            IsValid: conflict is null,
            ConflictReason: conflict,
            Notes: ["ChatGPT 直连选择“自动”时不发送 reasoning 字段，由官方服务按模型默认处理。"]);
    }

    private static GenerationPolicyAssessmentDto AssessCodex(ProviderProfile profile, string modelId, string level)
    {
        var cap = ManagedModelCapabilityCatalog.TryResolve(
            EngineExecutionKind.CodexAppServer,
            profile.CliConnection,
            modelId);
        var reported = cap?.SupportedLevels;

        string[] supported;
        bool supportsOff;
        bool supportsControl;
        GenerationCapabilityMode effectiveMode;
        string? conflict = null;
        bool omits;
        string effectiveLabel;
        string wirePreview;
        string[] notes;

        if (reported is not null)
        {
            var levelList = new List<string> { "auto" };
            supportsOff = reported.Contains("none", StringComparer.OrdinalIgnoreCase);
            if (supportsOff)
            {
                levelList.Add("off");
            }
            foreach (var candidate in new[] { "low", "medium", "high" })
            {
                if (reported.Contains(candidate, StringComparer.OrdinalIgnoreCase))
                {
                    levelList.Add(candidate);
                }
            }
            supported = [.. levelList];
            supportsControl = supported.Length > 1;
            effectiveMode = !supportsControl
                ? GenerationCapabilityMode.None
                : supportsOff
                    ? GenerationCapabilityMode.EffortWithNone
                    : GenerationCapabilityMode.Effort;

            var reportedDisplay = reported.Length > 0 ? string.Join("/", reported) : "无";
            if (level == "auto")
            {
                omits = true;
                effectiveLabel = "跟随 Codex 默认（省略 turn.effort）";
                wirePreview = "omitted/follow-service";
            }
            else if (level == "off")
            {
                if (supportsOff)
                {
                    omits = false;
                    effectiveLabel = "关闭思考（effort=none）";
                    wirePreview = "turn.effort=none";
                }
                else
                {
                    omits = true;
                    effectiveLabel = "当前模型不支持关闭（none）";
                    wirePreview = "unsupported:off";
                    conflict = $"Codex 模型 {modelId} 不支持关闭思考（none；支持：{reportedDisplay}）；请改用自动或受支持档位，不会静默降为 minimal。";
                }
            }
            else if (supported.Contains(level, StringComparer.Ordinal))
            {
                omits = false;
                effectiveLabel = $"turn.effort={level}";
                wirePreview = $"turn.effort={level}";
            }
            else
            {
                omits = true;
                effectiveLabel = $"当前模型不支持 {level}";
                wirePreview = $"unsupported:{level}";
                conflict = $"Codex 模型 {modelId} 不支持思考档位 {level}（支持：{reportedDisplay}）；请改用自动或受支持档位。";
            }

            notes =
            [
                "能力列表来自 Codex model/list 实际返回的 supportedReasoningEfforts。",
                "选择“自动”时 turn/start 省略 effort 字段，跟随模型默认。",
            ];
        }
        else
        {
            supported = ["auto"];
            supportsOff = false;
            supportsControl = false;
            effectiveMode = GenerationCapabilityMode.FollowModel;
            omits = true;
            if (level == "auto")
            {
                effectiveLabel = "跟随 Codex 默认（省略 turn.effort）";
                wirePreview = "omitted/follow-service";
            }
            else
            {
                effectiveLabel = $"未知模型暂不支持强制 {level}";
                wirePreview = $"unknown:{level}";
                conflict = $"Codex 模型 {modelId} 尚无能力元数据（未返回 supportedReasoningEfforts），当前无法验证思考档位「{level}」；请先刷新模型列表确认，或改用自动。";
            }

            notes =
            [
                "当前尚未获取到该模型的 supportedReasoningEfforts 元数据，暂只确认支持“自动（省略 turn.effort）”。",
            ];
        }

        return new GenerationPolicyAssessmentDto(
            ProviderType: ProviderType.OpenAiResponses,
            RawModelId: modelId,
            EffectiveCapabilityMode: effectiveMode,
            CapabilitySource: "managed_codex",
            CapabilityLabel: "Codex App Server",
            SupportsThinkingControl: supportsControl,
            SupportsOff: supportsOff,
            SupportedLevels: supported,
            OmitsReasoningControl: omits,
            EffectiveLevelLabel: effectiveLabel,
            WireControlPreview: wirePreview,
            OutputCapField: "codex_managed",
            SharesOutputBudget: true,
            UsesManualBudget: false,
            ManualThinkingBudget: 0,
            ReservedThinkingTokens: 0,
            MinRequiredOutputTokens: 0,
            EffectiveOutputTokensPreview: 0,
            MaxSegmentChars: 6712,
            MaxSegments: CoreBridge.MaxSegments,
            IsValid: conflict is null,
            ConflictReason: conflict,
            Notes: notes);
    }

    private static GenerationPolicyAssessmentDto AssessOmp(ProviderProfile profile, string modelId, string level)
    {
        var cap = ManagedModelCapabilityCatalog.TryResolve(
            EngineExecutionKind.OmpRpc,
            profile.CliConnection,
            modelId);
        var supportsThinking = cap?.SupportsThinking;

        string[] supported;
        bool supportsControl;
        bool supportsOff;
        GenerationCapabilityMode effectiveMode;
        string? conflict = null;
        bool omits;
        string effectiveLabel;
        string wirePreview;
        string[] notes;

        if (supportsThinking == true)
        {
            supported = ["auto", "off", "low", "medium", "high"];
            supportsControl = true;
            supportsOff = true;
            effectiveMode = GenerationCapabilityMode.EffortWithNone;
            if (level == "auto")
            {
                omits = true;
                effectiveLabel = "跟随 OMP 默认（未强制 set_thinking_level）";
                wirePreview = "omitted/follow-service";
            }
            else
            {
                omits = false;
                effectiveLabel = $"set_thinking_level={level}";
                wirePreview = $"set_thinking_level={level}";
            }

            notes =
            [
                "模型元数据声明支持思考控制（reasoning=true）；选择“自动”时不发送 set_thinking_level。",
            ];
        }
        else if (supportsThinking == false)
        {
            supported = ["auto"];
            supportsControl = false;
            supportsOff = false;
            effectiveMode = GenerationCapabilityMode.None;
            omits = true;
            if (level == "auto")
            {
                effectiveLabel = "跟随 OMP 默认（模型不支持思考调节）";
                wirePreview = "omitted/follow-service";
            }
            else
            {
                effectiveLabel = $"模型声明不支持思考调节（{level} 无效）";
                wirePreview = $"unsupported:{level}";
                conflict = $"OMP 模型 {modelId} 声明不支持思考调节（reasoning=false），无法使用「{level}」；请改用自动。";
            }

            notes =
            [
                "模型元数据声明 reasoning=false，仅支持“自动（不发送 set_thinking_level）”。",
            ];
        }
        else
        {
            supported = ["auto"];
            supportsControl = false;
            supportsOff = false;
            effectiveMode = GenerationCapabilityMode.FollowModel;
            omits = true;
            if (level == "auto")
            {
                effectiveLabel = "跟随 OMP 默认（未强制 set_thinking_level）";
                wirePreview = "omitted/follow-service";
            }
            else
            {
                effectiveLabel = $"未知模型暂不支持强制 {level}";
                wirePreview = $"unknown:{level}";
                conflict = $"OMP 模型 {modelId} 尚无思考能力元数据，无法确认是否支持「{level}」；请先刷新模型列表确认，或改用自动。";
            }

            notes =
            [
                "当前尚未获取到该 OMP 模型的思考能力元数据，仅确认支持“自动（不发送 set_thinking_level）”。",
            ];
        }

        return new GenerationPolicyAssessmentDto(
            ProviderType: ProviderType.OpenAiCompatible,
            RawModelId: modelId,
            EffectiveCapabilityMode: effectiveMode,
            CapabilitySource: "managed_omp",
            CapabilityLabel: "OMP RPC",
            SupportsThinkingControl: supportsControl,
            SupportsOff: supportsOff,
            SupportedLevels: supported,
            OmitsReasoningControl: omits,
            EffectiveLevelLabel: effectiveLabel,
            WireControlPreview: wirePreview,
            OutputCapField: "omp_managed",
            SharesOutputBudget: true,
            UsesManualBudget: false,
            ManualThinkingBudget: 0,
            ReservedThinkingTokens: 0,
            MinRequiredOutputTokens: 0,
            EffectiveOutputTokensPreview: 0,
            MaxSegmentChars: 6712,
            MaxSegments: CoreBridge.MaxSegments,
            IsValid: conflict is null,
            ConflictReason: conflict,
            Notes: notes);
    }

    internal static string DescribeProtocolName(ProviderType providerType, EngineExecutionKind executionKind = EngineExecutionKind.NativeApi) =>
        executionKind switch
        {
            EngineExecutionKind.ChatGptDirect => "ChatGPT Direct (Responses)",
            EngineExecutionKind.CodexAppServer => "Codex App Server",
            EngineExecutionKind.OmpRpc => "OMP RPC",
            _ => providerType switch
            {
                ProviderType.OpenAiCompatible => "OpenAI Chat",
                ProviderType.OpenAiResponses => "OpenAI Responses",
                ProviderType.AnthropicMessages => "Anthropic Messages",
                ProviderType.GeminiGenerateContent => "Gemini generateContent",
                _ => providerType.ToString(),
            },
        };

    internal static (string ProtocolLabel, string ModelId, string EffectiveReasoning, bool HasBody, bool UpstreamConfirmed, string? FinishReason, ushort? StatusCode, string Detail)
        SummarizeTestOutcome(
            ProviderProfile? profile,
            ProviderSettings? draftSettings,
            TranslationResponse response)
    {
        var execKind = profile?.ResolvedExecutionKind ?? EngineExecutionKind.NativeApi;
        var diag = response.Diagnostics;
        var cliDiag = response.CliDiagnostics;
        var directDiag = response.DirectDiagnostics;

        var protocol = DescribeProtocolName(diag?.ProviderType ?? draftSettings?.ProviderType ?? profile?.ProviderType ?? ProviderType.OpenAiCompatible, execKind);
        var model = !string.IsNullOrWhiteSpace(diag?.ModelId)
            ? diag.ModelId
            : directDiag?.ModelId
              ?? cliDiag?.ModelId
              ?? (!string.IsNullOrWhiteSpace(draftSettings?.TextModel) ? draftSettings.TextModel : profile?.TextModel)
              ?? string.Empty;
        var effectiveReasoning = diag?.EffectiveReasoning
            ?? directDiag?.EffectiveReasoning
            ?? cliDiag?.EffectiveReasoning
            ?? "auto";
        var hasBody = diag?.HasResponseBody
            ?? directDiag?.HasResponseBody
            ?? cliDiag?.HasResponseBody
            ?? !string.IsNullOrWhiteSpace(response.Result.TranslatedText);
        var upstreamConfirmed = (diag?.UpstreamConfirmed
            ?? directDiag?.UpstreamConfirmed
            ?? cliDiag?.UpstreamConfirmed
            ?? (!response.Result.IsPartial && hasBody))
            && !response.Result.IsPartial;
        var finishReason = diag?.FinishReason ?? directDiag?.FinishReason ?? cliDiag?.FinishReason;
        ushort? statusCode = diag is { StatusCode: > 0 } ? diag.StatusCode : null;

        var sb = new StringBuilder();
        sb.Append($"协议 {protocol}");
        if (!string.IsNullOrWhiteSpace(model))
        {
            sb.Append($" · 模型 {model}");
        }
        sb.Append($" · 思考 {effectiveReasoning}");
        sb.Append(hasBody ? " · 有正文" : " · 无正文");
        if (upstreamConfirmed)
        {
            sb.Append(" · 已发送且上游已确认");
        }
        else
        {
            sb.Append(" · 请求已发送但上游未确认完整完成");
        }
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
