//! Generation policy: the single place that turns the user's
//! `reasoning_level` plus the resolved output budget into each protocol's
//! native wire controls.
//!
//! ## Integration point (for the main thread)
//!
//! Call [`apply_generation_policy`] in `provider_sdk::prepare` AFTER the
//! protocol body has been built (every SDK-generated reasoning control has
//! been stripped: `reasoning_effort`, `reasoning`, `thinking`,
//! `generationConfig.thinkingConfig`, `output_config`, and all output-cap
//! fields — this module strips them again itself, so the call is idempotent).
//! It replaces both the interim `apply_reasoning_controls` helper and the
//! interim "raise the ceiling above the thinking budget" logic in
//! `provider_sdk.rs`: under this policy the thinking budget always lives
//! INSIDE the resolved total output budget (thinking <= total / 3), never on
//! top of it.
//!
//! `adaptive_output` must be the value already computed by
//! `crate::provider::output_token_limit(request, settings)`. The policy
//! defensively re-clamps it to the explicit `settings.output_tokens` ceiling
//! and to the hard product cap of 65 536 tokens.
//!
//! ## Capability model (conservative, known families only)
//!
//! - **`OpenAI` chat/Responses**: `gpt-5*` (non-chat variants) and the
//!   `o1`/`o3`/`o4` series (minus `o1-mini`/`o1-preview`) take
//!   `reasoning_effort` / `reasoning.effort`, require
//!   `max_completion_tokens` / `max_output_tokens`, and only accept the
//!   default temperature. Regular GPT-4/GPT-3.5 models and unknown gateway
//!   IDs never receive a reasoning control; an explicit level is a
//!   `Configuration` error instead of a silently ignored field.
//! - **GLM (OpenAI-compatible only)**: keeps the historical contract —
//!   switchable models (`glm-4.5` … `glm-5.2`, via
//!   [`crate::provider::glm_thinking_config`]) send
//!   `thinking: {"type": "enabled"|"disabled"}` and never `reasoning_effort`.
//!   `Auto` keeps the legacy default `disabled`.
//! - **Anthropic**: `claude` 4.7+/5+ reject manual budgets — they get
//!   adaptive output with `output_config.effort`. Claude 3.7 and 4.0–4.6 get
//!   a manual `thinking.budget_tokens` validated against the total budget.
//!   Older/non-thinking Claude models send nothing.
//! - **Gemini**: 3.x uses `thinkingLevel` (Flash additionally supports medium; `off` is
//!   rejected clearly — Pro has no medium/off and Flash cannot truly
//!   disable thinking, so we never fake an "off"). 2.5 uses
//!   `thinkingBudget` (Pro cannot be off; Flash disables with 0). Older or
//!   unrecognized Gemini models get no thinking control at all.
//!
//! No level is ever silently compressed or downgraded: an unsupported
//! combination is a `Configuration` error with an actionable message.

use crate::provider::{
    ProviderError, ProviderErrorKind, glm_thinking_config, strip_known_model_prefix,
};
use popglot_domain::{GenerationCapabilityMode, ProviderSettings, ProviderType, ReasoningLevel};
use serde::{Deserialize, Serialize};
use serde_json::{Value, json};

/// Hard product-wide cap on the total output budget (visible translation +
/// thinking) sent on the wire, regardless of what any adaptive computation
/// produced.
const MAX_TOTAL_OUTPUT_TOKENS: u32 = 65_536;

/// Anthropic's minimum extended-thinking budget; every manual budget this
/// module emits is at least this large.
const MIN_ANTHROPIC_THINKING_BUDGET: u32 = 1_024;

/// Minimum visible-output room reserved alongside a manual thinking budget.
/// Replaces the older rigid 3x rule so valid explicit ceilings (e.g. High 8192
/// inside 12k–20k total output) are not rejected needlessly while still
/// guaranteeing space for visible translation.
const MIN_VISIBLE_OUTPUT_RESERVE: u32 = 512;

/// Manual thinking budgets for the level names, shared by every protocol
/// that meters thoughts in tokens (Anthropic manual, Gemini 2.5).
const THINKING_BUDGET_LOW: u32 = 1_024;
const THINKING_BUDGET_MEDIUM: u32 = 4_096;
const THINKING_BUDGET_HIGH: u32 = 8_192;

/// Unified capability & generation policy assessment shared between Web UI,
/// WPF editor, save validation, connection tests, and runtime requests.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[allow(clippy::struct_excessive_bools)]
pub struct GenerationPolicyAssessment {
    pub provider_type: ProviderType,
    pub raw_model_id: String,
    pub effective_capability_mode: GenerationCapabilityMode,
    pub capability_source: String,
    pub capability_label: String,
    pub supports_thinking_control: bool,
    pub supports_off: bool,
    pub supported_levels: Vec<String>,
    pub omits_reasoning_control: bool,
    pub effective_level_label: String,
    pub wire_control_preview: String,
    pub output_cap_field: String,
    pub shares_output_budget: bool,
    pub uses_manual_budget: bool,
    pub manual_thinking_budget: u32,
    pub reserved_thinking_tokens: u32,
    pub min_required_output_tokens: u32,
    pub effective_output_tokens_preview: u32,
    pub max_segment_chars: usize,
    pub max_segments: usize,
    pub is_valid: bool,
    pub conflict_reason: Option<String>,
    pub notes: Vec<String>,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum CapabilityKind {
    OpenAiReasoningEffort {
        supports_none: bool,
        require_completion_cap: bool,
        strip_temperature: bool,
    },
    OpenAiReasoningFixed,
    GlmSwitchable,
    ToggleSwitch {
        auto_omits: bool,
    },
    EnableThinkingSwitch,
    AnthropicAdaptive,
    AnthropicManual,
    Gemini3ThinkingLevel {
        pro: bool,
    },
    Gemini25Manual {
        pro: bool,
    },
    NoThinking {
        is_unknown_alias: bool,
        known_reason: &'static str,
    },
}

struct ResolvedCapability {
    kind: CapabilityKind,
    mode: GenerationCapabilityMode,
    source: &'static str,
    label: String,
}

impl CapabilityKind {
    fn output_cap_field(self, provider_type: ProviderType) -> &'static str {
        match provider_type {
            ProviderType::OpenAiCompatible => match self {
                Self::OpenAiReasoningEffort {
                    require_completion_cap: true,
                    ..
                }
                | Self::OpenAiReasoningFixed => "max_completion_tokens",
                _ => "max_tokens",
            },
            ProviderType::OpenAiResponses => "max_output_tokens",
            ProviderType::AnthropicMessages => "max_tokens",
            ProviderType::GeminiGenerateContent => "generationConfig.maxOutputTokens",
        }
    }

    fn shares_output_budget(self, level: ReasoningLevel) -> bool {
        match self {
            Self::NoThinking { .. } => false,
            Self::OpenAiReasoningFixed => true,
            Self::OpenAiReasoningEffort { .. }
            | Self::AnthropicAdaptive
            | Self::AnthropicManual
            | Self::Gemini3ThinkingLevel { .. }
            | Self::Gemini25Manual { .. } => !matches!(level, ReasoningLevel::Off),
            Self::GlmSwitchable | Self::ToggleSwitch { .. } | Self::EnableThinkingSwitch => {
                matches!(
                    level,
                    ReasoningLevel::Low | ReasoningLevel::Medium | ReasoningLevel::High
                )
            }
        }
    }

    fn uses_manual_budget(self, level: ReasoningLevel) -> bool {
        matches!(self, Self::AnthropicManual | Self::Gemini25Manual { .. })
            && matches!(
                level,
                ReasoningLevel::Low | ReasoningLevel::Medium | ReasoningLevel::High
            )
    }
}

/// Evaluates the full capability, wire preview, budget bounds, and potential
/// legacy conflicts for `settings` (either text model or vision model).
#[must_use]
#[allow(clippy::too_many_lines)]
pub fn assess_generation_policy(
    settings: &ProviderSettings,
    for_vision: bool,
) -> GenerationPolicyAssessment {
    let raw_model = if for_vision {
        settings.vision_model.trim()
    } else {
        settings.text_model.trim()
    };
    let resolved = resolve_capability(settings, raw_model);
    let level = settings.reasoning_level;
    let supported_levels = supported_levels_for(&resolved.kind);
    let supports_thinking_control = !matches!(resolved.kind, CapabilityKind::NoThinking { .. })
        && !matches!(resolved.kind, CapabilityKind::OpenAiReasoningFixed);
    let supports_off = supported_levels.iter().any(|item| item == "off");

    let uses_manual_budget = resolved.kind.uses_manual_budget(level);
    let shares_output_budget = resolved.kind.shares_output_budget(level);
    let manual_thinking_budget = if uses_manual_budget {
        manual_budget(level)
    } else {
        0
    };
    let reserved_thinking_tokens = thinking_headroom(&resolved.kind, level);
    let min_required_output_tokens = if uses_manual_budget {
        manual_thinking_budget.saturating_add(MIN_VISIBLE_OUTPUT_RESERVE)
    } else {
        MIN_VISIBLE_OUTPUT_RESERVE
    };

    let explicit_output = popglot_domain::resolve_output_tokens(settings.output_tokens);
    let context = popglot_domain::resolve_context_tokens(settings.context_tokens);
    let preview_total = if explicit_output > 0 {
        explicit_output.min(MAX_TOTAL_OUTPUT_TOKENS)
    } else {
        crate::provider::MAX_MODEL_OUTPUT_TOKENS
            .saturating_add(reserved_thinking_tokens)
            .min(MAX_TOTAL_OUTPUT_TOKENS)
    };

    let (omits_reasoning_control, effective_level_label, fallback_wire_preview) =
        describe_effective_behavior(&resolved.kind, level);
    let mut probe_body = json!({});
    write_wire_controls(
        settings.provider_type,
        &resolved.kind,
        level,
        preview_total,
        &mut probe_body,
    );
    let wire_control_preview =
        extract_wire_controls_preview(settings.provider_type, &probe_body, &fallback_wire_preview);

    let mut notes = build_assessment_notes(&resolved, level, explicit_output, preview_total);
    let mut conflict_reason: Option<String> = None;

    // 1. Validate raw context/output window relationship first so legacy invalid
    //    cross-field configs fail with clear guidance.
    let usable_context = context.saturating_sub(2_048);
    if explicit_output > 0 && explicit_output.saturating_add(2_048) >= context {
        conflict_reason = Some(format!(
            "输出上限（{explicit_output}）与提示词预留（2048）合计达到或超过上下文窗口（{context}），请降低输出上限或增大上下文窗口。"
        ));
    }

    // 2. Validate level compatibility & manual thinking budget against total output.
    if conflict_reason.is_none()
        && let Err(err) =
            validate_capability_and_budget(&resolved.kind, raw_model, level, preview_total)
    {
        conflict_reason = Some(err.message);
    }

    // 3. Check session char budget under the resolved protocol behavior.
    let budget = popglot_domain::session_char_budget_with_policy(
        settings.context_tokens,
        settings.output_tokens,
        popglot_domain::SessionBudgetPolicy {
            thinking_reserve_tokens: reserved_thinking_tokens,
            shares_output_budget,
            uses_manual_budget,
        },
    );
    if conflict_reason.is_none() && budget.max_segment_chars == 0 {
        conflict_reason = Some(format!(
            "当前上下文窗口（{context}，可用 {usable_context}）或输出上限无法容纳思考预留（{reserved_thinking_tokens}）与至少 {MIN_VISIBLE_OUTPUT_RESERVE} 可见译文 tokens；请增大上下文/输出上限或降低思考级别。"
        ));
    }

    if conflict_reason.is_none()
        && !uses_manual_budget
        && shares_output_budget
        && explicit_output > 0
        && explicit_output < reserved_thinking_tokens.saturating_add(MIN_VISIBLE_OUTPUT_RESERVE)
    {
        notes.push(format!(
            "当前输出上限 {explicit_output} 与思考共享，较紧凑（建议 ≥ {} 以便同时容纳思考与完整译文）。",
            reserved_thinking_tokens.saturating_add(MIN_VISIBLE_OUTPUT_RESERVE)
        ));
    }

    GenerationPolicyAssessment {
        provider_type: settings.provider_type,
        raw_model_id: raw_model.to_owned(),
        effective_capability_mode: resolved.mode,
        capability_source: resolved.source.to_owned(),
        capability_label: resolved.label,
        supports_thinking_control,
        supports_off,
        supported_levels,
        omits_reasoning_control,
        effective_level_label,
        wire_control_preview,
        output_cap_field: resolved
            .kind
            .output_cap_field(settings.provider_type)
            .to_owned(),
        shares_output_budget,
        uses_manual_budget,
        manual_thinking_budget,
        reserved_thinking_tokens,
        min_required_output_tokens,
        effective_output_tokens_preview: preview_total,
        max_segment_chars: budget.max_segment_chars,
        max_segments: budget.max_segments,
        is_valid: conflict_reason.is_none(),
        conflict_reason,
        notes,
    }
}

pub(crate) fn adaptive_thinking_headroom(settings: &ProviderSettings, model: &str) -> u32 {
    let resolved = resolve_capability(settings, model);
    wire_thinking_headroom(&resolved.kind, model, settings.reasoning_level)
}

pub(crate) fn describe_sent_reasoning(
    settings: &ProviderSettings,
    model: &str,
    sent_body: Option<(ProviderType, &Value)>,
) -> String {
    let resolved = resolve_capability(settings, model);
    let (_, _, fallback_preview) =
        describe_effective_behavior(&resolved.kind, settings.reasoning_level);
    if let Some((provider_type, body)) = sent_body {
        let actual_fallback = if fallback_preview.starts_with("omitted/")
            || fallback_preview.starts_with("unsupported:")
        {
            fallback_preview.as_str()
        } else {
            "omitted"
        };
        return extract_wire_controls_preview(provider_type, body, actual_fallback);
    }
    let total = resolve_total_output_budget(settings, 0);
    let mut probe_body = json!({});
    write_wire_controls(
        settings.provider_type,
        &resolved.kind,
        settings.reasoning_level,
        total,
        &mut probe_body,
    );
    extract_wire_controls_preview(settings.provider_type, &probe_body, &fallback_preview)
}

fn extract_wire_controls_preview(
    provider_type: ProviderType,
    body: &Value,
    fallback: &str,
) -> String {
    match provider_type {
        ProviderType::OpenAiCompatible => {
            if let Some(effort) = body.get("reasoning_effort").and_then(Value::as_str) {
                return format!("reasoning_effort={effort}");
            }
            if let Some(thinking) = body.get("thinking") {
                return format_thinking_object_preview(thinking, fallback);
            }
            if let Some(enabled) = body.get("enable_thinking").and_then(Value::as_bool) {
                return format!("enable_thinking={enabled}");
            }
        }
        ProviderType::OpenAiResponses => {
            if let Some(effort) = body.pointer("/reasoning/effort").and_then(Value::as_str) {
                return format!("reasoning.effort={effort}");
            }
            if let Some(thinking) = body.get("thinking") {
                return format_thinking_object_preview(thinking, fallback);
            }
        }
        ProviderType::AnthropicMessages => {
            if let Some(thinking) = body.get("thinking") {
                if thinking.get("type").and_then(Value::as_str) == Some("adaptive") {
                    if let Some(effort) = body
                        .pointer("/output_config/effort")
                        .and_then(Value::as_str)
                    {
                        return format!("thinking=adaptive, output_config.effort={effort}");
                    }
                    return "thinking=adaptive".to_owned();
                }
                return format_thinking_object_preview(thinking, fallback);
            }
        }
        ProviderType::GeminiGenerateContent => {
            if let Some(tc) = body.pointer("/generationConfig/thinkingConfig") {
                if let Some(level) = tc.get("thinkingLevel").and_then(Value::as_str) {
                    return format!("thinkingLevel={level}");
                }
                if let Some(budget) = tc.get("thinkingBudget").and_then(Value::as_u64) {
                    return format!("thinkingBudget={budget}");
                }
            }
        }
    }
    fallback.to_owned()
}

fn format_thinking_object_preview(thinking: &Value, fallback: &str) -> String {
    match thinking.get("type").and_then(Value::as_str) {
        Some("disabled") => "thinking: {\"type\":\"disabled\"}".to_owned(),
        Some("enabled") => {
            if let Some(budget) = thinking.get("budget_tokens").and_then(Value::as_u64) {
                format!("thinking.budget_tokens={budget}")
            } else {
                "thinking: {\"type\":\"enabled\"}".to_owned()
            }
        }
        _ => fallback.to_owned(),
    }
}

fn is_likely_thinking_alias(model: &str) -> bool {
    let lower = strip_known_model_prefix(model).to_ascii_lowercase();
    lower.contains("thinking")
        || lower.contains("reasoner")
        || lower.contains("qwq")
        || lower.starts_with("glm-5.3")
        || lower.starts_with("minimax-m2")
        || lower.ends_with("-r1")
        || lower.contains("-r1-")
        || lower.contains("/r1")
}

/// Extra output-token headroom reserved on the wire (`max_tokens` /
/// `max_completion_tokens` / `maxOutputTokens` / `max_output_tokens`) so
/// thinking tokens never crowd out the visible translation. Setting a higher
/// ceiling costs zero extra latency or tokens when the model finishes early.
fn wire_thinking_headroom(kind: &CapabilityKind, model: &str, level: ReasoningLevel) -> u32 {
    match kind {
        CapabilityKind::AnthropicManual | CapabilityKind::Gemini25Manual { .. } => match level {
            ReasoningLevel::Off => 0,
            // Server-default dynamic thinking (e.g. Gemini 2.5 Flash/Pro on Auto)
            // shares the total output ceiling with the visible translation.
            ReasoningLevel::Auto => 4_096,
            ReasoningLevel::Low | ReasoningLevel::Medium | ReasoningLevel::High => {
                manual_budget(level)
            }
        },
        CapabilityKind::OpenAiReasoningEffort { .. }
        | CapabilityKind::AnthropicAdaptive
        | CapabilityKind::Gemini3ThinkingLevel { .. } => match level {
            ReasoningLevel::Off => 0,
            ReasoningLevel::Low => 2_048,
            ReasoningLevel::Auto | ReasoningLevel::Medium => 4_096,
            ReasoningLevel::High => 8_192,
        },
        CapabilityKind::OpenAiReasoningFixed => 4_096,
        CapabilityKind::GlmSwitchable => match level {
            ReasoningLevel::Low | ReasoningLevel::Medium | ReasoningLevel::High => 4_096,
            // GLM switchable sends `disabled` on Auto, so no thinking tokens are spent.
            ReasoningLevel::Auto | ReasoningLevel::Off => 0,
        },
        CapabilityKind::ToggleSwitch { auto_omits } => match level {
            ReasoningLevel::Off => 0,
            ReasoningLevel::Auto => {
                if *auto_omits {
                    4_096
                } else {
                    0
                }
            }
            ReasoningLevel::Low | ReasoningLevel::Medium | ReasoningLevel::High => 4_096,
        },
        CapabilityKind::EnableThinkingSwitch => match level {
            ReasoningLevel::Off => 0,
            ReasoningLevel::Auto
            | ReasoningLevel::Low
            | ReasoningLevel::Medium
            | ReasoningLevel::High => 4_096,
        },
        CapabilityKind::NoThinking {
            is_unknown_alias: true,
            ..
        } if is_likely_thinking_alias(model) => 4_096,
        CapabilityKind::NoThinking { .. } => 0,
    }
}

fn thinking_headroom(kind: &CapabilityKind, level: ReasoningLevel) -> u32 {
    match kind {
        CapabilityKind::AnthropicManual | CapabilityKind::Gemini25Manual { .. } => {
            manual_budget(level)
        }
        CapabilityKind::OpenAiReasoningEffort { .. }
        | CapabilityKind::AnthropicAdaptive
        | CapabilityKind::Gemini3ThinkingLevel { .. } => match level {
            ReasoningLevel::Low => 512,
            ReasoningLevel::Medium => 1_536,
            ReasoningLevel::High => 3_072,
            ReasoningLevel::Auto | ReasoningLevel::Off => 0,
        },
        CapabilityKind::GlmSwitchable
        | CapabilityKind::ToggleSwitch { .. }
        | CapabilityKind::EnableThinkingSwitch => match level {
            ReasoningLevel::Low | ReasoningLevel::Medium | ReasoningLevel::High => 1_024,
            ReasoningLevel::Auto | ReasoningLevel::Off => 0,
        },
        CapabilityKind::OpenAiReasoningFixed | CapabilityKind::NoThinking { .. } => 0,
    }
}

fn supported_levels_for(kind: &CapabilityKind) -> Vec<String> {
    let mut levels = vec!["auto".to_owned()];
    match kind {
        CapabilityKind::OpenAiReasoningEffort { supports_none, .. } => {
            if *supports_none {
                levels.push("off".to_owned());
            }
            levels.extend(["low".to_owned(), "medium".to_owned(), "high".to_owned()]);
        }
        CapabilityKind::GlmSwitchable
        | CapabilityKind::ToggleSwitch { .. }
        | CapabilityKind::EnableThinkingSwitch
        | CapabilityKind::AnthropicAdaptive
        | CapabilityKind::AnthropicManual => {
            levels.extend([
                "off".to_owned(),
                "low".to_owned(),
                "medium".to_owned(),
                "high".to_owned(),
            ]);
        }
        CapabilityKind::Gemini3ThinkingLevel { pro } => {
            levels.push("low".to_owned());
            if !*pro {
                levels.push("medium".to_owned());
            }
            levels.push("high".to_owned());
        }
        CapabilityKind::Gemini25Manual { pro } => {
            if !*pro {
                levels.push("off".to_owned());
            }
            levels.extend(["low".to_owned(), "medium".to_owned(), "high".to_owned()]);
        }
        CapabilityKind::NoThinking {
            is_unknown_alias: false,
            ..
        } => {
            levels.push("off".to_owned());
        }
        CapabilityKind::OpenAiReasoningFixed
        | CapabilityKind::NoThinking {
            is_unknown_alias: true,
            ..
        } => {}
    }
    levels
}

#[allow(clippy::too_many_lines)]
fn describe_effective_behavior(
    kind: &CapabilityKind,
    level: ReasoningLevel,
) -> (bool, String, String) {
    use ReasoningLevel::{Auto, High, Low, Medium, Off};
    match kind {
        CapabilityKind::GlmSwitchable => match level {
            Auto => (
                false,
                "关闭思考（兼容 GLM 历史默认）".to_owned(),
                "thinking: {\"type\":\"disabled\"}".to_owned(),
            ),
            Off => (
                false,
                "关闭思考（disabled）".to_owned(),
                "thinking: {\"type\":\"disabled\"}".to_owned(),
            ),
            Low | Medium | High => (
                false,
                "开启思考（仅开关，低/中/高同效）".to_owned(),
                "thinking: {\"type\":\"enabled\"}".to_owned(),
            ),
        },
        CapabilityKind::ToggleSwitch { .. } => match level {
            Auto => (
                true,
                "跟随服务默认（省略思考字段）".to_owned(),
                "omitted/follow-service".to_owned(),
            ),
            Off => (
                false,
                "关闭思考（disabled）".to_owned(),
                "thinking: {\"type\":\"disabled\"}".to_owned(),
            ),
            Low | Medium | High => (
                false,
                "开启思考（仅开关，低/中/高同效）".to_owned(),
                "thinking: {\"type\":\"enabled\"}".to_owned(),
            ),
        },
        CapabilityKind::EnableThinkingSwitch => match level {
            Auto => (
                true,
                "跟随服务默认（省略思考字段）".to_owned(),
                "omitted/follow-service".to_owned(),
            ),
            Off => (
                false,
                "关闭思考（enable_thinking=false）".to_owned(),
                "enable_thinking=false".to_owned(),
            ),
            Low | Medium | High => (
                false,
                "开启思考（仅开关，低/中/高同效）".to_owned(),
                "enable_thinking=true".to_owned(),
            ),
        },
        CapabilityKind::OpenAiReasoningEffort { supports_none, .. } => match level {
            Auto => (
                true,
                "跟随服务默认（省略 effort）".to_owned(),
                "omitted/follow-service".to_owned(),
            ),
            Off if *supports_none => (
                false,
                "关闭思考（effort=none）".to_owned(),
                "effort=none".to_owned(),
            ),
            Off => (
                true,
                "当前模型不支持关闭（none）".to_owned(),
                "unsupported:off".to_owned(),
            ),
            Low | Medium | High => {
                let s = effort_str(level);
                (false, format!("推理强度 {s}"), format!("effort={s}"))
            }
        },
        CapabilityKind::OpenAiReasoningFixed => match level {
            Auto => (
                true,
                "跟随模型内置推理（省略控制）".to_owned(),
                "omitted/fixed-reasoning".to_owned(),
            ),
            _ => (
                true,
                "旧版固定推理模型不支持切换档位".to_owned(),
                "unsupported:level".to_owned(),
            ),
        },
        CapabilityKind::AnthropicAdaptive => match level {
            Auto => (
                true,
                "跟随服务默认（省略思考控制）".to_owned(),
                "omitted/follow-service".to_owned(),
            ),
            Off => (
                false,
                "关闭思考（disabled）".to_owned(),
                "thinking: {\"type\":\"disabled\"}".to_owned(),
            ),
            Low | Medium | High => {
                let s = effort_str(level);
                (
                    false,
                    format!("自适应思考（effort={s}）"),
                    format!("thinking=adaptive, output_config.effort={s}"),
                )
            }
        },
        CapabilityKind::AnthropicManual => match level {
            Auto => (
                true,
                "跟随服务默认（省略思考控制）".to_owned(),
                "omitted/follow-service".to_owned(),
            ),
            Off => (
                false,
                "关闭思考（disabled）".to_owned(),
                "thinking: {\"type\":\"disabled\"}".to_owned(),
            ),
            Low | Medium | High => {
                let b = manual_budget(level);
                (
                    false,
                    format!("手动预算 {b} tokens"),
                    format!("thinking.budget_tokens={b}"),
                )
            }
        },
        CapabilityKind::Gemini3ThinkingLevel { pro } => match level {
            Auto => (
                true,
                "跟随服务默认（省略 thinkingConfig）".to_owned(),
                "omitted/follow-service".to_owned(),
            ),
            Off => (
                true,
                "Gemini 3 不支持完全关闭思考".to_owned(),
                "unsupported:off".to_owned(),
            ),
            Medium if *pro => (
                true,
                "Gemini 3 Pro 不支持 medium".to_owned(),
                "unsupported:medium".to_owned(),
            ),
            Low | Medium | High => {
                let s = effort_str(level);
                (
                    false,
                    format!("thinkingLevel={s}"),
                    format!("thinkingLevel={s}"),
                )
            }
        },
        CapabilityKind::Gemini25Manual { pro } => match level {
            Auto => (
                true,
                "跟随服务默认（省略 thinkingConfig）".to_owned(),
                "omitted/follow-service".to_owned(),
            ),
            Off if !*pro => (
                false,
                "关闭思考（thinkingBudget=0）".to_owned(),
                "thinkingBudget=0".to_owned(),
            ),
            Off => (
                true,
                "Gemini 2.5 Pro 不支持关闭".to_owned(),
                "unsupported:off".to_owned(),
            ),
            Low | Medium | High => {
                let b = manual_budget(level);
                (
                    false,
                    format!("手动预算 thinkingBudget={b}"),
                    format!("thinkingBudget={b}"),
                )
            }
        },
        CapabilityKind::NoThinking {
            is_unknown_alias,
            known_reason,
        } => match level {
            Auto => (
                true,
                if *is_unknown_alias {
                    "跟随服务默认（未知模型省略思考字段）".to_owned()
                } else {
                    "标准输出（无思考字段）".to_owned()
                },
                "omitted/follow-service".to_owned(),
            ),
            Off if !*is_unknown_alias => (
                true,
                "无思考阶段（省略思考字段）".to_owned(),
                "omitted/non-thinking".to_owned(),
            ),
            _ => (
                true,
                (*known_reason).to_owned(),
                "unsupported:level".to_owned(),
            ),
        },
    }
}

fn build_assessment_notes(
    resolved: &ResolvedCapability,
    level: ReasoningLevel,
    explicit_output: u32,
    preview_total: u32,
) -> Vec<String> {
    let mut notes = Vec::new();
    match resolved.kind {
        CapabilityKind::GlmSwitchable => {
            notes.push("GLM 可切换模型仅区分开启/关闭；低/中/高都会发送 thinking.type=enabled，自动按历史默认发送 disabled。".to_owned());
        }
        CapabilityKind::ToggleSwitch { .. } | CapabilityKind::EnableThinkingSwitch => {
            notes.push("仅开关模式：默认跟随上游；关闭可显著提速，开启适合长难句。".to_owned());
        }
        CapabilityKind::AnthropicManual | CapabilityKind::Gemini25Manual { .. } => {
            if matches!(
                level,
                ReasoningLevel::Low | ReasoningLevel::Medium | ReasoningLevel::High
            ) {
                let budget = manual_budget(level);
                notes.push(format!(
                    "手动预算协议：总输出上限 {preview_total} tokens 由思考预算（{budget}）与可见输出共享，至少为可见输出保留 {MIN_VISIBLE_OUTPUT_RESERVE} tokens。"
                ));
            }
        }
        CapabilityKind::NoThinking {
            is_unknown_alias: true,
            ..
        } => {
            notes.push("未识别的中转/自定义模型默认“跟随服务”（不额外发送思考参数），模型名仍原样发给上游；可在高级设置指定兼容模型或能力覆盖。".to_owned());
        }
        _ => {}
    }
    if explicit_output == 0 {
        notes.push("输出上限为 0（自适应）：按文本长度自动计算可见输出预算，并在需要时叠加协议对应的思考空间。".to_owned());
    }
    notes
}

fn resolve_capability(settings: &ProviderSettings, raw_model: &str) -> ResolvedCapability {
    let mode = settings.capability_mode;
    let compatible = settings.compatible_model_id.trim();

    if mode != GenerationCapabilityMode::FollowModel {
        let kind = capability_from_override(settings.provider_type, mode);
        return ResolvedCapability {
            kind,
            mode,
            source: "capability_override",
            label: format!("显式能力覆盖（{}）", capability_mode_label(mode)),
        };
    }

    let (probe_model, source) = if compatible.is_empty() {
        (raw_model, "")
    } else {
        (compatible, "compatible_model")
    };

    resolve_from_model_name(settings.provider_type, probe_model, source)
}

fn capability_from_override(
    provider_type: ProviderType,
    mode: GenerationCapabilityMode,
) -> CapabilityKind {
    match mode {
        GenerationCapabilityMode::FollowModel => CapabilityKind::NoThinking {
            is_unknown_alias: false,
            known_reason: "自动检测",
        },
        GenerationCapabilityMode::None => CapabilityKind::NoThinking {
            is_unknown_alias: false,
            known_reason: "已通过高级覆盖设为“无思考控制”",
        },
        GenerationCapabilityMode::Effort => CapabilityKind::OpenAiReasoningEffort {
            supports_none: false,
            require_completion_cap: matches!(
                provider_type,
                ProviderType::OpenAiCompatible | ProviderType::OpenAiResponses
            ),
            strip_temperature: true,
        },
        GenerationCapabilityMode::EffortWithNone => CapabilityKind::OpenAiReasoningEffort {
            supports_none: true,
            require_completion_cap: matches!(
                provider_type,
                ProviderType::OpenAiCompatible | ProviderType::OpenAiResponses
            ),
            strip_temperature: true,
        },
        GenerationCapabilityMode::Toggle => CapabilityKind::ToggleSwitch { auto_omits: true },
        GenerationCapabilityMode::ManualBudget => {
            if matches!(provider_type, ProviderType::GeminiGenerateContent) {
                CapabilityKind::Gemini25Manual { pro: false }
            } else {
                CapabilityKind::AnthropicManual
            }
        }
        GenerationCapabilityMode::AdaptiveEffort => CapabilityKind::AnthropicAdaptive,
        GenerationCapabilityMode::ThinkingLevel => {
            CapabilityKind::Gemini3ThinkingLevel { pro: false }
        }
    }
}

fn capability_mode_label(mode: GenerationCapabilityMode) -> &'static str {
    match mode {
        GenerationCapabilityMode::FollowModel => "按模型识别",
        GenerationCapabilityMode::None => "无思考控制",
        GenerationCapabilityMode::Effort => "推理强度 (effort)",
        GenerationCapabilityMode::EffortWithNone => "推理强度 (含 none 关闭)",
        GenerationCapabilityMode::Toggle => "仅开关 (enabled/disabled)",
        GenerationCapabilityMode::ManualBudget => "手动 Token 预算",
        GenerationCapabilityMode::AdaptiveEffort => "自适应思考 (adaptive)",
        GenerationCapabilityMode::ThinkingLevel => "思考等级 (thinkingLevel)",
    }
}

#[allow(clippy::too_many_lines)]
fn resolve_from_model_name(
    provider_type: ProviderType,
    model: &str,
    source_override: &'static str,
) -> ResolvedCapability {
    let pick_source = |default_src: &'static str| {
        if source_override.is_empty() {
            default_src
        } else {
            source_override
        }
    };
    let compat_suffix = if source_override == "compatible_model" {
        format!("（按兼容模型 {model}）")
    } else {
        String::new()
    };

    if model.trim().is_empty() {
        return ResolvedCapability {
            kind: CapabilityKind::NoThinking {
                is_unknown_alias: true,
                known_reason: "未填写模型名，默认跟随服务端。",
            },
            mode: GenerationCapabilityMode::FollowModel,
            source: pick_source("unknown_alias"),
            label: "未指定模型（跟随服务）".to_owned(),
        };
    }

    match provider_type {
        ProviderType::OpenAiCompatible => {
            if glm_thinking_config(model).is_some() {
                return ResolvedCapability {
                    kind: CapabilityKind::GlmSwitchable,
                    mode: GenerationCapabilityMode::Toggle,
                    source: pick_source("toggle_model"),
                    label: format!("GLM 思考开关{compat_suffix}"),
                };
            }
            if let Some(compat) = resolve_openai_compat_family(model, pick_source, &compat_suffix) {
                return compat;
            }
            match openai_family(model) {
                OpenAiFamily::ReasoningEffort => {
                    let supports_none = openai_supports_none(model);
                    ResolvedCapability {
                        kind: CapabilityKind::OpenAiReasoningEffort {
                            supports_none,
                            require_completion_cap: true,
                            strip_temperature: true,
                        },
                        mode: if supports_none {
                            GenerationCapabilityMode::EffortWithNone
                        } else {
                            GenerationCapabilityMode::Effort
                        },
                        source: pick_source("known_model"),
                        label: format!("OpenAI 推理强度{compat_suffix}"),
                    }
                }
                OpenAiFamily::ReasoningNoEffort => ResolvedCapability {
                    kind: CapabilityKind::OpenAiReasoningFixed,
                    mode: GenerationCapabilityMode::None,
                    source: pick_source("known_model"),
                    label: format!("固定推理模型{compat_suffix}"),
                },
                OpenAiFamily::ChatVariant | OpenAiFamily::Ordinary => ResolvedCapability {
                    kind: CapabilityKind::NoThinking {
                        is_unknown_alias: false,
                        known_reason: "普通对话模型不发送思考参数",
                    },
                    mode: GenerationCapabilityMode::None,
                    source: pick_source("known_model"),
                    label: format!("普通对话模型{compat_suffix}"),
                },
                OpenAiFamily::Unknown => {
                    if let Some(cross) = resolve_cross_protocol_compatible(model) {
                        return cross;
                    }
                    ResolvedCapability {
                        kind: CapabilityKind::NoThinking {
                            is_unknown_alias: true,
                            known_reason: "未识别模型默认跟随服务，不会强塞 reasoning_effort",
                        },
                        mode: GenerationCapabilityMode::FollowModel,
                        source: pick_source("unknown_alias"),
                        label: format!("自定义模型（默认跟随服务）{compat_suffix}"),
                    }
                }
            }
        }
        ProviderType::OpenAiResponses => match openai_family(model) {
            OpenAiFamily::ReasoningEffort => {
                let supports_none = openai_supports_none(model);
                ResolvedCapability {
                    kind: CapabilityKind::OpenAiReasoningEffort {
                        supports_none,
                        require_completion_cap: true,
                        strip_temperature: true,
                    },
                    mode: if supports_none {
                        GenerationCapabilityMode::EffortWithNone
                    } else {
                        GenerationCapabilityMode::Effort
                    },
                    source: pick_source("known_model"),
                    label: format!("OpenAI Responses 推理强度{compat_suffix}"),
                }
            }
            OpenAiFamily::ReasoningNoEffort => ResolvedCapability {
                kind: CapabilityKind::OpenAiReasoningFixed,
                mode: GenerationCapabilityMode::None,
                source: pick_source("known_model"),
                label: format!("旧版固定推理模型{compat_suffix}"),
            },
            OpenAiFamily::ChatVariant | OpenAiFamily::Ordinary => ResolvedCapability {
                kind: CapabilityKind::NoThinking {
                    is_unknown_alias: false,
                    known_reason: "普通对话模型不发送 reasoning 参数",
                },
                mode: GenerationCapabilityMode::None,
                source: pick_source("known_model"),
                label: format!("普通对话模型{compat_suffix}"),
            },
            OpenAiFamily::Unknown => ResolvedCapability {
                kind: CapabilityKind::NoThinking {
                    is_unknown_alias: true,
                    known_reason: "未识别模型默认跟随服务，不发送 reasoning 参数",
                },
                mode: GenerationCapabilityMode::FollowModel,
                source: pick_source("unknown_alias"),
                label: format!("未知模型（默认跟随服务）{compat_suffix}"),
            },
        },
        ProviderType::AnthropicMessages => match claude_family(model) {
            ClaudeFamily::AdaptiveEffort => ResolvedCapability {
                kind: CapabilityKind::AnthropicAdaptive,
                mode: GenerationCapabilityMode::AdaptiveEffort,
                source: pick_source("known_model"),
                label: format!("Claude 自适应思考{compat_suffix}"),
            },
            ClaudeFamily::ManualBudget => ResolvedCapability {
                kind: CapabilityKind::AnthropicManual,
                mode: GenerationCapabilityMode::ManualBudget,
                source: pick_source("known_model"),
                label: format!("Claude 手动思考预算{compat_suffix}"),
            },
            ClaudeFamily::NonThinking => ResolvedCapability {
                kind: CapabilityKind::NoThinking {
                    is_unknown_alias: false,
                    known_reason: "旧版 Claude 不支持 thinking 控制",
                },
                mode: GenerationCapabilityMode::None,
                source: pick_source("known_model"),
                label: format!("旧版非思考 Claude{compat_suffix}"),
            },
            ClaudeFamily::Unrecognized => {
                if source_override == "compatible_model"
                    && let Some(cross) = resolve_cross_protocol_compatible(model)
                {
                    return cross;
                }
                ResolvedCapability {
                    kind: CapabilityKind::NoThinking {
                        is_unknown_alias: true,
                        known_reason: "未识别模型默认跟随服务，不发送 thinking 参数",
                    },
                    mode: GenerationCapabilityMode::FollowModel,
                    source: pick_source("unknown_alias"),
                    label: format!("未知模型（默认跟随服务）{compat_suffix}"),
                }
            }
        },
        ProviderType::GeminiGenerateContent => match gemini_family(model) {
            GeminiFamily::V3 { pro } => ResolvedCapability {
                kind: CapabilityKind::Gemini3ThinkingLevel { pro },
                mode: GenerationCapabilityMode::ThinkingLevel,
                source: pick_source("known_model"),
                label: format!(
                    "{}{compat_suffix}",
                    if pro {
                        "Gemini 3 Pro (thinkingLevel)"
                    } else {
                        "Gemini 3 Flash (thinkingLevel)"
                    }
                ),
            },
            GeminiFamily::V25 { pro } => ResolvedCapability {
                kind: CapabilityKind::Gemini25Manual { pro },
                mode: GenerationCapabilityMode::ManualBudget,
                source: pick_source("known_model"),
                label: format!(
                    "{}{compat_suffix}",
                    if pro {
                        "Gemini 2.5 Pro (thinkingBudget)"
                    } else {
                        "Gemini 2.5 Flash (thinkingBudget)"
                    }
                ),
            },
            GeminiFamily::Legacy => ResolvedCapability {
                kind: CapabilityKind::NoThinking {
                    is_unknown_alias: false,
                    known_reason: "旧版 Gemini 不支持 thinkingConfig",
                },
                mode: GenerationCapabilityMode::None,
                source: pick_source("known_model"),
                label: format!("旧版非思考 Gemini{compat_suffix}"),
            },
            GeminiFamily::Unrecognized => {
                if source_override == "compatible_model"
                    && let Some(cross) = resolve_cross_protocol_compatible(model)
                {
                    return cross;
                }
                ResolvedCapability {
                    kind: CapabilityKind::NoThinking {
                        is_unknown_alias: true,
                        known_reason: "未识别模型默认跟随服务，不发送 thinkingConfig",
                    },
                    mode: GenerationCapabilityMode::FollowModel,
                    source: pick_source("unknown_alias"),
                    label: format!("未知模型（默认跟随服务）{compat_suffix}"),
                }
            }
        },
    }
}

fn resolve_openai_compat_family(
    model: &str,
    pick_source: impl Fn(&'static str) -> &'static str,
    compat_suffix: &str,
) -> Option<ResolvedCapability> {
    let lower = strip_known_model_prefix(model).to_ascii_lowercase();
    if lower.starts_with("qwen3") && !lower.contains("instruct") && !lower.contains("coder") {
        return Some(ResolvedCapability {
            kind: CapabilityKind::EnableThinkingSwitch,
            mode: GenerationCapabilityMode::Toggle,
            source: pick_source("toggle_model"),
            label: format!("Qwen3 思考开关{compat_suffix}"),
        });
    }
    if lower.starts_with("doubao-seed")
        || lower.starts_with("doubao-1-5-thinking")
        || lower.starts_with("doubao-1.5-thinking")
        || lower.starts_with("kimi-k2-thinking")
        || lower.starts_with("kimi-k2.5")
    {
        return Some(ResolvedCapability {
            kind: CapabilityKind::ToggleSwitch { auto_omits: true },
            mode: GenerationCapabilityMode::Toggle,
            source: pick_source("toggle_model"),
            label: format!("思考开关模型{compat_suffix}"),
        });
    }
    if lower.starts_with("deepseek-reasoner") || lower.starts_with("deepseek-r1") {
        return Some(ResolvedCapability {
            kind: CapabilityKind::OpenAiReasoningFixed,
            mode: GenerationCapabilityMode::None,
            source: pick_source("known_model"),
            label: format!("DeepSeek 固定推理模型{compat_suffix}"),
        });
    }
    if lower.starts_with("deepseek-chat") {
        return Some(ResolvedCapability {
            kind: CapabilityKind::NoThinking {
                is_unknown_alias: false,
                known_reason: "普通对话模型不发送思考参数",
            },
            mode: GenerationCapabilityMode::None,
            source: pick_source("known_model"),
            label: format!("DeepSeek 对话模型{compat_suffix}"),
        });
    }
    if lower.starts_with("grok-3-mini") {
        return Some(ResolvedCapability {
            kind: CapabilityKind::OpenAiReasoningEffort {
                supports_none: false,
                require_completion_cap: false,
                strip_temperature: false,
            },
            mode: GenerationCapabilityMode::Effort,
            source: pick_source("known_model"),
            label: format!("Grok 推理强度{compat_suffix}"),
        });
    }
    None
}

fn resolve_cross_protocol_compatible(model: &str) -> Option<ResolvedCapability> {
    match claude_family(model) {
        ClaudeFamily::AdaptiveEffort => {
            return Some(ResolvedCapability {
                kind: CapabilityKind::AnthropicAdaptive,
                mode: GenerationCapabilityMode::AdaptiveEffort,
                source: "compatible_model",
                label: format!("Claude 自适应思考（按兼容模型 {model}）"),
            });
        }
        ClaudeFamily::ManualBudget => {
            return Some(ResolvedCapability {
                kind: CapabilityKind::AnthropicManual,
                mode: GenerationCapabilityMode::ManualBudget,
                source: "compatible_model",
                label: format!("Claude 手动思考预算（按兼容模型 {model}）"),
            });
        }
        ClaudeFamily::NonThinking | ClaudeFamily::Unrecognized => {}
    }
    match gemini_family(model) {
        GeminiFamily::V3 { pro } => Some(ResolvedCapability {
            kind: CapabilityKind::Gemini3ThinkingLevel { pro },
            mode: GenerationCapabilityMode::ThinkingLevel,
            source: "compatible_model",
            label: format!("Gemini 3 思考等级（按兼容模型 {model}）"),
        }),
        GeminiFamily::V25 { pro } => Some(ResolvedCapability {
            kind: CapabilityKind::Gemini25Manual { pro },
            mode: GenerationCapabilityMode::ManualBudget,
            source: "compatible_model",
            label: format!("Gemini 2.5 手动预算（按兼容模型 {model}）"),
        }),
        GeminiFamily::Legacy | GeminiFamily::Unrecognized => None,
    }
}

/// Applies the generation policy to one prepared request body.
///
/// * `settings` — the effective provider settings for this request (text or
///   dedicated vision provider); `provider_type` selects the wire protocol,
///   `reasoning_level` the requested thinking depth, and `output_tokens` the
///   explicit user ceiling (`0` = adaptive).
/// * `model` — the opaque gateway model ID the body was built for (kept verbatim
///   in the outgoing body even when capability resolution uses overrides).
/// * `adaptive_output` — the current total output budget as computed by
///   `crate::provider::output_token_limit(request, settings)`; defensively
///   clamped here to `min(explicit, 65_536)`.
/// * `body` — the SDK-generated JSON body with reasoning controls already
///   stripped (stripping is repeated here, so double application is safe).
///
/// # Errors
///
/// Returns [`ProviderError`] with kind [`ProviderErrorKind::Configuration`]
/// when the requested reasoning level is not genuinely supported by the
/// resolved capability, or when a manual thinking budget cannot fit
/// inside the total output budget with room for the visible translation.
pub(crate) fn apply_generation_policy(
    settings: &ProviderSettings,
    model: &str,
    adaptive_output: u32,
    body: &mut Value,
) -> Result<(), ProviderError> {
    if !body.is_object() {
        return Err(configuration_error(
            "请求体不是 JSON 对象，无法应用生成策略。",
        ));
    }
    let total = resolve_total_output_budget(settings, adaptive_output);
    let resolved = resolve_capability(settings, model);
    strip_stale_generation_controls(body);
    validate_capability_and_budget(&resolved.kind, model, settings.reasoning_level, total)?;
    write_wire_controls(
        settings.provider_type,
        &resolved.kind,
        settings.reasoning_level,
        total,
        body,
    );
    Ok(())
}

fn validate_capability_and_budget(
    kind: &CapabilityKind,
    model: &str,
    level: ReasoningLevel,
    total: u32,
) -> Result<(), ProviderError> {
    use ReasoningLevel::{Auto, High, Low, Medium, Off};
    match kind {
        CapabilityKind::OpenAiReasoningEffort { supports_none, .. } => {
            if matches!(level, Off) && !*supports_none {
                return Err(configuration_error(format!(
                    "模型 {model} 始终进行推理，不支持关闭思考；请改用 Auto 或 low/medium/high。"
                )));
            }
        }
        CapabilityKind::OpenAiReasoningFixed => {
            if !matches!(level, Auto) {
                return Err(configuration_error(
                    "这个旧版推理模型不支持设置思考程度，请使用自动。",
                ));
            }
        }
        CapabilityKind::GlmSwitchable
        | CapabilityKind::ToggleSwitch { .. }
        | CapabilityKind::EnableThinkingSwitch
        | CapabilityKind::AnthropicAdaptive => {}
        CapabilityKind::AnthropicManual => {
            if matches!(level, Low | Medium | High) {
                ensure_budget_fits(manual_budget(level), total, model)?;
            }
        }
        CapabilityKind::Gemini3ThinkingLevel { pro } => match level {
            Off => {
                return Err(configuration_error(
                    "Gemini 3 系列无法真正关闭思考（Pro 没有 off 级别，Flash 也不能完全关闭），\
                     不能假装已关闭；请改用 low/high 或 Auto。",
                ));
            }
            Medium if *pro => {
                return Err(configuration_error(
                    "Gemini 3 不支持 medium 思考级别（gemini-3-pro 仅支持 low/high）：thinkingLevel 仅接受 low/high。",
                ));
            }
            Auto | Low | Medium | High => {}
        },
        CapabilityKind::Gemini25Manual { pro } => match level {
            Off if *pro => {
                return Err(configuration_error(format!(
                    "模型 {model} 无法关闭思考：gemini-2.5-pro 的 thinkingBudget 不支持 0。\
                     请改用 Auto 或降低思考级别。"
                )));
            }
            Low | Medium | High => ensure_budget_fits(manual_budget(level), total, model)?,
            Auto | Off => {}
        },
        CapabilityKind::NoThinking {
            is_unknown_alias: true,
            ..
        } => {
            if !matches!(level, Auto) {
                return Err(configuration_error(format!(
                    "模型 {model} 未识别为已知思考模型，默认跟随服务不发送思考参数；请改用自动，或在高级设置中指定兼容模型/能力覆盖。"
                )));
            }
        }
        CapabilityKind::NoThinking {
            is_unknown_alias: false,
            known_reason,
        } => {
            if matches!(level, Low | Medium | High) {
                return Err(configuration_error(format!(
                    "模型 {model} 不支持思考控制（{known_reason}）；请改用自动，或在高级设置中选择能力覆盖。"
                )));
            }
        }
    }
    Ok(())
}

#[allow(clippy::too_many_lines)]
fn write_wire_controls(
    provider_type: ProviderType,
    kind: &CapabilityKind,
    level: ReasoningLevel,
    total: u32,
    body: &mut Value,
) {
    use ReasoningLevel::{Auto, High, Low, Medium, Off};

    match kind {
        CapabilityKind::GlmSwitchable => {
            body["thinking"] = match level {
                Auto | Off => json!({"type": "disabled"}),
                Low | Medium | High => json!({"type": "enabled"}),
            };
        }
        CapabilityKind::ToggleSwitch { .. } => match level {
            Auto => {}
            Off => body["thinking"] = json!({"type": "disabled"}),
            Low | Medium | High => body["thinking"] = json!({"type": "enabled"}),
        },
        CapabilityKind::EnableThinkingSwitch => match level {
            Auto => {}
            Off => body["enable_thinking"] = json!(false),
            Low | Medium | High => body["enable_thinking"] = json!(true),
        },
        CapabilityKind::OpenAiReasoningEffort {
            strip_temperature, ..
        } => {
            if *strip_temperature {
                remove_temperature(provider_type, body);
            }
            match (provider_type, level) {
                (_, Auto) => {}
                (ProviderType::OpenAiCompatible, Off) => {
                    body["reasoning_effort"] = json!("none");
                }
                (ProviderType::OpenAiCompatible, Low | Medium | High) => {
                    body["reasoning_effort"] = json!(effort_str(level));
                }
                (ProviderType::OpenAiResponses, Off) => {
                    body["reasoning"] = json!({"effort": "none"});
                }
                (ProviderType::OpenAiResponses, Low | Medium | High) => {
                    body["reasoning"] = json!({"effort": effort_str(level)});
                }
                (ProviderType::AnthropicMessages, Off) => {
                    body["thinking"] = json!({"type": "disabled"});
                }
                (ProviderType::AnthropicMessages, Low | Medium | High) => {
                    body["output_config"] = json!({"effort": effort_str(level)});
                    body["thinking"] = json!({"type": "adaptive"});
                }
                (ProviderType::GeminiGenerateContent, Off) => {
                    set_gemini_thinking_control(body, json!({"thinkingBudget": 0}));
                }
                (ProviderType::GeminiGenerateContent, Low | Medium | High) => {
                    set_gemini_thinking_control(body, json!({"thinkingLevel": effort_str(level)}));
                }
            }
        }
        CapabilityKind::OpenAiReasoningFixed => {
            remove_temperature(provider_type, body);
        }
        CapabilityKind::AnthropicAdaptive => match (provider_type, level) {
            (_, Auto) => {}
            (ProviderType::OpenAiCompatible, Off) => {
                body["reasoning_effort"] = json!("none");
            }
            (ProviderType::OpenAiCompatible, Low | Medium | High) => {
                remove_temperature(provider_type, body);
                body["reasoning_effort"] = json!(effort_str(level));
            }
            (ProviderType::OpenAiResponses, Off) => {
                body["reasoning"] = json!({"effort": "none"});
            }
            (ProviderType::OpenAiResponses, Low | Medium | High) => {
                remove_temperature(provider_type, body);
                body["reasoning"] = json!({"effort": effort_str(level)});
            }
            (ProviderType::AnthropicMessages, Off) => {
                body["thinking"] = json!({"type": "disabled"});
            }
            (ProviderType::AnthropicMessages, Low | Medium | High) => {
                remove_temperature(provider_type, body);
                body["output_config"] = json!({"effort": effort_str(level)});
                body["thinking"] = json!({"type": "adaptive"});
            }
            (ProviderType::GeminiGenerateContent, Off) => {
                set_gemini_thinking_control(body, json!({"thinkingBudget": 0}));
            }
            (ProviderType::GeminiGenerateContent, Low | Medium | High) => {
                set_gemini_thinking_control(body, json!({"thinkingLevel": effort_str(level)}));
            }
        },
        CapabilityKind::AnthropicManual => match (provider_type, level) {
            (_, Auto) => {}
            (ProviderType::GeminiGenerateContent, Off) => {
                set_gemini_thinking_control(body, json!({"thinkingBudget": 0}));
            }
            (ProviderType::GeminiGenerateContent, Low | Medium | High) => {
                set_gemini_thinking_control(body, json!({"thinkingBudget": manual_budget(level)}));
            }
            (_, Off) => {
                body["thinking"] = json!({"type": "disabled"});
            }
            (_, Low | Medium | High) => {
                remove_temperature(provider_type, body);
                body["thinking"] =
                    json!({"type": "enabled", "budget_tokens": manual_budget(level)});
            }
        },
        CapabilityKind::Gemini3ThinkingLevel { .. } => {
            if provider_type == ProviderType::GeminiGenerateContent {
                remove_temperature(provider_type, body);
            }
            match (provider_type, level) {
                (_, Auto | Off) => {}
                (ProviderType::GeminiGenerateContent, Low | Medium | High) => {
                    set_gemini_thinking_control(body, json!({"thinkingLevel": effort_str(level)}));
                }
                (ProviderType::OpenAiCompatible, Low | Medium | High) => {
                    body["reasoning_effort"] = json!(effort_str(level));
                }
                (ProviderType::OpenAiResponses, Low | Medium | High) => {
                    body["reasoning"] = json!({"effort": effort_str(level)});
                }
                (ProviderType::AnthropicMessages, Low | Medium | High) => {
                    body["output_config"] = json!({"effort": effort_str(level)});
                    body["thinking"] = json!({"type": "adaptive"});
                }
            }
        }
        CapabilityKind::Gemini25Manual { .. } => match (provider_type, level) {
            (_, Auto) => {}
            (ProviderType::GeminiGenerateContent, Off) => {
                set_gemini_thinking_control(body, json!({"thinkingBudget": 0}));
            }
            (ProviderType::GeminiGenerateContent, Low | Medium | High) => {
                set_gemini_thinking_control(body, json!({"thinkingBudget": manual_budget(level)}));
            }
            (_, Off) => {
                body["thinking"] = json!({"type": "disabled"});
            }
            (_, Low | Medium | High) => {
                remove_temperature(provider_type, body);
                body["thinking"] =
                    json!({"type": "enabled", "budget_tokens": manual_budget(level)});
            }
        },
        CapabilityKind::NoThinking { .. } => {}
    }

    write_output_cap(provider_type, kind, total, body);
}

fn remove_temperature(provider_type: ProviderType, body: &mut Value) {
    if provider_type == ProviderType::GeminiGenerateContent {
        if let Some(config) = body
            .get_mut("generationConfig")
            .and_then(Value::as_object_mut)
        {
            config.remove("temperature");
        }
    } else if let Some(object) = body.as_object_mut() {
        object.remove("temperature");
    }
}

fn write_output_cap(
    provider_type: ProviderType,
    kind: &CapabilityKind,
    total: u32,
    body: &mut Value,
) {
    match provider_type {
        ProviderType::OpenAiCompatible => {
            let require_completion = matches!(
                kind,
                CapabilityKind::OpenAiReasoningEffort {
                    require_completion_cap: true,
                    ..
                } | CapabilityKind::OpenAiReasoningFixed
            );
            set_openai_chat_cap(body, total, require_completion);
        }
        ProviderType::OpenAiResponses => {
            if let Some(object) = body.as_object_mut() {
                object.insert("max_output_tokens".to_owned(), json!(u64::from(total)));
            }
        }
        ProviderType::AnthropicMessages => {
            if let Some(object) = body.as_object_mut() {
                object.insert("max_tokens".to_owned(), json!(u64::from(total)));
            }
        }
        ProviderType::GeminiGenerateContent => {
            if let Some(config) = gemini_generation_config(body) {
                config.insert("maxOutputTokens".to_owned(), json!(u64::from(total)));
            }
        }
    }
}

/// Clamps the adaptive budget to the explicit user ceiling and the hard
/// product cap. The explicit ceiling from `resolve_output_tokens` is already
/// domain-clamped; re-clamping here is defensive so a future change in the
/// adaptive computation can never exceed what the user configured.
fn resolve_total_output_budget(settings: &ProviderSettings, adaptive_output: u32) -> u32 {
    let mut total = adaptive_output.min(MAX_TOTAL_OUTPUT_TOKENS);
    let explicit = popglot_domain::resolve_output_tokens(settings.output_tokens);
    if explicit != 0 {
        total = total.min(explicit);
    }
    total.max(1)
}

/// Removes every generation-related control so exactly one canonical set is
/// written afterwards, no matter what the SDK (or an earlier policy pass)
/// left behind. This makes the policy idempotent and resolves conflicting
/// output-cap fields (`max_tokens` vs `max_completion_tokens` vs
/// `max_output_tokens` vs `generationConfig.maxOutputTokens`) by rebuilding
/// the correct one from scratch.
fn strip_stale_generation_controls(body: &mut Value) {
    if let Some(object) = body.as_object_mut() {
        for key in [
            "reasoning_effort",
            "reasoning",
            "thinking",
            "enable_thinking",
            "output_config",
            "max_tokens",
            "max_completion_tokens",
            "max_output_tokens",
        ] {
            object.remove(key);
        }
    }
    if let Some(config) = body
        .get_mut("generationConfig")
        .and_then(Value::as_object_mut)
    {
        config.remove("thinkingConfig");
    }
}

fn configuration_error(message: impl Into<String>) -> ProviderError {
    ProviderError::new(ProviderErrorKind::Configuration, message)
}

fn effort_str(level: ReasoningLevel) -> &'static str {
    match level {
        ReasoningLevel::Low => "low",
        ReasoningLevel::Medium => "medium",
        ReasoningLevel::High => "high",
        ReasoningLevel::Auto | ReasoningLevel::Off => "auto",
    }
}

/// Manual token budget for a named level. `Auto`/`Off` never carry a budget.
const fn manual_budget(level: ReasoningLevel) -> u32 {
    match level {
        ReasoningLevel::Low => THINKING_BUDGET_LOW,
        ReasoningLevel::Medium => THINKING_BUDGET_MEDIUM,
        ReasoningLevel::High => THINKING_BUDGET_HIGH,
        ReasoningLevel::Auto | ReasoningLevel::Off => 0,
    }
}

/// Validates that a manual thinking budget fits inside the total output
/// budget while leaving at least [`MIN_VISIBLE_OUTPUT_RESERVE`] tokens for
/// visible translation (without multiplying by a rigid 3x factor).
fn ensure_budget_fits(budget: u32, total: u32, model: &str) -> Result<(), ProviderError> {
    debug_assert!(budget >= MIN_ANTHROPIC_THINKING_BUDGET);
    let min_required = budget.saturating_add(MIN_VISIBLE_OUTPUT_RESERVE);
    if min_required > total {
        return Err(configuration_error(format!(
            "模型 {model} 的手动思考预算为 {budget} tokens，思考与可见译文共用总输出上限 {total}；至少需要 {min_required}（思考 {budget} + 可见输出至少 {MIN_VISIBLE_OUTPUT_RESERVE}）。请将输出上限提高到至少 {min_required}，或降低思考级别；不会自动压缩思考或译文预算。"
        )));
    }
    Ok(())
}

/// Sets the only output-cap field the chat-completions protocol should
/// carry. Reasoning models (o-series, gpt-5+) reject `max_tokens` outright,
/// so they get `max_completion_tokens`; everything else keeps the widely
/// compatible `max_tokens`. The stale counterpart was already stripped.
fn set_openai_chat_cap(body: &mut Value, total: u32, reasoning_model: bool) {
    if let Some(object) = body.as_object_mut() {
        let key = if reasoning_model {
            "max_completion_tokens"
        } else {
            "max_tokens"
        };
        object.insert(key.to_owned(), json!(u64::from(total)));
    }
}

/// Known `OpenAI` model families. Conservative: an unrecognized ID is
/// `Unknown` and never receives a reasoning control.
enum OpenAiFamily {
    /// gpt-5+ (non-chat variants) and o1/o3/o4 (minus o1-mini/o1-preview):
    /// accept effort controls, reject `max_tokens` and non-default
    /// temperature.
    ReasoningEffort,
    ReasoningNoEffort,
    /// Chat-tuned gpt-5 variants (e.g. `gpt-5-chat-latest`): ordinary model.
    ChatVariant,
    /// GPT-4/GPT-3.5 generation: no reasoning control.
    Ordinary,
    /// Anything else — custom gateways included.
    Unknown,
}

fn openai_family(model: &str) -> OpenAiFamily {
    let lower = strip_known_model_prefix(model).to_ascii_lowercase();
    let gpt_major = lower
        .strip_prefix("gpt-")
        .and_then(|rest| rest.split(['.', '-']).next())
        .and_then(|major| major.parse::<u32>().ok());
    if gpt_major.is_some_and(|major| major >= 5) {
        return if lower.contains("chat") {
            OpenAiFamily::ChatVariant
        } else {
            OpenAiFamily::ReasoningEffort
        };
    }
    if lower.starts_with("o1-mini") || lower.starts_with("o1-preview") {
        return OpenAiFamily::ReasoningNoEffort;
    }
    if is_o_series(&lower) {
        return OpenAiFamily::ReasoningEffort;
    }
    if lower.starts_with("gpt-4") || lower.starts_with("gpt-3") {
        return OpenAiFamily::Ordinary;
    }
    OpenAiFamily::Unknown
}

/// `o1`/`o3`/`o4` prefixes accept `reasoning_effort`, except the documented
/// non-reasoning `o1-mini`/`o1-preview`.
fn is_o_series(lower: &str) -> bool {
    let mut segments = lower.split('-');
    let head = segments.next().unwrap_or("");
    if !matches!(head, "o1" | "o3" | "o4") {
        return false;
    }
    !matches!(segments.next(), Some("mini" | "preview") if head == "o1")
}

fn openai_supports_none(model: &str) -> bool {
    let lower = strip_known_model_prefix(model).to_ascii_lowercase();
    let Some(version) = lower.strip_prefix("gpt-").and_then(|v| v.split('-').next()) else {
        return false;
    };
    let mut parts = version.split('.');
    let major = parts
        .next()
        .and_then(|v| v.parse::<u32>().ok())
        .unwrap_or(0);
    let minor = parts
        .next()
        .and_then(|v| v.parse::<u32>().ok())
        .unwrap_or(0);
    major > 5 || major == 5 && minor >= 1
}

/// Known Claude families.
enum ClaudeFamily {
    /// 4.7+ and 5+: reject manual `thinking.budget_tokens`; take adaptive
    /// output with `output_config.effort`.
    AdaptiveEffort,
    /// 3.7 and 4.0–4.6: manual `thinking.budget_tokens`.
    ManualBudget,
    /// Pre-3.7 Claude: no thinking support.
    NonThinking,
    /// A `claude-*` ID whose version cannot be parsed conservatively.
    Unrecognized,
}

/// Parses `(major, minor)` from Claude ID shapes: `claude-3-7-sonnet-…`,
/// `claude-sonnet-4-5-…`, `claude-opus-4-1`, `claude-sonnet-5-…`,
/// `claude-4.5`. Date-stamp segments (>= 100) are ignored.
fn claude_version(model: &str) -> Option<(u32, u32)> {
    let lower = strip_known_model_prefix(model).to_ascii_lowercase();
    let rest = lower.strip_prefix("claude-")?;
    let mut major: Option<u32> = None;
    for token in rest.split('-') {
        if let Some((left, right)) = token.split_once('.') {
            if let (Ok(left), Ok(right)) = (left.parse::<u32>(), right.parse::<u32>()) {
                return Some((left, right));
            }
        } else if let Ok(value) = token.parse::<u32>() {
            if value >= 100 {
                // Date stamps like 20250219 are not version segments.
                continue;
            }
            if major.is_none() {
                major = Some(value);
            } else {
                return Some((major.unwrap_or(0), value));
            }
        }
    }
    major.map(|major| (major, 0))
}

fn claude_family(model: &str) -> ClaudeFamily {
    let Some((major, minor)) = claude_version(model) else {
        return ClaudeFamily::Unrecognized;
    };
    if major >= 5 || (major == 4 && minor >= 7) {
        ClaudeFamily::AdaptiveEffort
    } else if major == 4 || (major == 3 && minor >= 7) {
        ClaudeFamily::ManualBudget
    } else {
        ClaudeFamily::NonThinking
    }
}

/// Known Gemini families.
enum GeminiFamily {
    /// 3.x: qualitative `thinkingLevel` (low/high). `medium` does not exist
    /// and there is no true off (Flash supports medium but cannot fully disable; Pro has no
    /// off level), so those requests fail clearly instead of faking it.
    V3 { pro: bool },
    /// 2.5: token-metered `thinkingBudget`; Pro cannot be off, Flash can
    /// (budget 0). `maxOutputTokens` includes the thinking budget.
    V25 { pro: bool },
    /// 1.x / 2.0 and earlier: no thinking support.
    Legacy,
    /// Unrecognized `gemini-*` IDs (e.g. `gemini-flash-latest`, exp builds).
    Unrecognized,
}

fn gemini_family(model: &str) -> GeminiFamily {
    let lower = strip_known_model_prefix(model).to_ascii_lowercase();
    let Some(rest) = lower.strip_prefix("gemini-") else {
        return GeminiFamily::Unrecognized;
    };
    // Anything without "flash" is treated with Pro's stricter rules — the
    // conservative direction for medium/off restrictions.
    let pro = !rest.contains("flash");
    let first = rest.split('-').next().unwrap_or("");
    let version = if let Some((left, right)) = first.split_once('.') {
        match (left.parse::<u32>(), right.parse::<u32>()) {
            (Ok(left), Ok(right)) => Some((left, right)),
            _ => None,
        }
    } else {
        first.parse::<u32>().ok().map(|major| (major, 0))
    };
    match version {
        Some((major, _)) if major >= 3 => GeminiFamily::V3 { pro },
        Some((2, minor)) if minor >= 5 => GeminiFamily::V25 { pro },
        Some((1 | 2, _)) => GeminiFamily::Legacy,
        _ => GeminiFamily::Unrecognized,
    }
}

fn set_gemini_thinking_control(body: &mut Value, control: Value) {
    if let Some(config) = gemini_generation_config(body) {
        config.insert("thinkingConfig".to_owned(), control);
    }
}

/// Returns the `generationConfig` object, creating it when missing. The body
/// was validated as a JSON object by the entry point.
fn gemini_generation_config(body: &mut Value) -> Option<&mut serde_json::Map<String, Value>> {
    if !body.get("generationConfig").is_some_and(Value::is_object) {
        body.as_object_mut()?.insert(
            "generationConfig".to_owned(),
            Value::Object(serde_json::Map::new()),
        );
    }
    body.get_mut("generationConfig")?.as_object_mut()
}

#[cfg(test)]
mod tests {
    use super::*;

    fn settings(
        kind: ProviderType,
        model: &str,
        level: ReasoningLevel,
        output_tokens: u32,
    ) -> ProviderSettings {
        ProviderSettings {
            provider_type: kind,
            text_model: model.to_owned(),
            text_endpoint: "/chat/completions".to_owned(),
            reasoning_level: level,
            output_tokens,
            ..ProviderSettings::default()
        }
    }

    fn openai_body() -> Value {
        json!({
            "model": "m",
            "messages": [{"role": "user", "content": "hi"}],
            "max_tokens": 527,
            "temperature": 0.1,
        })
    }

    fn responses_body() -> Value {
        json!({
            "model": "m",
            "input": [{"role": "user", "content": "hi"}],
            "max_output_tokens": 527,
        })
    }

    fn anthropic_body() -> Value {
        json!({
            "model": "m",
            "messages": [{"role": "user", "content": "hi"}],
            "max_tokens": 527,
        })
    }

    fn gemini_body() -> Value {
        json!({
            "contents": [{"role": "user", "parts": [{"text": "hi"}]}],
            "generationConfig": {"maxOutputTokens": 527, "temperature": 0.1},
        })
    }

    #[test]
    fn total_budget_respects_explicit_cap_and_65536_on_every_protocol() {
        // (a) An explicit user ceiling caps even a bogus adaptive value.
        let explicit = 12_000u32;
        let mut body = openai_body();
        apply_generation_policy(
            &settings(
                ProviderType::OpenAiCompatible,
                "gpt-4o",
                ReasoningLevel::Auto,
                explicit,
            ),
            "gpt-4o",
            99_999,
            &mut body,
        )
        .unwrap();
        assert_eq!(body["max_tokens"].as_u64(), Some(12_000));

        let mut body = anthropic_body();
        apply_generation_policy(
            &settings(
                ProviderType::AnthropicMessages,
                "claude-3-7-sonnet",
                ReasoningLevel::Auto,
                explicit,
            ),
            "claude-3-7-sonnet",
            99_999,
            &mut body,
        )
        .unwrap();
        assert_eq!(body["max_tokens"].as_u64(), Some(12_000));

        let mut body = responses_body();
        apply_generation_policy(
            &settings(
                ProviderType::OpenAiResponses,
                "gpt-4o",
                ReasoningLevel::Auto,
                explicit,
            ),
            "gpt-4o",
            99_999,
            &mut body,
        )
        .unwrap();
        assert_eq!(body["max_output_tokens"].as_u64(), Some(12_000));

        let mut body = gemini_body();
        apply_generation_policy(
            &settings(
                ProviderType::GeminiGenerateContent,
                "gemini-2.5-pro",
                ReasoningLevel::Auto,
                explicit,
            ),
            "gemini-2.5-pro",
            99_999,
            &mut body,
        )
        .unwrap();
        assert_eq!(
            body["generationConfig"]["maxOutputTokens"].as_u64(),
            Some(12_000)
        );

        // (b) Without an explicit ceiling the hard product cap is 65 536.
        let mut body = openai_body();
        apply_generation_policy(
            &settings(
                ProviderType::OpenAiCompatible,
                "gpt-4o",
                ReasoningLevel::Auto,
                0,
            ),
            "gpt-4o",
            70_000,
            &mut body,
        )
        .unwrap();
        assert_eq!(body["max_tokens"].as_u64(), Some(65_536));
    }

    #[test]
    fn openai_reasoning_family_switches_cap_field_and_drops_temperature() {
        for model in ["o3", "o4-mini", "gpt-5", "gpt-5.1", "gpt-5-mini", "o1-pro"] {
            let mut body = openai_body();
            apply_generation_policy(
                &settings(
                    ProviderType::OpenAiCompatible,
                    model,
                    ReasoningLevel::High,
                    0,
                ),
                model,
                2_000,
                &mut body,
            )
            .unwrap();
            assert_eq!(body["reasoning_effort"], "high", "{model}");
            assert_eq!(
                body["max_completion_tokens"].as_u64(),
                Some(2_000),
                "{model}"
            );
            assert!(body.get("max_tokens").is_none(), "{model}");
            assert!(body.get("temperature").is_none(), "{model}");
        }
        // Auto on a reasoning model still gets the protocol-correct cap and
        // temperature handling, but no effort field.
        let mut body = openai_body();
        apply_generation_policy(
            &settings(
                ProviderType::OpenAiCompatible,
                "o3",
                ReasoningLevel::Auto,
                0,
            ),
            "o3",
            2_000,
            &mut body,
        )
        .unwrap();
        assert!(body.get("reasoning_effort").is_none());
        assert_eq!(body["max_completion_tokens"].as_u64(), Some(2_000));
        assert!(body.get("temperature").is_none());

        // Ordinary models keep max_tokens + temperature and never get the
        // completion field.
        let mut body = openai_body();
        apply_generation_policy(
            &settings(
                ProviderType::OpenAiCompatible,
                "gpt-4o",
                ReasoningLevel::Auto,
                0,
            ),
            "gpt-4o",
            2_000,
            &mut body,
        )
        .unwrap();
        assert_eq!(body["max_tokens"].as_u64(), Some(2_000));
        assert!(body.get("max_completion_tokens").is_none());
        assert_eq!(body["temperature"], 0.1);
    }

    #[test]
    fn responses_protocol_uses_max_output_tokens_with_nested_effort() {
        let mut body = responses_body();
        apply_generation_policy(
            &settings(
                ProviderType::OpenAiResponses,
                "gpt-5",
                ReasoningLevel::Medium,
                0,
            ),
            "gpt-5",
            2_000,
            &mut body,
        )
        .unwrap();
        assert_eq!(body["reasoning"]["effort"], "medium");
        assert_eq!(body["max_output_tokens"].as_u64(), Some(2_000));
        assert!(body.get("max_tokens").is_none());
        assert!(body.get("max_completion_tokens").is_none());
        // A stale conflicting cap from a gateway template is removed.
        let mut body = responses_body();
        body["max_tokens"] = json!(99);
        apply_generation_policy(
            &settings(
                ProviderType::OpenAiResponses,
                "gpt-4o",
                ReasoningLevel::Auto,
                0,
            ),
            "gpt-4o",
            2_000,
            &mut body,
        )
        .unwrap();
        assert!(body.get("max_tokens").is_none());
        assert_eq!(body["max_output_tokens"].as_u64(), Some(2_000));
    }

    #[test]
    fn anthropic_manual_budget_is_validated_against_total_budget() {
        // Low fits at exactly budget * 3.
        let mut body = anthropic_body();
        apply_generation_policy(
            &settings(
                ProviderType::AnthropicMessages,
                "claude-3-7-sonnet-20250219",
                ReasoningLevel::Low,
                0,
            ),
            "claude-3-7-sonnet-20250219",
            3_072,
            &mut body,
        )
        .unwrap();
        assert_eq!(body["thinking"]["type"], "enabled");
        assert_eq!(body["thinking"]["budget_tokens"].as_u64(), Some(1_024));
        assert_eq!(body["max_tokens"].as_u64(), Some(3_072));
        assert!(body.get("temperature").is_none());

        // Medium/High on the 4.0–4.6 manual family.
        let mut body = anthropic_body();
        apply_generation_policy(
            &settings(
                ProviderType::AnthropicMessages,
                "claude-opus-4-5",
                ReasoningLevel::Medium,
                0,
            ),
            "claude-opus-4-5",
            12_288,
            &mut body,
        )
        .unwrap();
        assert_eq!(body["thinking"]["budget_tokens"].as_u64(), Some(4_096));
        let mut body = anthropic_body();
        apply_generation_policy(
            &settings(
                ProviderType::AnthropicMessages,
                "claude-sonnet-4-6",
                ReasoningLevel::High,
                0,
            ),
            "claude-sonnet-4-6",
            24_576,
            &mut body,
        )
        .unwrap();
        assert_eq!(body["thinking"]["budget_tokens"].as_u64(), Some(8_192));

        // High (8192 + 512 = 8704) fits inside 12,000 without any 3x cutoff.
        let mut body = anthropic_body();
        apply_generation_policy(
            &settings(
                ProviderType::AnthropicMessages,
                "claude-3-7-sonnet",
                ReasoningLevel::High,
                0,
            ),
            "claude-3-7-sonnet",
            12_000,
            &mut body,
        )
        .unwrap();
        assert_eq!(body["thinking"]["budget_tokens"].as_u64(), Some(8_192));

        // High cannot squeeze into an 8 500 budget (needs 8192 + 512 = 8704):
        // error, never compressed.
        let mut body = anthropic_body();
        let error = apply_generation_policy(
            &settings(
                ProviderType::AnthropicMessages,
                "claude-3-7-sonnet",
                ReasoningLevel::High,
                0,
            ),
            "claude-3-7-sonnet",
            8_500,
            &mut body,
        )
        .unwrap_err();
        assert_eq!(error.kind, ProviderErrorKind::Configuration);
        assert!(error.message.contains("8704"), "{}", error.message);

        // Off/Auto send nothing (thinking is opt-in on Anthropic).
        let mut body = anthropic_body();
        body["temperature"] = json!(0.7);
        apply_generation_policy(
            &settings(
                ProviderType::AnthropicMessages,
                "claude-3-7-sonnet",
                ReasoningLevel::Off,
                0,
            ),
            "claude-3-7-sonnet",
            2_000,
            &mut body,
        )
        .unwrap();
        assert_eq!(body["thinking"]["type"], "disabled");
        assert_eq!(body["temperature"], 0.7, "Off must not touch temperature");
    }

    #[test]
    fn modern_claude_uses_adaptive_effort_and_never_manual_budget() {
        for model in [
            "claude-opus-4-7",
            "claude-sonnet-5",
            "claude-opus-5-20251101",
        ] {
            let mut body = anthropic_body();
            body["thinking"] = json!({"type": "enabled", "budget_tokens": 8_192});
            apply_generation_policy(
                &settings(
                    ProviderType::AnthropicMessages,
                    model,
                    ReasoningLevel::High,
                    0,
                ),
                model,
                9_000,
                &mut body,
            )
            .unwrap();
            // The stale manual control is stripped and replaced by adaptive
            // effort; 4.7+/5+ reject manual budgets outright.
            assert_eq!(body["thinking"]["type"], "adaptive", "{model}");
            assert!(body["thinking"].get("budget_tokens").is_none());
            assert!(body["output_config"].get("type").is_none());
            assert_eq!(body["output_config"]["effort"], "high", "{model}");
            assert_eq!(body["max_tokens"].as_u64(), Some(9_000), "{model}");
        }
        let mut body = anthropic_body();
        apply_generation_policy(
            &settings(
                ProviderType::AnthropicMessages,
                "claude-sonnet-5",
                ReasoningLevel::Low,
                0,
            ),
            "claude-sonnet-5",
            9_000,
            &mut body,
        )
        .unwrap();
        assert_eq!(body["output_config"]["effort"], "low");
    }

    #[test]
    #[allow(clippy::too_many_lines)] // One protocol matrix; assertions share the same body contract.
    fn gemini3_uses_thinking_level_and_rejects_medium_and_off() {
        let mut body = gemini_body();
        apply_generation_policy(
            &settings(
                ProviderType::GeminiGenerateContent,
                "gemini-3-pro",
                ReasoningLevel::Low,
                0,
            ),
            "gemini-3-pro",
            4_000,
            &mut body,
        )
        .unwrap();
        assert_eq!(
            body["generationConfig"]["thinkingConfig"]["thinkingLevel"],
            "low"
        );
        assert!(
            body["generationConfig"]["thinkingConfig"]
                .get("thinkingBudget")
                .is_none(),
            "Gemini 3 must not carry a token budget"
        );
        assert_eq!(
            body["generationConfig"]["maxOutputTokens"].as_u64(),
            Some(4_000)
        );

        let mut body = gemini_body();
        apply_generation_policy(
            &settings(
                ProviderType::GeminiGenerateContent,
                "gemini-3-flash",
                ReasoningLevel::High,
                0,
            ),
            "gemini-3-flash",
            4_000,
            &mut body,
        )
        .unwrap();
        assert_eq!(
            body["generationConfig"]["thinkingConfig"]["thinkingLevel"],
            "high"
        );

        let mut flash_medium = gemini_body();
        apply_generation_policy(
            &settings(
                ProviderType::GeminiGenerateContent,
                "gemini-3-flash",
                ReasoningLevel::Medium,
                0,
            ),
            "gemini-3-flash",
            4000,
            &mut flash_medium,
        )
        .unwrap();
        assert_eq!(
            flash_medium["generationConfig"]["thinkingConfig"]["thinkingLevel"],
            "medium"
        );

        // Pro does not support medium; Flash supports its native medium.
        let mut body = gemini_body();
        let error = apply_generation_policy(
            &settings(
                ProviderType::GeminiGenerateContent,
                "gemini-3-pro",
                ReasoningLevel::Medium,
                0,
            ),
            "gemini-3-pro",
            30_000,
            &mut body,
        )
        .unwrap_err();
        assert_eq!(error.kind, ProviderErrorKind::Configuration);
        assert!(error.message.contains("medium"), "{}", error.message);

        // Off: 3 Pro has no off level and 3 Flash cannot truly disable —
        // never fake an off.
        for model in ["gemini-3-pro", "gemini-3-flash"] {
            let mut body = gemini_body();
            let error = apply_generation_policy(
                &settings(
                    ProviderType::GeminiGenerateContent,
                    model,
                    ReasoningLevel::Off,
                    0,
                ),
                model,
                4_000,
                &mut body,
            )
            .unwrap_err();
            assert_eq!(error.kind, ProviderErrorKind::Configuration);
            assert!(error.message.contains("关闭"), "{}", error.message);
        }

        // Auto keeps the gateway default: no thinkingConfig at all.
        let mut body = gemini_body();
        apply_generation_policy(
            &settings(
                ProviderType::GeminiGenerateContent,
                "gemini-3-pro",
                ReasoningLevel::Auto,
                0,
            ),
            "gemini-3-pro",
            4_000,
            &mut body,
        )
        .unwrap();
        assert!(body["generationConfig"].get("thinkingConfig").is_none());
    }

    #[test]
    fn gemini25_budgets_live_inside_the_total_and_off_follows_tier() {
        let mut body = gemini_body();
        apply_generation_policy(
            &settings(
                ProviderType::GeminiGenerateContent,
                "gemini-2.5-pro",
                ReasoningLevel::High,
                0,
            ),
            "gemini-2.5-pro",
            24_576,
            &mut body,
        )
        .unwrap();
        assert_eq!(
            body["generationConfig"]["thinkingConfig"]["thinkingBudget"].as_u64(),
            Some(8_192)
        );
        // The budget is inside the total, never added on top of it.
        assert_eq!(
            body["generationConfig"]["maxOutputTokens"].as_u64(),
            Some(24_576)
        );

        // Medium (4096 + 512 = 4608) fits cleanly inside 12 000, and fails
        // only when visible room is genuinely missing (4 500 < 4 608).
        let mut ok_body = gemini_body();
        apply_generation_policy(
            &settings(
                ProviderType::GeminiGenerateContent,
                "gemini-2.5-flash",
                ReasoningLevel::Medium,
                0,
            ),
            "gemini-2.5-flash",
            12_000,
            &mut ok_body,
        )
        .unwrap();
        assert_eq!(
            ok_body["generationConfig"]["thinkingConfig"]["thinkingBudget"].as_u64(),
            Some(4_096)
        );
        let mut body = gemini_body();
        let error = apply_generation_policy(
            &settings(
                ProviderType::GeminiGenerateContent,
                "gemini-2.5-flash",
                ReasoningLevel::Medium,
                0,
            ),
            "gemini-2.5-flash",
            4_500,
            &mut body,
        )
        .unwrap_err();
        assert!(error.message.contains("4608"), "{}", error.message);

        // 2.5 Flash disables with budget 0; 2.5 Pro cannot.
        let mut body = gemini_body();
        apply_generation_policy(
            &settings(
                ProviderType::GeminiGenerateContent,
                "gemini-2.5-flash",
                ReasoningLevel::Off,
                0,
            ),
            "gemini-2.5-flash",
            4_000,
            &mut body,
        )
        .unwrap();
        assert_eq!(
            body["generationConfig"]["thinkingConfig"]["thinkingBudget"].as_u64(),
            Some(0)
        );
        let mut body = gemini_body();
        let error = apply_generation_policy(
            &settings(
                ProviderType::GeminiGenerateContent,
                "gemini-2.5-pro",
                ReasoningLevel::Off,
                0,
            ),
            "gemini-2.5-pro",
            4_000,
            &mut body,
        )
        .unwrap_err();
        assert!(error.message.contains("关闭"), "{}", error.message);
    }

    #[test]
    fn legacy_and_unknown_models_reject_explicit_thinking_clearly() {
        // Ordinary / chat-variant / unknown OpenAI IDs never get effort.
        for (kind, model) in [
            (ProviderType::OpenAiCompatible, "gpt-4o"),
            (ProviderType::OpenAiCompatible, "gpt-4-turbo"),
            (ProviderType::OpenAiCompatible, "gpt-5-chat-latest"),
            (ProviderType::OpenAiCompatible, "o1-mini"),
            (ProviderType::OpenAiCompatible, "custom-gateway-id"),
            (ProviderType::OpenAiResponses, "gpt-4o"),
        ] {
            let mut body = if matches!(kind, ProviderType::OpenAiResponses) {
                responses_body()
            } else {
                openai_body()
            };
            let error = apply_generation_policy(
                &settings(kind, model, ReasoningLevel::Medium, 0),
                model,
                9_000,
                &mut body,
            )
            .unwrap_err();
            assert_eq!(error.kind, ProviderErrorKind::Configuration, "{model}");
            assert!(
                body.get("reasoning_effort").is_none() && body.get("reasoning").is_none(),
                "{model}"
            );
        }
        // Off on ordinary models is honest: no thinking exists to disable.
        let mut body = openai_body();
        apply_generation_policy(
            &settings(
                ProviderType::OpenAiCompatible,
                "gpt-4o",
                ReasoningLevel::Off,
                0,
            ),
            "gpt-4o",
            2_000,
            &mut body,
        )
        .unwrap();
        assert!(body.get("reasoning_effort").is_none() && body.get("thinking").is_none());

        // Old/unrecognized Claude and Gemini models: explicit levels error.
        for (kind, model) in [
            (
                ProviderType::AnthropicMessages,
                "claude-3-5-sonnet-20241022",
            ),
            (ProviderType::AnthropicMessages, "claude-3-opus"),
            (ProviderType::AnthropicMessages, "claude-instant"),
            (ProviderType::GeminiGenerateContent, "gemini-2.0-flash"),
            (ProviderType::GeminiGenerateContent, "gemini-1.5-pro"),
            (ProviderType::GeminiGenerateContent, "gemini-flash-latest"),
        ] {
            let mut body = if matches!(kind, ProviderType::AnthropicMessages) {
                anthropic_body()
            } else {
                gemini_body()
            };
            let error = apply_generation_policy(
                &settings(kind, model, ReasoningLevel::Low, 0),
                model,
                9_000,
                &mut body,
            )
            .unwrap_err();
            assert_eq!(error.kind, ProviderErrorKind::Configuration, "{model}");
        }
        // Off on a legacy non-thinking Gemini sends nothing (vacuously off).
        let mut body = gemini_body();
        apply_generation_policy(
            &settings(
                ProviderType::GeminiGenerateContent,
                "gemini-2.0-flash",
                ReasoningLevel::Off,
                0,
            ),
            "gemini-2.0-flash",
            2_000,
            &mut body,
        )
        .unwrap();
        assert!(body["generationConfig"].get("thinkingConfig").is_none());
    }

    #[test]
    fn glm_legacy_contract_is_preserved() {
        // Auto keeps the historical default: thinking disabled, never an
        // effort string, and the ordinary max_tokens cap field.
        let mut body = openai_body();
        apply_generation_policy(
            &settings(
                ProviderType::OpenAiCompatible,
                "glm-4.6",
                ReasoningLevel::Auto,
                0,
            ),
            "glm-4.6",
            2_000,
            &mut body,
        )
        .unwrap();
        assert_eq!(body["thinking"]["type"], "disabled");
        assert!(body.get("reasoning_effort").is_none());
        assert_eq!(body["max_tokens"].as_u64(), Some(2_000));

        let mut body = openai_body();
        apply_generation_policy(
            &settings(
                ProviderType::OpenAiCompatible,
                "glm-4.6",
                ReasoningLevel::Off,
                0,
            ),
            "glm-4.6",
            2_000,
            &mut body,
        )
        .unwrap();
        assert_eq!(body["thinking"]["type"], "disabled");

        let mut body = openai_body();
        apply_generation_policy(
            &settings(
                ProviderType::OpenAiCompatible,
                "glm-4.6",
                ReasoningLevel::High,
                0,
            ),
            "glm-4.6",
            2_000,
            &mut body,
        )
        .unwrap();
        assert_eq!(body["thinking"]["type"], "enabled");
        assert!(body.get("reasoning_effort").is_none());

        // GLM-5.3 is not switchable (it requires thinking) and must not get
        // a control invented for it.
        let mut body = openai_body();
        let error = apply_generation_policy(
            &settings(
                ProviderType::OpenAiCompatible,
                "glm-5.3",
                ReasoningLevel::High,
                0,
            ),
            "glm-5.3",
            2_000,
            &mut body,
        )
        .unwrap_err();
        assert_eq!(error.kind, ProviderErrorKind::Configuration);
        assert!(body.get("thinking").is_none() && body.get("reasoning_effort").is_none());
    }

    #[test]
    fn stale_generation_controls_are_stripped_idempotently() {
        let mut body = json!({
            "model": "claude-3-7-sonnet",
            "messages": [],
            "max_tokens": 99,
            "max_completion_tokens": 123,
            "reasoning_effort": "high",
            "thinking": {"type": "enabled", "budget_tokens": 65_536},
            "output_config": {"type": "adaptive"},
            "temperature": 0.3,
        });
        apply_generation_policy(
            &settings(
                ProviderType::AnthropicMessages,
                "claude-3-7-sonnet",
                ReasoningLevel::Auto,
                0,
            ),
            "claude-3-7-sonnet",
            2_000,
            &mut body,
        )
        .unwrap();
        assert!(body.get("max_completion_tokens").is_none());
        assert!(body.get("reasoning_effort").is_none());
        assert!(body.get("thinking").is_none());
        assert!(body.get("output_config").is_none());
        assert_eq!(body["max_tokens"].as_u64(), Some(2_000));
        // A second application is a no-op beyond the same result.
        apply_generation_policy(
            &settings(
                ProviderType::AnthropicMessages,
                "claude-3-7-sonnet",
                ReasoningLevel::Auto,
                0,
            ),
            "claude-3-7-sonnet",
            2_000,
            &mut body,
        )
        .unwrap();
        assert_eq!(body["max_tokens"].as_u64(), Some(2_000));
        assert!(body.get("thinking").is_none());
    }

    #[test]
    fn modern_off_legacy_caps_and_gemini_temperature_follow_real_capabilities() {
        let mut body = openai_body();
        apply_generation_policy(
            &settings(
                ProviderType::OpenAiCompatible,
                "gpt-5.2",
                ReasoningLevel::Off,
                4096,
            ),
            "gpt-5.2",
            4096,
            &mut body,
        )
        .unwrap();
        assert_eq!(body["reasoning_effort"], "none");
        let mut legacy = openai_body();
        apply_generation_policy(
            &settings(
                ProviderType::OpenAiCompatible,
                "o1-mini",
                ReasoningLevel::Auto,
                4096,
            ),
            "o1-mini",
            4096,
            &mut legacy,
        )
        .unwrap();
        assert_eq!(legacy["max_completion_tokens"], 4096);
        assert!(legacy.get("temperature").is_none());
        let mut gemini = gemini_body();
        gemini["generationConfig"]["temperature"] = json!(0.1);
        apply_generation_policy(
            &settings(
                ProviderType::GeminiGenerateContent,
                "gemini-3.5-flash-lite",
                ReasoningLevel::Auto,
                4096,
            ),
            "gemini-3.5-flash-lite",
            4096,
            &mut gemini,
        )
        .unwrap();
        assert!(gemini["generationConfig"].get("temperature").is_none());
    }

    #[test]
    fn manual_budgets_always_meet_the_anthropic_minimum() {
        assert!(manual_budget(ReasoningLevel::Low) >= MIN_ANTHROPIC_THINKING_BUDGET);
        assert!(manual_budget(ReasoningLevel::Medium) >= MIN_ANTHROPIC_THINKING_BUDGET);
        assert!(manual_budget(ReasoningLevel::High) >= MIN_ANTHROPIC_THINKING_BUDGET);
    }

    #[test]
    fn aggregator_model_prefixes_resolve_underlying_family() {
        let mut body = openai_body();
        apply_generation_policy(
            &settings(
                ProviderType::OpenAiCompatible,
                "openai/gpt-5",
                ReasoningLevel::Low,
                0,
            ),
            "openai/gpt-5",
            2_000,
            &mut body,
        )
        .unwrap();
        assert_eq!(body["reasoning_effort"], "low");
        assert_eq!(body["max_completion_tokens"].as_u64(), Some(2_000));

        let mut body = anthropic_body();
        apply_generation_policy(
            &settings(
                ProviderType::AnthropicMessages,
                "anthropic/claude-sonnet-4-5",
                ReasoningLevel::Low,
                9_000,
            ),
            "anthropic/claude-sonnet-4-5",
            9_000,
            &mut body,
        )
        .unwrap();
        assert_eq!(body["thinking"]["type"], "enabled");

        let mut body = gemini_body();
        apply_generation_policy(
            &settings(
                ProviderType::GeminiGenerateContent,
                "google/gemini-2.5-flash",
                ReasoningLevel::Off,
                0,
            ),
            "google/gemini-2.5-flash",
            2_000,
            &mut body,
        )
        .unwrap();
        assert_eq!(
            body["generationConfig"]["thinkingConfig"]["thinkingBudget"].as_u64(),
            Some(0)
        );

        // Multi-byte UTF-8 model names longer than ASCII prefixes must never panic on slicing.
        let mut body = openai_body();
        let outcome = apply_generation_policy(
            &settings(
                ProviderType::OpenAiCompatible,
                "中文自定义模型名称-v1",
                ReasoningLevel::Auto,
                0,
            ),
            "中文自定义模型名称-v1",
            2_000,
            &mut body,
        );
        assert!(outcome.is_ok());
    }

    #[test]
    fn compatible_model_and_capability_override_preserve_raw_upstream_model_id() {
        // Relay alias resolved via compatible_model_id keeps raw model name intact.
        let mut body = json!({
            "model": "relay/my-custom-alias",
            "messages": [{"role": "user", "content": "hi"}],
            "max_tokens": 527,
        });
        let s = ProviderSettings {
            provider_type: ProviderType::OpenAiCompatible,
            text_model: "relay/my-custom-alias".to_owned(),
            compatible_model_id: "glm-4.7".to_owned(),
            reasoning_level: ReasoningLevel::High,
            ..ProviderSettings::default()
        };
        apply_generation_policy(&s, "relay/my-custom-alias", 2_000, &mut body).unwrap();
        assert_eq!(body["model"], "relay/my-custom-alias");
        assert_eq!(body["thinking"]["type"], "enabled");
        assert!(body.get("reasoning_effort").is_none());

        // Explicit CapabilityOverride: Toggle on unknown model omits on Auto, enables on Low.
        let toggle_auto = ProviderSettings {
            provider_type: ProviderType::OpenAiCompatible,
            text_model: "gateway-secret-alias".to_owned(),
            capability_mode: GenerationCapabilityMode::Toggle,
            reasoning_level: ReasoningLevel::Auto,
            ..ProviderSettings::default()
        };
        let mut body_auto = json!({
            "model": "gateway-secret-alias",
            "messages": [{"role": "user", "content": "hi"}],
            "max_tokens": 527,
        });
        apply_generation_policy(&toggle_auto, "gateway-secret-alias", 2_000, &mut body_auto)
            .unwrap();
        assert!(body_auto.get("thinking").is_none());

        let toggle_low = ProviderSettings {
            reasoning_level: ReasoningLevel::Low,
            ..toggle_auto
        };
        apply_generation_policy(&toggle_low, "gateway-secret-alias", 2_000, &mut body_auto)
            .unwrap();
        assert_eq!(body_auto["model"], "gateway-secret-alias");
        assert_eq!(body_auto["thinking"]["type"], "enabled");

        // Assessment reports unknown alias cleanly, and detects legacy conflicts cleanly.
        let unknown_assess = assess_generation_policy(
            &settings(
                ProviderType::OpenAiCompatible,
                "gateway-unknown-alias",
                ReasoningLevel::High,
                0,
            ),
            false,
        );
        assert!(!unknown_assess.is_valid);
        assert!(unknown_assess.conflict_reason.is_some());
    }

    #[test]
    #[allow(clippy::too_many_lines)]
    fn wire_control_preview_and_sent_reasoning_match_actual_wire_fields_across_protocols() {
        // 1. OpenAI Responses nests `reasoning.effort` rather than flat `reasoning_effort`.
        let responses_settings = settings(
            ProviderType::OpenAiResponses,
            "gpt-5",
            ReasoningLevel::High,
            0,
        );
        let responses_assess = assess_generation_policy(&responses_settings, false);
        assert!(
            responses_assess
                .wire_control_preview
                .contains("reasoning.effort=high"),
            "got preview: {}",
            responses_assess.wire_control_preview
        );
        let mut responses_body = json!({"model": "gpt-5", "input": []});
        apply_generation_policy(&responses_settings, "gpt-5", 2_000, &mut responses_body).unwrap();
        assert_eq!(
            describe_sent_reasoning(
                &responses_settings,
                "gpt-5",
                Some((ProviderType::OpenAiResponses, &responses_body))
            ),
            "reasoning.effort=high"
        );

        // 2. OpenAI Chat uses flat `reasoning_effort`.
        let chat_settings = settings(
            ProviderType::OpenAiCompatible,
            "gpt-5",
            ReasoningLevel::Medium,
            0,
        );
        let chat_assess = assess_generation_policy(&chat_settings, false);
        assert!(
            chat_assess
                .wire_control_preview
                .contains("reasoning_effort=medium"),
            "got preview: {}",
            chat_assess.wire_control_preview
        );
        let mut chat_body = json!({"model": "gpt-5", "messages": []});
        apply_generation_policy(&chat_settings, "gpt-5", 2_000, &mut chat_body).unwrap();
        assert_eq!(
            describe_sent_reasoning(
                &chat_settings,
                "gpt-5",
                Some((ProviderType::OpenAiCompatible, &chat_body))
            ),
            "reasoning_effort=medium"
        );

        // 3. Anthropic 4.7+ uses `thinking=adaptive, output_config.effort=...`.
        let claude_adaptive = settings(
            ProviderType::AnthropicMessages,
            "claude-sonnet-4-7",
            ReasoningLevel::Low,
            0,
        );
        let claude_assess = assess_generation_policy(&claude_adaptive, false);
        assert!(
            claude_assess
                .wire_control_preview
                .contains("thinking=adaptive")
                && claude_assess
                    .wire_control_preview
                    .contains("output_config.effort=low"),
            "got preview: {}",
            claude_assess.wire_control_preview
        );
        let mut claude_body =
            json!({"model": "claude-sonnet-4-7", "messages": [], "max_tokens": 1000});
        apply_generation_policy(
            &claude_adaptive,
            "claude-sonnet-4-7",
            2_000,
            &mut claude_body,
        )
        .unwrap();
        assert_eq!(
            describe_sent_reasoning(
                &claude_adaptive,
                "claude-sonnet-4-7",
                Some((ProviderType::AnthropicMessages, &claude_body))
            ),
            "thinking=adaptive, output_config.effort=low"
        );

        // 4. Gemini 3 uses `thinkingLevel=...` whereas Gemini 2.5 uses `thinkingBudget=...`.
        let gemini3 = settings(
            ProviderType::GeminiGenerateContent,
            "gemini-3-flash-preview",
            ReasoningLevel::High,
            0,
        );
        assert!(
            assess_generation_policy(&gemini3, false)
                .wire_control_preview
                .contains("thinkingLevel=high")
        );
        let gemini25 = settings(
            ProviderType::GeminiGenerateContent,
            "gemini-2.5-flash",
            ReasoningLevel::Medium,
            0,
        );
        let expected_budget = format!("thinkingBudget={}", manual_budget(ReasoningLevel::Medium));
        let gemini25_preview = assess_generation_policy(&gemini25, false).wire_control_preview;
        assert!(
            gemini25_preview.contains(&expected_budget),
            "expected {expected_budget}, got {gemini25_preview}"
        );
        let mut gemini25_body = json!({});
        apply_generation_policy(&gemini25, "gemini-2.5-flash", 10_000, &mut gemini25_body).unwrap();
        assert_eq!(
            describe_sent_reasoning(
                &gemini25,
                "gemini-2.5-flash",
                Some((ProviderType::GeminiGenerateContent, &gemini25_body))
            ),
            expected_budget
        );

        // 5. If a body omits the control (e.g., Auto), sent preview faithfully reports omitted.
        let omitted_body = json!({"model": "gpt-5", "input": []});
        let omitted_preview = describe_sent_reasoning(
            &responses_settings,
            "gpt-5",
            Some((ProviderType::OpenAiResponses, &omitted_body)),
        );
        assert!(
            omitted_preview.contains("omitted"),
            "unexpected omitted preview: {omitted_preview}"
        );
    }

    #[test]
    fn modern_compat_families_qwen3_doubao_kimi_grok_and_relays_resolve_automatically() {
        // Qwen3 uses enable_thinking boolean on OpenAI-compatible gateways.
        let qwen_off = settings(
            ProviderType::OpenAiCompatible,
            "qwen/qwen3-32b",
            ReasoningLevel::Off,
            0,
        );
        let mut body = openai_body();
        apply_generation_policy(&qwen_off, "qwen/qwen3-32b", 2_000, &mut body).unwrap();
        assert_eq!(body["enable_thinking"], json!(false));
        assert!(body.get("reasoning_effort").is_none());

        let qwen_on = settings(
            ProviderType::OpenAiCompatible,
            "qwen3-235b-a22b",
            ReasoningLevel::Low,
            0,
        );
        let mut body = openai_body();
        apply_generation_policy(&qwen_on, "qwen3-235b-a22b", 2_000, &mut body).unwrap();
        assert_eq!(body["enable_thinking"], json!(true));

        // Doubao Seed & Kimi K2.5 use thinking: {type: enabled|disabled}.
        for model in ["doubao-seed-1-6-250615", "kimi-k2.5"] {
            let off_s = settings(
                ProviderType::OpenAiCompatible,
                model,
                ReasoningLevel::Off,
                0,
            );
            let mut body = openai_body();
            apply_generation_policy(&off_s, model, 2_000, &mut body).unwrap();
            assert_eq!(body["thinking"], json!({"type": "disabled"}), "{model}");
        }

        // Grok 3 Mini uses reasoning_effort with max_tokens.
        let grok = settings(
            ProviderType::OpenAiCompatible,
            "x-ai/grok-3-mini",
            ReasoningLevel::Low,
            0,
        );
        let mut body = openai_body();
        apply_generation_policy(&grok, "x-ai/grok-3-mini", 2_000, &mut body).unwrap();
        assert_eq!(body["reasoning_effort"], json!("low"));
        assert_eq!(body["max_tokens"], json!(2_000));

        // OpenRouter / relay serving Claude & Gemini over OpenAI-compatible auto-detects without compatible_model_id.
        let claude_relay = settings(
            ProviderType::OpenAiCompatible,
            "anthropic/claude-sonnet-4-5",
            ReasoningLevel::Off,
            0,
        );
        let assessment = assess_generation_policy(&claude_relay, false);
        assert!(assessment.supports_thinking_control);
        assert!(assessment.supports_off);
    }
}
