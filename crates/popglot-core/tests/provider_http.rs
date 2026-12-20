use popglot_core::provider::{
    ImageInput, ProviderClient, ProviderErrorKind, TranslationRequest, TransportLimits,
    provider_for,
};
use popglot_domain::{LanguagePair, ProviderSettings, ProviderType, ReasoningLevel};
use serde_json::Value;
use std::io::{Read, Write};
use std::net::{TcpListener, TcpStream};
use std::sync::{Arc, Mutex};
use std::thread::{self, JoinHandle};
use std::time::{Duration, Instant};
use tokio_util::sync::CancellationToken;

const STRUCTURED_RESULT: &str = r#"{\"translated_text\":\"连接测试\",\"transcription\":\"\",\"explanation\":\"ok\",\"protected_terms\":[],\"warnings\":[]}"#;

#[derive(Clone)]
struct MockResponse {
    status: u16,
    body: String,
    delay: Duration,
}

impl MockResponse {
    fn ok(body: impl Into<String>) -> Self {
        Self {
            status: 200,
            body: body.into(),
            delay: Duration::ZERO,
        }
    }
}

struct MockServer {
    base_url: String,
    requests: Arc<Mutex<Vec<String>>>,
    worker: Option<JoinHandle<()>>,
}

impl MockServer {
    fn start(responses: Vec<MockResponse>) -> Self {
        let listener = TcpListener::bind("127.0.0.1:0").expect("bind local mock server");
        let base_url = format!("http://{}", listener.local_addr().expect("mock address"));
        let requests = Arc::new(Mutex::new(Vec::new()));
        let captured = Arc::clone(&requests);
        let worker = thread::spawn(move || {
            for response in responses {
                let Ok((mut stream, _)) = listener.accept() else {
                    break;
                };
                let request = read_request(&mut stream);
                captured.lock().expect("capture request").push(request);
                if !response.delay.is_zero() {
                    thread::sleep(response.delay);
                }
                let reason = if response.status == 200 {
                    "OK"
                } else {
                    "Error"
                };
                let reply = format!(
                    "HTTP/1.1 {} {}\r\nContent-Type: application/json\r\nContent-Length: {}\r\nConnection: close\r\n\r\n{}",
                    response.status,
                    reason,
                    response.body.len(),
                    response.body
                );
                let _ = stream.write_all(reply.as_bytes());
                let _ = stream.flush();
            }
        });
        Self {
            base_url,
            requests,
            worker: Some(worker),
        }
    }

    fn requests(&self) -> Vec<String> {
        self.requests.lock().expect("read requests").clone()
    }
}

impl Drop for MockServer {
    fn drop(&mut self) {
        if let Some(worker) = self.worker.take() {
            let _ = TcpStream::connect(self.base_url.trim_start_matches("http://"));
            let _ = worker.join();
        }
    }
}

fn read_request(stream: &mut TcpStream) -> String {
    stream
        .set_read_timeout(Some(Duration::from_secs(2)))
        .expect("set mock read timeout");
    let mut request = Vec::new();
    let mut buffer = [0_u8; 4096];
    let mut content_length = None;
    loop {
        let count = stream.read(&mut buffer).unwrap_or(0);
        if count == 0 {
            break;
        }
        request.extend_from_slice(&buffer[..count]);
        if let Some(header_end) = find_header_end(&request) {
            content_length.get_or_insert_with(|| parse_content_length(&request[..header_end]));
            if request.len() >= header_end + 4 + content_length.unwrap_or_default() {
                break;
            }
        }
    }
    String::from_utf8(request).unwrap_or_default()
}

fn find_header_end(bytes: &[u8]) -> Option<usize> {
    bytes.windows(4).position(|window| window == b"\r\n\r\n")
}

fn parse_content_length(headers: &[u8]) -> usize {
    String::from_utf8_lossy(headers)
        .lines()
        .find_map(|line| {
            let (name, value) = line.split_once(':')?;
            name.eq_ignore_ascii_case("content-length")
                .then(|| value.trim().parse().ok())
                .flatten()
        })
        .unwrap_or_default()
}

fn settings(provider_type: ProviderType, server: &MockServer) -> ProviderSettings {
    let endpoint = provider_type.default_endpoint().to_owned();
    ProviderSettings {
        provider_type,
        api_base_url: server.base_url.clone(),
        text_endpoint: endpoint.clone(),
        vision_endpoint: endpoint,
        text_model: "test-text-model".to_owned(),
        vision_model: "test-vision-model".to_owned(),
        supports_text: true,
        supports_vision: true,
        network_enabled: true,
        safe_dev_mode: false,
        ..ProviderSettings::default()
    }
}

fn client() -> ProviderClient {
    ProviderClient::new(TransportLimits {
        connect_timeout: Duration::from_secs(1),
        total_timeout: Duration::from_secs(2),
        stream_idle_timeout: Duration::from_secs(2),
        stream_total_timeout: Duration::from_secs(5),
        max_response_bytes: 64 * 1024,
        max_retries: 0,
        retry_delay: Duration::from_millis(1),
        accept_invalid_certs: false,
    })
    .expect("create provider client")
}

fn chat_response() -> String {
    format!(r#"{{"choices":[{{"message":{{"content":"{STRUCTURED_RESULT}"}}}}]}}"#)
}

fn anthropic_response() -> String {
    format!(r#"{{"content":[{{"type":"text","text":"{STRUCTURED_RESULT}"}}]}}"#)
}

fn responses_api_response() -> String {
    format!(r#"{{"output_text":"{STRUCTURED_RESULT}"}}"#)
}

fn gemini_response() -> String {
    format!(r#"{{"candidates":[{{"content":{{"parts":[{{"text":"{STRUCTURED_RESULT}"}}]}}}}]}}"#)
}

#[tokio::test]
async fn openai_chat_sends_bearer_auth_and_image_url_content() {
    let server = MockServer::start(vec![MockResponse::ok(chat_response())]);
    let config = settings(ProviderType::OpenAiCompatible, &server);
    let response = client()
        .execute(
            provider_for(config.provider_type).as_ref(),
            &config,
            "local-test-key",
            "chat-mock",
            &TranslationRequest::vision(
                ImageInput::Bytes {
                    media_type: "image/png".to_owned(),
                    data: vec![1, 2, 3],
                },
                LanguagePair::new("auto", "zh-CN"),
            ),
            &CancellationToken::new(),
        )
        .await
        .expect("chat mock response");

    assert_eq!(response.result.translated_text, "连接测试");
    let request = server.requests().join("\n");
    assert!(
        request
            .to_ascii_lowercase()
            .contains("authorization: bearer local-test-key")
    );
    let body: Value = serde_json::from_str(request.split("\r\n\r\n").nth(1).expect("request body"))
        .expect("chat JSON body");
    assert_eq!(body["model"], "test-vision-model");
    assert_eq!(body["messages"][1]["content"][1]["type"], "image_url");
    assert!(
        body["messages"][1]["content"][1]["image_url"]["url"]
            .as_str()
            .expect("data URL")
            .starts_with("data:image/png;base64,")
    );
}

#[tokio::test]
async fn openai_responses_sends_bearer_auth_and_input_image_content() {
    let server = MockServer::start(vec![MockResponse::ok(responses_api_response())]);
    let config = settings(ProviderType::OpenAiResponses, &server);
    client()
        .execute(
            provider_for(config.provider_type).as_ref(),
            &config,
            "responses-local-key",
            "responses-mock",
            &TranslationRequest::vision(
                ImageInput::Url("https://example.invalid/image.png".to_owned()),
                LanguagePair::new("auto", "zh-CN"),
            ),
            &CancellationToken::new(),
        )
        .await
        .expect("Responses mock response");

    let request = server.requests().join("\n");
    assert!(
        request
            .to_ascii_lowercase()
            .contains("authorization: bearer responses-local-key")
    );
    let body: Value = serde_json::from_str(request.split("\r\n\r\n").nth(1).expect("request body"))
        .expect("Responses JSON body");
    assert_eq!(body["input"][0]["content"][1]["type"], "input_image");
    assert_eq!(
        body["input"][0]["content"][1]["image_url"],
        "https://example.invalid/image.png"
    );
    assert_eq!(body["store"], false);
}

#[tokio::test]
async fn anthropic_sends_native_auth_version_and_image_source() {
    let server = MockServer::start(vec![MockResponse::ok(anthropic_response())]);
    let config = settings(ProviderType::AnthropicMessages, &server);
    client()
        .execute(
            provider_for(config.provider_type).as_ref(),
            &config,
            "anthropic-local-key",
            "anthropic-mock",
            &TranslationRequest::vision(
                ImageInput::Bytes {
                    media_type: "image/jpeg".to_owned(),
                    data: vec![1, 2, 3],
                },
                LanguagePair::new("auto", "zh-CN"),
            ),
            &CancellationToken::new(),
        )
        .await
        .expect("Anthropic mock response");

    let request = server.requests().join("\n");
    let lowercase = request.to_ascii_lowercase();
    assert!(lowercase.contains("x-api-key: anthropic-local-key"));
    assert!(lowercase.contains("anthropic-version: 2023-06-01"));
    let body: Value = serde_json::from_str(request.split("\r\n\r\n").nth(1).expect("request body"))
        .expect("Anthropic JSON body");
    assert_eq!(body["messages"][0]["content"][0]["type"], "image");
    assert_eq!(
        body["messages"][0]["content"][0]["source"]["type"],
        "base64"
    );
}

#[tokio::test]
async fn gemini_sends_native_key_and_inline_data() {
    let server = MockServer::start(vec![MockResponse::ok(gemini_response())]);
    let config = settings(ProviderType::GeminiGenerateContent, &server);
    client()
        .execute(
            provider_for(config.provider_type).as_ref(),
            &config,
            "gemini-local-key",
            "gemini-mock",
            &TranslationRequest::vision(
                ImageInput::Bytes {
                    media_type: "image/webp".to_owned(),
                    data: vec![1, 2, 3],
                },
                LanguagePair::new("auto", "zh-CN"),
            ),
            &CancellationToken::new(),
        )
        .await
        .expect("Gemini mock response");

    let request = server.requests().join("\n");
    assert!(
        request
            .to_ascii_lowercase()
            .contains("x-goog-api-key: gemini-local-key")
    );
    assert!(request.starts_with("POST /v1beta/models/test-vision-model:generateContent"));
    let body: Value = serde_json::from_str(request.split("\r\n\r\n").nth(1).expect("request body"))
        .expect("Gemini JSON body");
    let inline = &body["contents"][0]["parts"][0]["inline_data"];
    assert_eq!(inline["mime_type"], "image/webp");
    assert_eq!(inline["data"], "AQID");
}

#[tokio::test]
async fn gemini_gateway_base_with_v1beta_does_not_duplicate_version_path() {
    let server = MockServer::start(vec![MockResponse::ok(gemini_response())]);
    let mut config = settings(ProviderType::GeminiGenerateContent, &server);
    config.api_base_url = format!("{}/v1beta", server.base_url);
    config.text_model = "gemini-3.7-flash-high".to_owned();

    client()
        .execute(
            provider_for(config.provider_type).as_ref(),
            &config,
            "gemini-local-key",
            "gemini-version-prefix-mock",
            &TranslationRequest::text("test", LanguagePair::new("en", "zh-CN")),
            &CancellationToken::new(),
        )
        .await
        .expect("Gemini gateway response");

    let request = server.requests().join("\n");
    assert!(request.starts_with("POST /v1beta/models/gemini-3.7-flash-high:generateContent"));
    assert!(!request.contains("/v1beta/v1beta/"));
    let body: Value = serde_json::from_str(request.split("\r\n\r\n").nth(1).expect("request body"))
        .expect("Gemini JSON body");
    assert!(body["generationConfig"].get("thinkingConfig").is_none());
}

#[tokio::test]
async fn transient_server_error_retries_once_then_succeeds() {
    let server = MockServer::start(vec![
        MockResponse {
            status: 503,
            body: r#"{"error":{"message":"temporary"}}"#.to_owned(),
            delay: Duration::ZERO,
        },
        MockResponse::ok(chat_response()),
    ]);
    let config = settings(ProviderType::OpenAiCompatible, &server);
    let retrying_client = ProviderClient::new(TransportLimits {
        max_retries: 1,
        retry_delay: Duration::from_millis(1),
        ..TransportLimits::default()
    })
    .expect("create retry client");
    let response = retrying_client
        .execute(
            provider_for(config.provider_type).as_ref(),
            &config,
            "local-test-key",
            "retry-mock",
            &TranslationRequest::text("test", LanguagePair::new("auto", "zh-CN")),
            &CancellationToken::new(),
        )
        .await
        .expect("retry succeeds");

    assert_eq!(response.diagnostics.attempts, 2);
    assert_eq!(server.requests().len(), 2);
}

#[tokio::test]
async fn authentication_error_is_classified_without_retry() {
    let server = MockServer::start(vec![MockResponse {
        status: 401,
        body: r#"{"error":{"message":"bad key"}}"#.to_owned(),
        delay: Duration::ZERO,
    }]);
    let config = settings(ProviderType::OpenAiCompatible, &server);
    let error = client()
        .execute(
            provider_for(config.provider_type).as_ref(),
            &config,
            "local-test-key",
            "auth-mock",
            &TranslationRequest::text("test", LanguagePair::new("auto", "zh-CN")),
            &CancellationToken::new(),
        )
        .await
        .expect_err("401 must fail");

    assert_eq!(error.kind, ProviderErrorKind::Authentication);
    assert!(!error.retryable);
    assert_eq!(server.requests().len(), 1);
}

#[tokio::test]
async fn oversized_response_is_rejected_without_unbounded_buffering() {
    let server = MockServer::start(vec![MockResponse::ok("x".repeat(256))]);
    let config = settings(ProviderType::OpenAiCompatible, &server);
    let bounded_client = ProviderClient::new(TransportLimits {
        max_response_bytes: 32,
        max_retries: 0,
        ..TransportLimits::default()
    })
    .expect("create bounded client");
    let error = bounded_client
        .execute(
            provider_for(config.provider_type).as_ref(),
            &config,
            "local-test-key",
            "oversized-mock",
            &TranslationRequest::text("test", LanguagePair::new("auto", "zh-CN")),
            &CancellationToken::new(),
        )
        .await
        .expect_err("oversized response must fail");

    assert_eq!(error.kind, ProviderErrorKind::InvalidResponse);
}

#[tokio::test]
async fn total_timeout_and_cancellation_are_distinct() {
    let timeout_server = MockServer::start(vec![MockResponse {
        status: 200,
        body: chat_response(),
        delay: Duration::from_millis(120),
    }]);
    let timeout_config = settings(ProviderType::OpenAiCompatible, &timeout_server);
    let timeout_client = ProviderClient::new(TransportLimits {
        total_timeout: Duration::from_millis(25),
        max_retries: 0,
        ..TransportLimits::default()
    })
    .expect("create timeout client");
    let timeout_error = timeout_client
        .execute(
            provider_for(timeout_config.provider_type).as_ref(),
            &timeout_config,
            "local-test-key",
            "timeout-mock",
            &TranslationRequest::text("test", LanguagePair::new("auto", "zh-CN")),
            &CancellationToken::new(),
        )
        .await
        .expect_err("request must time out");
    assert_eq!(timeout_error.kind, ProviderErrorKind::Timeout);

    let cancel_server = MockServer::start(vec![MockResponse {
        status: 200,
        body: chat_response(),
        delay: Duration::from_millis(120),
    }]);
    let cancel_config = settings(ProviderType::OpenAiCompatible, &cancel_server);
    let cancellation = CancellationToken::new();
    let cancel_after_start = cancellation.clone();
    tokio::spawn(async move {
        tokio::time::sleep(Duration::from_millis(20)).await;
        cancel_after_start.cancel();
    });
    let cancel_error = client()
        .execute(
            provider_for(cancel_config.provider_type).as_ref(),
            &cancel_config,
            "local-test-key",
            "cancel-mock",
            &TranslationRequest::text("test", LanguagePair::new("auto", "zh-CN")),
            &cancellation,
        )
        .await
        .expect_err("request must be cancelled");
    assert_eq!(cancel_error.kind, ProviderErrorKind::Cancelled);
}

#[allow(dead_code)]
enum SseFlow {
    Complete {
        content_type: &'static str,
        frames: Vec<(Vec<u8>, Duration)>,
    },
    Abrupt {
        content_type: &'static str,
        frames: Vec<(Vec<u8>, Duration)>,
    },
    ImmediateDisconnect,
    RawHttp {
        status: u16,
        body: String,
        delay: Duration,
    },
}

struct SseServer {
    base_url: String,
    requests: Arc<Mutex<Vec<String>>>,
    stopped: Arc<std::sync::atomic::AtomicBool>,
    worker: Option<JoinHandle<()>>,
}

impl SseServer {
    fn start(frames: Vec<(Vec<u8>, Duration)>) -> Self {
        Self::start_with_content_type("text/event-stream; charset=utf-8", frames)
    }

    fn start_with_content_type(
        content_type: &'static str,
        frames: Vec<(Vec<u8>, Duration)>,
    ) -> Self {
        Self::start_multi(vec![SseFlow::Complete {
            content_type,
            frames,
        }])
    }

    fn start_abrupt(frames: Vec<(Vec<u8>, Duration)>) -> Self {
        Self::start_multi(vec![SseFlow::Abrupt {
            content_type: "text/event-stream; charset=utf-8",
            frames,
        }])
    }

    #[allow(clippy::too_many_lines)]
    fn start_multi(flows: Vec<SseFlow>) -> Self {
        use std::sync::atomic::{AtomicBool, Ordering};
        let listener = TcpListener::bind("127.0.0.1:0").expect("bind SSE server");
        let base_url = format!("http://{}", listener.local_addr().expect("SSE address"));
        let requests = Arc::new(Mutex::new(Vec::new()));
        let captured = Arc::clone(&requests);
        let stopped = Arc::new(AtomicBool::new(false));
        let stopped_loop = Arc::clone(&stopped);
        let worker = thread::spawn(move || {
            let mut handlers = Vec::new();
            for flow in flows {
                if stopped_loop.load(Ordering::Acquire) {
                    break;
                }
                let Ok((mut stream, _)) = listener.accept() else {
                    break;
                };
                if stopped_loop.load(Ordering::Acquire) {
                    break;
                }
                let request = read_request(&mut stream);
                if stopped_loop.load(Ordering::Acquire) && request.is_empty() {
                    break;
                }
                captured.lock().expect("capture request").push(request);
                let stopped_conn = Arc::clone(&stopped_loop);
                handlers.push(thread::spawn(move || {
                    let sleep_interruptible = |delay: Duration| -> bool {
                        let deadline = Instant::now() + delay;
                        while Instant::now() < deadline {
                            if stopped_conn.load(Ordering::Acquire) {
                                return false;
                            }
                            thread::sleep(Duration::from_millis(10).min(deadline.saturating_duration_since(Instant::now())));
                        }
                        !stopped_conn.load(Ordering::Acquire)
                    };
                    match flow {
                        SseFlow::Complete {
                            content_type,
                            frames,
                        } => {
                            let header = format!(
                                "HTTP/1.1 200 OK\r\nContent-Type: {content_type}\r\nTransfer-Encoding: chunked\r\nConnection: close\r\n\r\n"
                            );
                            if stream.write_all(header.as_bytes()).is_err() {
                                return;
                            }
                            for (frame, delay) in frames {
                                if !delay.is_zero() && !sleep_interruptible(delay) {
                                    return;
                                }
                                let chunk_header = format!("{:X}\r\n", frame.len());
                                if stream.write_all(chunk_header.as_bytes()).is_err() {
                                    break;
                                }
                                if stream.write_all(&frame).is_err() {
                                    break;
                                }
                                if stream.write_all(b"\r\n").is_err() {
                                    break;
                                }
                                let _ = stream.flush();
                            }
                            let _ = stream.write_all(b"0\r\n\r\n");
                            let _ = stream.flush();
                        }
                        SseFlow::Abrupt {
                            content_type,
                            frames,
                        } => {
                            let header = format!(
                                "HTTP/1.1 200 OK\r\nContent-Type: {content_type}\r\nTransfer-Encoding: chunked\r\nConnection: close\r\n\r\n"
                            );
                            if stream.write_all(header.as_bytes()).is_err() {
                                return;
                            }
                            for (frame, delay) in frames {
                                if !delay.is_zero() && !sleep_interruptible(delay) {
                                    return;
                                }
                                let chunk_header = format!("{:X}\r\n", frame.len());
                                if stream.write_all(chunk_header.as_bytes()).is_err() {
                                    break;
                                }
                                if stream.write_all(&frame).is_err() {
                                    break;
                                }
                                if stream.write_all(b"\r\n").is_err() {
                                    break;
                                }
                                let _ = stream.flush();
                            }
                            // Intentionally drop stream without sending the terminating chunk `0\r\n\r\n`
                        }
                        SseFlow::ImmediateDisconnect => {
                            drop(stream);
                        }
                        SseFlow::RawHttp {
                            status,
                            body,
                            delay,
                        } => {
                            if !delay.is_zero() && !sleep_interruptible(delay) {
                                return;
                            }
                            let reason = if status == 200 { "OK" } else { "Error" };
                            let reply = format!(
                                "HTTP/1.1 {status} {reason}\r\nContent-Type: application/json\r\nContent-Length: {}\r\nConnection: close\r\n\r\n{body}",
                                body.len()
                            );
                            let _ = stream.write_all(reply.as_bytes());
                            let _ = stream.flush();
                        }
                    }
                }));
            }
            for h in handlers {
                let _ = h.join();
            }
        });
        Self {
            base_url,
            requests,
            stopped,
            worker: Some(worker),
        }
    }

    fn requests(&self) -> Vec<String> {
        self.requests.lock().expect("read requests").clone()
    }
}

impl Drop for SseServer {
    fn drop(&mut self) {
        self.stopped
            .store(true, std::sync::atomic::Ordering::Release);
        if let Some(worker) = self.worker.take() {
            let _ = TcpStream::connect(self.base_url.trim_start_matches("http://"));
            let _ = worker.join();
        }
    }
}

fn sse_settings(provider_type: ProviderType, server: &SseServer) -> ProviderSettings {
    let endpoint = provider_type.default_endpoint().to_owned();
    ProviderSettings {
        provider_type,
        api_base_url: server.base_url.clone(),
        text_endpoint: endpoint.clone(),
        vision_endpoint: endpoint,
        text_model: "stream-model".to_owned(),
        vision_model: "stream-model".to_owned(),
        supports_text: true,
        supports_vision: true,
        network_enabled: true,
        safe_dev_mode: false,
        ..ProviderSettings::default()
    }
}

#[tokio::test]
async fn long_slow_stream_survives_beyond_nonstream_total_timeout() {
    // 老bug回归：整条流曾被套在"非流式总预算"（线上 45 秒）里，慢而活的
    // 长生成到点即被腰斩——这正是「生成中断，内容不完整」的根源。存活
    // 判定必须看字块间空闲，而不是总时长。
    let delimiter = "PGMETA_slow_stream_0123456789";
    let payload = format!(
        "你好
{delimiter}
{{\"explanation\":\"ok\"}}"
    );
    let pieces: Vec<String> = payload
        .chars()
        .collect::<Vec<_>>()
        .chunks(4)
        .map(|chars| chars.iter().collect())
        .collect();
    let mut frames: Vec<(Vec<u8>, Duration)> = pieces
        .iter()
        .map(|piece| {
            (
                format!(
                    "data: {{\"choices\":[{{\"delta\":{{\"content\":{}}}}}]}}

",
                    serde_json::to_string(piece).expect("json piece")
                )
                .into_bytes(),
                Duration::from_millis(80),
            )
        })
        .collect();
    frames.push((
        b"data: [DONE]

"
        .to_vec(),
        Duration::from_millis(80),
    ));
    // 总时长约 pieces*80ms（>500ms 非流式预算），字块间隔 80ms（<3s 空闲预算）。
    let server = SseServer::start(frames);
    let config = sse_settings(ProviderType::OpenAiCompatible, &server);
    let slow_client = ProviderClient::new(TransportLimits {
        total_timeout: Duration::from_millis(500),
        stream_idle_timeout: Duration::from_secs(3),
        stream_total_timeout: Duration::from_secs(15),
        max_retries: 0,
        ..TransportLimits::default()
    })
    .expect("create slow-stream client");
    let mut deltas = Vec::new();
    let response = slow_client
        .execute_stream(
            provider_for(ProviderType::OpenAiCompatible).as_ref(),
            &config,
            "stream-key",
            "slow-stream-test",
            &TranslationRequest::text("hello", LanguagePair::new("auto", "zh-CN")),
            Some(delimiter),
            &CancellationToken::new(),
            |delta| deltas.push(delta.to_owned()),
        )
        .await
        .expect("a slow but alive stream must complete, never hit the non-stream budget");
    assert_eq!(response.result.translated_text, "你好");
    assert_eq!(response.result.explanation, "ok");
}

#[tokio::test]
async fn silent_stream_is_cut_by_idle_timeout() {
    // 存活判定的另一半：彻底静默的流必须在空闲超时处被明确掐断，
    // 而不是挂到总上限才失败。
    let delimiter = "PGMETA_stall_stream_0123456789";
    let payload = format!(
        "卡住
{delimiter}
{{\"explanation\":\"ok\"}}"
    );
    let first = format!(
        "data: {{\"choices\":[{{\"delta\":{{\"content\":{}}}}}]}}

",
        serde_json::to_string(&payload).expect("json string")
    )
    .into_bytes();
    let server = SseServer::start(vec![
        (first, Duration::ZERO),
        (
            b"data: [DONE]

"
            .to_vec(),
            Duration::from_secs(10),
        ),
    ]);
    let config = sse_settings(ProviderType::OpenAiCompatible, &server);
    let stall_client = ProviderClient::new(TransportLimits {
        stream_idle_timeout: Duration::from_millis(300),
        stream_total_timeout: Duration::from_secs(20),
        max_retries: 0,
        ..TransportLimits::default()
    })
    .expect("create stall client");
    let error = stall_client
        .execute_stream(
            provider_for(ProviderType::OpenAiCompatible).as_ref(),
            &config,
            "stream-key",
            "stall-stream-test",
            &TranslationRequest::text("hello", LanguagePair::new("auto", "zh-CN")),
            Some(delimiter),
            &CancellationToken::new(),
            |_delta| {},
        )
        .await
        .expect_err("a silent stream must be cut by the idle timeout");
    assert_eq!(error.kind, ProviderErrorKind::Timeout);
    assert!(error.message.contains("未收到新数据"));
}

#[tokio::test]
async fn openai_streaming_protocols_assemble_text_before_final() {
    for provider_type in [
        ProviderType::OpenAiCompatible,
        ProviderType::OpenAiResponses,
    ] {
        let delimiter = "PGMETA_stream_test_0123456789";
        let payload = format!("你好\n{delimiter}\n{{\"explanation\":\"ok\"}}");
        let frames = match provider_type {
            ProviderType::OpenAiCompatible => vec![
                (
                    format!(
                        "data: {{\"choices\":[{{\"delta\":{{\"content\":{}}}}}]}}\n\n",
                        serde_json::to_string(&payload).expect("json string")
                    )
                    .into_bytes(),
                    Duration::ZERO,
                ),
                (b"data: [DONE]\n\n".to_vec(), Duration::from_millis(20)),
            ],
            ProviderType::OpenAiResponses => vec![
                (
                    format!(
                        "event: response.output_text.delta\ndata: {{\"type\":\"response.output_text.delta\",\"delta\":{}}}\n\n",
                        serde_json::to_string(&payload).expect("json string")
                    )
                    .into_bytes(),
                    Duration::ZERO,
                ),
                (
                    b"event: response.completed\ndata: {\"type\":\"response.completed\"}\n\n"
                        .to_vec(),
                    Duration::from_millis(20),
                ),
            ],
            _ => unreachable!(),
        };
        let server = SseServer::start(frames);
        let config = sse_settings(provider_type, &server);
        let mut deltas = Vec::new();
        let response = client()
            .execute_stream(
                provider_for(provider_type).as_ref(),
                &config,
                "stream-key",
                "stream-test",
                &TranslationRequest::text("hello", LanguagePair::new("auto", "zh-CN")),
                Some(delimiter),
                &CancellationToken::new(),
                |delta| deltas.push(delta.to_owned()),
            )
            .await
            .expect("stream response");
        assert_eq!(deltas.concat(), "你好");
        assert_eq!(response.result.translated_text, deltas.concat());
        assert_eq!(response.result.explanation, "ok");
    }
}

#[tokio::test]
async fn openai_json_stream_fallback_parses_text_first_outer_response_once() {
    let delimiter = "PGMETA_json_fallback_012345";
    let payload =
        format!("译文\n{delimiter}\n{{\"explanation\":\"说明\",\"warnings\":[\"模型警告\"]}}");
    for provider_type in [
        ProviderType::OpenAiCompatible,
        ProviderType::OpenAiResponses,
    ] {
        let body = match provider_type {
            ProviderType::OpenAiCompatible => serde_json::json!({
                "choices": [{"message": {"content": payload}}],
            })
            .to_string(),
            ProviderType::OpenAiResponses => serde_json::json!({
                "output": [{"content": [{"type": "output_text", "text": payload}]}],
            })
            .to_string(),
            _ => unreachable!(),
        };
        let server = SseServer::start_multi(vec![SseFlow::RawHttp {
            status: 200,
            body,
            delay: Duration::ZERO,
        }]);
        let config = sse_settings(provider_type, &server);
        let mut deltas = Vec::new();
        let response = client()
            .execute_stream(
                provider_for(provider_type).as_ref(),
                &config,
                "stream-key",
                "json-fallback",
                &TranslationRequest::text("hello", LanguagePair::new("auto", "zh-CN")),
                Some(delimiter),
                &CancellationToken::new(),
                |delta| deltas.push(delta.to_owned()),
            )
            .await
            .expect("JSON fallback response");
        assert_eq!(deltas, vec!["译文"]);
        assert_eq!(response.result.translated_text, "译文");
        assert_eq!(response.result.explanation, "说明");
        assert_eq!(
            response.result.warnings,
            vec!["模型警告", "Provider 未返回 SSE，已回退为非流式响应。"]
        );
        assert!(!response.result.translated_text.contains(delimiter));
        assert_eq!(server.requests().len(), 1);
    }
}

#[tokio::test]
async fn openai_json_stream_fallback_preserves_body_without_or_with_bad_trailer() {
    let delimiter = "PGMETA_json_bad_trailer_01234";
    for payload in [
        "正文".to_owned(),
        format!("正文\n{delimiter}\n{{not-json}}"),
    ] {
        let body = serde_json::json!({
            "choices": [{"message": {"content": payload}}],
        })
        .to_string();
        let server = SseServer::start_multi(vec![SseFlow::RawHttp {
            status: 200,
            body,
            delay: Duration::ZERO,
        }]);
        let config = sse_settings(ProviderType::OpenAiCompatible, &server);
        let response = client()
            .execute_stream(
                provider_for(config.provider_type).as_ref(),
                &config,
                "stream-key",
                "json-fallback-bad-trailer",
                &TranslationRequest::text("hello", LanguagePair::new("auto", "zh-CN")),
                Some(delimiter),
                &CancellationToken::new(),
                |_| {},
            )
            .await
            .expect("JSON fallback response");
        assert_eq!(response.result.translated_text, "正文");
        assert!(!response.result.translated_text.contains(delimiter));
        assert_eq!(response.result.explanation, "");
        assert_eq!(server.requests().len(), 1);
    }
}

#[tokio::test]
async fn openai_json_fallback_preserves_finish_reason_integrity() {
    for (finish_reason, incomplete) in [
        (Some("length"), true),
        (Some("content_filter"), true),
        (Some("stop"), false),
        (None, false),
    ] {
        let mut choice = serde_json::json!({"message": {"content": "已返回的译文片段"}});
        if let Some(reason) = finish_reason {
            choice["finish_reason"] = serde_json::json!(reason);
        }
        let server = SseServer::start_multi(vec![SseFlow::RawHttp {
            status: 200,
            body: serde_json::json!({"choices": [choice]}).to_string(),
            delay: Duration::ZERO,
        }]);
        let config = sse_settings(ProviderType::OpenAiCompatible, &server);
        let mut deltas = Vec::new();
        let response = client()
            .execute_stream(
                provider_for(config.provider_type).as_ref(),
                &config,
                "stream-key",
                "json-fallback-completion",
                &TranslationRequest::text("hello", LanguagePair::new("auto", "zh-CN")),
                Some("PGMETA_json_completion_012345"),
                &CancellationToken::new(),
                |delta| deltas.push(delta.to_owned()),
            )
            .await
            .expect("HTTP 200 application/json fallback");
        assert_eq!(response.result.is_partial, incomplete, "{finish_reason:?}");
        assert_eq!(response.result.translated_text, "已返回的译文片段");
        assert_eq!(deltas.concat(), response.result.translated_text);
        assert_eq!(
            server.requests().len(),
            1,
            "truncation must not trigger a hidden retry"
        );
    }
}

async fn collect_stream(
    provider_type: ProviderType,
    server: &SseServer,
    delimiter: &str,
) -> (Vec<String>, popglot_core::provider::TranslationResponse) {
    let config = sse_settings(provider_type, server);
    let mut deltas = Vec::new();
    let response = client()
        .execute_stream(
            provider_for(provider_type).as_ref(),
            &config,
            "stream-key",
            "stream-case",
            &TranslationRequest::text("hello", LanguagePair::new("auto", "zh-CN")),
            Some(delimiter),
            &CancellationToken::new(),
            |delta| deltas.push(delta.to_owned()),
        )
        .await
        .expect("stream response");
    (deltas, response)
}

#[tokio::test]
async fn anthropic_and_gemini_sse_streams_assemble_text_and_metadata() {
    let delimiter = "PGMETA_native_stream_0123456789";
    let payload = format!("你好\n{delimiter}\n{{\"explanation\":\"ok\"}}");
    for (provider_type, frames) in [
        (
            ProviderType::AnthropicMessages,
            vec![
                (b": ping\n\n".to_vec(), Duration::ZERO),
                (
                    format!(
                        "event: content_block_delta\ndata: {{\"type\":\"content_block_delta\",\"delta\":{{\"type\":\"text_delta\",\"text\":{}}}}}\n\n",
                        serde_json::to_string(&payload).expect("JSON string")
                    )
                    .into_bytes(),
                    Duration::ZERO,
                ),
                (
                    b"event: message_stop\ndata: {\"type\":\"message_stop\"}\n\n".to_vec(),
                    Duration::ZERO,
                ),
            ],
        ),
        (
            ProviderType::GeminiGenerateContent,
            vec![(
                format!(
                    "data: {{\"candidates\":[{{\"content\":{{\"parts\":[{{\"text\":{}}}]}},\"finishReason\":\"STOP\"}}]}}\n\n",
                    serde_json::to_string(&payload).expect("JSON string")
                )
                .into_bytes(),
                Duration::ZERO,
            )],
        ),
    ] {
        let server = SseServer::start(frames);
        let (deltas, response) = collect_stream(provider_type, &server, delimiter).await;
        assert_eq!(deltas.concat(), "你好");
        assert_eq!(response.result.translated_text, deltas.concat());
        assert_eq!(response.result.explanation, "ok");
        assert!(!response.result.is_partial);
    }
}

#[tokio::test]
async fn gemini_chunked_stream_with_finish_reason_stop_completes_normally() {
    let delimiter = "PGMETA_gemini_stop_123456789";
    let frames = vec![
        (
            "data: {\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"你好，\"}]}}]}\n\n"
                .as_bytes()
                .to_vec(),
            Duration::ZERO,
        ),
        (
            format!(
                "data: {{\"candidates\":[{{\"content\":{{\"parts\":[{{\"text\":\"世界！\\n{delimiter}\\n{{\\\"explanation\\\":\\\"ok\\\"}}\"}}]}},\"finishReason\":\"STOP\"}}]}}\n\n"
            )
            .into_bytes(),
            Duration::ZERO,
        ),
    ];
    let server = SseServer::start(frames);
    let (deltas, response) =
        collect_stream(ProviderType::GeminiGenerateContent, &server, delimiter).await;
    assert_eq!(deltas, vec!["你好，", "世界！"]);
    assert_eq!(response.result.translated_text, "你好，世界！");
    assert_eq!(response.result.explanation, "ok");
    assert!(!response.result.is_partial);
    assert!(
        !response
            .result
            .warnings
            .iter()
            .any(|w| w.contains("正常结束；译文可能不完整"))
    );
}

#[tokio::test]
async fn gemini_chunked_stream_without_stop_on_clean_eof_returns_partial_and_warning() {
    let delimiter = "PGMETA_gemini_nostop_12345678";
    let frames = vec![
        (
            "data: {\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"未完成的\"}]}}]}\n\n"
                .as_bytes()
                .to_vec(),
            Duration::ZERO,
        ),
        (
            "data: {\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"译文\"}]}}]}\n\n"
                .as_bytes()
                .to_vec(),
            Duration::ZERO,
        ),
    ];
    let server = SseServer::start(frames);
    let (deltas, response) =
        collect_stream(ProviderType::GeminiGenerateContent, &server, delimiter).await;
    assert_eq!(deltas, vec!["未完成的", "译文"]);
    assert_eq!(response.result.translated_text, "未完成的译文");
    assert!(response.result.is_partial);
    assert!(
        response
            .result
            .warnings
            .iter()
            .any(|w| w.contains("SSE 流在协议完成事件前正常结束；译文可能不完整。"))
    );
}

#[tokio::test]
async fn chat_in_stream_error_fails_immediately_without_completed() {
    let chat_server = SseServer::start(vec![
        (
            "data: {\"choices\":[{\"delta\":{\"content\":\"部分译文\"}}]}\n\n"
                .as_bytes()
                .to_vec(),
            Duration::ZERO,
        ),
        (
            "data: {\"error\":{\"message\":\"chat completion model overloaded\",\"type\":\"server_error\"}}\n\n"
                .as_bytes()
                .to_vec(),
            Duration::ZERO,
        ),
    ]);
    let chat_config = sse_settings(ProviderType::OpenAiCompatible, &chat_server);
    let mut chat_deltas = Vec::new();
    let chat_error = client()
        .execute_stream(
            provider_for(chat_config.provider_type).as_ref(),
            &chat_config,
            "stream-key",
            "chat-stream-error",
            &TranslationRequest::text("hello", LanguagePair::new("auto", "zh-CN")),
            Some("PGMETA_chat_error_0123456789"),
            &CancellationToken::new(),
            |delta| chat_deltas.push(delta.to_owned()),
        )
        .await
        .expect_err("chat in-stream error must immediately fail without returning success");
    assert_eq!(chat_error.kind, ProviderErrorKind::InvalidResponse);
    assert!(
        chat_error
            .message
            .contains("chat completion model overloaded")
    );
    assert_eq!(chat_deltas, vec!["部分译文"]);
}

#[tokio::test]
async fn responses_in_stream_error_fails_immediately_without_completed() {
    let responses_server = SseServer::start(vec![
        (
            "event: response.output_text.delta\ndata: {\"type\":\"response.output_text.delta\",\"delta\":\"响应部分\"}\n\n"
                .as_bytes()
                .to_vec(),
            Duration::ZERO,
        ),
        (
            "event: response.failed\ndata: {\"type\":\"response.failed\",\"error\":{\"message\":\"responses quota exhausted\"}}\n\n"
                .as_bytes()
                .to_vec(),
            Duration::ZERO,
        ),
    ]);
    let responses_config = sse_settings(ProviderType::OpenAiResponses, &responses_server);
    let mut responses_deltas = Vec::new();
    let responses_error = client()
        .execute_stream(
            provider_for(responses_config.provider_type).as_ref(),
            &responses_config,
            "stream-key",
            "responses-stream-error",
            &TranslationRequest::text("hello", LanguagePair::new("auto", "zh-CN")),
            Some("PGMETA_responses_error_012345"),
            &CancellationToken::new(),
            |delta| responses_deltas.push(delta.to_owned()),
        )
        .await
        .expect_err("responses in-stream error must immediately fail without returning success");
    assert_eq!(responses_error.kind, ProviderErrorKind::InvalidResponse);
    assert!(
        responses_error
            .message
            .contains("responses quota exhausted")
    );
    assert_eq!(responses_deltas, vec!["响应部分"]);
}

#[tokio::test]
async fn anthropic_in_stream_error_fails_immediately_without_completed() {
    let anthropic_server = SseServer::start(vec![
        (
            "event: content_block_delta\ndata: {\"type\":\"content_block_delta\",\"delta\":{\"type\":\"text_delta\",\"text\":\"Claude译文\"}}\n\n"
                .as_bytes()
                .to_vec(),
            Duration::ZERO,
        ),
        (
            "event: error\ndata: {\"type\":\"error\",\"error\":{\"type\":\"overloaded_error\",\"message\":\"anthropic service overloaded\"}}\n\n"
                .as_bytes()
                .to_vec(),
            Duration::ZERO,
        ),
    ]);
    let anthropic_config = sse_settings(ProviderType::AnthropicMessages, &anthropic_server);
    let mut anthropic_deltas = Vec::new();
    let anthropic_error = client()
        .execute_stream(
            provider_for(anthropic_config.provider_type).as_ref(),
            &anthropic_config,
            "stream-key",
            "anthropic-stream-error",
            &TranslationRequest::text("hello", LanguagePair::new("auto", "zh-CN")),
            Some("PGMETA_anthropic_error_012345"),
            &CancellationToken::new(),
            |delta| anthropic_deltas.push(delta.to_owned()),
        )
        .await
        .expect_err("anthropic in-stream error must fail");
    assert_eq!(anthropic_error.kind, ProviderErrorKind::InvalidResponse);
    assert!(
        anthropic_error
            .message
            .contains("anthropic service overloaded")
    );
    assert_eq!(anthropic_deltas, vec!["Claude译文"]);
}

#[tokio::test]
async fn disconnect_after_first_delta_does_not_retry_or_fallback() {
    let server = SseServer::start_abrupt(vec![(
        "data: {\"choices\":[{\"delta\":{\"content\":\"正文\"}}]}\n\n"
            .as_bytes()
            .to_vec(),
        Duration::ZERO,
    )]);
    let config = sse_settings(ProviderType::OpenAiCompatible, &server);
    let retrying = ProviderClient::new(TransportLimits {
        max_retries: 2,
        retry_delay: Duration::from_millis(1),
        ..TransportLimits::default()
    })
    .expect("retrying client");
    let mut deltas = Vec::new();
    let error = retrying
        .execute_stream(
            provider_for(config.provider_type).as_ref(),
            &config,
            "stream-key",
            "no-retry-after-delta",
            &TranslationRequest::text("hello", LanguagePair::new("auto", "zh-CN")),
            Some("PGMETA_disconnect_case_012345"),
            &CancellationToken::new(),
            |delta| deltas.push(delta.to_owned()),
        )
        .await
        .expect_err("abrupt stream must fail after its first delta");
    assert_eq!(deltas, vec!["正文"]);
    assert_eq!(deltas.concat(), "正文");
    assert_eq!(error.kind, ProviderErrorKind::Transport);
    assert_eq!(server.requests().len(), 1);
}

#[tokio::test]
async fn zero_delta_transport_failure_retries_and_succeeds() {
    let delimiter = "PGMETA_zero_delta_retry_012345";
    let payload = format!("重试成功\n{delimiter}\n{{\"explanation\":\"ok\"}}");
    let server = SseServer::start_multi(vec![
        // Attempt 1: Server accepts connection, but abruptly closes without sending any delta/frame
        SseFlow::Abrupt {
            content_type: "text/event-stream; charset=utf-8",
            frames: vec![],
        },
        // Attempt 2: Server sends valid SSE frames and finishes chunked encoding
        SseFlow::Complete {
            content_type: "text/event-stream; charset=utf-8",
            frames: vec![
                (
                    format!(
                        "data: {{\"choices\":[{{\"delta\":{{\"content\":{}}}}}]}}\n\n",
                        serde_json::to_string(&payload).expect("json string")
                    )
                    .into_bytes(),
                    Duration::ZERO,
                ),
                (b"data: [DONE]\n\n".to_vec(), Duration::ZERO),
            ],
        },
    ]);
    let config = sse_settings(ProviderType::OpenAiCompatible, &server);
    let retrying_client = ProviderClient::new(TransportLimits {
        max_retries: 1,
        retry_delay: Duration::from_millis(1),
        ..TransportLimits::default()
    })
    .expect("create retry client");
    let mut deltas = Vec::new();
    let response = retrying_client
        .execute_stream(
            provider_for(config.provider_type).as_ref(),
            &config,
            "stream-key",
            "zero-delta-retry",
            &TranslationRequest::text("hello", LanguagePair::new("auto", "zh-CN")),
            Some(delimiter),
            &CancellationToken::new(),
            |delta| deltas.push(delta.to_owned()),
        )
        .await
        .expect("retry after zero-delta failure must succeed");

    assert_eq!(response.diagnostics.attempts, 2);
    assert_eq!(server.requests().len(), 2);
    assert_eq!(deltas.concat(), "重试成功");
    assert_eq!(response.result.translated_text, "重试成功");
    assert_eq!(response.result.explanation, "ok");
    assert!(!response.result.is_partial);
}

#[tokio::test]
async fn cancellation_during_slow_ttft_and_mid_stream_returns_cancelled_without_subsequent_deltas()
{
    // 1. Cancellation during slow first frame (slow TTFT)
    let slow_ttft_server = SseServer::start(vec![(
        "data: {\"choices\":[{\"delta\":{\"content\":\"延迟译文\"}}]}\n\n"
            .as_bytes()
            .to_vec(),
        Duration::from_millis(200),
    )]);
    let slow_config = sse_settings(ProviderType::OpenAiCompatible, &slow_ttft_server);
    let cancellation_slow = CancellationToken::new();
    let cancel_slow_clone = cancellation_slow.clone();
    tokio::spawn(async move {
        tokio::time::sleep(Duration::from_millis(20)).await;
        cancel_slow_clone.cancel();
    });
    let mut slow_deltas = Vec::new();
    let slow_error = client()
        .execute_stream(
            provider_for(slow_config.provider_type).as_ref(),
            &slow_config,
            "stream-key",
            "slow-ttft-cancel",
            &TranslationRequest::text("hello", LanguagePair::new("auto", "zh-CN")),
            Some("PGMETA_cancel_ttft_012345"),
            &cancellation_slow,
            |delta| slow_deltas.push(delta.to_owned()),
        )
        .await
        .expect_err("slow TTFT cancellation must return Cancelled error");
    assert_eq!(slow_error.kind, ProviderErrorKind::Cancelled);
    assert_eq!(slow_deltas, [] as [std::string::String; 0]);

    // 2. Cancellation mid-stream: callback triggers cancellation upon receiving first delta
    let mid_stream_server = SseServer::start(vec![
        (
            "data: {\"choices\":[{\"delta\":{\"content\":\"第一段\"}}]}\n\n"
                .as_bytes()
                .to_vec(),
            Duration::ZERO,
        ),
        (
            "data: {\"choices\":[{\"delta\":{\"content\":\"第二段\"}}]}\n\n"
                .as_bytes()
                .to_vec(),
            Duration::from_millis(200),
        ),
        (
            "data: {\"choices\":[{\"delta\":{\"content\":\"第三段\"}}]}\n\n"
                .as_bytes()
                .to_vec(),
            Duration::ZERO,
        ),
        (b"data: [DONE]\n\n".to_vec(), Duration::ZERO),
    ]);
    let mid_config = sse_settings(ProviderType::OpenAiCompatible, &mid_stream_server);
    let cancellation_mid = CancellationToken::new();
    let cancel_mid_trigger = cancellation_mid.clone();
    let mut mid_deltas = Vec::new();
    let mid_error = client()
        .execute_stream(
            provider_for(mid_config.provider_type).as_ref(),
            &mid_config,
            "stream-key",
            "mid-stream-cancel",
            &TranslationRequest::text("hello", LanguagePair::new("auto", "zh-CN")),
            Some("PGMETA_cancel_mid_0123456"),
            &cancellation_mid,
            |delta| {
                mid_deltas.push(delta.to_owned());
                cancel_mid_trigger.cancel();
            },
        )
        .await
        .expect_err("mid-stream cancellation must return Cancelled error");
    assert_eq!(mid_error.kind, ProviderErrorKind::Cancelled);
    assert_eq!(mid_deltas, vec!["第一段"]);
}

#[tokio::test]
async fn clean_eof_without_completion_event_yields_partial_warning() {
    // 1. OpenAI Compatible (Chat) normal chunked EOF without [DONE] or finish_reason
    let chat_server = SseServer::start(vec![(
        "data: {\"choices\":[{\"delta\":{\"content\":\"未完正文\"}}]}\n\n"
            .as_bytes()
            .to_vec(),
        Duration::ZERO,
    )]);
    let (chat_deltas, chat_response) = collect_stream(
        ProviderType::OpenAiCompatible,
        &chat_server,
        "PGMETA_eof_chat_0123456789",
    )
    .await;
    assert_eq!(chat_deltas.concat(), "未完正文");
    assert_eq!(chat_response.result.translated_text, "未完正文");
    assert!(chat_response.result.is_partial);
    assert!(
        chat_response
            .result
            .warnings
            .iter()
            .any(|w| w.contains("SSE 流在协议完成事件前正常结束；译文可能不完整。"))
    );

    // 2. OpenAI Responses normal chunked EOF without response.completed
    let responses_server = SseServer::start(vec![(
        "event: response.output_text.delta\ndata: {\"type\":\"response.output_text.delta\",\"delta\":\"响应未完\"}\n\n"
            .as_bytes()
            .to_vec(),
        Duration::ZERO,
    )]);
    let (responses_deltas, responses_response) = collect_stream(
        ProviderType::OpenAiResponses,
        &responses_server,
        "PGMETA_eof_responses_01234",
    )
    .await;
    assert_eq!(responses_deltas.concat(), "响应未完");
    assert_eq!(responses_response.result.translated_text, "响应未完");
    assert!(responses_response.result.is_partial);
    assert!(
        responses_response
            .result
            .warnings
            .iter()
            .any(|w| w.contains("SSE 流在协议完成事件前正常结束；译文可能不完整。"))
    );

    // 3. Anthropic normal chunked EOF without message_stop
    let anthropic_server = SseServer::start(vec![(
        "event: content_block_delta\ndata: {\"type\":\"content_block_delta\",\"delta\":{\"type\":\"text_delta\",\"text\":\"Claude未完\"}}\n\n"
            .as_bytes()
            .to_vec(),
        Duration::ZERO,
    )]);
    let (anthropic_deltas, anthropic_response) = collect_stream(
        ProviderType::AnthropicMessages,
        &anthropic_server,
        "PGMETA_eof_anthropic_01234",
    )
    .await;
    assert_eq!(anthropic_deltas.concat(), "Claude未完");
    assert_eq!(anthropic_response.result.translated_text, "Claude未完");
    assert!(anthropic_response.result.is_partial);
    assert!(
        anthropic_response
            .result
            .warnings
            .iter()
            .any(|w| w.contains("SSE 流在协议完成事件前正常结束；译文可能不完整。"))
    );
}

#[tokio::test]
async fn finish_reason_length_yields_partial_with_truncation_warning() {
    // 0.1.27：finish_reason=length 后即使网关补发 [DONE]，也必须按
    // 「内容不完整」落盘并给出截断原因——截断事实不能被 [DONE] 覆盖。
    let server = SseServer::start(vec![
        (
            "data: {\"choices\":[{\"delta\":{\"content\":\"前半段\"}}]}\n\n"
                .as_bytes()
                .to_vec(),
            Duration::ZERO,
        ),
        (
            "data: {\"choices\":[{\"delta\":{\"content\":\"尾段\"},\"finish_reason\":\"length\"}]}\n\ndata: [DONE]\n\n"
                .as_bytes()
                .to_vec(),
            Duration::ZERO,
        ),
    ]);
    let (deltas, response) = collect_stream(
        ProviderType::OpenAiCompatible,
        &server,
        "PGMETA_trunc_length_0123",
    )
    .await;
    assert_eq!(deltas.concat(), "前半段尾段");
    assert_eq!(response.result.translated_text, "前半段尾段");
    assert!(response.result.is_partial);
    assert!(
        response
            .result
            .warnings
            .iter()
            .any(|w| w.contains("长度上限"))
    );
}
#[tokio::test]
async fn long_chinese_translation_sends_expanded_output_budget() {
    let server = SseServer::start(vec![(
        "data: {\"choices\":[{\"delta\":{\"content\":\"译文\"},\"finish_reason\":\"stop\"}]}\n\ndata: [DONE]\n\n"
            .as_bytes()
            .to_vec(),
        Duration::ZERO,
    )]);
    let config = sse_settings(ProviderType::OpenAiCompatible, &server);
    let response = client()
        .execute_stream(
            provider_for(ProviderType::OpenAiCompatible).as_ref(),
            &config,
            "stream-key",
            "long-chinese-budget",
            &TranslationRequest::text("中".repeat(700), LanguagePair::new("zh-CN", "en")),
            Some("PGMETA_long_budget_0123456789"),
            &CancellationToken::new(),
            |_| {},
        )
        .await
        .expect("stream response");
    assert!(!response.result.is_partial);
    let request = server.requests().pop().expect("captured request");
    let body: Value = serde_json::from_str(request.split("\r\n\r\n").nth(1).expect("request body"))
        .expect("request JSON");
    assert!(body["max_tokens"].as_u64().expect("max_tokens") >= 2_600);
}

#[tokio::test]
async fn chat_sse_handles_utf8_split_multiple_events_and_heartbeat() {
    let delimiter = "PGMETA_utf8_split_0123456789";
    let payload = format!("你好\n{delimiter}\n{{\"warnings\":[\"mock warning\"]}}");
    let wire = format!(
        "data: {{\"choices\":[{{\"delta\":{{\"content\":{}}}}}]}}\n\n",
        serde_json::to_string(&payload).expect("JSON string")
    )
    .into_bytes();

    // Split in the middle of UTF-8 character '你' (3 bytes: [0xE4, 0xBD, 0xA0])
    let split = wire
        .windows("你".len())
        .position(|bytes| bytes == "你".as_bytes())
        .expect("UTF-8 text")
        + 1;

    // Chunk 1: wire up to the middle of '你'
    let chunk1 = wire[..split].to_vec();

    // Chunk 2: rest of wire including heartbeat and [DONE]
    let mut chunk2 = Vec::from(&wire[split..]);
    chunk2.extend_from_slice(b": heartbeat\n\ndata: [DONE]\n\n");

    let server = SseServer::start(vec![(chunk1, Duration::ZERO), (chunk2, Duration::ZERO)]);
    let (deltas, response) =
        collect_stream(ProviderType::OpenAiCompatible, &server, delimiter).await;
    assert_eq!(deltas.concat(), "你好");
    assert_eq!(response.result.translated_text, deltas.concat());
    assert_eq!(response.result.warnings, vec!["mock warning"]);
    assert!(!response.result.is_partial);
}

#[tokio::test]
async fn missing_or_malformed_trailer_preserves_visible_body_with_warning() {
    for payload in ["正文", "正文\nPGMETA_trailer_case_0123456789\n{not-json}"] {
        let server = SseServer::start(vec![
            (
                format!(
                    "data: {{\"choices\":[{{\"delta\":{{\"content\":{}}}}}]}}\n\n",
                    serde_json::to_string(payload).expect("JSON string")
                )
                .into_bytes(),
                Duration::ZERO,
            ),
            (b"data: [DONE]\n\n".to_vec(), Duration::ZERO),
        ]);
        let (deltas, response) = collect_stream(
            ProviderType::OpenAiCompatible,
            &server,
            "PGMETA_trailer_case_0123456789",
        )
        .await;
        assert_eq!(deltas.concat(), "正文");
        assert_eq!(response.result.translated_text, deltas.concat());
        assert_ne!(response.result.warnings, [] as [std::string::String; 0]);
    }
}

#[tokio::test]
async fn gemini_stream_endpoint_query_merges_alt_sse_and_keeps_existing_query() {
    let delimiter = "PGMETA_gemini_query_01234567";
    let payload = format!("双语\n{delimiter}\n{{\"explanation\":\"说明\"}}");
    let server = SseServer::start(vec![(
        format!(
            "data: {{\"candidates\":[{{\"content\":{{\"parts\":[{{\"text\":{}}}]}},\"finishReason\":\"STOP\"}}]}}\n\n",
            serde_json::to_string(&payload).expect("JSON string")
        )
        .into_bytes(),
        Duration::ZERO,
    )]);
    let mut config = sse_settings(ProviderType::GeminiGenerateContent, &server);
    config.text_endpoint =
        "/v1beta/models/{model}:generateContent?key=custom-key&alt=json".to_owned();

    let mut deltas = Vec::new();
    let response = client()
        .execute_stream(
            provider_for(config.provider_type).as_ref(),
            &config,
            "gemini-key",
            "gemini-query-test",
            &TranslationRequest::text("hello", LanguagePair::new("auto", "zh-CN")),
            Some(delimiter),
            &CancellationToken::new(),
            |delta| deltas.push(delta.to_owned()),
        )
        .await
        .expect("stream response");

    assert_eq!(deltas.concat(), "双语");
    assert_eq!(response.result.translated_text, "双语");
    assert_eq!(response.result.explanation, "说明");
    let request = server.requests().join("\n");
    assert!(
        request.contains(
            "POST /v1beta/models/stream-model:streamGenerateContent?key=custom-key&alt=sse"
        ),
        "request was: {request}"
    );
}

#[tokio::test]
async fn gemini_json_stream_fallback_parses_text_first_outer_response_without_delimiter_leak() {
    let delimiter = "PGMETA_gemini_fallback_0123";
    let payload = format!(
        "降级译文\n{delimiter}\n{{\"explanation\":\"降级说明\",\"warnings\":[\"降级警告\"]}}"
    );
    let body = serde_json::json!({
        "candidates": [{
            "content": {
                "parts": [{"text": payload}]
            },
            "finishReason": "STOP"
        }]
    })
    .to_string();

    let server = SseServer::start_multi(vec![SseFlow::RawHttp {
        status: 200,
        body,
        delay: Duration::ZERO,
    }]);
    let config = sse_settings(ProviderType::GeminiGenerateContent, &server);
    let mut deltas = Vec::new();
    let response = client()
        .execute_stream(
            provider_for(config.provider_type).as_ref(),
            &config,
            "gemini-key",
            "gemini-fallback",
            &TranslationRequest::text("hello", LanguagePair::new("auto", "zh-CN")),
            Some(delimiter),
            &CancellationToken::new(),
            |delta| deltas.push(delta.to_owned()),
        )
        .await
        .expect("fallback response");

    assert_eq!(deltas, vec!["降级译文"]);
    assert_eq!(response.result.translated_text, "降级译文");
    assert_eq!(response.result.explanation, "降级说明");
    assert_eq!(
        response.result.warnings,
        vec!["降级警告", "Provider 未返回 SSE，已回退为非流式响应。"]
    );
    assert!(!response.result.translated_text.contains(delimiter));
}

#[tokio::test]
async fn gemini_stream_safety_block_returns_safety_blocked_error() {
    // 1. promptFeedback safety block
    let prompt_block_server = SseServer::start(vec![(
        "data: {\"promptFeedback\":{\"blockReason\":\"SAFETY\"}}\n\n"
            .as_bytes()
            .to_vec(),
        Duration::ZERO,
    )]);
    let prompt_config = sse_settings(ProviderType::GeminiGenerateContent, &prompt_block_server);
    let err1 = client()
        .execute_stream(
            provider_for(prompt_config.provider_type).as_ref(),
            &prompt_config,
            "gemini-key",
            "prompt-block-test",
            &TranslationRequest::text("hello", LanguagePair::new("auto", "zh-CN")),
            Some("PGMETA_safety_block_012345"),
            &CancellationToken::new(),
            |_| {},
        )
        .await
        .expect_err("promptFeedback block must fail");
    assert_eq!(err1.kind, ProviderErrorKind::SafetyBlocked);

    // 2. candidate finishReason safety block
    let candidate_block_server = SseServer::start(vec![(
        "data: {\"candidates\":[{\"finishReason\":\"SAFETY\"}]}\n\n"
            .as_bytes()
            .to_vec(),
        Duration::ZERO,
    )]);
    let candidate_config =
        sse_settings(ProviderType::GeminiGenerateContent, &candidate_block_server);
    let err2 = client()
        .execute_stream(
            provider_for(candidate_config.provider_type).as_ref(),
            &candidate_config,
            "gemini-key",
            "candidate-block-test",
            &TranslationRequest::text("hello", LanguagePair::new("auto", "zh-CN")),
            Some("PGMETA_safety_block_012345"),
            &CancellationToken::new(),
            |_| {},
        )
        .await
        .expect_err("candidate finishReason block must fail");
    assert_eq!(err2.kind, ProviderErrorKind::SafetyBlocked);
}

/// Builds a Chat Completions SSE frame whose delta payload carries raw bytes.
///
/// Used to verify binary responses: the frame body is deliberately not valid
/// UTF-8 and must be rejected by the SSE decoder before any JSON parsing.
fn binary_chat_delta_frame(payload_bytes: &[u8]) -> Vec<u8> {
    let mut frame = Vec::new();
    frame.extend_from_slice(b"data: {\"choices\":[{\"delta\":{\"content\":\"");
    frame.extend_from_slice(payload_bytes);
    frame.extend_from_slice(b"\"}}]}\n\n");
    frame
}

#[tokio::test]
async fn openai_same_frame_final_delta_completes_cleanly() {
    for provider_type in [
        ProviderType::OpenAiCompatible,
        ProviderType::OpenAiResponses,
    ] {
        let delimiter = "PGMETA_same_frame_0123456";
        let payload = format!("同帧译文\n{delimiter}\n{{\"explanation\":\"同帧说明\"}}");
        let frame = match provider_type {
            ProviderType::OpenAiCompatible => {
                let mut frame = format!(
                    "data: {{\"choices\":[{{\"delta\":{{\"content\":{}}}}}]}}\n\n",
                    serde_json::to_string(&payload).expect("json string")
                )
                .into_bytes();
                frame.extend_from_slice(b"data: [DONE]\n\n");
                frame
            }
            ProviderType::OpenAiResponses => {
                let mut frame = format!(
                    "event: response.output_text.delta\ndata: {{\"type\":\"response.output_text.delta\",\"delta\":{}}}\n\n",
                    serde_json::to_string(&payload).expect("json string")
                )
                .into_bytes();
                frame.extend_from_slice(
                    b"event: response.completed\ndata: {\"type\":\"response.completed\"}\n\n",
                );
                frame
            }
            _ => unreachable!(),
        };
        // The final delta, the metadata trailer, and the protocol completion
        // marker all arrive inside one transport chunk.
        let server = SseServer::start(vec![(frame, Duration::ZERO)]);
        let (deltas, response) = collect_stream(provider_type, &server, delimiter).await;
        assert_eq!(deltas.concat(), "同帧译文");
        assert_eq!(response.result.translated_text, "同帧译文");
        assert_eq!(response.result.explanation, "同帧说明");
        assert!(!response.result.is_partial);
        assert_eq!(response.result.warnings, [] as [std::string::String; 0]);
    }
}

#[tokio::test]
async fn illegal_utf8_sse_fails_without_retry() {
    let frame = binary_chat_delta_frame(&[0xFF, 0xFE, 0xC3, 0x28]);
    let server = SseServer::start(vec![(frame, Duration::ZERO)]);
    let config = sse_settings(ProviderType::OpenAiCompatible, &server);
    let retrying_client = ProviderClient::new(TransportLimits {
        max_retries: 2,
        retry_delay: Duration::from_millis(1),
        ..TransportLimits::default()
    })
    .expect("create retrying client");
    let mut deltas = Vec::new();
    let error = retrying_client
        .execute_stream(
            provider_for(config.provider_type).as_ref(),
            &config,
            "stream-key",
            "illegal-utf8-sse",
            &TranslationRequest::text("hello", LanguagePair::new("auto", "zh-CN")),
            Some("PGMETA_illegal_utf8_01234"),
            &CancellationToken::new(),
            |delta| deltas.push(delta.to_owned()),
        )
        .await
        .expect_err("illegal UTF-8 SSE must fail as InvalidResponse");

    assert_eq!(error.kind, ProviderErrorKind::InvalidResponse);
    assert!(!error.retryable);
    assert!(error.message.contains("UTF-8"));
    assert_eq!(server.requests().len(), 1);
    assert_eq!(deltas, [] as [std::string::String; 0]);
}

#[tokio::test]
async fn stream_exceeding_size_limit_fails_without_retry() {
    let big_delta = "x".repeat(256);
    let frame = format!(
        "data: {{\"choices\":[{{\"delta\":{{\"content\":\"{big_delta}\"}}}}]}}\n\ndata: [DONE]\n\n"
    )
    .into_bytes();
    let server = SseServer::start(vec![(frame, Duration::ZERO)]);
    let config = sse_settings(ProviderType::OpenAiCompatible, &server);
    let retrying_client = ProviderClient::new(TransportLimits {
        max_response_bytes: 32,
        max_retries: 2,
        retry_delay: Duration::from_millis(1),
        ..TransportLimits::default()
    })
    .expect("create retrying client");
    let mut deltas = Vec::new();
    let error = retrying_client
        .execute_stream(
            provider_for(config.provider_type).as_ref(),
            &config,
            "stream-key",
            "stream-over-limit",
            &TranslationRequest::text("hello", LanguagePair::new("auto", "zh-CN")),
            Some("PGMETA_over_limit_01234567"),
            &CancellationToken::new(),
            |delta| deltas.push(delta.to_owned()),
        )
        .await
        .expect_err("stream above the byte limit must fail as InvalidResponse");

    assert_eq!(error.kind, ProviderErrorKind::InvalidResponse);
    assert!(!error.retryable);
    assert!(error.message.contains("上限"));
    assert_eq!(server.requests().len(), 1);
    assert_eq!(deltas, [] as [std::string::String; 0]);
}

#[tokio::test]
async fn gemini_illegal_endpoint_fails_with_configuration_error() {
    let server = SseServer::start_multi(vec![]);
    let mut config = sse_settings(ProviderType::GeminiGenerateContent, &server);
    config.text_endpoint = "/v1beta/models/{model}:unknownMethod".to_owned();

    let err = client()
        .execute_stream(
            provider_for(config.provider_type).as_ref(),
            &config,
            "gemini-key",
            "illegal-endpoint-test",
            &TranslationRequest::text("hello", LanguagePair::new("auto", "zh-CN")),
            Some("PGMETA_illegal_endpoint_0123"),
            &CancellationToken::new(),
            |_| {},
        )
        .await
        .expect_err("illegal endpoint must fail with configuration error");
    assert_eq!(err.kind, ProviderErrorKind::Configuration);
    assert_eq!(server.requests().len(), 0);
}

#[tokio::test]
async fn empty_api_key_on_local_runtime_omits_auth_headers() {
    let payload = format!(r#"{{"choices":[{{"message":{{"content":"{STRUCTURED_RESULT}"}}}}]}}"#);
    let server = MockServer::start(vec![MockResponse::ok(payload)]);
    let config = ProviderSettings {
        api_base_url: server.base_url.clone(),
        text_model: "llama3.2".to_owned(),
        network_enabled: false,
        safe_dev_mode: true,
        ..ProviderSettings::default()
    };

    let response = client()
        .execute(
            provider_for(ProviderType::OpenAiCompatible).as_ref(),
            &config,
            "",
            "local-empty-key",
            &TranslationRequest::text("hello", LanguagePair::new("auto", "zh-CN")),
            &CancellationToken::new(),
        )
        .await
        .expect("local loopback with empty key succeeds");
    assert_eq!(response.result.translated_text, "连接测试");
    let raw_request = &server.requests()[0];
    let headers = raw_request
        .split("\r\n\r\n")
        .next()
        .unwrap_or("")
        .to_ascii_lowercase();
    assert!(
        !headers.contains("\r\nauthorization:"),
        "empty key must not emit blank Authorization header: {headers}"
    );
}

#[tokio::test]
#[allow(clippy::too_many_lines)]
async fn full_loopback_four_protocols_draft_save_reopen_test_translate_and_summary() {
    use popglot_core::{AppCore, assess_generation_policy};
    use popglot_domain::{GenerationCapabilityMode, ReasoningLevel};

    struct Case<'a> {
        kind: ProviderType,
        model: &'a str,
        level: ReasoningLevel,
        cap_mode: GenerationCapabilityMode,
        compat_model: &'a str,
        output_tokens: u32,
        json_resp: String,
        sse_resp: &'a str,
        expected_path_sub: &'a str,
    }

    let dir = std::env::temp_dir().join(format!(
        "popglot-http-loop-{}",
        std::time::SystemTime::now()
            .duration_since(std::time::UNIX_EPOCH)
            .map_or(0, |d| d.as_nanos())
    ));
    std::fs::create_dir_all(&dir).expect("isolated core dir");

    // 1. Legacy JSON without capability_mode/compatible_model_id loads cleanly.
    let legacy_json = serde_json::json!({
        "schema_version": 3,
        "provider_type": "OpenAiCompatible",
        "api_base_url": "https://api.example.com/v1",
        "text_endpoint": "/chat/completions",
        "vision_endpoint": "/chat/completions",
        "text_model": "gpt-4o",
        "vision_model": "",
        "extra_headers": {},
        "anthropic_version": "2023-06-01",
        "supports_text": true,
        "supports_vision": false,
        "network_enabled": true,
        "mode": "Auto",
        "allow_image_upload_in_auto": false,
        "safe_dev_mode": false,
        "allow_insecure_tls": false,
        "api_key_configured": true,
        "source_language": "auto",
        "target_language": "zh-CN",
        "include_explanation": true,
        "protect_code_tokens": true,
        "reasoning_level": "high"
    });
    let legacy: ProviderSettings = serde_json::from_value(legacy_json).expect("legacy parse");
    let legacy_assess = assess_generation_policy(&legacy, false);
    assert!(!legacy_assess.is_valid);
    assert!(legacy_assess.conflict_reason.is_some());

    // 2. Four protocols matrix: draft -> save -> reopen -> test_connection -> translate & summarize.
    let chat_sse = "data: {\"choices\":[{\"delta\":{\"content\":\"**Closed loop** 译文\"},\"finish_reason\":\"stop\"}]}\n\ndata: [DONE]\n\n";
    let resp_sse = "event: response.output_text.delta\ndata: {\"type\":\"response.output_text.delta\",\"delta\":\"**Closed loop** 译文\"}\n\nevent: response.completed\ndata: {\"type\":\"response.completed\",\"response\":{\"status\":\"completed\"}}\n\n";
    let ant_sse = "event: content_block_delta\ndata: {\"type\":\"content_block_delta\",\"delta\":{\"type\":\"text_delta\",\"text\":\"**Closed loop** 译文\"}}\n\nevent: message_delta\ndata: {\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"end_turn\"}}\n\nevent: message_stop\ndata: {\"type\":\"message_stop\"}\n\n";
    let gem_sse = "data: {\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"**Closed loop** 译文\"}]},\"finishReason\":\"STOP\"}]}\n\n";

    let chat_json = serde_json::json!({
        "choices": [{
            "message": { "content": r#"{"translated_text":"连接测试","transcription":"","explanation":"","protected_terms":[],"warnings":[]}"# },
            "finish_reason": "stop"
        }]
    }).to_string();
    let resp_json = serde_json::json!({
        "status": "completed",
        "output_text": r#"{"translated_text":"连接测试","transcription":"","explanation":"","protected_terms":[],"warnings":[]}"#
    }).to_string();
    let ant_json = serde_json::json!({
        "stop_reason": "end_turn",
        "content": [{ "type": "text", "text": r#"{"translated_text":"连接测试","transcription":"","explanation":"","protected_terms":[],"warnings":[]}"# }]
    }).to_string();
    let gem_json = serde_json::json!({
        "candidates": [{
            "finishReason": "STOP",
            "content": { "parts": [{ "text": r#"{"translated_text":"连接测试","transcription":"","explanation":"","protected_terms":[],"warnings":[]}"# }] }
        }]
    }).to_string();

    let server_chat = SseServer::start(vec![
        (chat_json.clone().into_bytes(), Duration::ZERO),
        (chat_sse.as_bytes().to_vec(), Duration::ZERO),
        (chat_sse.as_bytes().to_vec(), Duration::ZERO),
    ]);
    // Use individual MockServer/SseServer per protocol for crisp request capture.
    drop(server_chat);

    let cases = [
        Case {
            kind: ProviderType::OpenAiCompatible,
            model: "glm-4.7",
            level: ReasoningLevel::High,
            cap_mode: GenerationCapabilityMode::FollowModel,
            compat_model: "",
            output_tokens: 0,
            json_resp: chat_json.clone(),
            sse_resp: chat_sse,
            expected_path_sub: "/chat/completions",
        },
        Case {
            kind: ProviderType::OpenAiResponses,
            model: "openai/gpt-5",
            level: ReasoningLevel::Low,
            cap_mode: GenerationCapabilityMode::FollowModel,
            compat_model: "",
            output_tokens: 0,
            json_resp: resp_json.clone(),
            sse_resp: resp_sse,
            expected_path_sub: "/responses",
        },
        Case {
            kind: ProviderType::AnthropicMessages,
            model: "relay-claude-alias",
            level: ReasoningLevel::High,
            cap_mode: GenerationCapabilityMode::FollowModel,
            compat_model: "claude-3-7-sonnet",
            output_tokens: 12_000,
            json_resp: ant_json.clone(),
            sse_resp: ant_sse,
            expected_path_sub: "/v1/messages",
        },
        Case {
            kind: ProviderType::GeminiGenerateContent,
            model: "gemini-3-pro",
            level: ReasoningLevel::High,
            cap_mode: GenerationCapabilityMode::FollowModel,
            compat_model: "",
            output_tokens: 0,
            json_resp: gem_json.clone(),
            sse_resp: gem_sse,
            expected_path_sub: "/v1beta/models/gemini-3-pro:",
        },
    ];

    for (idx, c) in cases.iter().enumerate() {
        let non_stream = MockServer::start(vec![MockResponse::ok(c.json_resp.clone())]);
        let draft = ProviderSettings {
            provider_type: c.kind,
            api_base_url: non_stream.base_url.clone(),
            text_endpoint: c.kind.default_endpoint().to_owned(),
            vision_endpoint: c.kind.default_endpoint().to_owned(),
            text_model: c.model.to_owned(),
            reasoning_level: c.level,
            output_tokens: c.output_tokens,
            capability_mode: c.cap_mode,
            compatible_model_id: c.compat_model.to_owned(),
            network_enabled: true,
            supports_text: true,
            ..ProviderSettings::default()
        };

        let assess = assess_generation_policy(&draft, false);
        assert!(
            assess.is_valid,
            "case {idx} invalid: {:?}",
            assess.conflict_reason
        );

        let draft_resp = AppCore::test_connection_draft(
            &draft,
            "test-secret-key",
            None,
            &CancellationToken::new(),
        )
        .await
        .expect("draft test ok");
        assert!(draft_resp.diagnostics.upstream_confirmed);
        assert!(draft_resp.diagnostics.has_response_body);
        assert_eq!(draft_resp.diagnostics.model_id, c.model);

        let stream_tr_srv =
            SseServer::start(vec![(c.sse_resp.as_bytes().to_vec(), Duration::ZERO)]);
        let stream_sum_srv =
            SseServer::start(vec![(c.sse_resp.as_bytes().to_vec(), Duration::ZERO)]);
        let persisted = ProviderSettings {
            api_base_url: stream_tr_srv.base_url.clone(),
            ..draft.clone()
        };
        let sub_dir = dir.join(format!("core-{idx}"));
        let mut core = AppCore::open(&sub_dir).expect("open core");
        core.save_settings(persisted).expect("save settings");
        let reopened = AppCore::open(&sub_dir).expect("reopen core");
        assert_eq!(reopened.settings().compatible_model_id, c.compat_model);
        assert_eq!(reopened.settings().output_tokens, c.output_tokens);

        let trans = AppCore::execute_translate_text_stream_snapshot_with_preference(
            reopened.settings(),
            reopened.provider_client(),
            "test-secret-key",
            "Closed loop",
            &LanguagePair::new("en", "zh-CN"),
            &format!("loop-tr-{idx}"),
            None,
            None,
            None,
            &CancellationToken::new(),
            |_| {},
        )
        .await
        .expect("translate ok");
        assert!(!trans.result.is_partial);
        assert!(trans.diagnostics.upstream_confirmed);
        assert!(trans.diagnostics.has_response_body);

        let summary_settings = ProviderSettings {
            api_base_url: stream_sum_srv.base_url.clone(),
            ..reopened.settings().clone()
        };
        let summary = AppCore::execute_text_task_stream_snapshot(
            &summary_settings,
            reopened.provider_client(),
            "test-secret-key",
            "Closed loop",
            &LanguagePair::new("en", "zh-CN"),
            &format!("loop-sum-{idx}"),
            popglot_core::TextTask::Summarize,
            None,
            None,
            None,
            &CancellationToken::new(),
            |_| {},
        )
        .await
        .expect("summary ok");
        assert!(!summary.result.is_partial);
        assert!(summary.diagnostics.upstream_confirmed);

        let mut raw_reqs = stream_tr_srv.requests();
        raw_reqs.extend(stream_sum_srv.requests());
        assert_eq!(raw_reqs.len(), 2);
        for req in raw_reqs {
            let first_line = req.lines().next().unwrap_or("");
            assert!(first_line.contains(c.expected_path_sub), "{first_line}");
            let body: Value = serde_json::from_str(req.split("\r\n\r\n").nth(1).unwrap()).unwrap();
            if c.kind != ProviderType::GeminiGenerateContent {
                assert_eq!(
                    body["model"], c.model,
                    "raw upstream model ID must remain untouched"
                );
            }
            match c.kind {
                ProviderType::OpenAiCompatible => assert_eq!(body["thinking"]["type"], "enabled"),
                ProviderType::OpenAiResponses => assert_eq!(body["reasoning"]["effort"], "low"),
                ProviderType::AnthropicMessages => {
                    assert_eq!(body["thinking"]["budget_tokens"], 8192);
                    assert_eq!(body["max_tokens"], 12_000);
                }
                ProviderType::GeminiGenerateContent => {
                    assert_eq!(
                        body["generationConfig"]["thinkingConfig"]["thinkingLevel"],
                        "high"
                    );
                }
            }
        }
    }

    // 3. Unknown alias omits thinking on Auto and fails cleanly on High without override.
    let unknown_srv = SseServer::start(vec![(chat_sse.as_bytes().to_vec(), Duration::ZERO)]);
    let unknown_auto = ProviderSettings {
        api_base_url: unknown_srv.base_url.clone(),
        text_model: "relay/unknown-custom-v9".to_owned(),
        reasoning_level: ReasoningLevel::Auto,
        network_enabled: true,
        supports_text: true,
        ..ProviderSettings::default()
    };
    let ok = client()
        .execute_stream(
            provider_for(ProviderType::OpenAiCompatible).as_ref(),
            &unknown_auto,
            "k",
            "unk-auto",
            &TranslationRequest::text("Closed loop", LanguagePair::new("en", "zh-CN")),
            Some("PGMETA_four_0123"),
            &CancellationToken::new(),
            |_| {},
        )
        .await
        .expect("unknown alias Auto succeeds");
    assert_eq!(
        ok.diagnostics.effective_reasoning.as_deref(),
        Some("omitted/follow-service")
    );
    let req_body: Value =
        serde_json::from_str(unknown_srv.requests()[0].split("\r\n\r\n").nth(1).unwrap()).unwrap();
    assert!(req_body.get("reasoning_effort").is_none());
    assert!(req_body.get("thinking").is_none());

    let unknown_high = ProviderSettings {
        reasoning_level: ReasoningLevel::High,
        ..unknown_auto
    };
    let err = client()
        .execute_stream(
            provider_for(ProviderType::OpenAiCompatible).as_ref(),
            &unknown_high,
            "k",
            "unk-high",
            &TranslationRequest::text("Closed loop", LanguagePair::new("en", "zh-CN")),
            Some("PGMETA_four_0123"),
            &CancellationToken::new(),
            |_| {},
        )
        .await
        .expect_err("unknown alias High rejects without override");
    assert_eq!(err.kind, ProviderErrorKind::Configuration);
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
#[allow(clippy::too_many_lines)]
async fn closed_loop_matrix_reasoning_states_empty_truncated_and_latency() {
    use popglot_domain::ReasoningLevel;
    // Tests fixed text "Closed loop" across auto/low/high, normal/empty/truncated, and retry latency.
    for (level, expected_effort) in [
        (ReasoningLevel::Auto, None),
        (ReasoningLevel::Low, Some("low")),
        (ReasoningLevel::High, Some("high")),
    ] {
        let sse = "data: {\"choices\":[{\"delta\":{\"content\":\"**Closed loop**\"},\"finish_reason\":\"stop\"}]}\n\ndata: [DONE]\n\n";
        let server = SseServer::start(vec![(sse.as_bytes().to_vec(), Duration::from_millis(25))]);
        let settings = ProviderSettings {
            provider_type: ProviderType::OpenAiCompatible,
            api_base_url: server.base_url.clone(),
            text_model: "gpt-5".to_owned(),
            reasoning_level: level,
            network_enabled: true,
            supports_text: true,
            ..ProviderSettings::default()
        };
        let resp = client()
            .execute_stream(
                provider_for(ProviderType::OpenAiCompatible).as_ref(),
                &settings,
                "k",
                "cl-level",
                &TranslationRequest::text("Closed loop", LanguagePair::new("en", "zh-CN")),
                Some("PGMETA_closed_loop_012345"),
                &CancellationToken::new(),
                |_| {},
            )
            .await
            .expect("closed loop completes");
        assert!(!resp.result.is_partial);
        assert!(resp.diagnostics.has_response_body);
        assert!(resp.diagnostics.upstream_confirmed);
        assert!(resp.diagnostics.first_wire_event_ms.is_some());
        assert!(resp.diagnostics.first_delta_ms.is_some());
        let body: Value =
            serde_json::from_str(server.requests()[0].split("\r\n\r\n").nth(1).unwrap()).unwrap();
        assert_eq!(
            body.get("reasoning_effort").and_then(Value::as_str),
            expected_effort
        );
    }

    // Truncated length
    let trunc_sse = "data: {\"choices\":[{\"delta\":{\"content\":\"**Closed\"},\"finish_reason\":\"length\"}]}\n\ndata: [DONE]\n\n";
    let trunc_srv = SseServer::start(vec![(trunc_sse.as_bytes().to_vec(), Duration::ZERO)]);
    let trunc_resp = client()
        .execute_stream(
            provider_for(ProviderType::OpenAiCompatible).as_ref(),
            &sse_settings(ProviderType::OpenAiCompatible, &trunc_srv),
            "k",
            "cl-trunc",
            &TranslationRequest::text("Closed loop", LanguagePair::new("en", "zh-CN")),
            Some("PGMETA_closed_loop_trunc_012345"),
            &CancellationToken::new(),
            |_| {},
        )
        .await
        .expect("truncated returns partial");
    assert!(trunc_resp.result.is_partial);
    assert_eq!(
        trunc_resp.diagnostics.finish_reason.as_deref(),
        Some("length")
    );
    assert!(!trunc_resp.diagnostics.upstream_confirmed);

    // Empty 200 SSE response (no delta, no completion)
    let empty_srv = SseServer::start(vec![(b"data: [DONE]\n\n".to_vec(), Duration::ZERO)]);
    let empty_resp = client()
        .execute_stream(
            provider_for(ProviderType::OpenAiCompatible).as_ref(),
            &sse_settings(ProviderType::OpenAiCompatible, &empty_srv),
            "k",
            "cl-empty",
            &TranslationRequest::text("Closed loop", LanguagePair::new("en", "zh-CN")),
            Some("PGMETA_closed_loop_empty_012345"),
            &CancellationToken::new(),
            |_| {},
        )
        .await
        .expect("empty yields non-body result");
    assert_eq!(empty_resp.result.translated_text, "");
    assert!(!empty_resp.diagnostics.has_response_body);

    // Retry + latency diagnostics
    let ok_json = serde_json::json!({
        "choices": [{
            "message": { "content": r#"{"translated_text":"Closed loop","transcription":"","explanation":"","protected_terms":[],"warnings":[]}"# },
            "finish_reason": "stop"
        }]
    }).to_string();
    let retry_srv = MockServer::start(vec![
        MockResponse {
            status: 503,
            body: r#"{"error":{"message":"busy"}}"#.to_owned(),
            delay: Duration::ZERO,
        },
        MockResponse::ok(ok_json),
    ]);
    let retry_client = ProviderClient::new(TransportLimits {
        connect_timeout: Duration::from_secs(1),
        total_timeout: Duration::from_secs(3),
        stream_idle_timeout: Duration::from_secs(2),
        stream_total_timeout: Duration::from_secs(5),
        max_response_bytes: 64 * 1024,
        max_retries: 1,
        retry_delay: Duration::from_millis(25),
        accept_invalid_certs: false,
    })
    .expect("retry client");
    let retry_resp = retry_client
        .execute(
            provider_for(ProviderType::OpenAiCompatible).as_ref(),
            &ProviderSettings {
                api_base_url: retry_srv.base_url.clone(),
                text_model: "gpt-4o".to_owned(),
                network_enabled: true,
                supports_text: true,
                ..ProviderSettings::default()
            },
            "k",
            "cl-retry",
            &TranslationRequest::text("Closed loop", LanguagePair::new("en", "zh-CN")),
            &CancellationToken::new(),
        )
        .await
        .expect("retry succeeds");
    assert_eq!(retry_resp.diagnostics.attempts, 2);
    assert!(retry_resp.diagnostics.retry_delay_ms >= 15);
    assert_eq!(
        retry_resp.diagnostics.finish_reason.as_deref(),
        Some("stop")
    );
    assert!(retry_resp.diagnostics.upstream_confirmed);
}

#[tokio::test]
async fn trailer_truncation_after_delimiter_keeps_clean_completion() {
    let delimiter = "PGMETA_trailer_cut_0123456789";
    let payload = format!("这是完整译文。\n{delimiter}\n{{\"explanation\":\"截断中的说");
    let server = SseServer::start(vec![(
        format!(
            "data: {{\"choices\":[{{\"delta\":{{\"content\":{}}},\"finish_reason\":\"length\"}}]}}\n\n",
            serde_json::to_string(&payload).expect("JSON string")
        )
        .into_bytes(),
        Duration::ZERO,
    )]);
    let (deltas, response) =
        collect_stream(ProviderType::OpenAiCompatible, &server, delimiter).await;
    assert_eq!(deltas.concat(), "这是完整译文。");
    assert_eq!(response.result.translated_text, "这是完整译文。");
    assert!(
        !response.result.is_partial,
        "truncation inside optional trailer after complete body must not mark translation partial"
    );
    assert!(response.diagnostics.upstream_confirmed);
    assert!(
        response.result.warnings.is_empty(),
        "unexpected warnings after clean body completion: {:?}",
        response.result.warnings
    );
}

#[tokio::test]
async fn empty_truncation_in_adaptive_mode_retries_with_boosted_budget() {
    let delimiter = "PGMETA_empty_trunc_retry_0123";
    let ok_payload =
        format!("自动扩容后完整译文\n{delimiter}\n{{\"explanation\":\"\",\"warnings\":[]}}");
    let server = SseServer::start_multi(vec![
        SseFlow::Complete {
            content_type: "text/event-stream; charset=utf-8",
            frames: vec![(
                b"data: {\"choices\":[{\"delta\":{\"content\":\"\"},\"finish_reason\":\"length\"}]}\n\n"
                    .to_vec(),
                Duration::ZERO,
            )],
        },
        SseFlow::Complete {
            content_type: "text/event-stream; charset=utf-8",
            frames: vec![
                (
                    format!(
                        "data: {{\"choices\":[{{\"delta\":{{\"content\":{}}}}}]}}\n\n",
                        serde_json::to_string(&ok_payload).expect("JSON string")
                    )
                    .into_bytes(),
                    Duration::ZERO,
                ),
                (b"data: [DONE]\n\n".to_vec(), Duration::ZERO),
            ],
        },
    ]);
    let (deltas, response) =
        collect_stream(ProviderType::OpenAiCompatible, &server, delimiter).await;
    assert_eq!(deltas.concat(), "自动扩容后完整译文");
    assert_eq!(response.result.translated_text, "自动扩容后完整译文");
    assert!(!response.result.is_partial);
    assert_eq!(response.diagnostics.attempts, 2);

    let captured = server.requests.lock().expect("requests");
    assert_eq!(captured.len(), 2);
    let first_body: serde_json::Value =
        serde_json::from_str(captured[0].split("\r\n\r\n").nth(1).expect("first body"))
            .expect("first json");
    let second_body: serde_json::Value =
        serde_json::from_str(captured[1].split("\r\n\r\n").nth(1).expect("second body"))
            .expect("second json");
    let first_cap = first_body["max_tokens"].as_u64().expect("first max_tokens");
    let second_cap = second_body["max_tokens"]
        .as_u64()
        .expect("second max_tokens");
    assert!(
        second_cap >= 16_384 && second_cap > first_cap,
        "retry must boost max_tokens: first={first_cap}, second={second_cap}"
    );
}

#[tokio::test]
async fn stale_socket_reset_before_headers_retries_cleanly() {
    let delimiter = "PGMETA_stale_socket_retry_012";
    let ok_payload = format!("重连成功译文\n{delimiter}\n{{\"explanation\":\"\",\"warnings\":[]}}");
    let server = SseServer::start_multi(vec![
        // First connection closes immediately before returning HTTP headers
        // (simulates a stale keep-alive socket dropped by NAT/proxy/gateway).
        SseFlow::Abrupt {
            content_type: "text/event-stream; charset=utf-8",
            frames: vec![],
        },
        SseFlow::Complete {
            content_type: "text/event-stream; charset=utf-8",
            frames: vec![
                (
                    format!(
                        "data: {{\"choices\":[{{\"delta\":{{\"content\":{}}}}}]}}\n\n",
                        serde_json::to_string(&ok_payload).expect("JSON string")
                    )
                    .into_bytes(),
                    Duration::ZERO,
                ),
                (b"data: [DONE]\n\n".to_vec(), Duration::ZERO),
            ],
        },
    ]);
    let config = sse_settings(ProviderType::OpenAiCompatible, &server);
    let retry_client = ProviderClient::new(TransportLimits {
        connect_timeout: Duration::from_secs(2),
        total_timeout: Duration::from_secs(5),
        stream_idle_timeout: Duration::from_secs(3),
        stream_total_timeout: Duration::from_secs(8),
        max_response_bytes: 64 * 1024,
        max_retries: 2,
        retry_delay: Duration::from_millis(10),
        accept_invalid_certs: false,
    })
    .expect("retry client");
    let mut deltas = Vec::new();
    let response = retry_client
        .execute_stream(
            provider_for(ProviderType::OpenAiCompatible).as_ref(),
            &config,
            "local-test-key",
            "stale-retry",
            &TranslationRequest::text("Hello", LanguagePair::new("en", "zh-CN")),
            Some(delimiter),
            &CancellationToken::new(),
            |delta| deltas.push(delta.to_owned()),
        )
        .await
        .expect("stale socket drop must retry and succeed");
    assert_eq!(deltas.concat(), "重连成功译文");
    assert_eq!(response.result.translated_text, "重连成功译文");
    assert!(!response.result.is_partial);
    assert_eq!(response.diagnostics.attempts, 2);
}

fn ok_stream_frames(delimiter: &str, text: &str) -> Vec<(Vec<u8>, Duration)> {
    vec![
        (
            format!(
                "data: {{\"choices\":[{{\"delta\":{{\"content\":{}}}}}]}}\n\n",
                serde_json::to_string(&format!("{text}\n{delimiter}\n{{\"explanation\":\"ok\"}}"))
                    .expect("json string")
            )
            .into_bytes(),
            Duration::ZERO,
        ),
        (b"data: [DONE]\n\n".to_vec(), Duration::ZERO),
    ]
}

#[tokio::test]
async fn empty_sse_200_eof_before_any_translation_is_retryable_and_recovers() {
    // Critical regression: a relay that answers `200 text/event-stream` and
    // then closes the socket without a single frame used to surface as an
    // empty Partial result, so the retry loop never ran and the user saw a
    // blank translation. It must now be a retryable transport failure.
    let delimiter = "PGMETA_empty_sse_eof_012345";
    let server = SseServer::start_multi(vec![
        // Attempt 1: clean chunked termination with zero frames (HTTP 200, then EOF).
        SseFlow::Complete {
            content_type: "text/event-stream; charset=utf-8",
            frames: vec![],
        },
        // Attempt 2: a real text-first stream.
        SseFlow::Complete {
            content_type: "text/event-stream; charset=utf-8",
            frames: ok_stream_frames(delimiter, "重试后的译文"),
        },
    ]);
    let config = sse_settings(ProviderType::OpenAiCompatible, &server);
    let retry_client = ProviderClient::new(TransportLimits {
        max_retries: 2,
        retry_delay: Duration::from_millis(1),
        ..TransportLimits::default()
    })
    .expect("retry client");
    let mut deltas = Vec::new();
    let response = retry_client
        .execute_stream(
            provider_for(config.provider_type).as_ref(),
            &config,
            "stream-key",
            "empty-sse-eof",
            &TranslationRequest::text("hello", LanguagePair::new("auto", "zh-CN")),
            Some(delimiter),
            &CancellationToken::new(),
            |delta| deltas.push(delta.to_owned()),
        )
        .await
        .expect("an empty 200 SSE EOF must retry, not return a blank result");
    assert_eq!(response.diagnostics.attempts, 2);
    assert_eq!(server.requests().len(), 2);
    assert_eq!(deltas.concat(), "重试后的译文");
    assert_eq!(response.result.translated_text, "重试后的译文");
    assert!(!response.result.is_partial);
    assert!(
        response.result.warnings.is_empty(),
        "{:?}",
        response.result.warnings
    );

    // Without retry budget the same failure is reported as a retryable
    // transport error, never as an empty partial translation.
    let single = SseServer::start_multi(vec![SseFlow::Complete {
        content_type: "text/event-stream; charset=utf-8",
        frames: vec![],
    }]);
    let single_config = sse_settings(ProviderType::OpenAiCompatible, &single);
    let error = client()
        .execute_stream(
            provider_for(ProviderType::OpenAiCompatible).as_ref(),
            &single_config,
            "stream-key",
            "empty-sse-eof-single",
            &TranslationRequest::text("hello", LanguagePair::new("auto", "zh-CN")),
            Some(delimiter),
            &CancellationToken::new(),
            |_delta| {},
        )
        .await
        .expect_err("an empty 200 SSE EOF without retry budget must fail");
    assert_eq!(error.kind, ProviderErrorKind::Transport);
    assert!(
        error.retryable,
        "the failure must stay retryable for callers"
    );
    assert!(error.message.contains("提前断开"), "{error}");

    // A stream that only carries reasoning frames and then EOF is the same
    // failure: nothing visible was produced, so it must not be a blank Ok.
    let reasoning_only = SseServer::start(vec![(
        b"data: {\"choices\":[{\"delta\":{\"reasoning_content\":\"thinking...\"}}]}\n\n".to_vec(),
        Duration::ZERO,
    )]);
    let reasoning_config = sse_settings(ProviderType::OpenAiCompatible, &reasoning_only);
    let error = client()
        .execute_stream(
            provider_for(ProviderType::OpenAiCompatible).as_ref(),
            &reasoning_config,
            "stream-key",
            "reasoning-only-eof",
            &TranslationRequest::text("hello", LanguagePair::new("auto", "zh-CN")),
            Some(delimiter),
            &CancellationToken::new(),
            |_delta| {},
        )
        .await
        .expect_err("a reasoning-only stream that dies must not become a blank Ok");
    assert_eq!(error.kind, ProviderErrorKind::Transport);
    assert!(error.retryable);
}

#[tokio::test]
async fn completed_empty_stream_is_still_a_clean_result_not_a_retry() {
    // The counterpart of the fix: a provider that explicitly completes with
    // an empty body (`[DONE]` only) is a real answer, not a dropped socket.
    let delimiter = "PGMETA_completed_empty_0123";
    let server = SseServer::start(vec![(b"data: [DONE]\n\n".to_vec(), Duration::ZERO)]);
    let config = sse_settings(ProviderType::OpenAiCompatible, &server);
    let response = client()
        .execute_stream(
            provider_for(config.provider_type).as_ref(),
            &config,
            "stream-key",
            "completed-empty",
            &TranslationRequest::text("hello", LanguagePair::new("auto", "zh-CN")),
            Some(delimiter),
            &CancellationToken::new(),
            |_delta| {},
        )
        .await
        .expect("completed empty stream is a result");
    assert_eq!(response.result.translated_text, "");
    assert!(!response.result.is_partial);
    assert_eq!(response.diagnostics.attempts, 1);
    assert_eq!(server.requests().len(), 1);
}

#[tokio::test]
async fn stall_before_first_stream_event_fails_fast_and_retries() {
    // Headers arrive, then nothing: the first-event budget (not the long idle
    // budget) cuts the attempt and the failure is retryable, so the retry
    // loop moves to a fresh connection instead of hanging for two minutes.
    let delimiter = "PGMETA_first_event_stall_012";
    let server = SseServer::start_multi(vec![
        SseFlow::Complete {
            content_type: "text/event-stream; charset=utf-8",
            frames: vec![(b": ping\n\n".to_vec(), Duration::from_millis(5_000))],
        },
        SseFlow::Complete {
            content_type: "text/event-stream; charset=utf-8",
            frames: ok_stream_frames(delimiter, "首事件超时后重试成功"),
        },
    ]);
    let mut config = sse_settings(ProviderType::OpenAiCompatible, &server);
    config.text_model = "gpt-5.2".to_owned();
    config.reasoning_level = ReasoningLevel::Off;
    let retry_client = ProviderClient::new(TransportLimits {
        stream_idle_timeout: Duration::from_millis(300),
        stream_total_timeout: Duration::from_secs(20),
        max_retries: 1,
        retry_delay: Duration::from_millis(1),
        ..TransportLimits::default()
    })
    .expect("retry client");
    let started = Instant::now();
    let mut deltas = Vec::new();
    let response = retry_client
        .execute_stream(
            provider_for(config.provider_type).as_ref(),
            &config,
            "stream-key",
            "first-event-stall",
            &TranslationRequest::text("hello", LanguagePair::new("auto", "zh-CN")),
            Some(delimiter),
            &CancellationToken::new(),
            |delta| deltas.push(delta.to_owned()),
        )
        .await
        .expect("a stall before the first event must retry and succeed");
    assert_eq!(response.diagnostics.attempts, 2);
    assert_eq!(server.requests().len(), 2);
    assert_eq!(deltas.concat(), "首事件超时后重试成功");
    assert!(
        started.elapsed() < Duration::from_secs(3),
        "the stalled attempt must be cut by the short first-event budget, not the idle budget"
    );

    // Without retry budget the error is a retryable timeout naming the phase.
    let single = SseServer::start(vec![(b": ping\n\n".to_vec(), Duration::from_millis(5_000))]);
    let single_config = sse_settings(ProviderType::OpenAiCompatible, &single);
    let error = client()
        .execute_stream(
            provider_for(ProviderType::OpenAiCompatible).as_ref(),
            &single_config,
            "stream-key",
            "first-event-stall-single",
            &TranslationRequest::text("hello", LanguagePair::new("auto", "zh-CN")),
            Some(delimiter),
            &CancellationToken::new(),
            |_delta| {},
        )
        .await
        .expect_err("a silent stream must time out");
    assert_eq!(error.kind, ProviderErrorKind::Timeout);
    assert!(error.retryable);
    assert!(error.message.contains("首个流式事件"), "{error}");
}

#[tokio::test]
async fn cloudflare_edge_errors_are_retryable_server_errors() {
    // Cloudflare 520-524 mean the origin was down, timed out or unreachable:
    // transient, so they must retry like 502/503 instead of failing as a
    // generic non-retryable transport rejection.
    for status in [520u16, 521, 522, 523, 524] {
        let server = MockServer::start(vec![
            MockResponse {
                status,
                body: "<html><title>example.com | 522: Connection timed out</title></html>"
                    .to_owned(),
                delay: Duration::ZERO,
            },
            MockResponse::ok(chat_response()),
        ]);
        let config = settings(ProviderType::OpenAiCompatible, &server);
        let retrying_client = ProviderClient::new(TransportLimits {
            max_retries: 1,
            retry_delay: Duration::from_millis(1),
            ..TransportLimits::default()
        })
        .expect("retry client");
        let response = retrying_client
            .execute(
                provider_for(config.provider_type).as_ref(),
                &config,
                "local-test-key",
                "cf-edge-retry",
                &TranslationRequest::text("test", LanguagePair::new("auto", "zh-CN")),
                &CancellationToken::new(),
            )
            .await
            .unwrap_or_else(|error| panic!("HTTP {status} must retry and succeed, got {error:?}"));
        assert_eq!(response.diagnostics.attempts, 2, "HTTP {status}");
        assert_eq!(server.requests().len(), 2, "HTTP {status}");
    }

    // Exhausted retries still report the classified, retryable server error.
    let single = MockServer::start(vec![MockResponse {
        status: 524,
        body: String::new(),
        delay: Duration::ZERO,
    }]);
    let config = settings(ProviderType::OpenAiCompatible, &single);
    let error = client()
        .execute(
            provider_for(config.provider_type).as_ref(),
            &config,
            "local-test-key",
            "cf-edge-exhausted",
            &TranslationRequest::text("test", LanguagePair::new("auto", "zh-CN")),
            &CancellationToken::new(),
        )
        .await
        .expect_err("524 without retry budget must fail");
    assert_eq!(error.kind, ProviderErrorKind::Server);
    assert!(error.retryable);
    assert_eq!(error.status_code, Some(524));
}
