//! Cross-platform `PopGlot` application core.
//!
//! The host shell supplies a configuration directory and platform services.
//! This crate never discovers Windows folders, invokes Win32, or performs a
//! network request implicitly.

pub mod benchmark;
mod generation_policy;
pub mod prompt_store;
pub mod provider;
pub mod provider_sdk;
pub mod sse;
pub mod streaming;
pub mod text_job;
pub mod transport_pool;

pub use benchmark::{
    BenchmarkFixtureItem, BenchmarkItemResult, BenchmarkSafetyError, BenchmarkSubset,
    LiveBenchmarkConfig, LiveBenchmarkReport, LiveBenchmarkSafetyFlags, MockBenchmarkExecutor,
    RealProviderClientExecutor, compute_endpoint_fingerprint, generate_dry_run_report,
    load_benchmark_fixtures, resolve_benchmark_api_key, resolve_benchmark_api_key_with_lookup,
    run_live_benchmark, sanitize_error_string,
};
pub use generation_policy::{GenerationPolicyAssessment, assess_generation_policy};
pub use prompt_store::{PromptConfig, PromptStore, PromptStoreError};
pub use provider::{
    STREAM_PROMPT_VERSION, StreamPrompt, StreamPromptBuilder, StreamPromptError, TextTask,
};
pub use streaming::{
    StreamingTokenRestorer, TextFirstAssembler, TextFirstResult, TranslationMetadata,
};

use popglot_domain::{
    LanguagePair, NetworkProxyConfig, ProviderSettings, RoutingContext, RoutingDecision,
    TranslationMode, effective_proxy_for, protect_tokens, restore_tokens, select_route,
    validate_proxy_config,
};
use std::fs::{self, File};
use std::io::Write;
use std::path::{Path, PathBuf};
use std::sync::OnceLock;
use std::sync::atomic::{AtomicU64, Ordering};
use tokio_util::sync::CancellationToken;

use provider::{
    ImageInput, ProviderClient, ProviderError, ProviderErrorKind, TranslationRequest,
    TranslationResponse, TransportLimits, provider_for, validate_provider_settings,
};

const SETTINGS_FILE: &str = "provider-settings.json";
const MAX_SOURCE_BYTES: usize = 256 * 1024;
static REQUEST_SEQUENCE: AtomicU64 = AtomicU64::new(1);
static TEMP_FILE_SEQUENCE: AtomicU64 = AtomicU64::new(1);

pub(crate) fn write_atomic_with_backup(
    path: &Path,
    backup_path: Option<&Path>,
    bytes: &[u8],
) -> std::io::Result<()> {
    let seq = TEMP_FILE_SEQUENCE.fetch_add(1, Ordering::Relaxed);
    let pid = std::process::id();
    let file_name = path
        .file_name()
        .and_then(|name| name.to_str())
        .unwrap_or("popglot");
    let temp_path = path.with_file_name(format!("{file_name}.tmp.{pid}.{seq}"));

    let write_result = (|| -> std::io::Result<()> {
        let mut file = File::create(&temp_path)?;
        file.write_all(bytes)?;
        file.sync_all()?;
        drop(file);

        if let Some(bak) = backup_path
            && path.exists()
        {
            let _ = fs::copy(path, bak);
        }

        let mut last_err = None;
        for attempt in 0..3_u64 {
            match fs::rename(&temp_path, path) {
                Ok(()) => return Ok(()),
                Err(err)
                    if err.kind() == std::io::ErrorKind::PermissionDenied
                        || matches!(err.raw_os_error(), Some(5 | 32)) =>
                {
                    last_err = Some(err);
                    std::thread::sleep(std::time::Duration::from_millis(20 * (attempt + 1)));
                }
                Err(err) => return Err(err),
            }
        }
        Err(last_err.unwrap_or_else(|| std::io::Error::other("atomic replace failed")))
    })();

    if write_result.is_err() {
        let _ = fs::remove_file(&temp_path);
    }
    write_result
}

#[derive(Debug)]
pub struct AppCore {
    settings_path: PathBuf,
    settings: ProviderSettings,
    proxy_config: NetworkProxyConfig,
    prompt_store: PromptStore,
    provider_client: OnceLock<ProviderClient>,
    startup_notice: Option<String>,
}

impl AppCore {
    /// Opens an application core rooted at a shell-provided configuration directory.
    ///
    /// # Errors
    ///
    /// Returns [`CoreError`] when the directory cannot be created or existing
    /// settings cannot be read. Corrupt JSON files are backed up safely with a
    /// timestamp suffix so user data is never lost.
    pub fn open(config_directory: impl AsRef<Path>) -> Result<Self, CoreError> {
        Self::open_with_proxy(config_directory, &NetworkProxyConfig::default())
    }

    /// Opens an application core with an explicit initial network proxy policy.
    ///
    /// # Errors
    ///
    /// Returns [`CoreError`] when the directory cannot be created, existing
    /// settings cannot be read, or the proxy configuration is invalid.
    pub fn open_with_proxy(
        config_directory: impl AsRef<Path>,
        proxy_config: &NetworkProxyConfig,
    ) -> Result<Self, CoreError> {
        let proxy_config = validate_proxy_config(proxy_config)
            .map_err(|e| ProviderError::new(ProviderErrorKind::Configuration, e.to_string()))?;
        let directory = config_directory.as_ref();
        fs::create_dir_all(directory)?;
        let settings_path = directory.join(SETTINGS_FILE);
        let mut startup_notice = None;
        let settings = if settings_path.exists() {
            let bytes = fs::read(&settings_path)?;
            let loaded = String::from_utf8(bytes)
                .ok()
                .and_then(|json| serde_json::from_str::<ProviderSettings>(&json).ok());
            if let Some(loaded) = loaded {
                loaded
            } else {
                let timestamp = std::time::SystemTime::now()
                    .duration_since(std::time::UNIX_EPOCH)
                    .map_or(0, |d| d.as_secs());
                let corrupt_name = format!("provider-settings.corrupt-{timestamp}.json");
                let corrupt_path = directory.join(&corrupt_name);
                let _ = fs::rename(&settings_path, &corrupt_path);
                tracing::warn!(
                    "Corrupted provider settings backed up to {:?}",
                    corrupt_path
                );
                // The shell surfaces this so a silent-looking reset is never
                // mistaken for the user's own configuration.
                startup_notice = Some(format!(
                    "provider-settings.json 无法解析，已重置为默认设置；原文件保留为 {corrupt_name}，可从中恢复你的配置。"
                ));
                ProviderSettings::default()
            }
        } else {
            ProviderSettings::default()
        };
        let effective_proxy = Self::resolve_effective_proxy(&settings, &proxy_config)
            .unwrap_or_else(|_| NetworkProxyConfig::direct());
        ProviderClient::validate_proxy_transport(&effective_proxy)?;
        let prompt_store =
            PromptStore::open(directory).map_err(|e| std::io::Error::other(e.to_string()))?;
        Ok(Self {
            settings_path,
            settings,
            proxy_config,
            prompt_store,
            provider_client: OnceLock::new(),
            startup_notice,
        })
    }

    fn build_provider_client(&self) -> Result<ProviderClient, ProviderError> {
        let effective_proxy = Self::resolve_effective_proxy(&self.settings, &self.proxy_config)
            .unwrap_or_else(|_| NetworkProxyConfig::direct());
        ProviderClient::new_with_proxy(Self::limits_for(&self.settings), &effective_proxy)
    }

    fn resolve_effective_proxy(
        settings: &ProviderSettings,
        fallback_proxy: &NetworkProxyConfig,
    ) -> Result<NetworkProxyConfig, ProviderError> {
        let candidate = settings.proxy.as_ref().unwrap_or(fallback_proxy);
        effective_proxy_for(&settings.api_base_url, candidate)
            .map_err(|e| ProviderError::new(ProviderErrorKind::Configuration, e.to_string()))
    }

    #[must_use]
    pub fn limits_for(settings: &ProviderSettings) -> TransportLimits {
        TransportLimits {
            accept_invalid_certs: settings.allow_insecure_tls,
            ..TransportLimits::default()
        }
    }

    #[must_use]
    pub fn settings(&self) -> &ProviderSettings {
        &self.settings
    }

    #[must_use]
    pub fn proxy_config(&self) -> &NetworkProxyConfig {
        &self.proxy_config
    }

    /// Returns the active HTTP transport client, building it lazily on first
    /// use so startup and idle tray sessions avoid allocating TLS roots and
    /// connection pools until a network call actually occurs.
    ///
    /// # Panics
    ///
    /// Panics only if `reqwest` cannot initialize even a default TLS client.
    #[must_use]
    pub fn provider_client(&self) -> &ProviderClient {
        self.provider_client.get_or_init(|| {
            self.build_provider_client().unwrap_or_else(|_| {
                ProviderClient::new(Self::limits_for(&self.settings))
                    .expect("fallback direct ProviderClient initialization must succeed")
            })
        })
    }

    /// Drops the lazily initialized HTTP client and its underlying connection
    /// pool while parked idle in the tray. Returns `true` if a client was
    /// initialized and released.
    pub fn trim_idle_resources(&mut self) -> bool {
        let had_client = self.provider_client.get().is_some();
        if had_client {
            self.provider_client = OnceLock::new();
        }
        had_client
    }

    /// Returns a provider client matching `settings.vision_provider` when a
    /// dedicated vision endpoint overrides TLS or proxy settings; otherwise
    /// clones the shared text client.
    ///
    /// # Errors
    ///
    /// Returns [`ProviderError`] if constructing a dedicated vision client fails.
    pub fn vision_provider_client(&self) -> Result<ProviderClient, ProviderError> {
        let Some(vision) = &self.settings.vision_provider else {
            return Ok(self.provider_client().clone());
        };
        let vision_settings = self.settings.with_vision_provider(vision);
        let text_effective = Self::resolve_effective_proxy(&self.settings, &self.proxy_config)
            .unwrap_or_else(|_| NetworkProxyConfig::direct());
        let vision_effective = Self::resolve_effective_proxy(&vision_settings, &self.proxy_config)?;
        if vision_settings.allow_insecure_tls != self.settings.allow_insecure_tls
            || vision_effective != text_effective
        {
            ProviderClient::new_with_proxy(Self::limits_for(&vision_settings), &vision_effective)
        } else {
            Ok(self.provider_client().clone())
        }
    }

    /// Updates the core's network proxy configuration and invalidates any
    /// cached HTTP client so changes take effect immediately on the next
    /// request without eagerly allocating a new pool when idle.
    ///
    /// # Errors
    ///
    /// Returns [`CoreError`] when the proxy configuration is invalid.
    pub fn set_network_proxy(
        &mut self,
        proxy_config: &NetworkProxyConfig,
    ) -> Result<(), CoreError> {
        let normalized = validate_proxy_config(proxy_config)
            .map_err(|e| ProviderError::new(ProviderErrorKind::Configuration, e.to_string()))?;
        let effective = Self::resolve_effective_proxy(&self.settings, &normalized)?;
        ProviderClient::validate_proxy_transport(&effective)?;
        if normalized == self.proxy_config {
            return Ok(());
        }
        self.proxy_config = normalized;
        self.provider_client = OnceLock::new();
        Ok(())
    }

    /// Returns and clears the one-shot startup notice (e.g. corrupted settings
    /// were backed up), so the shell can tell the user what happened.
    pub fn take_startup_notice(&mut self) -> Option<String> {
        let notices = [
            self.startup_notice.take(),
            self.prompt_store.take_startup_notice(),
        ]
        .into_iter()
        .flatten()
        .collect::<Vec<_>>();
        (!notices.is_empty()).then(|| notices.join("\n"))
    }

    #[must_use]
    pub fn prompt_store(&self) -> &PromptStore {
        &self.prompt_store
    }

    pub fn prompt_store_mut(&mut self) -> &mut PromptStore {
        &mut self.prompt_store
    }

    /// Validates and atomically persists non-secret provider settings.
    ///
    /// Writes to a temporary file, flushes to disk, backs up the previous version,
    /// and performs an atomic replace so process interruption never corrupts the configuration.
    ///
    /// # Errors
    ///
    /// Returns [`CoreError`] for invalid endpoints or an unsuccessful file write.
    pub fn save_settings(&mut self, settings: ProviderSettings) -> Result<(), CoreError> {
        validate_settings(&settings)?;
        validate_provider_settings(&settings)?;
        let json = serde_json::to_string_pretty(&settings)?;
        let prev_effective = Self::resolve_effective_proxy(&self.settings, &self.proxy_config)
            .unwrap_or_else(|_| NetworkProxyConfig::direct());
        let next_effective = Self::resolve_effective_proxy(&settings, &self.proxy_config)?;
        // Validate transport/proxy before any disk write so a failure leaves
        // settings untouched on both memory and disk; drop any cached client
        // afterward so it rebuilds lazily on the next request.
        let transport_changed = settings.allow_insecure_tls != self.settings.allow_insecure_tls
            || next_effective != prev_effective;
        if transport_changed {
            ProviderClient::validate_proxy_transport(&next_effective)?;
        }

        let bak_path = self.settings_path.with_extension("bak");
        write_atomic_with_backup(&self.settings_path, Some(&bak_path), json.as_bytes())?;

        if transport_changed {
            self.provider_client = OnceLock::new();
        }
        self.settings = settings;
        Ok(())
    }

    /// Explains which screenshot pipeline the current settings would choose.
    ///
    /// The shell asks before capturing so that routing lives in one place
    /// instead of being re-derived by each platform front-end.
    #[must_use]
    pub fn plan_screenshot_route(
        &self,
        local_ocr_available: bool,
        credential_present: bool,
    ) -> RoutingDecision {
        select_route(&RoutingContext::from_settings(
            &self.settings,
            local_ocr_available,
            credential_present,
        ))
    }

    /// Sends a minimal text-only connection test using active settings.
    ///
    /// # Errors
    ///
    /// Returns [`ProviderError`] for transport or configuration failures.
    pub async fn test_connection(
        &self,
        api_key: &str,
        cancellation: &CancellationToken,
    ) -> Result<TranslationResponse, ProviderError> {
        let request_id = format!(
            "connection-test-{}",
            REQUEST_SEQUENCE.fetch_add(1, Ordering::Relaxed)
        );
        Self::execute_test_connection_snapshot(
            &self.settings,
            self.provider_client(),
            api_key,
            &request_id,
            cancellation,
        )
        .await
    }

    /// Tests connection using an in-memory draft configuration.
    ///
    /// Does not mutate the active core settings, change the stored credential,
    /// or write to disk.
    ///
    /// # Errors
    ///
    /// Returns [`ProviderError`] for invalid draft settings or transport failures.
    pub async fn test_connection_draft(
        draft_settings: &ProviderSettings,
        api_key: &str,
        request_id: Option<&str>,
        cancellation: &CancellationToken,
    ) -> Result<TranslationResponse, ProviderError> {
        let fallback = NetworkProxyConfig::direct();
        let proxy = draft_settings.proxy.as_ref().unwrap_or(&fallback);
        Self::test_connection_draft_with_proxy(
            draft_settings,
            proxy,
            api_key,
            request_id,
            cancellation,
        )
        .await
    }

    /// Tests connection using an in-memory draft configuration and an explicit
    /// proxy policy.
    ///
    /// # Errors
    ///
    /// Returns [`ProviderError`] for invalid draft settings, invalid proxy
    /// configuration, or transport failures.
    pub async fn test_connection_draft_with_proxy(
        draft_settings: &ProviderSettings,
        proxy: &NetworkProxyConfig,
        api_key: &str,
        request_id: Option<&str>,
        cancellation: &CancellationToken,
    ) -> Result<TranslationResponse, ProviderError> {
        validate_settings(draft_settings)
            .map_err(|e| ProviderError::new(ProviderErrorKind::Configuration, e.to_string()))?;
        validate_provider_settings(draft_settings)?;
        let effective = Self::resolve_effective_proxy(draft_settings, proxy)?;
        // P04: the draft connection test rides the pooled transport (same
        // origin/limits/proxy key as the draft execution paths) instead of
        // paying TCP + TLS setup per click.
        let client = crate::transport_pool::pooled_client_with_proxy(
            &draft_settings.api_base_url,
            &Self::limits_for(draft_settings),
            &effective,
        )?;
        let generated_id = format!(
            "connection-draft-{}",
            REQUEST_SEQUENCE.fetch_add(1, Ordering::Relaxed)
        );
        let req_id = request_id.unwrap_or(&generated_id);
        Self::execute_test_connection_snapshot(
            draft_settings,
            &client,
            api_key,
            req_id,
            cancellation,
        )
        .await
    }

    async fn execute_test_connection_snapshot(
        settings: &ProviderSettings,
        client: &ProviderClient,
        api_key: &str,
        request_id: &str,
        cancellation: &CancellationToken,
    ) -> Result<TranslationResponse, ProviderError> {
        let provider = provider_for(settings.provider_type);
        let request = TranslationRequest::text(
            "Connection test",
            LanguagePair::new("en", &settings.target_language),
        )
        .with_explanation(false);
        client
            .execute(
                provider.as_ref(),
                settings,
                api_key,
                request_id,
                &request,
                cancellation,
            )
            .await
    }

    /// Translates user-selected text through the configured Provider.
    ///
    /// # Errors
    ///
    /// Returns a classified Provider error for invalid text, privacy gates,
    /// cancellation, transport failures, or invalid model output.
    pub async fn translate_text(
        &self,
        api_key: &str,
        source: &str,
        languages: &LanguagePair,
        cancellation: &CancellationToken,
    ) -> Result<TranslationResponse, ProviderError> {
        let request_id = format!(
            "translation-{}",
            REQUEST_SEQUENCE.fetch_add(1, Ordering::Relaxed)
        );
        Self::execute_translate_text_snapshot(
            &self.settings,
            self.provider_client(),
            api_key,
            source,
            languages,
            &request_id,
            cancellation,
        )
        .await
    }

    /// Translates selected text through the text-first streaming protocol.
    /// The callback receives protected tokens already restored and the final
    /// response always equals the concatenation of visible deltas.
    ///
    /// # Errors
    ///
    /// Returns a classified Provider error for invalid source text, privacy
    /// gates, cancellation, transport, or stream protocol failures.
    pub async fn translate_text_stream<F>(
        &self,
        api_key: &str,
        source: &str,
        languages: &LanguagePair,
        cancellation: &CancellationToken,
        on_delta: F,
    ) -> Result<TranslationResponse, ProviderError>
    where
        F: FnMut(&str),
    {
        let request_id = format!(
            "translation-{}",
            REQUEST_SEQUENCE.fetch_add(1, Ordering::Relaxed)
        );
        Self::execute_translate_text_stream_snapshot(
            &self.settings,
            self.provider_client(),
            api_key,
            source,
            languages,
            &request_id,
            cancellation,
            on_delta,
        )
        .await
    }

    /// Executes a text-first stream with template/preference snapshot data.
    ///
    /// # Errors
    ///
    /// Returns a classified error for invalid source text, provider failures,
    /// cancellation, or text-first stream protocol failures.
    #[allow(clippy::too_many_arguments)]
    pub async fn execute_translate_text_stream_snapshot_with_preference<F>(
        settings: &ProviderSettings,
        client: &ProviderClient,
        api_key: &str,
        source: &str,
        languages: &LanguagePair,
        request_id: &str,
        preference: Option<&str>,
        template_id: Option<&str>,
        template_revision: Option<u64>,
        cancellation: &CancellationToken,
        mut on_delta: F,
    ) -> Result<TranslationResponse, ProviderError>
    where
        F: FnMut(&str),
    {
        let source = source.trim();
        if source.is_empty() || source.len() > MAX_SOURCE_BYTES {
            return Err(ProviderError::new(
                ProviderErrorKind::Configuration,
                format!(
                    "选中文本必须大于 0 且不超过 {} KiB。",
                    MAX_SOURCE_BYTES / 1024
                ),
            ));
        }
        let provider = provider_for(settings.provider_type);
        if !settings.protect_code_tokens {
            let mut request = TranslationRequest::text(source, languages.clone())
                .with_explanation(settings.include_explanation);
            if let Some(pref) = preference {
                request = request.with_preference(pref);
            }
            if let (Some(t_id), Some(rev)) = (template_id, template_revision) {
                request = request.with_template_snapshot(t_id, rev);
            }
            return client
                .execute_stream(
                    provider.as_ref(),
                    settings,
                    api_key,
                    request_id,
                    &request,
                    None,
                    cancellation,
                    on_delta,
                )
                .await;
        }
        let protected = protect_tokens(source);
        let mut request = TranslationRequest::text(protected.sanitized_text, languages.clone())
            .with_explanation(settings.include_explanation);
        if let Some(pref) = preference {
            request = request.with_preference(pref);
        }
        if let (Some(t_id), Some(rev)) = (template_id, template_revision) {
            request = request.with_template_snapshot(t_id, rev);
        }
        let mut restorer = StreamingTokenRestorer::new(&protected.tokens);
        let stream_result = client
            .execute_stream(
                provider.as_ref(),
                settings,
                api_key,
                request_id,
                &request,
                None,
                cancellation,
                |delta| {
                    let visible = restorer.push(delta);
                    if !visible.is_empty() {
                        on_delta(&visible);
                    }
                },
            )
            .await;
        // Do not flush buffered data after cancellation: an FFI callback may
        // have cancelled its request while processing the preceding delta.
        if cancellation.is_cancelled() {
            return Err(ProviderError::new(
                ProviderErrorKind::Cancelled,
                "翻译请求已取消。",
            ));
        }
        let tail = restorer.finish_delta();
        if !tail.is_empty() {
            on_delta(&tail);
        }
        let restoration = restorer.finish();
        let mut response = stream_result?;
        Self::apply_restoration(&mut response, &protected.tokens, restoration);
        Ok(response)
    }

    /// Executes a text-first stream through an immutable settings snapshot.
    ///
    /// `on_delta` is called synchronously by the provider stream task. It must
    /// return promptly; callers that bridge it to a UI must copy data and queue
    /// it rather than block this network task.
    ///
    /// # Errors
    ///
    /// Returns a classified error for invalid source text, provider failures,
    /// cancellation, or text-first stream protocol failures.
    #[allow(clippy::too_many_arguments)]
    pub async fn execute_translate_text_stream_snapshot<F>(
        settings: &ProviderSettings,
        client: &ProviderClient,
        api_key: &str,
        source: &str,
        languages: &LanguagePair,
        request_id: &str,
        cancellation: &CancellationToken,
        on_delta: F,
    ) -> Result<TranslationResponse, ProviderError>
    where
        F: FnMut(&str),
    {
        Self::execute_translate_text_stream_snapshot_with_preference(
            settings,
            client,
            api_key,
            source,
            languages,
            request_id,
            None,
            None,
            None,
            cancellation,
            on_delta,
        )
        .await
    }

    /// Runs a reading task through the text-first stream protocol so the
    /// shell can paint the body while it is still being generated.
    ///
    /// Uses the task's concise reading instructions and output budget with the
    /// shared text-first body/metadata protocol.
    ///
    /// # Errors
    ///
    /// Returns a classified provider error for invalid input, configuration,
    /// cancellation, transport failure, or stream protocol failures.
    #[allow(clippy::too_many_arguments)]
    pub async fn execute_text_task_stream_snapshot<F>(
        settings: &ProviderSettings,
        client: &ProviderClient,
        api_key: &str,
        source: &str,
        languages: &LanguagePair,
        request_id: &str,
        task: TextTask,
        preference: Option<&str>,
        template_id: Option<&str>,
        template_revision: Option<u64>,
        cancellation: &CancellationToken,
        on_delta: F,
    ) -> Result<TranslationResponse, ProviderError>
    where
        F: FnMut(&str),
    {
        let source = source.trim();
        if source.is_empty() || source.len() > MAX_SOURCE_BYTES {
            return Err(ProviderError::new(
                ProviderErrorKind::Configuration,
                format!(
                    "处理文本必须大于 0 且不超过 {} KiB。",
                    MAX_SOURCE_BYTES / 1024
                ),
            ));
        }
        if task == TextTask::Translate {
            return Self::execute_translate_text_stream_snapshot_with_preference(
                settings,
                client,
                api_key,
                source,
                languages,
                request_id,
                preference,
                template_id,
                template_revision,
                cancellation,
                on_delta,
            )
            .await;
        }
        let provider = provider_for(settings.provider_type);
        let mut request = TranslationRequest::text(source, languages.clone())
            .with_task(task)
            .with_explanation(task == TextTask::Explain);
        if let Some(preference) = preference {
            request = request.with_preference(preference);
        }
        if let (Some(template_id), Some(revision)) = (template_id, template_revision) {
            request = request.with_template_snapshot(template_id, revision);
        }
        client
            .execute_stream(
                provider.as_ref(),
                settings,
                api_key,
                request_id,
                &request,
                None,
                cancellation,
                on_delta,
            )
            .await
    }

    /// Applies exactly-once restoration to a finished translation: the restored
    /// text and protected terms always land; dropped, duplicated or unknown
    /// placeholders mark the result partial with an explanatory warning each.
    fn apply_restoration(
        response: &mut TranslationResponse,
        tokens: &[popglot_domain::ProtectedToken],
        restoration: popglot_domain::RestoredText,
    ) {
        response.result.translated_text = restoration.text;
        response.result.protected_terms =
            tokens.iter().map(|token| token.original.clone()).collect();
        if !restoration.dropped_terms.is_empty() {
            response.result.is_partial = true;
            response.result.warnings.push(format!(
                "模型未在译文中保留这些代码元素：{}",
                restoration.dropped_terms.join("、")
            ));
        }
        if !restoration.duplicated_terms.is_empty() {
            response.result.is_partial = true;
            response.result.warnings.push(format!(
                "这些占位符在译文中重复出现，结果不完整：{}",
                restoration.duplicated_terms.join("、")
            ));
        }
        if !restoration.unknown_placeholders.is_empty() {
            response.result.is_partial = true;
            response.result.warnings.push(format!(
                "译文中出现了本请求未发出的占位符：{}",
                restoration.unknown_placeholders.join("、")
            ));
        }
    }

    /// Executes a lock-free text translation with template/preference snapshot data.
    ///
    /// # Errors
    ///
    /// Returns a classified error for invalid source text, provider failures,
    /// cancellation, or invalid model output.
    #[allow(clippy::too_many_arguments)]
    pub async fn execute_translate_text_snapshot_with_preference(
        settings: &ProviderSettings,
        client: &ProviderClient,
        api_key: &str,
        source: &str,
        languages: &LanguagePair,
        request_id: &str,
        preference: Option<&str>,
        template_id: Option<&str>,
        template_revision: Option<u64>,
        cancellation: &CancellationToken,
    ) -> Result<TranslationResponse, ProviderError> {
        let source = source.trim();
        if source.is_empty() || source.len() > MAX_SOURCE_BYTES {
            return Err(ProviderError::new(
                ProviderErrorKind::Configuration,
                format!(
                    "选中文本必须大于 0 且不超过 {} KiB。",
                    MAX_SOURCE_BYTES / 1024
                ),
            ));
        }

        if !settings.protect_code_tokens {
            let provider = provider_for(settings.provider_type);
            let mut request = TranslationRequest::text(source, languages.clone())
                .with_explanation(settings.include_explanation);
            if let Some(pref) = preference {
                request = request.with_preference(pref);
            }
            if let (Some(t_id), Some(rev)) = (template_id, template_revision) {
                request = request.with_template_snapshot(t_id, rev);
            }
            return client
                .execute(
                    provider.as_ref(),
                    settings,
                    api_key,
                    request_id,
                    &request,
                    cancellation,
                )
                .await;
        }

        let protected = protect_tokens(source);
        let provider = provider_for(settings.provider_type);
        let mut request = TranslationRequest::text(protected.sanitized_text, languages.clone())
            .with_explanation(settings.include_explanation);
        if let Some(pref) = preference {
            request = request.with_preference(pref);
        }
        if let (Some(t_id), Some(rev)) = (template_id, template_revision) {
            request = request.with_template_snapshot(t_id, rev);
        }
        let mut response = client
            .execute(
                provider.as_ref(),
                settings,
                api_key,
                request_id,
                &request,
                cancellation,
            )
            .await?;

        if !protected.tokens.is_empty() {
            let restored = restore_tokens(&response.result.translated_text, &protected.tokens);
            Self::apply_restoration(&mut response, &protected.tokens, restored);
        }
        Ok(response)
    }

    /// Pure lock-free text translation snapshot execution.
    ///
    /// # Errors
    ///
    /// Returns [`ProviderError`] for transport or parsing failures.
    #[allow(clippy::too_many_arguments)]
    pub async fn execute_translate_text_snapshot(
        settings: &ProviderSettings,
        client: &ProviderClient,
        api_key: &str,
        source: &str,
        languages: &LanguagePair,
        request_id: &str,
        cancellation: &CancellationToken,
    ) -> Result<TranslationResponse, ProviderError> {
        Self::execute_translate_text_snapshot_with_preference(
            settings,
            client,
            api_key,
            source,
            languages,
            request_id,
            None,
            None,
            None,
            cancellation,
        )
        .await
    }

    /// Translates one captured screenshot through the configured vision Provider.
    ///
    /// # Errors
    ///
    /// Returns [`ProviderError`] for transport or parsing failures.
    pub async fn translate_vision(
        &self,
        api_key: &str,
        media_type: &str,
        image: Vec<u8>,
        languages: &LanguagePair,
        cancellation: &CancellationToken,
    ) -> Result<TranslationResponse, ProviderError> {
        let request_id = format!(
            "translation-{}",
            REQUEST_SEQUENCE.fetch_add(1, Ordering::Relaxed)
        );
        let active_client = self.vision_provider_client()?;
        Self::execute_translate_vision_snapshot(
            &self.settings,
            &active_client,
            api_key,
            // No separate vision key on the legacy in-core path: without a
            // dedicated vision provider the text key authenticates both.
            "",
            media_type,
            image,
            languages,
            &request_id,
            cancellation,
        )
        .await
    }

    /// Pure lock-free vision translation snapshot execution.
    ///
    /// # Errors
    ///
    /// Returns [`ProviderError`] for transport or parsing failures.
    #[allow(clippy::too_many_arguments)]
    pub async fn execute_translate_vision_snapshot(
        settings: &ProviderSettings,
        client: &ProviderClient,
        api_key: &str,
        vision_api_key: &str,
        media_type: &str,
        image: Vec<u8>,
        languages: &LanguagePair,
        request_id: &str,
        cancellation: &CancellationToken,
    ) -> Result<TranslationResponse, ProviderError> {
        Self::execute_translate_vision_snapshot_with_preference(
            settings,
            client,
            api_key,
            vision_api_key,
            media_type,
            image,
            languages,
            request_id,
            None,
            None,
            None,
            cancellation,
        )
        .await
    }

    /// Executes a vision translation with template/preference snapshot data.
    ///
    /// # Errors
    ///
    /// Returns a classified error for prohibited image uploads, invalid image
    /// input, provider failures, or cancellation.
    #[allow(clippy::too_many_arguments)]
    pub async fn execute_translate_vision_snapshot_with_preference(
        settings: &ProviderSettings,
        client: &ProviderClient,
        api_key: &str,
        vision_api_key: &str,
        media_type: &str,
        image: Vec<u8>,
        languages: &LanguagePair,
        request_id: &str,
        preference: Option<&str>,
        template_id: Option<&str>,
        template_revision: Option<u64>,
        cancellation: &CancellationToken,
    ) -> Result<TranslationResponse, ProviderError> {
        if settings.mode == TranslationMode::LocalOcr {
            return Err(ProviderError::new(
                ProviderErrorKind::UnsupportedInput,
                "当前模式为本地 OCR，截图不应上传；请由外壳使用本地 OCR 后翻译文字。",
            ));
        }
        // A dedicated vision provider replaces the text provider's connection
        // details wholesale - base URL, protocol, endpoint, model, headers -
        // and is authenticated with its own key, never the text key.
        let (effective_settings, effective_key) =
            resolve_vision_runtime(settings, api_key, vision_api_key);

        // The upload consent protects images leaving the device. A loopback
        // vision provider still receives the image, but it remains local and
        // must work in Network Off / Safe Mode.
        if !effective_settings.allow_image_upload_in_auto
            && !effective_settings.targets_local_runtime()
        {
            return Err(ProviderError::new(
                ProviderErrorKind::NetworkDisabled,
                "隐私设置未授权上传截图；未发送图片。可在设置中勾选“允许截图上传”，或使用本地 OCR 模式。",
            ));
        }

        let provider = provider_for(effective_settings.provider_type);
        let mut request = TranslationRequest::vision(
            ImageInput::Bytes {
                media_type: media_type.to_owned(),
                data: image,
            },
            languages.clone(),
        )
        .with_explanation(effective_settings.include_explanation);
        if let Some(pref) = preference {
            request = request.with_preference(pref);
        }
        if let (Some(t_id), Some(rev)) = (template_id, template_revision) {
            request = request.with_template_snapshot(t_id, rev);
        }
        client
            .execute(
                provider.as_ref(),
                &effective_settings,
                &effective_key,
                request_id,
                &request,
                cancellation,
            )
            .await
    }

    /// Executes a vision text-first stream with template/preference snapshot data.
    ///
    /// # Errors
    ///
    /// Returns a classified error for prohibited image uploads, invalid image
    /// input, provider failures, cancellation, or stream protocol failures.
    #[allow(clippy::too_many_arguments)]
    pub async fn execute_translate_vision_stream_snapshot_with_preference<F>(
        settings: &ProviderSettings,
        client: &ProviderClient,
        api_key: &str,
        vision_api_key: &str,
        media_type: &str,
        image: Vec<u8>,
        languages: &LanguagePair,
        request_id: &str,
        preference: Option<&str>,
        template_id: Option<&str>,
        template_revision: Option<u64>,
        cancellation: &CancellationToken,
        on_delta: F,
    ) -> Result<TranslationResponse, ProviderError>
    where
        F: FnMut(&str),
    {
        if settings.mode == TranslationMode::LocalOcr {
            return Err(ProviderError::new(
                ProviderErrorKind::UnsupportedInput,
                "当前模式为本地 OCR，截图不应上传；请由外壳使用本地 OCR 后翻译文字。",
            ));
        }
        let (effective_settings, effective_key) =
            resolve_vision_runtime(settings, api_key, vision_api_key);
        if !effective_settings.allow_image_upload_in_auto
            && !effective_settings.targets_local_runtime()
        {
            return Err(ProviderError::new(
                ProviderErrorKind::NetworkDisabled,
                "隐私设置未授权上传截图；未发送图片。可在设置中勾选“允许截图上传”，或使用本地 OCR 模式。",
            ));
        }
        let provider = provider_for(effective_settings.provider_type);
        let mut request = TranslationRequest::vision(
            ImageInput::Bytes {
                media_type: media_type.to_owned(),
                data: image,
            },
            languages.clone(),
        )
        .with_explanation(effective_settings.include_explanation);
        if let Some(pref) = preference {
            request = request.with_preference(pref);
        }
        if let (Some(t_id), Some(rev)) = (template_id, template_revision) {
            request = request.with_template_snapshot(t_id, rev);
        }
        client
            .execute_stream(
                provider.as_ref(),
                &effective_settings,
                &effective_key,
                request_id,
                &request,
                None,
                cancellation,
                on_delta,
            )
            .await
    }

    /// Executes a vision text-first stream through immutable draft settings.
    /// The transport and prompt implementation are shared with the non-stream
    /// snapshot path; only the provider's stream adapter differs.
    ///
    /// # Errors
    ///
    /// Returns a classified error for prohibited image uploads, invalid image
    /// input, provider failures, cancellation, or stream protocol failures.
    #[allow(clippy::too_many_arguments)]
    pub async fn execute_translate_vision_stream_snapshot<F>(
        settings: &ProviderSettings,
        client: &ProviderClient,
        api_key: &str,
        vision_api_key: &str,
        media_type: &str,
        image: Vec<u8>,
        languages: &LanguagePair,
        request_id: &str,
        cancellation: &CancellationToken,
        on_delta: F,
    ) -> Result<TranslationResponse, ProviderError>
    where
        F: FnMut(&str),
    {
        Self::execute_translate_vision_stream_snapshot_with_preference(
            settings,
            client,
            api_key,
            vision_api_key,
            media_type,
            image,
            languages,
            request_id,
            None,
            None,
            None,
            cancellation,
            on_delta,
        )
        .await
    }
}

/// Resolves provider details and authentication together. A dedicated vision
/// route never inherits the text credential: an empty vision credential must
/// fail closed in provider validation instead of leaking the text key to a
/// different host.
fn resolve_vision_runtime(
    settings: &ProviderSettings,
    text_api_key: &str,
    vision_api_key: &str,
) -> (ProviderSettings, String) {
    if let Some(vision) = &settings.vision_provider {
        (
            settings.with_vision_provider(vision),
            vision_api_key.to_owned(),
        )
    } else {
        (settings.clone(), text_api_key.to_owned())
    }
}

fn validate_settings(settings: &ProviderSettings) -> Result<(), CoreError> {
    let base = settings.api_base_url.trim();
    if base.is_empty() {
        return Err(CoreError::InvalidSettings(
            "API Base URL 不能为空。".to_owned(),
        ));
    }
    if !(base.starts_with("https://")
        || (base.starts_with("http://") && popglot_domain::is_local_base_url(base)))
    {
        return Err(CoreError::InvalidSettings(
            "API Base URL 必须使用 HTTPS；仅本机或局域网服务 (如 Ollama/LM Studio) 允许 HTTP。"
                .to_owned(),
        ));
    }
    Ok(())
}

#[derive(Debug, thiserror::Error)]
pub enum CoreError {
    #[error("I/O error: {0}")]
    Io(#[from] std::io::Error),
    #[error("settings JSON error: {0}")]
    Json(#[from] serde_json::Error),
    #[error("invalid settings: {0}")]
    InvalidSettings(String),
    #[error("provider error: {0}")]
    Provider(#[from] ProviderError),
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::collections::BTreeMap;
    use std::time::{SystemTime, UNIX_EPOCH};

    fn scratch_directory(label: &str) -> PathBuf {
        let suffix = SystemTime::now()
            .duration_since(UNIX_EPOCH)
            .expect("clock")
            .as_nanos();
        std::env::temp_dir().join(format!("popglot-{label}-{suffix}"))
    }

    #[test]
    fn dedicated_vision_route_never_inherits_text_credential() {
        let settings = ProviderSettings {
            vision_provider: Some(popglot_domain::VisionProviderSettings {
                provider_type: popglot_domain::ProviderType::GeminiGenerateContent,
                api_base_url: "https://vision.example".to_owned(),
                vision_endpoint: "/v1beta/models/{model}:generateContent".to_owned(),
                vision_model: "configured-vision".to_owned(),
                extra_headers: BTreeMap::default(),
                anthropic_version: String::new(),
                allow_insecure_tls: false,
                allow_lan_endpoints: false,
            }),
            ..ProviderSettings::default()
        };

        let (vision_settings, key) = resolve_vision_runtime(&settings, "text-secret", "");
        assert_eq!(vision_settings.api_base_url, "https://vision.example");
        assert!(key.is_empty(), "missing vision key must fail closed");

        let (_, independent_key) =
            resolve_vision_runtime(&settings, "text-secret", "vision-secret");
        assert_eq!(independent_key, "vision-secret");
    }

    fn pair() -> LanguagePair {
        LanguagePair::new("auto", "zh-CN")
    }

    #[test]
    fn settings_round_trip_without_secret_value() {
        let directory = scratch_directory("core-test");
        let mut core = AppCore::open(&directory).expect("open core");
        let settings = ProviderSettings {
            text_model: "demo-text".to_owned(),
            api_key_configured: true,
            target_language: "ja".to_owned(),
            ..ProviderSettings::default()
        };
        core.save_settings(settings.clone()).expect("save settings");
        let reopened = AppCore::open(&directory).expect("reopen core");
        assert_eq!(reopened.settings(), &settings);
        let persisted = fs::read_to_string(directory.join(SETTINGS_FILE)).expect("read file");
        assert!(!persisted.contains("api_key\":"));
        fs::remove_dir_all(directory).expect("remove isolated test directory");
    }

    #[test]
    fn corrupt_settings_fall_back_to_defaults_and_backup_corrupt_file() {
        let directory = scratch_directory("corrupt-test");
        fs::create_dir_all(&directory).expect("create directory");
        fs::write(directory.join(SETTINGS_FILE), "{ not json").expect("write corrupt settings");
        let mut core = AppCore::open(&directory).expect("core must still open");
        assert_eq!(core.settings(), &ProviderSettings::default());

        // The shell is told what happened instead of the reset being silent.
        let notice = core.take_startup_notice().expect("startup notice");
        assert!(notice.contains("provider-settings.corrupt-"), "{notice}");
        assert!(core.take_startup_notice().is_none(), "notice is one-shot");

        // Corrupt file must be preserved with a backup name
        let entries = fs::read_dir(&directory)
            .expect("read dir")
            .filter_map(std::result::Result::ok)
            .map(|e| e.file_name().to_string_lossy().to_string())
            .collect::<Vec<_>>();
        assert!(
            entries
                .iter()
                .any(|name| name.starts_with("provider-settings.corrupt-"))
        );

        fs::remove_dir_all(directory).expect("remove isolated test directory");
    }

    #[test]
    fn healthy_settings_produce_no_startup_notice() {
        let directory = scratch_directory("notice-test");
        let mut core = AppCore::open(&directory).expect("open core");
        assert!(core.take_startup_notice().is_none());
        fs::remove_dir_all(directory).expect("remove isolated test directory");
    }

    #[test]
    fn non_utf8_settings_recover_with_defaults_and_backup() {
        let directory = scratch_directory("settings-non-utf8");
        fs::create_dir_all(&directory).expect("create directory");
        // 0xFF 在 UTF-8 中永远非法：设置文件损坏为非 UTF-8 字节时必须回退
        // 默认并保留原始字节，而不是让 open 失败或静默丢数据。
        fs::write(directory.join(SETTINGS_FILE), [0xFF_u8, 0xFE, 0x7B, 0x7D])
            .expect("write non-utf8 settings");
        let mut core = AppCore::open(&directory).expect("core must still open");
        assert_eq!(core.settings(), &ProviderSettings::default());

        let notice = core.take_startup_notice().expect("startup notice");
        assert!(notice.contains("provider-settings.corrupt-"), "{notice}");
        assert!(core.take_startup_notice().is_none(), "notice is one-shot");

        let has_backup = fs::read_dir(&directory)
            .expect("read dir")
            .filter_map(std::result::Result::ok)
            .any(|entry| {
                entry
                    .file_name()
                    .to_string_lossy()
                    .starts_with("provider-settings.corrupt-")
            });
        assert!(has_backup, "non-utf8 bytes must be preserved in a backup");

        fs::remove_dir_all(directory).expect("remove isolated test directory");
    }

    #[test]
    fn startup_notice_joins_settings_and_prompt_notices() {
        let directory = scratch_directory("dual-notice");
        fs::create_dir_all(&directory).expect("create directory");
        fs::write(directory.join(SETTINGS_FILE), "{ not json").expect("write corrupt settings");
        // prompt 文件用非法 UTF-8 字节：同时覆盖提示词的非 UTF-8 恢复路径。
        fs::write(
            directory.join("prompt-templates.json"),
            [0xFF_u8, 0xFE, 0x7B],
        )
        .expect("write non-utf8 prompts");

        let mut core = AppCore::open(&directory).expect("open core");
        let notice = core.take_startup_notice().expect("joined startup notice");
        assert!(
            notice.contains("provider-settings.corrupt-")
                && notice.contains("prompt-templates.corrupt-"),
            "both notices must be joined: {notice}"
        );
        assert!(
            notice.lines().count() >= 2,
            "notices join on lines: {notice}"
        );
        assert!(core.take_startup_notice().is_none(), "notice is one-shot");

        fs::remove_dir_all(directory).expect("remove isolated test directory");
    }

    #[test]
    fn http_is_rejected_for_public_hosts_and_allowed_for_loopback() {
        let directory = scratch_directory("url-test");
        let mut core = AppCore::open(&directory).expect("open core");
        let public_http = ProviderSettings {
            api_base_url: "http://api.example.com/v1".to_owned(),
            ..ProviderSettings::default()
        };
        assert!(core.save_settings(public_http).is_err());
        let loopback = ProviderSettings {
            api_base_url: "http://127.0.0.1:11434/v1".to_owned(),
            ..ProviderSettings::default()
        };
        assert!(core.save_settings(loopback).is_ok());
        fs::remove_dir_all(directory).expect("remove isolated test directory");
    }

    #[tokio::test]
    async fn selected_text_respects_validation_and_network_gate() {
        let directory = scratch_directory("selection-test");
        let mut core = AppCore::open(&directory).expect("open core");
        let cancellation = CancellationToken::new();
        let empty = core
            .translate_text("key", "   ", &pair(), &cancellation)
            .await
            .expect_err("empty selection must fail");
        assert_eq!(empty.kind, ProviderErrorKind::Configuration);
        core.settings.network_enabled = false;
        let disabled = core
            .translate_text("key", "selected text", &pair(), &cancellation)
            .await
            .expect_err("disabled network gate must fail");
        assert_eq!(disabled.kind, ProviderErrorKind::NetworkDisabled);
        fs::remove_dir_all(directory).expect("remove isolated test directory");
    }

    #[tokio::test]
    async fn screenshot_route_never_bypasses_local_or_upload_permission() {
        let directory = scratch_directory("vision-test");
        let mut core = AppCore::open(&directory).expect("open core");
        let cancellation = CancellationToken::new();
        core.settings.mode = TranslationMode::LocalOcr;
        let local = core
            .translate_vision("key", "image/png", vec![1], &pair(), &cancellation)
            .await
            .expect_err("local mode must not upload");
        assert_eq!(local.kind, ProviderErrorKind::UnsupportedInput);
        core.settings.mode = TranslationMode::VisionDirect;
        core.settings.allow_image_upload_in_auto = false;
        let unapproved = core
            .translate_vision("key", "image/png", vec![1], &pair(), &cancellation)
            .await
            .expect_err("unapproved screenshot must not upload");
        assert_eq!(unapproved.kind, ProviderErrorKind::NetworkDisabled);
        fs::remove_dir_all(directory).expect("remove isolated test directory");
    }

    #[test]
    fn screenshot_route_plan_reflects_credentials_and_permissions() {
        let directory = scratch_directory("route-test");
        let mut core = AppCore::open(&directory).expect("open core");
        core.settings.mode = TranslationMode::Auto;
        // Fresh installs declare no model; this test exercises the route
        // matrix with a vision-capable provider configured.
        core.settings.supports_vision = true;
        core.settings.vision_model = "vision-test-model".to_owned();
        core.settings.allow_image_upload_in_auto = true;

        // No credential yet: the vision model is unreachable, so local OCR wins.
        let without_key = core.plan_screenshot_route(true, false);
        assert_eq!(without_key.selected_mode, TranslationMode::LocalOcr);
        assert!(!without_key.may_upload_image);

        // Credential present and upload permitted: vision becomes reachable and
        // simple text still prefers local OCR.
        let with_key = core.plan_screenshot_route(true, true);
        assert_eq!(with_key.reason_code, "auto_local_first");

        // No OCR language pack: remote vision runs the two-stage pipeline
        // (recognize with the vision model, translate with the text model).
        let no_ocr = core.plan_screenshot_route(false, true);
        assert_eq!(no_ocr.selected_mode, TranslationMode::VisionOcr);
        assert_eq!(no_ocr.reason_code, "auto_remote_vision_two_stage");

        // The offline switch outranks everything.
        core.settings.safe_dev_mode = true;
        let offline = core.plan_screenshot_route(true, true);
        assert!(!offline.may_upload_image);

        fs::remove_dir_all(directory).expect("remove isolated test directory");
    }

    #[test]
    fn app_core_proxy_configuration_and_local_bypass_rebuild_client() {
        let directory = scratch_directory("proxy-core-test");
        let mut core = AppCore::open_with_proxy(
            &directory,
            &NetworkProxyConfig::custom("http://127.0.0.1:7890"),
        )
        .expect("open core with proxy");

        // Default base_url is https://api.openai.com/v1 -> Custom proxy active.
        assert_eq!(
            core.provider_client().proxy_mode(),
            popglot_domain::ProxyMode::Custom
        );

        // Switching to a local Ollama URL forces Direct (.no_proxy()) on save_settings.
        let local = ProviderSettings {
            api_base_url: "http://127.0.0.1:11434/v1".to_owned(),
            ..ProviderSettings::default()
        };
        core.save_settings(local).expect("save local settings");
        assert_eq!(
            core.provider_client().proxy_mode(),
            popglot_domain::ProxyMode::Direct
        );

        // Switching back to a public HTTPS URL restores Custom proxy.
        let remote = ProviderSettings {
            api_base_url: "https://api.openai.com/v1".to_owned(),
            ..ProviderSettings::default()
        };
        core.save_settings(remote).expect("save remote settings");
        assert_eq!(
            core.provider_client().proxy_mode(),
            popglot_domain::ProxyMode::Custom
        );

        // Switching proxy mode to System updates provider_client immediately.
        core.set_network_proxy(&NetworkProxyConfig::system())
            .expect("set system proxy");
        assert_eq!(
            core.provider_client().proxy_mode(),
            popglot_domain::ProxyMode::System
        );

        // Invalid custom proxy URL fails cleanly and preserves previous proxy config.
        assert!(
            core.set_network_proxy(&NetworkProxyConfig::custom("ftp://127.0.0.1:21"))
                .is_err()
        );
        assert_eq!(core.proxy_config().mode, popglot_domain::ProxyMode::System);

        fs::remove_dir_all(directory).expect("remove isolated test directory");
    }

    #[test]
    fn provider_client_initializes_lazily_and_trims_on_idle() {
        let directory = scratch_directory("lazy-client-test");
        let mut core = AppCore::open(&directory).expect("open core");

        // Opening AppCore must not eagerly build a reqwest::Client.
        assert!(!core.trim_idle_resources());

        // No-op proxy update must not build or drop the client.
        let current = core.proxy_config().clone();
        core.set_network_proxy(&current).expect("noop proxy update");
        assert!(!core.trim_idle_resources());

        // First access constructs the client lazily.
        assert_eq!(
            core.provider_client().proxy_mode(),
            popglot_domain::ProxyMode::Direct
        );

        // Idle trim drops the initialized client; a second trim is a no-op.
        assert!(core.trim_idle_resources());
        assert!(!core.trim_idle_resources());

        // Subsequent access lazily reconstructs cleanly.
        assert_eq!(
            core.provider_client().proxy_mode(),
            popglot_domain::ProxyMode::Direct
        );
        fs::remove_dir_all(directory).expect("remove isolated test directory");
    }
}
