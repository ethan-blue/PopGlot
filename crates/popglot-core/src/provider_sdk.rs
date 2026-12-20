//! Direct, deterministic request builders for the four supported wire
//! protocols: `OpenAI` Chat Completions, `OpenAI` Responses, Anthropic Messages
//! and Gemini generateContent.
//!
//! `PopGlot` owns every byte that leaves the process — transport policy,
//! request caps, cancellation, retry, privacy checks and the request bodies
//! themselves. The former `genai` SDK boundary had been reduced to a single
//! `prepare_payload` call whose output was immediately stripped of every
//! SDK-inferred option (`reasoning_effort`, `reasoning`, `thinking`,
//! `prompt_cache_options`, `generationConfig.thinkingConfig`) before the
//! user's own reasoning selection was applied, so the vendored SDK added no
//! behaviour over these builders while costing a pinned third-party source
//! tree. Protocol selection stays explicit: a model name never silently
//! chooses another wire protocol.
//!
//! The user's reasoning selection is the ONLY reasoning control that may
//! enter the payload, mapped to each protocol's native field by
//! [`crate::generation_policy::apply_generation_policy`]. `Auto` keeps the
//! historical contract: nothing is sent and every gateway keeps its own
//! default.

use crate::provider::{
    ImageInput, PreparedProviderRequest, ProviderError, ProviderErrorKind, StreamPrompt,
    TranslationInput, TranslationRequest, extra_headers, gemini_stream_endpoint,
    output_token_limit, require_model, validate_image, validate_image_url,
    validate_model_path_segment,
};
use base64::Engine as _;
use popglot_domain::ProviderSettings;
use popglot_domain::ProviderType;
use serde_json::{Value, json};

/// Sampling temperature for the two protocols that accept one. Low enough to
/// keep translations faithful, non-zero so gateways that reject `0` still
/// accept the request. Anthropic Messages and `OpenAI` Responses keep their
/// protocol defaults, as they always have.
const TRANSLATION_TEMPERATURE: f64 = 0.1;

/// An image already validated and encoded for the wire.
#[derive(Debug, Clone, PartialEq, Eq)]
enum Image {
    Base64 { media_type: String, data: String },
    Url(String),
}

impl Image {
    /// The `image_url` / `image_url` value both `OpenAI` protocols accept: a
    /// `data:` URL for local bytes, the remote URL itself otherwise.
    fn openai_url(&self) -> String {
        match self {
            Self::Base64 { media_type, data } => {
                format!("data:{media_type};base64,{data}")
            }
            Self::Url(url) => url.clone(),
        }
    }

    /// The `inline_data` pair Gemini generateContent accepts. Remote images
    /// are rejected before a Gemini body is built, so this is `None` only for
    /// text requests.
    fn inline(&self) -> Option<(&str, &str)> {
        match self {
            Self::Base64 { media_type, data } => Some((media_type, data)),
            Self::Url(_) => None,
        }
    }
}

fn resolve_image(
    input: &TranslationInput,
    kind: ProviderType,
) -> Result<Option<Image>, ProviderError> {
    let TranslationInput::Vision { image } = input else {
        return Ok(None);
    };
    let image = match image {
        ImageInput::Bytes { media_type, data } => {
            validate_image(media_type, data.len())?;
            Image::Base64 {
                media_type: media_type.clone(),
                data: base64::engine::general_purpose::STANDARD.encode(data),
            }
        }
        ImageInput::Url(url) => {
            if kind == ProviderType::GeminiGenerateContent {
                return Err(ProviderError::new(
                    ProviderErrorKind::UnsupportedInput,
                    "此协议需要本地图片。",
                ));
            }
            validate_image_url(url)?;
            Image::Url(url.clone())
        }
    };
    Ok(Some(image))
}

/// Chat Completions body: `system` is the first message, the user turn is a
/// plain string for text and `text` + `image_url` parts for vision.
fn openai_chat_body(
    model: &str,
    stream: bool,
    system: &str,
    image: Option<&Image>,
    text: &str,
    output_limit: u32,
) -> Value {
    let user = match image {
        None => json!(text),
        Some(image) => json!([
            {"type": "text", "text": text},
            {"type": "image_url", "image_url": {"url": image.openai_url()}},
        ]),
    };
    let mut body = json!({
        "model": model,
        "stream": stream,
        "temperature": TRANSLATION_TEMPERATURE,
        "messages": [
            {"role": "system", "content": system},
            {"role": "user", "content": user},
        ],
    });
    body[openai_output_cap_key(model)] = json!(output_limit);
    body
}

/// GPT-5/6 and the o1/o3/o4 series reject `max_tokens`; they take
/// `max_completion_tokens`. The generation policy rebuilds this key from the
/// resolved capability, so the base body only needs to be valid on its own.
fn openai_output_cap_key(model: &str) -> &'static str {
    if ["gpt-5", "gpt-6", "o1", "o3", "o4"]
        .iter()
        .any(|prefix| model.starts_with(prefix))
    {
        "max_completion_tokens"
    } else {
        "max_tokens"
    }
}

/// Responses body: the system prompt is the top-level `instructions` field,
/// `store` is always opted out for privacy, and vision uses `input_text` +
/// `input_image` parts.
fn openai_responses_body(
    model: &str,
    stream: bool,
    system: &str,
    image: Option<&Image>,
    text: &str,
    output_limit: u32,
) -> Value {
    let user = match image {
        None => json!(text),
        Some(image) => json!([
            {"type": "input_text", "text": text},
            {"type": "input_image", "detail": "auto", "image_url": image.openai_url()},
        ]),
    };
    json!({
        "store": false,
        "model": model,
        "stream": stream,
        "instructions": system,
        "input": [{"role": "user", "content": user}],
        "max_output_tokens": output_limit,
    })
}

/// Messages body: the system prompt is the top-level `system` string and the
/// image block leads the user turn, as the API expects media before text.
/// `max_tokens` is mandatory for this protocol.
fn anthropic_body(
    model: &str,
    stream: bool,
    system: &str,
    image: Option<&Image>,
    text: &str,
    output_limit: u32,
) -> Value {
    let image_block = image.map(|image| match image {
        Image::Base64 { media_type, data } => json!({
            "type": "image",
            "source": {"type": "base64", "media_type": media_type, "data": data},
        }),
        Image::Url(url) => json!({
            "type": "image",
            "source": {"type": "url", "url": url},
        }),
    });
    let user = match image_block {
        None => json!(text),
        Some(block) => json!([block, {"type": "text", "text": text}]),
    };
    json!({
        "model": model,
        "stream": stream,
        "system": system,
        "messages": [{"role": "user", "content": user}],
        "max_tokens": output_limit,
    })
}

/// generateContent body: the system prompt is `systemInstruction`, the user
/// turn is a `user` content with `inline_data` before `text`. Non-stream
/// requests ask for JSON output because the structured prompt already
/// demands one JSON object; streams stay plain text for the text-first
/// trailer protocol.
fn gemini_body(
    stream: bool,
    system: &str,
    inline_image: Option<(&str, &str)>,
    text: &str,
    output_limit: u32,
) -> Value {
    let parts = match inline_image {
        None => json!([{"text": text}]),
        Some((media_type, data)) => json!([
            {"inline_data": {"mime_type": media_type, "data": data}},
            {"text": text},
        ]),
    };
    let mut generation_config = json!({
        "temperature": TRANSLATION_TEMPERATURE,
        "maxOutputTokens": output_limit,
    });
    if !stream {
        generation_config["responseMimeType"] = json!("application/json");
    }
    json!({
        "systemInstruction": {"parts": [{"text": system}]},
        "contents": [{"role": "user", "parts": parts}],
        "generationConfig": generation_config,
    })
}

fn apply_model_policy(
    kind: ProviderType,
    settings: &ProviderSettings,
    model: &str,
    vision: bool,
    output_limit: u32,
    body: &mut Value,
) -> Result<(), ProviderError> {
    let mut policy_settings = settings.clone();
    policy_settings.provider_type = kind;
    if vision && settings.vision_model != settings.text_model {
        policy_settings.reasoning_level = popglot_domain::ReasoningLevel::Auto;
    }
    crate::generation_policy::apply_generation_policy(&policy_settings, model, output_limit, body)
}

/// Builds the protocol request body, endpoint and headers without opening a
/// network connection. `prompt` selects the text-first streaming protocol;
/// `None` builds the structured (non-stream) request.
pub(crate) fn prepare(
    kind: ProviderType,
    settings: &ProviderSettings,
    request: &TranslationRequest,
    prompt: Option<&StreamPrompt>,
) -> Result<PreparedProviderRequest, ProviderError> {
    let vision = matches!(request.input, TranslationInput::Vision { .. });
    let model = require_model(
        if vision {
            &settings.vision_model
        } else {
            &settings.text_model
        },
        "模型",
    )?;
    let stream = prompt.is_some();
    let mut endpoint = if vision {
        settings.vision_endpoint.clone()
    } else {
        settings.text_endpoint.clone()
    };
    if kind == ProviderType::GeminiGenerateContent {
        validate_model_path_segment(model)?;
        endpoint = endpoint.replace("{model}", model);
        if stream {
            endpoint = gemini_stream_endpoint(&endpoint)?;
        }
    }
    let system = prompt.map_or_else(
        || request.system_instructions(),
        |p| p.system_instructions.clone(),
    );
    let text = prompt.map_or_else(
        || match &request.input {
            TranslationInput::Text { source } => source.clone(),
            TranslationInput::Vision { .. } => request.vision_prompt(),
        },
        |p| p.user_payload.clone(),
    );
    let image = resolve_image(&request.input, kind)?;
    let output_limit = output_token_limit(request, settings);
    let mut body = match kind {
        ProviderType::OpenAiCompatible => {
            openai_chat_body(model, stream, &system, image.as_ref(), &text, output_limit)
        }
        ProviderType::OpenAiResponses => {
            openai_responses_body(model, stream, &system, image.as_ref(), &text, output_limit)
        }
        ProviderType::AnthropicMessages => {
            anthropic_body(model, stream, &system, image.as_ref(), &text, output_limit)
        }
        ProviderType::GeminiGenerateContent => gemini_body(
            stream,
            &system,
            image.as_ref().and_then(Image::inline),
            &text,
            output_limit,
        ),
    };
    // The user's reasoning selection is the ONLY reasoning control that may
    // enter the payload, mapped to each protocol's native field. `Auto` keeps
    // the historical contract: nothing is sent and every gateway keeps its
    // own default.
    apply_model_policy(kind, settings, model, vision, output_limit, &mut body)?;
    let mut headers = extra_headers(settings);
    if kind == ProviderType::AnthropicMessages {
        headers.push((
            "anthropic-version".to_owned(),
            settings.anthropic_version.clone(),
        ));
    }
    Ok(PreparedProviderRequest {
        provider_type: kind,
        endpoint,
        contains_image: vision,
        extra_headers: headers,
        body,
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    use popglot_domain::LanguagePair;

    const DELIMITER: &str = "PGMETA-native-wire-0123456789";

    fn settings(kind: ProviderType, model: &str) -> ProviderSettings {
        ProviderSettings {
            provider_type: kind,
            text_model: model.to_owned(),
            vision_model: model.to_owned(),
            text_endpoint: if kind == ProviderType::GeminiGenerateContent {
                "/v1beta/models/{model}:generateContent".to_owned()
            } else {
                "/gateway/custom".to_owned()
            },
            vision_endpoint: if kind == ProviderType::GeminiGenerateContent {
                "/v1beta/models/{model}:generateContent".to_owned()
            } else {
                "/gateway/custom".to_owned()
            },
            ..ProviderSettings::default()
        }
    }

    fn text_request() -> TranslationRequest {
        TranslationRequest::text(
            "hello \"world\"\n<script>",
            LanguagePair::new("en", "zh-CN"),
        )
    }

    fn bytes_request() -> TranslationRequest {
        TranslationRequest::vision(
            ImageInput::Bytes {
                media_type: "image/png".to_owned(),
                data: vec![1, 2, 3, 4],
            },
            LanguagePair::new("auto", "zh-CN"),
        )
    }

    fn url_request() -> TranslationRequest {
        TranslationRequest::vision(
            ImageInput::Url("https://example.com/a.png".to_owned()),
            LanguagePair::new("auto", "zh-CN"),
        )
    }

    fn stream_prompt(request: &TranslationRequest) -> StreamPrompt {
        crate::provider::StreamPromptBuilder::new(request, DELIMITER)
            .build()
            .expect("valid stream prompt")
    }

    /// The exact body each protocol must put on the wire for a non-stream
    /// text request with an unknown gateway model and `Auto` reasoning.
    #[test]
    fn native_text_bodies_match_the_reviewed_wire_contract() {
        let request = text_request();
        let system = request.system_instructions();
        let cases = [
            (
                ProviderType::OpenAiCompatible,
                json!({
                    "model": "custom-model",
                    "stream": false,
                    "temperature": 0.1,
                    "messages": [
                        {"role": "system", "content": system},
                        {"role": "user", "content": "hello \"world\"\n<script>"},
                    ],
                    "max_tokens": 4_096,
                }),
            ),
            (
                ProviderType::OpenAiResponses,
                json!({
                    "store": false,
                    "model": "custom-model",
                    "stream": false,
                    "instructions": system,
                    "input": [{"role": "user", "content": "hello \"world\"\n<script>"}],
                    "max_output_tokens": 4_096,
                }),
            ),
            (
                ProviderType::AnthropicMessages,
                json!({
                    "model": "custom-model",
                    "stream": false,
                    "system": system,
                    "messages": [{"role": "user", "content": "hello \"world\"\n<script>"}],
                    "max_tokens": 4_096,
                }),
            ),
            (
                ProviderType::GeminiGenerateContent,
                json!({
                    "systemInstruction": {"parts": [{"text": system}]},
                    "contents": [{"role": "user", "parts": [{"text": "hello \"world\"\n<script>"}]}],
                    "generationConfig": {
                        "temperature": 0.1,
                        "maxOutputTokens": 4_096,
                        "responseMimeType": "application/json",
                    },
                }),
            ),
        ];
        for (kind, expected) in cases {
            let prepared =
                prepare(kind, &settings(kind, "custom-model"), &request, None).expect("prepare");
            assert_eq!(prepared.body, expected, "{kind:?}");
            assert!(!prepared.contains_image);
            let expected_endpoint = if kind == ProviderType::GeminiGenerateContent {
                "/v1beta/models/custom-model:generateContent"
            } else {
                "/gateway/custom"
            };
            assert_eq!(prepared.endpoint, expected_endpoint, "{kind:?}");
        }
    }

    /// The exact body each protocol must put on the wire for a text-first
    /// stream request: the system prompt and the JSON user payload come from
    /// the versioned stream prompt, never from the raw source.
    #[test]
    fn native_stream_bodies_carry_the_text_first_prompt() {
        let request = text_request();
        let prompt = stream_prompt(&request);
        let cases = [
            (
                ProviderType::OpenAiCompatible,
                "/gateway/custom",
                json!({
                    "model": "custom-model",
                    "stream": true,
                    "temperature": 0.1,
                    "messages": [
                        {"role": "system", "content": prompt.system_instructions},
                        {"role": "user", "content": prompt.user_payload},
                    ],
                    "max_tokens": 4_096,
                }),
            ),
            (
                ProviderType::OpenAiResponses,
                "/gateway/custom",
                json!({
                    "store": false,
                    "model": "custom-model",
                    "stream": true,
                    "instructions": prompt.system_instructions,
                    "input": [{"role": "user", "content": prompt.user_payload}],
                    "max_output_tokens": 4_096,
                }),
            ),
            (
                ProviderType::AnthropicMessages,
                "/gateway/custom",
                json!({
                    "model": "custom-model",
                    "stream": true,
                    "system": prompt.system_instructions,
                    "messages": [{"role": "user", "content": prompt.user_payload}],
                    "max_tokens": 4_096,
                }),
            ),
            (
                ProviderType::GeminiGenerateContent,
                "/v1beta/models/custom-model:streamGenerateContent?alt=sse",
                json!({
                    "systemInstruction": {"parts": [{"text": prompt.system_instructions}]},
                    "contents": [{"role": "user", "parts": [{"text": prompt.user_payload}]}],
                    "generationConfig": {"temperature": 0.1, "maxOutputTokens": 4_096},
                }),
            ),
        ];
        for (kind, endpoint, expected) in cases {
            let prepared = prepare(
                kind,
                &settings(kind, "custom-model"),
                &request,
                Some(&prompt),
            )
            .expect("prepare");
            assert_eq!(prepared.body, expected, "{kind:?}");
            assert_eq!(prepared.endpoint, endpoint, "{kind:?}");
        }
    }

    /// Local image bytes reach every protocol in its native multi-part shape,
    /// with the image before the text on Anthropic and Gemini and after it
    /// on both `OpenAI` protocols, exactly as before the SDK was removed.
    #[test]
    fn native_vision_bodies_use_each_protocols_image_part() {
        let request = bytes_request();
        let system = request.system_instructions();
        let vision_prompt = request.vision_prompt();
        let cases = [
            (
                ProviderType::OpenAiCompatible,
                json!({
                    "model": "custom-model",
                    "stream": false,
                    "temperature": 0.1,
                    "messages": [
                        {"role": "system", "content": system},
                        {"role": "user", "content": [
                            {"type": "text", "text": vision_prompt},
                            {"type": "image_url", "image_url": {"url": "data:image/png;base64,AQIDBA=="}},
                        ]},
                    ],
                    "max_tokens": 8_192,
                }),
            ),
            (
                ProviderType::OpenAiResponses,
                json!({
                    "store": false,
                    "model": "custom-model",
                    "stream": false,
                    "instructions": system,
                    "input": [{"role": "user", "content": [
                        {"type": "input_text", "text": vision_prompt},
                        {"type": "input_image", "detail": "auto", "image_url": "data:image/png;base64,AQIDBA=="},
                    ]}],
                    "max_output_tokens": 8_192,
                }),
            ),
            (
                ProviderType::AnthropicMessages,
                json!({
                    "model": "custom-model",
                    "stream": false,
                    "system": system,
                    "messages": [{"role": "user", "content": [
                        {"type": "image", "source": {"type": "base64", "media_type": "image/png", "data": "AQIDBA=="}},
                        {"type": "text", "text": vision_prompt},
                    ]}],
                    "max_tokens": 8_192,
                }),
            ),
            (
                ProviderType::GeminiGenerateContent,
                json!({
                    "systemInstruction": {"parts": [{"text": system}]},
                    "contents": [{"role": "user", "parts": [
                        {"inline_data": {"mime_type": "image/png", "data": "AQIDBA=="}},
                        {"text": vision_prompt},
                    ]}],
                    "generationConfig": {
                        "temperature": 0.1,
                        "maxOutputTokens": 8_192,
                        "responseMimeType": "application/json",
                    },
                }),
            ),
        ];
        for (kind, expected) in cases {
            let prepared =
                prepare(kind, &settings(kind, "custom-model"), &request, None).expect("prepare");
            assert_eq!(prepared.body, expected, "{kind:?}");
            assert!(prepared.contains_image, "{kind:?}");
            if kind == ProviderType::AnthropicMessages {
                assert_eq!(
                    prepared.extra_headers,
                    vec![("anthropic-version".to_owned(), "2023-06-01".to_owned())]
                );
            } else {
                assert!(prepared.extra_headers.is_empty(), "{kind:?}");
            }
        }
    }

    /// Remote images are forwarded by URL on the protocols that accept one
    /// and refused up front on Gemini, which only takes inline bytes.
    #[test]
    fn remote_images_use_native_url_sources_where_allowed() {
        let request = url_request();
        let vision_prompt = request.vision_prompt();
        let chat = prepare(
            ProviderType::OpenAiCompatible,
            &settings(ProviderType::OpenAiCompatible, "m"),
            &request,
            None,
        )
        .expect("chat url image");
        assert_eq!(
            chat.body["messages"][1]["content"][1],
            json!({"type": "image_url", "image_url": {"url": "https://example.com/a.png"}})
        );
        assert_eq!(
            chat.body["messages"][1]["content"][0]["text"],
            vision_prompt
        );

        let responses = prepare(
            ProviderType::OpenAiResponses,
            &settings(ProviderType::OpenAiResponses, "m"),
            &request,
            None,
        )
        .expect("responses url image");
        assert_eq!(
            responses.body["input"][0]["content"][1],
            json!({"type": "input_image", "detail": "auto", "image_url": "https://example.com/a.png"})
        );

        let anthropic = prepare(
            ProviderType::AnthropicMessages,
            &settings(ProviderType::AnthropicMessages, "m"),
            &request,
            None,
        )
        .expect("anthropic url image");
        assert_eq!(
            anthropic.body["messages"][0]["content"][0],
            json!({"type": "image", "source": {"type": "url", "url": "https://example.com/a.png"}})
        );

        let gemini = prepare(
            ProviderType::GeminiGenerateContent,
            &settings(ProviderType::GeminiGenerateContent, "m"),
            &request,
            None,
        )
        .expect_err("gemini refuses remote images");
        assert_eq!(gemini.kind, ProviderErrorKind::UnsupportedInput);
        assert_eq!(gemini.message, "此协议需要本地图片。");
    }

    /// Every protocol body is distinguishable by its native envelope and
    /// never carries another protocol's fields.
    #[test]
    fn every_product_protocol_builds_its_native_wire_shape() {
        let request = text_request();
        for (kind, required, foreign) in [
            (
                ProviderType::OpenAiCompatible,
                "messages",
                ["input", "system", "systemInstruction"],
            ),
            (
                ProviderType::OpenAiResponses,
                "input",
                ["messages", "system", "systemInstruction"],
            ),
            (
                ProviderType::AnthropicMessages,
                "system",
                ["input", "instructions", "systemInstruction"],
            ),
            (
                ProviderType::GeminiGenerateContent,
                "systemInstruction",
                ["messages", "input", "instructions"],
            ),
        ] {
            for prompt in [None, Some(stream_prompt(&request))] {
                let prepared = prepare(
                    kind,
                    &settings(kind, "custom-model"),
                    &request,
                    prompt.as_ref(),
                )
                .expect("prepare");
                assert!(
                    prepared.body.get(required).is_some(),
                    "{kind:?} lacks {required}"
                );
                assert_eq!(prepared.provider_type, kind);
                for key in foreign {
                    assert!(prepared.body.get(key).is_none(), "{kind:?} leaks {key}");
                }
            }
        }
    }

    #[test]
    fn gemini_non_stream_requests_json_but_streams_stay_text_first() {
        let request = text_request();
        let config = settings(ProviderType::GeminiGenerateContent, "gemini-2.5-flash");
        let non_stream = prepare(ProviderType::GeminiGenerateContent, &config, &request, None)
            .expect("non-stream");
        assert_eq!(
            non_stream.body["generationConfig"]["responseMimeType"],
            "application/json"
        );
        let stream = prepare(
            ProviderType::GeminiGenerateContent,
            &config,
            &request,
            Some(&stream_prompt(&request)),
        )
        .expect("stream");
        assert!(
            non_stream.body.get("stream").is_none(),
            "Gemini has no stream flag"
        );
        assert!(
            stream.body["generationConfig"]
                .get("responseMimeType")
                .is_none()
        );
    }

    #[test]
    fn openai_output_cap_key_follows_the_reasoning_model_families() {
        for (model, key) in [
            ("custom-model", "max_tokens"),
            ("gpt-4.1", "max_tokens"),
            ("gpt-5.6-high", "max_completion_tokens"),
            ("gpt-6-astra", "max_completion_tokens"),
            ("o3-mini", "max_completion_tokens"),
        ] {
            assert_eq!(openai_output_cap_key(model), key, "{model}");
        }
        let body = openai_chat_body("o1-preview", false, "s", None, "t", 7);
        assert_eq!(body["max_completion_tokens"], 7);
        assert!(body.get("max_tokens").is_none());
    }

    #[test]
    fn invalid_images_are_rejected_before_any_body_is_built() {
        let config = settings(ProviderType::OpenAiCompatible, "custom-model");
        let cases = [
            (
                ImageInput::Bytes {
                    media_type: "image/gif".to_owned(),
                    data: vec![1],
                },
                ProviderErrorKind::UnsupportedInput,
            ),
            (
                ImageInput::Bytes {
                    media_type: "image/png".to_owned(),
                    data: Vec::new(),
                },
                ProviderErrorKind::RequestTooLarge,
            ),
            (
                ImageInput::Url("http://example.com/a.png".to_owned()),
                ProviderErrorKind::UnsupportedInput,
            ),
            (
                ImageInput::Url("not a url".to_owned()),
                ProviderErrorKind::UnsupportedInput,
            ),
        ];
        for (image, kind) in cases {
            let request = TranslationRequest::vision(image, LanguagePair::new("auto", "zh-CN"));
            let error = prepare(ProviderType::OpenAiCompatible, &config, &request, None)
                .expect_err("invalid image must be refused");
            assert_eq!(error.kind, kind, "{}", error.message);
        }
    }

    #[test]
    fn production_requests_preserve_gateway_ids_without_unconfigured_sdk_options() {
        for kind in [
            ProviderType::OpenAiCompatible,
            ProviderType::OpenAiResponses,
            ProviderType::AnthropicMessages,
            ProviderType::GeminiGenerateContent,
        ] {
            let native_models: &[&str] = match kind {
                ProviderType::OpenAiCompatible | ProviderType::OpenAiResponses => {
                    &["gpt-5.6-high", "gpt-6-astra", "vendor::gpt-6-astra-zero"]
                }
                ProviderType::AnthropicMessages => {
                    &["claude-sonnet-5", "claude-haiku-5", "claude-opus-4-8-zero"]
                }
                ProviderType::GeminiGenerateContent => &["gemini-3-pro-zero", "gemini-4-argon"],
            };
            for model in ["custom-model-high", "vendor::custom-model-low"]
                .into_iter()
                .chain(native_models.iter().copied())
            {
                let config = settings(kind, model);
                let request =
                    TranslationRequest::text("  code_name\n", LanguagePair::new("en", "zh-CN"));
                let prompt = crate::provider::StreamPromptBuilder::new(
                    &request,
                    "sdk-test-delimiter-20260926",
                )
                .build()
                .unwrap();
                for stream in [None, Some(&prompt)] {
                    let prepared = crate::provider::provider_for(kind);
                    let prepared = if let Some(prompt) = stream {
                        prepared.prepare_stream(&config, &request, prompt)
                    } else {
                        prepared.prepare(&config, &request)
                    };
                    if kind == ProviderType::GeminiGenerateContent && model.contains(':') {
                        assert_eq!(prepared.unwrap_err().kind, ProviderErrorKind::Configuration);
                        continue;
                    }
                    let prepared = prepared.unwrap();
                    assert!(prepared.body.get("reasoning").is_none());
                    assert!(prepared.body.get("reasoning_effort").is_none());
                    assert!(prepared.body.get("thinking").is_none());
                    assert!(prepared.body.get("prompt_cache_options").is_none());
                    assert!(prepared.body["output_config"].get("effort").is_none());
                    assert!(
                        prepared.body["generationConfig"]
                            .get("thinkingConfig")
                            .is_none()
                    );
                    if kind == ProviderType::GeminiGenerateContent {
                        assert!(prepared.endpoint.contains(model));
                    } else {
                        assert_eq!(prepared.body["model"], model);
                        assert_eq!(prepared.endpoint, "/gateway/custom");
                    }
                    if kind == ProviderType::OpenAiResponses {
                        assert_eq!(prepared.body["store"], false);
                    }
                }
            }
        }
    }

    #[test]
    fn configured_thinking_uses_capability_policy_without_raising_output_cap() {
        let config = ProviderSettings {
            provider_type: ProviderType::GeminiGenerateContent,
            text_model: "gemini-3-flash".to_owned(),
            text_endpoint: "/v1beta/models/{model}:generateContent".to_owned(),
            vision_endpoint: "/v1beta/models/{model}:generateContent".to_owned(),
            reasoning_level: popglot_domain::ReasoningLevel::High,
            output_tokens: 4096,
            ..ProviderSettings::default()
        };
        let request = text_request();
        let prepared = prepare(config.provider_type, &config, &request, None).unwrap();
        assert_eq!(prepared.body["generationConfig"]["maxOutputTokens"], 4096);
        assert_eq!(
            prepared.body["generationConfig"]["thinkingConfig"]["thinkingLevel"],
            "high"
        );
    }

    #[test]
    fn explicit_output_ceiling_sizes_every_protocol_request() {
        let request = text_request();
        let base = ProviderSettings {
            output_tokens: 12_000,
            text_model: "custom-model".to_owned(),
            vision_model: "custom-model".to_owned(),
            ..ProviderSettings::default()
        };
        for (kind, pointer) in [
            (ProviderType::OpenAiCompatible, "/max_tokens"),
            (ProviderType::OpenAiResponses, "/max_output_tokens"),
            (ProviderType::AnthropicMessages, "/max_tokens"),
            (
                ProviderType::GeminiGenerateContent,
                "/generationConfig/maxOutputTokens",
            ),
        ] {
            let mut tuned = base.clone();
            tuned.provider_type = kind;
            tuned.text_endpoint = if kind == ProviderType::GeminiGenerateContent {
                "/v1beta/models/{model}:generateContent".to_owned()
            } else {
                "/custom".to_owned()
            };
            tuned.vision_endpoint = tuned.text_endpoint.clone();
            let prepared = crate::provider::provider_for(kind)
                .prepare(&tuned, &request)
                .unwrap();
            assert_eq!(
                prepared.body.pointer(pointer).and_then(Value::as_u64),
                Some(12_000),
                "{kind:?}"
            );
        }
    }

    #[test]
    fn output_budget_uses_each_protocols_native_wire_field() {
        let request = TranslationRequest::text("x".repeat(800), LanguagePair::new("en", "zh-CN"));
        assert_eq!(
            output_token_limit(&request, &ProviderSettings::default()),
            4_448
        );

        for (kind, model, pointer, expected) in [
            (
                ProviderType::OpenAiCompatible,
                "custom-model",
                "/max_tokens",
                4_448_u64,
            ),
            (
                ProviderType::OpenAiCompatible,
                "gpt-5.6-high",
                "/max_completion_tokens",
                8_544_u64,
            ),
            (
                ProviderType::OpenAiCompatible,
                "gpt-6-astra",
                "/max_completion_tokens",
                8_544_u64,
            ),
            (
                ProviderType::OpenAiResponses,
                "gpt-6-astra",
                "/max_output_tokens",
                8_544_u64,
            ),
            (
                ProviderType::AnthropicMessages,
                "claude-opus-4-8",
                "/max_tokens",
                8_544_u64,
            ),
            (
                ProviderType::GeminiGenerateContent,
                "gemini-3-pro-zero",
                "/generationConfig/maxOutputTokens",
                8_544_u64,
            ),
        ] {
            let config = settings(kind, model);
            let prepared = crate::provider::provider_for(kind)
                .prepare(&config, &request)
                .unwrap();
            assert_eq!(
                prepared.body.pointer(pointer).and_then(Value::as_u64),
                Some(expected)
            );
            if pointer == "/max_completion_tokens" {
                assert!(prepared.body.get("max_tokens").is_none());
            }
        }
    }

    #[test]
    fn summaries_size_short_outputs_without_reducing_long_summary_ceiling() {
        for (source, expected) in [("short".to_owned(), 2_048), ("x".repeat(2_000), 4_096)] {
            let request = TranslationRequest::text(source, LanguagePair::new("en", "zh-CN"))
                .with_task(crate::provider::TextTask::Summarize)
                .with_explanation(false);
            assert_eq!(
                output_token_limit(&request, &ProviderSettings::default()),
                expected
            );
            for (kind, pointer) in [
                (ProviderType::OpenAiCompatible, "/max_tokens"),
                (ProviderType::OpenAiResponses, "/max_output_tokens"),
                (ProviderType::AnthropicMessages, "/max_tokens"),
                (
                    ProviderType::GeminiGenerateContent,
                    "/generationConfig/maxOutputTokens",
                ),
            ] {
                let config = settings(kind, "opaque-gateway-model");
                let prepared = crate::provider::provider_for(kind)
                    .prepare(&config, &request)
                    .expect("prepare");
                assert_eq!(
                    prepared.body.pointer(pointer).and_then(Value::as_u64),
                    Some(u64::from(expected))
                );
            }
        }
    }

    #[test]
    fn text_and_vision_requests_use_their_own_model_and_endpoint() {
        let config = ProviderSettings {
            provider_type: ProviderType::OpenAiCompatible,
            text_model: "text-model".to_owned(),
            vision_model: "vision-model".to_owned(),
            text_endpoint: "/text-route".to_owned(),
            vision_endpoint: "/vision-route".to_owned(),
            ..ProviderSettings::default()
        };
        let text_request = TranslationRequest::text("hello", LanguagePair::new("en", "zh-CN"));
        let vision_request = TranslationRequest::vision(
            ImageInput::Bytes {
                media_type: "image/png".to_owned(),
                data: vec![1, 2, 3],
            },
            LanguagePair::new("auto", "zh-CN"),
        );

        let text = prepare(ProviderType::OpenAiCompatible, &config, &text_request, None).unwrap();
        let vision = prepare(
            ProviderType::OpenAiCompatible,
            &config,
            &vision_request,
            None,
        )
        .unwrap();
        assert_eq!(text.body["model"], "text-model");
        assert_eq!(text.endpoint, "/text-route");
        assert!(!text.contains_image);
        assert_eq!(vision.body["model"], "vision-model");
        assert_eq!(vision.endpoint, "/vision-route");
        assert!(vision.contains_image);
    }

    #[test]
    fn maximum_image_still_fits_the_request_body_budget() {
        for kind in [
            ProviderType::OpenAiCompatible,
            ProviderType::OpenAiResponses,
            ProviderType::AnthropicMessages,
            ProviderType::GeminiGenerateContent,
        ] {
            let config = settings(kind, "vision-model");
            let request = TranslationRequest::vision(
                ImageInput::Bytes {
                    media_type: "image/png".to_owned(),
                    data: vec![0; crate::provider::MAX_IMAGE_BYTES],
                },
                LanguagePair::new("auto", "zh-CN"),
            );
            let prepared = prepare(kind, &config, &request, None).unwrap();
            let serialized = serde_json::to_vec(&prepared.body).unwrap();
            assert!(
                serialized.len() <= crate::provider::MAX_REQUEST_BYTES,
                "{kind:?} encoded {} bytes for the maximum image",
                serialized.len()
            );
        }
    }
}
