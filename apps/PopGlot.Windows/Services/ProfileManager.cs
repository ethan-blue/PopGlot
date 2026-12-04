using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PopGlot.Windows.Services;

internal sealed class ProviderProfile
{
    public ProviderProfile()
    {
    }

    /// <summary>Full copy, used by tests and migrations to derive variants.</summary>
    public ProviderProfile(ProviderProfile source)
    {
        Id = source.Id;
        Name = source.Name;
        ProviderType = source.ProviderType;
        ApiBaseUrl = source.ApiBaseUrl;
        TextEndpoint = source.TextEndpoint;
        VisionEndpoint = source.VisionEndpoint;
        TextModel = source.TextModel;
        VisionModel = source.VisionModel;
        ExtraHeaders = new Dictionary<string, string>(source.ExtraHeaders, StringComparer.OrdinalIgnoreCase);
        AnthropicVersion = source.AnthropicVersion;
        SupportsText = source.SupportsText;
        SupportsVision = source.SupportsVision;
        AllowInsecureTls = source.AllowInsecureTls;
        CredentialTarget = source.CredentialTarget;
        CredentialOrigin = source.CredentialOrigin;
        CredentialCleared = source.CredentialCleared;
        IsLocal = source.IsLocal;
        AllowLanEndpoints = source.AllowLanEndpoints;
        LastTestOutcome = source.LastTestOutcome;
        LastTestedAtUtc = source.LastTestedAtUtc;
        LastTestFingerprint = source.LastTestFingerprint;
        CredentialRevision = source.CredentialRevision;
        // P05: the execution dimension is part of the profile identity.
        // Serialized as a stable string so unknown values from newer builds
        // round-trip (as unsupported) instead of failing the whole config.
        ExecutionKind = source.ExecutionKind;
        CliConnection = source.CliConnection?.Clone();
        DirectConnection = source.DirectConnection?.Clone();
        ReasoningLevel = source.ReasoningLevel;
        ContextTokens = source.ContextTokens;
        OutputTokens = source.OutputTokens;
        CapabilityMode = source.CapabilityMode;
        CompatibleModelId = source.CompatibleModelId;
        IsEnabled = source.IsEnabled;
    }

    public ProviderProfile Clone() => new(this);

    public string Id { get; set; } = "openai-default";
    public string Name { get; set; } = "OpenAI";
    public ProviderType ProviderType { get; set; } = ProviderType.OpenAiCompatible;
    public string ApiBaseUrl { get; set; } = "https://api.openai.com/v1";
    public string TextEndpoint { get; set; } = "/chat/completions";
    public string VisionEndpoint { get; set; } = "/chat/completions";
    public string TextModel { get; set; } = string.Empty;
    public string VisionModel { get; set; } = string.Empty;
    public Dictionary<string, string> ExtraHeaders { get; set; } = new();
    public string AnthropicVersion { get; set; } = "2023-06-01";
    public bool SupportsText { get; set; } = true;
    public bool SupportsVision { get; set; } = true;
    public bool AllowInsecureTls { get; set; }
    public string CredentialTarget { get; set; } = "PopGlot/provider/openai-default";
    public string CredentialOrigin { get; set; } = string.Empty;
    public bool CredentialCleared { get; set; }
    public bool IsLocal { get; set; }

    /// <summary>
    /// 思考程度：auto（默认，不发送任何 reasoning 控制，保持历史负载契约）
    /// | off | low | medium | high。由核心按各协议原生字段映射，未知值按
    /// <see cref="ServiceDraftCoordinator.NormalizeReasoningLevel"/> 归一。
    /// </summary>
    public string ReasoningLevel { get; set; } = "auto";

    /// <summary>模型上下文窗口 tokens；0 = 自动（核心保守默认，整篇优先）。</summary>
    public uint ContextTokens { get; set; }

    /// <summary>单次请求输出上限 tokens；0 = 自适应（按原文长度预算）。</summary>
    public uint OutputTokens { get; set; }

    /// <summary>显式能力覆盖；FollowModel 时按模型名或 CompatibleModelId 解析。</summary>
    public GenerationCapabilityMode CapabilityMode { get; set; } = GenerationCapabilityMode.FollowModel;

    /// <summary>可选兼容官方模型 ID（仅用于能力识别，不改发往上游的模型 ID）。</summary>
    public string CompatibleModelId { get; set; } = string.Empty;

    /// <summary>
    /// Explicit permission for a service on another LAN device. Never derived
    /// from the URL: a private-range address alone grants nothing, and older
    /// configs deserialize as false so no existing permission widens.
    /// </summary>
    public bool AllowLanEndpoints { get; set; }

    /// <summary>
    /// Last explicit connection check. This is evidence tied to
    /// <see cref="LastTestFingerprint"/>, not a promise that a remote service
    /// will remain online forever. No credential or response body is stored.
    /// </summary>
    public string? LastTestOutcome { get; set; }
    public DateTime? LastTestedAtUtc { get; set; }
    public string? LastTestFingerprint { get; set; }

    /// <summary>
    /// Increments when this engine's saved credential is written or cleared.
    /// Not a key and not a hash of a key. Verification evidence is valid only
    /// for the revision captured when the test started.
    /// </summary>
    public int CredentialRevision { get; set; }

    /// <summary>
    /// P05: the execution dimension, serialized as a stable string
    /// ("native-api" | "codex-app-server" | "omp-rpc"). Anything else loads
    /// as unsupported — an unknown backend never silently executes as
    /// NativeApi. Absent on legacy configs = native-api, and legacy fields
    /// are never reset by the migration.
    /// </summary>
    public string ExecutionKind { get; set; } =
        AiConnections.EngineExecutionKindNames.NativeApi;

    /// <summary>
    /// P05: connection details when <see cref="ExecutionKind"/> routes this
    /// profile through a local AI tool subprocess. Null for API profiles.
    /// </summary>
    public AiConnections.CliConnectionSettings? CliConnection { get; set; }
    public AiConnections.DirectConnectionSettings? DirectConnection { get; set; }

    /// <summary>Whether this engine is enabled in the quick switcher and routing.</summary>
    public bool IsEnabled { get; set; } = true;

    /// <summary>Typed view of <see cref="ExecutionKind"/>; unknown stays unknown.</summary>
    public AiConnections.EngineExecutionKind ResolvedExecutionKind =>
        AiConnections.EngineExecutionKindNames.Parse(ExecutionKind);

    /// <summary>
    /// P05: the typed execution facts every routing surface consumes. The
    /// CLI profiles require an enabled adapter and complete connection. OMP
    /// protocol compatibility is checked at runtime; vision is never
    /// claimed for CLI execution (screenshots never enter a CLI channel).
    /// </summary>
    public AiConnections.EngineExecutionFacts ExecutionFacts => new(
        ResolvedExecutionKind,
        CliConnection,
        TextCapable:
            ResolvedExecutionKind == AiConnections.EngineExecutionKind.NativeApi
                ? SupportsText && !string.IsNullOrWhiteSpace(TextModel)
                : ResolvedExecutionKind == AiConnections.EngineExecutionKind.ChatGptDirect
                    ? DirectConnection is { Enabled: true } direct && !string.IsNullOrWhiteSpace(direct.ModelId)
                        && AiConnections.ChatGptAccountStore.HasCredentials(direct.AccountId)
                : ResolvedExecutionKind is AiConnections.EngineExecutionKind.CodexAppServer or AiConnections.EngineExecutionKind.OmpRpc
                    && CliConnection is { Enabled: true }
                    && AiConnections.EngineExecutionFacts.AdapterEnabledFor(ResolvedExecutionKind)
                    && (ResolvedExecutionKind == AiConnections.EngineExecutionKind.OmpRpc
                        || CliConnection.ExpectedVersion == AiConnections.CliLauncher.ReferenceToolVersion(ResolvedExecutionKind))
                    && !string.IsNullOrWhiteSpace(CliConnection.ExecutablePath)
                    && !string.IsNullOrWhiteSpace(CliConnection.ModelId)
                    && (ResolvedExecutionKind != AiConnections.EngineExecutionKind.OmpRpc || !string.IsNullOrWhiteSpace(CliConnection.UpstreamProviderId)),
        VisionCapable:
            ResolvedExecutionKind == AiConnections.EngineExecutionKind.NativeApi
                && SupportsVision && !string.IsNullOrWhiteSpace(VisionModel),
        NetworkRoute: ResolvedExecutionKind != AiConnections.EngineExecutionKind.Unknown);

    public static ProviderProfile CreateOpenAi() => new()
    {
        Id = "openai-default",
        Name = "OpenAI",
        ProviderType = ProviderType.OpenAiCompatible,
        ApiBaseUrl = "https://api.openai.com/v1",
        TextEndpoint = "/chat/completions",
        VisionEndpoint = "/chat/completions",
        TextModel = string.Empty,
        VisionModel = string.Empty,
        CredentialTarget = "PopGlot/provider/openai-default",
    };

    public static ProviderProfile CreateDeepSeek() => new()
    {
        Id = "deepseek",
        Name = "DeepSeek",
        ProviderType = ProviderType.OpenAiCompatible,
        ApiBaseUrl = "https://api.deepseek.com/v1",
        TextEndpoint = "/chat/completions",
        VisionEndpoint = "/chat/completions",
        TextModel = string.Empty,
        VisionModel = string.Empty,
        SupportsVision = false,
        CredentialTarget = "PopGlot/provider/deepseek",
    };

    public static ProviderProfile CreateOllama() => new()
    {
        Id = "ollama-local",
        Name = "Ollama（本地）",
        ProviderType = ProviderType.OpenAiCompatible,
        ApiBaseUrl = "http://localhost:11434/v1",
        TextEndpoint = "/chat/completions",
        VisionEndpoint = "/chat/completions",
        TextModel = string.Empty,
        VisionModel = string.Empty,
        CredentialTarget = "PopGlot/provider/ollama-local",
        IsLocal = true,
    };

    public static ProviderProfile CreateGemini() => new()
    {
        Id = "gemini",
        Name = "Google Gemini",
        ProviderType = ProviderType.GeminiGenerateContent,
        ApiBaseUrl = "https://generativelanguage.googleapis.com",
        TextEndpoint = "/v1beta/models/{model}:generateContent",
        VisionEndpoint = "/v1beta/models/{model}:generateContent",
        TextModel = string.Empty,
        VisionModel = string.Empty,
        CredentialTarget = "PopGlot/provider/gemini",
    };

    public static ProviderProfile CreateClaude() => new()
    {
        Id = "claude",
        Name = "Anthropic Claude",
        ProviderType = ProviderType.AnthropicMessages,
        ApiBaseUrl = "https://api.anthropic.com",
        TextEndpoint = "/v1/messages",
        VisionEndpoint = "/v1/messages",
        TextModel = string.Empty,
        VisionModel = string.Empty,
        CredentialTarget = "PopGlot/provider/claude",
    };

    public static ProviderProfile CreateZhipu() => new()
    {
        Id = "zhipu",
        Name = "智谱 GLM",
        ProviderType = ProviderType.OpenAiCompatible,
        ApiBaseUrl = "https://open.bigmodel.cn/api/paas/v4",
        TextEndpoint = "/chat/completions",
        VisionEndpoint = "/chat/completions",
        TextModel = string.Empty,
        VisionModel = string.Empty,
        CredentialTarget = "PopGlot/provider/zhipu",
    };

    public ProviderSettings ToProviderSettings(ProviderSettings baseSettings) =>
        ExecutionFacts.IsManagedExecution ? baseSettings with
        {
            // The native core must never execute a CLI route as an HTTP profile.
            TextModel = string.Empty, SupportsText = true, VisionModel = string.Empty, SupportsVision = false,
            ApiBaseUrl = "https://api.openai.com/v1", TextEndpoint = "/chat/completions", VisionEndpoint = "/chat/completions",
            ExtraHeaders = new Dictionary<string, string>(), VisionProvider = null,
            AllowInsecureTls = false,
            AllowLanEndpoints = false,
        } : baseSettings with
        {
            ProviderType = ProviderType,
            ApiBaseUrl = ApiBaseUrl,
            TextEndpoint = TextEndpoint,
            VisionEndpoint = VisionEndpoint,
            TextModel = TextModel,
            VisionModel = VisionModel,
            ExtraHeaders = ExtraHeaders,
            AnthropicVersion = AnthropicVersion,
            SupportsText = SupportsText,
            SupportsVision = SupportsVision,
            AllowInsecureTls = AllowInsecureTls,
            AllowLanEndpoints = AllowLanEndpoints,
            // 生成参数随引擎：会话块预算与 reasoning 负载都从这里进入核心。
            ReasoningLevel = ServiceDraftCoordinator.NormalizeReasoningLevel(ReasoningLevel),
            ContextTokens = ContextTokens,
            OutputTokens = OutputTokens,
            CapabilityMode = CapabilityMode,
            CompatibleModelId = CompatibleModelId?.Trim() ?? string.Empty,
        };
}

/// One fully resolved runtime route. A route carries the provider's complete
/// connection details plus the credential target that holds its key, so text
/// and vision can run against entirely different services.
internal sealed record ProviderRoute(ProviderProfile Profile, string CredentialTarget);

internal sealed record TextProfileResolution(
    ProviderRoute? Route,
    bool IsMissing,
    bool IsDisabled,
    string? NotReadyReason);

internal enum ScreenshotPipeline
{
    Unavailable,
    LocalOcr,
    VisionDirect,
    /// 视觉模型识别截图文字，译文由文本模型流式生成。
    VisionOcr,
}

/// <summary>
/// Authoritative, fully resolved runtime route shared by execution and every
/// route preview. It describes configured providers and the screenshot path
/// that is usable under the current privacy policy; it never contains keys.
/// </summary>
internal sealed record ResolvedRoute(
    ProviderRoute? Text,
    ProviderRoute? Vision,
    ScreenshotPipeline ScreenshotPipeline,
    bool MayUploadImage,
    string ExplanationZh);

internal sealed class CoreProductConfig
{
    public CoreProductConfig()
    {
    }

    public CoreProductConfig(CoreProductConfig source)
    {
        SchemaVersion = source.SchemaVersion;
        ActiveProfileId = source.ActiveProfileId;
        VisionProfileId = source.VisionProfileId;
        PreferFreeEngine = source.PreferFreeEngine;
        LegacyGlobalKeyMigrated = source.LegacyGlobalKeyMigrated;
        Profiles = source.Profiles.Select(p => new ProviderProfile(p)).ToList();
    }

    public CoreProductConfig Clone() => new(this);

    public int SchemaVersion { get; set; } = 7;
    public string ActiveProfileId { get; set; } = string.Empty;
    public string? VisionProfileId { get; set; }

    /// <summary>
    /// 用户在快速切换器里显式选择了内置免费引擎作为文字线路：即使配置了
    /// 其它服务，文字翻译也走免费引擎（仅文字；截图的视觉线路不受影响）。
    /// </summary>
    public bool PreferFreeEngine { get; set; }
    public bool LegacyGlobalKeyMigrated { get; set; }
    public List<ProviderProfile> Profiles { get; set; } = [];

    /// <summary>
    /// The configured default text service, or null when nothing is
    /// configured. Never invents a provider: an empty config means no
    /// provider, no model and no capability. A CLI-backed profile stays the
    /// active profile when selected (its execution verdict is the
    /// coordinator's typed capability, never a silent fallback to free).
    /// </summary>
    public ProviderProfile? TryGetActiveProfile() =>
        PreferFreeEngine
            ? null
            : Profiles.FirstOrDefault(p => p.Id == ActiveProfileId && p.SupportsText && p.IsEnabled) ??
              Profiles.FirstOrDefault(p => p.SupportsText && p.IsEnabled);

    /// <summary>
    /// The explicit default vision service, or the text service when vision
    /// is configured to follow it. Empty configuration still resolves null.
    /// P05: vision eligibility consumes the typed execution facts — a CLI
    /// profile never claims vision, so screenshots never enter a CLI channel.
    ///
    /// 「视觉跟随文字」跟随的是**已配置的默认引擎**（<see cref="ActiveProfileId"/>），
    /// 而不是当前文字线路：用户把文字切到内置免费引擎或自定义翻译 API
    /// （<see cref="PreferFreeEngine"/>）时，只替换文字这一段，截图的视觉线路
    /// 继续跟随已配置的引擎。否则切换到免费引擎会连带让视觉线路消失，
    /// 强制视觉模式下截图直接「没有可用的线路」，而设置里明明有一个带图片
    /// 模型的引擎。
    /// </summary>
    public ProviderProfile? TryGetVisionProfile()
    {
        if (string.IsNullOrEmpty(VisionProfileId))
        {
            return TryGetConfiguredDefaultProfile() is { ExecutionFacts.VisionCapable: true } follows ? follows : null;
        }
        return Profiles.FirstOrDefault(p => p.Id == VisionProfileId && p.IsEnabled) is { } explicitVision &&
            explicitVision.ExecutionFacts.VisionCapable
            ? explicitVision
            : null;
    }

    /// <summary>
    /// The configured default text engine regardless of whether TEXT is
    /// currently routed through the free engine or a custom API. This is the
    /// service the screenshot vision leg follows when no explicit vision
    /// profile is pinned. Disabled profiles are never followed.
    /// </summary>
    public ProviderProfile? TryGetConfiguredDefaultProfile() =>
        Profiles.FirstOrDefault(p => p.Id == ActiveProfileId && p.IsEnabled) ??
        Profiles.FirstOrDefault(p => p.SupportsText && p.IsEnabled);
}

/// <summary>
/// Factory provider templates. These are NOT user services: they only seed
/// the add-service flow and never appear in the configured list. A fresh
/// install has an empty ConfiguredServices list.
/// </summary>
internal static class ProviderCatalog
{
    public static IReadOnlyList<ProviderProfile> Templates =>
    [
        ProviderProfile.CreateOpenAi(),
        ProviderProfile.CreateDeepSeek(),
        ProviderProfile.CreateOllama(),
        ProviderProfile.CreateGemini(),
        ProviderProfile.CreateClaude(),
        ProviderProfile.CreateZhipu(),
    ];

    public static ProviderProfile? Find(string id) =>
        Templates.FirstOrDefault(t => t.Id == id);

    /// <summary>
    /// True when the profile is byte-for-byte a factory template: same id and
    /// the same visible fields. Such entries only existed because older
    /// builds seeded them; user-configured ones (renamed, re-modelled, with a
    /// key, or edited) never match.
    /// </summary>
    public static bool IsPristineTemplate(ProviderProfile profile)
    {
        var template = Find(profile.Id);
        if (template is null)
        {
            return false;
        }
        return NameMatchesTemplate(profile.Id, profile.Name, template.Name) &&
            profile.ProviderType == template.ProviderType &&
            string.Equals(profile.ApiBaseUrl, template.ApiBaseUrl, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(profile.TextEndpoint, template.TextEndpoint, StringComparison.Ordinal) &&
            string.Equals(profile.VisionEndpoint, template.VisionEndpoint, StringComparison.Ordinal) &&
            ModelIsFactoryDefault(profile.Id, profile.TextModel, vision: false) &&
            ModelIsFactoryDefault(profile.Id, profile.VisionModel, vision: true) &&
            profile.SupportsText == template.SupportsText &&
            profile.SupportsVision == template.SupportsVision;
    }

    /// <summary>
    /// v5 起模板名改用全角括号「Ollama（本地）」，≤0.1.2 存量配置里仍是
    /// ASCII 括号旧名「Ollama (本地)」。两种写法都是没动过的出厂模板，
    /// v4→v5 的 pristine 清理迁移必须同等识别，否则旧配置里的占位条目
    /// 会被误判为用户数据而残留。
    /// </summary>
    private static bool NameMatchesTemplate(string id, string name, string templateName) =>
        string.Equals(name, templateName, StringComparison.Ordinal) ||
        (id == "ollama-local" && string.Equals(name, LegacyOllamaTemplateName, StringComparison.Ordinal));

    private const string LegacyOllamaTemplateName = "Ollama (本地)";

    private static bool ModelIsFactoryDefault(string id, string model, bool vision)
    {
        if (string.IsNullOrWhiteSpace(model))
        {
            return true;
        }
        var legacy = (id, vision) switch
        {
            ("openai-default", _) => "gpt-4o-mini",
            ("deepseek", false) => "deepseek-chat",
            ("ollama-local", false) => "qwen2.5:7b",
            ("ollama-local", true) => "llava:7b",
            ("gemini", _) => "gemini-3.6-flash",
            ("claude", _) => "claude-3-5-sonnet-latest",
            ("zhipu", false) => "glm-4-flash",
            ("zhipu", true) => "glm-4v-flash",
            _ => string.Empty,
        };
        return string.Equals(model, legacy, StringComparison.Ordinal);
    }
}

internal sealed class ProfileActivationException : InvalidOperationException
{
    public string ProfileId { get; }
    public ProfileActivationException(string profileId, Exception inner)
        : base("连接已保存，但运行引擎未更新。请重启 PopGlot 后重试。", inner) => ProfileId = profileId;
}

internal static class ProfileManager
{
    private static readonly object Gate = new();

    // Resolve lazily; caching this path can pin the process to the real user
    // directory before a test/measurement root is installed.
    private static string ConfigPath => StoragePaths.ProductConfig;

    /// <summary>Test seam: redirects the config file (also disables seeding).</summary>
    internal static string? ConfigPathOverride;

    private static int _revision;

    /// <summary>Monotonically increasing version counter for profile/engine configuration changes.</summary>
    public static int Revision => Volatile.Read(ref _revision);

    public static void BumpRevision() => Interlocked.Increment(ref _revision);

    /// <summary>Test seam: clears the process-wide cache between scenarios.</summary>
    internal static void ResetForTests()
    {
        lock (Gate)
        {
            _cached = null;
            ConfigPathOverride = null;
            _pendingLegacyCredentialNotice = null;
            _activeLegacyCredentialRebindNotice = null;
            Interlocked.Increment(ref _revision);
        }
    }

    internal const string LegacyCredentialRebindNoticeText =
        "检测到旧版全局 API Key，但无法确认其所属服务来源，已保留旧凭据未自动关联。请在「服务」设置中为对应引擎重新填写并绑定 API Key。";

    private static CoreProductConfig? _cached;
    private static string? _pendingLegacyCredentialNotice;
    private static string? _activeLegacyCredentialRebindNotice;

    public static string? TakeLegacyCredentialNotice()
    {
        lock (Gate)
        {
            var notice = _pendingLegacyCredentialNotice;
            _pendingLegacyCredentialNotice = null;
            return notice;
        }
    }

    public static string? GetLegacyCredentialRebindNotice()
    {
        lock (Gate)
        {
            if (string.IsNullOrWhiteSpace(_activeLegacyCredentialRebindNotice))
            {
                return null;
            }
            if (!HasNonEmptyLegacyGlobalKey())
            {
                _activeLegacyCredentialRebindNotice = null;
                _pendingLegacyCredentialNotice = null;
                return null;
            }
            return _activeLegacyCredentialRebindNotice;
        }
    }

    private static string EffectivePath =>
        ConfigPathOverride ?? ConfigPath;

    public static CoreProductConfig Load()
    {
        lock (Gate)
        {
            if (_cached != null)
            {
                return _cached.Clone();
            }
            var path = EffectivePath;
            var profileFileExists = File.Exists(path);
            try
            {
                if (profileFileExists)
                {
                    var json = File.ReadAllText(path);
                    var config = JsonSerializer.Deserialize<CoreProductConfig>(json);
                    if (config is not null)
                    {
                        var originalVersion = config.SchemaVersion;
                        // Schema v4 and older seeded factory templates as if the
                        // user had configured them; migrate them away once.
                        if (config.SchemaVersion < 5)
                        {
                            config = MigrateToV5InMemory(config);
                        }
                        if (config.SchemaVersion < 6)
                        {
                            config = MigrateToV6InMemory(config);
                        }
                        if (config.SchemaVersion < 7)
                        {
                            // v7 introduces the independent LAN permission.
                            // Every existing profile migrates with it absent
                            // (false): a private-range URL alone never earns
                            // the right to receive content.
                            config.SchemaVersion = 7;
                        }
                        var migratedLegacyKey = false;
                        var markedCleanNoLegacyKey = false;
                        if (!config.LegacyGlobalKeyMigrated)
                        {
                            if (!HasNonEmptyLegacyGlobalKey())
                            {
                                config.LegacyGlobalKeyMigrated = true;
                                markedCleanNoLegacyKey = true;
                                _pendingLegacyCredentialNotice = null;
                                _activeLegacyCredentialRebindNotice = null;
                            }
                            else
                            {
                                migratedLegacyKey = MigrateLegacyGlobalCredentialInMemory(config);
                                if (migratedLegacyKey)
                                {
                                    config.LegacyGlobalKeyMigrated = true;
                                }
                            }
                        }
                        if (originalVersion < 7 || migratedLegacyKey || markedCleanNoLegacyKey)
                        {
                            try
                            {
                                SaveLocked(config);
                                if (migratedLegacyKey)
                                {
                                    TryDeleteLegacyGlobalCredential();
                                }
                            }
                            catch
                            {
                                // Disk write failed: original file remains untouched,
                                // in-memory config can continue to be used.
                            }
                        }
                        _cached = config.Clone();
                    }
                }
            }
            catch
            {
                // fallback to defaults on corrupt/missing file
            }

            // First run with profiles (no product-config.json yet): adopt the
            // live legacy provider-settings.json before ApplyActiveToCore can
            // ever overwrite it. Never runs once a profile file exists or when
            // tests use ConfigPathOverride.
            if (_cached is null && ConfigPathOverride is null && !profileFileExists)
            {
                _cached = SeedFromLiveSettings();
            }
            if (_cached is null && profileFileExists && HasNonEmptyLegacyGlobalKey())
            {
                RecordLegacyRebindRequired();
            }
            _cached ??= new CoreProductConfig();
            return _cached.Clone();
        }
    }

    /// <summary>
    /// Schema v4 → v5 (in-memory only): factory templates that the user never touched stop
    /// posing as configured services. Anything the user customised — renamed,
    /// re-modelled, holding a key, or an adopted live setting — is preserved.
    /// </summary>
    private static CoreProductConfig MigrateToV5InMemory(CoreProductConfig config)
    {
        var kept = new List<ProviderProfile>();
        foreach (var profile in config.Profiles)
        {
            var hasKey = false;
            try
            {
                hasKey = !string.IsNullOrWhiteSpace(profile.CredentialTarget) &&
                    CredentialStore.HasApiKey(profile.CredentialTarget);
            }
            catch (Exception exception) when (
                exception is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // Vault unavailable: keep the profile rather than risk loss.
                hasKey = true;
            }

            if (!ProviderCatalog.IsPristineTemplate(profile) || hasKey)
            {
                kept.Add(profile);
            }
        }

        return new CoreProductConfig
        {
            SchemaVersion = 5,
            Profiles = kept,
            ActiveProfileId = kept.Any(p => p.Id == config.ActiveProfileId)
                ? config.ActiveProfileId
                : (kept.FirstOrDefault()?.Id ?? string.Empty),
            VisionProfileId = kept.Any(p => p.Id == config.VisionProfileId)
                ? config.VisionProfileId
                : null,
            PreferFreeEngine = config.PreferFreeEngine,
            LegacyGlobalKeyMigrated = config.LegacyGlobalKeyMigrated,
        };
    }

    /// <summary>
    /// Schema v5 → v6 (in-memory only): model fields are the single source of truth for route
    /// roles. Older builds could save a VisionModel while SupportsVision was
    /// false, making a visibly configured image model unusable. Preserve every
    /// model and credential, derive both roles, and refresh locality from URL.
    /// A single identical model in both fields is intentionally dual-purpose.
    /// </summary>
    private static CoreProductConfig MigrateToV6InMemory(CoreProductConfig config)
    {
        foreach (var profile in config.Profiles)
        {
            profile.SupportsText = !string.IsNullOrWhiteSpace(profile.TextModel);
            profile.SupportsVision = !string.IsNullOrWhiteSpace(profile.VisionModel);
            profile.IsLocal = ProviderSettings.IsLocalBaseUrl(profile.ApiBaseUrl);
        }
        config.SchemaVersion = 6;
        if (!config.Profiles.Any(profile =>
                profile.Id == config.ActiveProfileId && profile.SupportsText))
        {
            config.ActiveProfileId = config.Profiles.FirstOrDefault(profile => profile.SupportsText)?.Id
                ?? string.Empty;
        }
        if (config.VisionProfileId is { Length: > 0 } visionId &&
            !config.Profiles.Any(profile => profile.Id == visionId))
        {
            config.VisionProfileId = null;
        }
        return config;
    }

    private static CoreProductConfig? SeedFromLiveSettings()
    {
        try
        {
            var live = CoreBridge.GetSettings();
            var legacyOriginEvidence = TryReadProviderSettingsSource();
            var hasLegacyKey = HasNonEmptyLegacyGlobalKey();

            // Fresh installs carry no model at all now; only adopt a genuinely
            // configured provider-settings.json. An orphan legacy global key with
            // no trustworthy provider-settings.json must never be guessed as OpenAI.
            if (string.IsNullOrWhiteSpace(live.TextModel) && legacyOriginEvidence is null)
            {
                if (hasLegacyKey)
                {
                    RecordLegacyRebindRequired();
                }
                return null;
            }

            var migratedKey = false;
            var profile = new ProviderProfile
            {
                Id = "default",
                Name = string.IsNullOrWhiteSpace(live.TextModel) ? "我的服务" : live.TextModel,
                ProviderType = live.ProviderType,
                ApiBaseUrl = live.ApiBaseUrl,
                TextEndpoint = live.TextEndpoint,
                VisionEndpoint = live.VisionEndpoint,
                TextModel = live.TextModel,
                VisionModel = live.VisionModel,
                ExtraHeaders = new Dictionary<string, string>(
                    live.ExtraHeaders.ToDictionary(pair => pair.Key, pair => pair.Value),
                    StringComparer.OrdinalIgnoreCase),
                AnthropicVersion = live.AnthropicVersion,
                SupportsText = !string.IsNullOrWhiteSpace(live.TextModel),
                SupportsVision = !string.IsNullOrWhiteSpace(live.VisionModel),
                AllowInsecureTls = live.AllowInsecureTls,
                CredentialTarget = "PopGlot/provider/default",
                CredentialOrigin = CredentialOriginBinding.NormalizeOrEmpty(live.ApiBaseUrl),
                IsLocal = live.TargetsLocalRuntime,
            };
            var profileOrigin = CredentialOriginBinding.NormalizeOrEmpty(profile.ApiBaseUrl);
            if (hasLegacyKey)
            {
                if (legacyOriginEvidence is not null &&
                    string.Equals(legacyOriginEvidence.Value.Origin, profileOrigin, StringComparison.Ordinal) &&
                    !CredentialStore.HasApiKey(profile.CredentialTarget))
                {
                    var legacyKey = CredentialStore.LoadApiKey(CredentialStore.DefaultTargetName);
                    if (!string.IsNullOrWhiteSpace(legacyKey))
                    {
                        CredentialStore.SaveApiKey(legacyKey, profile.CredentialTarget);
                        migratedKey = true;
                        ClearLegacyRebindNotice();
                    }
                }
                else
                {
                    RecordLegacyRebindRequired();
                }
            }
            var seeded = new CoreProductConfig
            {
                ActiveProfileId = profile.Id,
                LegacyGlobalKeyMigrated = !hasLegacyKey || migratedKey,
                Profiles = [profile],
            };
            if (migratedKey)
            {
                try
                {
                    SaveLocked(seeded);
                    TryDeleteLegacyGlobalCredential();
                }
                catch
                {
                }
            }
            return seeded;
        }
        catch (Exception exception) when (
            exception is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private readonly record struct LegacySourceEvidence(string Origin);

    private static bool HasNonEmptyLegacyGlobalKey()
    {
        try
        {
            if (!CredentialStore.HasApiKey(CredentialStore.DefaultTargetName))
            {
                return false;
            }
            return !string.IsNullOrWhiteSpace(CredentialStore.LoadApiKey(CredentialStore.DefaultTargetName));
        }
        catch (Exception exception) when (
            exception is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private static void RecordLegacyRebindRequired()
    {
        _pendingLegacyCredentialNotice = LegacyCredentialRebindNoticeText;
        _activeLegacyCredentialRebindNotice = LegacyCredentialRebindNoticeText;
    }

    private static void ClearLegacyRebindNotice()
    {
        _pendingLegacyCredentialNotice = null;
        _activeLegacyCredentialRebindNotice = null;
    }

    /// <summary>
    /// Reads the pre-profile provider-settings.json solely during first-time
    /// upgrade from a truly legacy installation (when product-config.json does
    /// not yet exist and ApplyActiveToCore has never overwritten the file).
    /// Once product-config.json exists, provider-settings.json is a mutable
    /// mirror of whichever profile was last active and must never be used to
    /// infer ownership of the legacy global key.
    /// </summary>
    private static LegacySourceEvidence? TryReadProviderSettingsSource()
    {
        var settingsPath = Path.Combine(StoragePaths.CoreConfigDirectory, "provider-settings.json");
        if (!File.Exists(settingsPath))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(settingsPath));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var apiBaseUrl = root.TryGetProperty("api_base_url", out var baseProp) && baseProp.ValueKind == JsonValueKind.String
                ? baseProp.GetString()
                : null;
            if (!CredentialOriginBinding.TryNormalizeOrigin(apiBaseUrl, out var origin))
            {
                return null;
            }

            var textModel = root.TryGetProperty("text_model", out var tmProp) && tmProp.ValueKind == JsonValueKind.String
                ? tmProp.GetString()
                : null;
            var visionModel = root.TryGetProperty("vision_model", out var vmProp) && vmProp.ValueKind == JsonValueKind.String
                ? vmProp.GetString()
                : null;
            var apiKeyConfigured = root.TryGetProperty("api_key_configured", out var keyProp) &&
                keyProp.ValueKind is JsonValueKind.True or JsonValueKind.False &&
                keyProp.GetBoolean();

            var isConfiguredService =
                !string.IsNullOrWhiteSpace(textModel) ||
                !string.IsNullOrWhiteSpace(visionModel) ||
                apiKeyConfigured ||
                !string.Equals(origin, "https://api.openai.com:443", StringComparison.Ordinal);
            if (!isConfiguredService)
            {
                return null;
            }

            return new LegacySourceEvidence(origin);
        }
        catch
        {
            return null;
        }
    }

    internal static bool MigrateLegacyGlobalCredentialInMemory(
        CoreProductConfig config,
        string? originalOrigin = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        try
        {
            if (!CredentialStore.HasApiKey(CredentialStore.DefaultTargetName))
            {
                ClearLegacyRebindNotice();
                return false;
            }
            var legacyKey = CredentialStore.LoadApiKey(CredentialStore.DefaultTargetName);
            if (string.IsNullOrWhiteSpace(legacyKey))
            {
                ClearLegacyRebindNotice();
                return false;
            }

            // Once product-config.json exists, provider-settings.json can be
            // overwritten by ApplyActiveToCore on any profile switch or delete,
            // so it cannot prove ownership regardless of remaining profile count
            // or active selection. Require an independent, non-overwritable
            // originalOrigin; otherwise refuse migration, keep the old key, and
            // surface the rebind guidance.
            if (originalOrigin is null ||
                !CredentialOriginBinding.TryNormalizeOrigin(originalOrigin, out var normalizedOrigin))
            {
                RecordLegacyRebindRequired();
                return false;
            }

            static string ResolveCandidateTarget(ProviderProfile p) =>
                string.IsNullOrWhiteSpace(p.CredentialTarget)
                    ? $"PopGlot/provider/{p.Id}"
                    : p.CredentialTarget;

            static bool HasDedicatedKey(ProviderProfile p)
            {
                var target = ResolveCandidateTarget(p);
                return !string.Equals(target, CredentialStore.DefaultTargetName, StringComparison.OrdinalIgnoreCase) &&
                       CredentialStore.HasApiKey(target);
            }

            var originMatches = config.Profiles
                .Where(p =>
                    !p.ExecutionFacts.IsManagedExecution &&
                    CredentialOriginBinding.TryNormalizeOrigin(p.ApiBaseUrl, out var pOrigin) &&
                    string.Equals(pOrigin, normalizedOrigin, StringComparison.Ordinal))
                .ToList();

            if (originMatches.Count != 1 || originMatches.Any(HasDedicatedKey))
            {
                RecordLegacyRebindRequired();
                return false;
            }

            var owner = originMatches[0];
            if (owner.CredentialCleared)
            {
                RecordLegacyRebindRequired();
                return false;
            }

            if (string.IsNullOrWhiteSpace(owner.CredentialTarget) ||
                string.Equals(owner.CredentialTarget, CredentialStore.DefaultTargetName, StringComparison.OrdinalIgnoreCase))
            {
                owner.CredentialTarget = $"PopGlot/provider/{owner.Id}";
            }
            CredentialStore.SaveApiKey(legacyKey, owner.CredentialTarget);
            owner.CredentialOrigin = normalizedOrigin;
            owner.CredentialCleared = false;
            ClearLegacyRebindNotice();
            return true;
        }
        catch (Exception exception) when (
            exception is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private static void TryDeleteLegacyGlobalCredential()
    {
        try
        {
            CredentialStore.DeleteApiKey(CredentialStore.DefaultTargetName);
        }
        catch
        {
        }
    }

    public static void Save(CoreProductConfig config)
    {
        lock (Gate)
        {
            SaveLocked(config);
        }
    }

    public static Task SaveAsync(CoreProductConfig config) => Task.Run(() => Save(config));

    public static Task SaveProfilesAsync(CoreProductConfig config) => SaveAsync(config);
    /// <summary>Merges one API editor commit into the latest configuration.</summary>
    public static CoreProductConfig SaveApiProfile(ProviderProfile profile, string? editingId)
    {
        lock (Gate)
        {
            var config = Load();
            var index = config.Profiles.FindIndex(p => p.Id == editingId);
            if (editingId is not null && index < 0)
                throw new InvalidOperationException("该引擎已被删除，请重新添加。");
            var first = config.Profiles.Count == 0;
            if (index >= 0) config.Profiles[index] = profile.Clone();
            else config.Profiles.Add(profile.Clone());
            if ((!config.PreferFreeEngine && config.ActiveProfileId == profile.Id) || (first && profile.SupportsText && !string.IsNullOrWhiteSpace(profile.TextModel)))
            {
                config.ActiveProfileId = profile.Id;
                config.PreferFreeEngine = false;
            }
            SaveLocked(config);
            return config;
        }
    }

    public static void SaveCliProfile(ProviderProfile profile, string? editingId, bool use)
    {
        lock (Gate)
        {
            var config = Load();
            var index = config.Profiles.FindIndex(p => p.Id == (editingId ?? profile.Id));
            if (editingId is not null && index < 0) throw new InvalidOperationException("该连接已被删除，请重新连接后保存。");
            if (!profile.ExecutionFacts.TextCapable) throw new InvalidOperationException("连接未配置完整。");
            if (editingId is not null && profile.Id != editingId) throw new InvalidOperationException("引擎标识已改变，请重新打开编辑。");
            var existing = index >= 0 ? config.Profiles[index] : null;
            if (profile.LastTestFingerprint is null && existing?.LastTestFingerprint == ProfileVerification.EvidenceFingerprint(profile, false))
            {
                profile.LastTestOutcome = existing.LastTestOutcome;
                profile.LastTestedAtUtc = existing.LastTestedAtUtc;
                profile.LastTestFingerprint = existing.LastTestFingerprint;
            }
            if (index >= 0) config.Profiles[index] = profile.Clone();
            else config.Profiles.Add(profile.Clone());
            if (use) { config.ActiveProfileId = profile.Id; config.PreferFreeEngine = false; }
            SaveLocked(config);
            if (use || config.ActiveProfileId == profile.Id)
            {
                try { ApplyActiveToCore(config); }
                catch (Exception exception) { throw new ProfileActivationException(profile.Id, exception); }
            }
        }
    }

    public static void DisableCliProfile(string id)
    {
        lock (Gate)
        {
            var config = Load();
            var profile = config.Profiles.FirstOrDefault(p => p.Id == id);
            if (profile?.CliConnection is { } connection) connection.Enabled = false;
            else if (profile?.DirectConnection is { } direct) direct.Enabled = false;
            else return;
            profile.LastTestOutcome = null; profile.LastTestedAtUtc = null; profile.LastTestFingerprint = null;
            SaveLocked(config);
            AiConnections.CliTranslationExecutor.CancelProfile(id);
        }
        PruneComparisonSettingsInStore();
    }

    public static CoreProductConfig SetProfileEnabled(string id, bool enabled)
    {
        CoreProductConfig saved;
        var changed = false;
        lock (Gate)
        {
            var config = Load();
            var profile = config.Profiles.FirstOrDefault(p => p.Id == id);
            if (profile is null)
            {
                return config;
            }
            profile.IsEnabled = enabled;
            if (!enabled && config.ActiveProfileId == id)
            {
                var next = config.Profiles.FirstOrDefault(p => p.Id != id && p.SupportsText && p.IsEnabled);
                config.ActiveProfileId = next?.Id ?? string.Empty;
                if (next is null)
                {
                    config.PreferFreeEngine = CanUseConfiguredFreeFallback();
                }
            }
            else if (enabled && string.IsNullOrEmpty(config.ActiveProfileId) && profile.SupportsText)
            {
                config.ActiveProfileId = id;
            }
            if (!enabled && string.Equals(config.VisionProfileId, id, StringComparison.Ordinal))
            {
                config.VisionProfileId = null;
            }
            SaveLocked(config);
            ApplyActiveToCore(config);
            saved = config;
            changed = true;
        }
        if (changed && !enabled)
        {
            PruneComparisonSettingsInStore();
        }
        return saved;
    }

    private static void SaveLocked(CoreProductConfig config)
    {
        var targetPath = EffectivePath;
        var dir = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }
        var json = JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true });

        // Same durability contract as the core settings: random temp file, flush,
        // atomic replace, previous copy kept as .bak. The in-memory cache is
        // updated only AFTER the file replace succeeds, so a failed save can
        // never leave memory and disk disagreeing.
        var tempPath = Path.Combine(
            string.IsNullOrEmpty(dir) ? "." : dir,
            $"{Path.GetFileName(targetPath)}.{Guid.NewGuid():N}.tmp");
        var bakPath = targetPath + ".bak";
        var bytes = System.Text.Encoding.UTF8.GetBytes(json);
        try
        {
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(true);
            }
            if (File.Exists(targetPath))
            {
                File.Copy(targetPath, bakPath, overwrite: true);
            }
            File.Move(tempPath, targetPath, overwrite: true);
            _cached = config.Clone();
            Interlocked.Increment(ref _revision);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch
                {
                    // Best effort cleanup of temp file
                }
            }
        }
    }

    /// <summary>
    /// Mirrors the default text profile (plus an optional same-protocol vision
    /// profile) into the core so the running app uses it immediately. Shared
    /// by the settings page and the footer quick switcher so both paths can
    /// never diverge.
    /// </summary>
    public static void ApplyActiveToCore(CoreProductConfig config)
    {
        var current = CoreBridge.GetSettings();
        var textProfile = config.TryGetActiveProfile();
        if (textProfile is null)
        {
            // Nothing configured: keep user preferences but drop every
            // provider detail, so the core can never mistake an empty setup
            // for an OpenAI service.
            CoreBridge.SaveSettings(current with
            {
                ProviderType = ProviderType.OpenAiCompatible,
                ApiBaseUrl = "https://api.openai.com/v1",
                TextEndpoint = "/chat/completions",
                VisionEndpoint = "/chat/completions",
                TextModel = string.Empty,
                VisionModel = string.Empty,
                ExtraHeaders = new Dictionary<string, string>(),
                SupportsText = true,
                SupportsVision = false,
                AllowInsecureTls = false,
                AllowLanEndpoints = false,
                VisionProvider = null,
            });
            return;
        }

        var settings = textProfile.ToProviderSettings(current) with
        {
            AllowLanEndpoints = textProfile.AllowLanEndpoints,
        };
        var visionProfile = config.TryGetVisionProfile();
        if (visionProfile is not null && visionProfile.SupportsVision &&
            !string.IsNullOrWhiteSpace(visionProfile.VisionModel))
        {
            // Never fold by host/protocol. The selected vision profile is an
            // independent route even when it happens to share the same URL,
            // and it carries its own LAN permission.
            settings = settings with
            {
                SupportsVision = true,
                VisionProvider = new VisionProviderOverride(
                    visionProfile.ProviderType,
                    visionProfile.ApiBaseUrl,
                    visionProfile.VisionEndpoint,
                    visionProfile.VisionModel,
                    visionProfile.ExtraHeaders,
                    visionProfile.AnthropicVersion,
                    visionProfile.AllowInsecureTls,
                    visionProfile.AllowLanEndpoints),
            };
        }
        else
        {
            settings = settings with { SupportsVision = false, VisionProvider = null };
        }
        CoreBridge.SaveSettings(settings);
    }

    public static Task ApplyActiveToCoreAsync(CoreProductConfig config) => Task.Run(() => ApplyActiveToCore(config));
    public static Task ApplyLatestToCoreAsync() => Task.Run(() =>
    {
        lock (Gate) ApplyActiveToCore(Load());
    });

    /// <summary>
    /// One-click text engine switch for the footer quick switcher. Validates
    /// readiness (key for cloud services, model and base URL) before saving,
    /// then applies to the core so the next translation uses it.
    /// </summary>
    public static bool TrySwitchActiveProfile(string profileId, out string error)
    {

        lock (Gate)
        {
            var config = Load();
            var profile = config.Profiles.FirstOrDefault(p => p.Id == profileId);
            if (profile is null)
            {
                error = "该引擎已不存在，请刷新列表。";
                return false;
            }
            if (!profile.SupportsText)
            {
                error = $"「{profile.Name}」未配置文字模型，不能作为文字引擎。";
                return false;
            }
            if (!IsProfileExecutable(profile, out var notReady))
            {
                error = $"无法切换到「{profile.Name}」：{notReady}。";
                return false;
            }
            config.ActiveProfileId = profile.Id;
            config.PreferFreeEngine = false;
            SaveLocked(config);
            ApplyActiveToCore(config);
            error = string.Empty;
            return true;
        }

    }

    /// <summary>
    /// 把内置免费引擎选为当前文字线路（仅文字；截图的视觉线路不变）。
    /// 先按出网策略校验：安全离线/断网/已拒绝授权时明确拒绝。
    /// </summary>
    public static bool TrySwitchToFreeEngine(out string error) =>
        TrySwitchToFreeEngine(FreeEngineProvider.Google, out error);

    public static bool TrySwitchToFreeEngine(FreeEngineProvider provider, out string error)
    {
        var settings = CoreBridge.GetSettings();
        if (!OutboundPolicy.AllowsFreeEngine(settings, out var denial))
        {
            error = denial is null
                ? "当前策略不允许使用免费引擎。"
                : $"{denial.Message} {denial.ActionableSuggestion}".Trim();
            return false;
        }
        var shell = ShellSettingsStore.Load();
        if (provider == FreeEngineProvider.Auto && shell.IsFreeRouteDisabled(FreeEngineProvider.Auto))
        {
            error = "自动优选需要至少启用一条常规公共线路（Google / Bing / MyMemory）；仅剩手动实验线路时请手动选择具体线路。";
            return false;
        }
        if (shell.FreeEngineProvider != provider)
        {
            ShellSettingsStore.Update(current => current with
            {
                FreeEngineProvider = provider,

            });
        }
        lock (Gate)
        {
            var config = Load();
            config.PreferFreeEngine = true;
            SaveLocked(config);
            ApplyActiveToCore(config);
            error = string.Empty;
            return true;
        }
    }

    public static bool TrySwitchToCustomTranslationApi(string customApiId, out string error)
    {
        var settings = CoreBridge.GetSettings();
        if (!OutboundPolicy.AllowsFreeEngine(settings, out var denial))
        {
            error = denial is null
                ? "当前策略不允许使用免费引擎。"
                : $"{denial.Message} {denial.ActionableSuggestion}".Trim();
            return false;
        }
        var entry = CustomTranslationApi.LoadAll().FirstOrDefault(x => string.Equals(x.Id, customApiId, StringComparison.Ordinal));
        if (entry is null)
        {
            error = "该自定义翻译 API 已不存在，请刷新列表。";
            return false;
        }
        if (!entry.IsEnabled)
        {
            CustomTranslationApi.SetEnabled(entry.Id, true);
        }
        ShellSettingsStore.Update(current => current with
        {
            FreeEngineProvider = FreeEngineProvider.Custom,
            ActiveCustomTranslationApiId = entry.Id,

        });
        lock (Gate)
        {
            var config = Load();
            config.PreferFreeEngine = true;
            SaveLocked(config);
            ApplyActiveToCore(config);
            error = string.Empty;
            return true;
        }
    }

    /// <summary>
    /// One-click vision engine switch. Pass null to make vision follow the
    /// text service again.
    /// </summary>
    public static bool TrySwitchVisionProfile(string? profileId, out string error)
    {
        lock (Gate)
        {
            var config = Load();
            if (profileId is not null)
            {
                var profile = config.Profiles.FirstOrDefault(p => p.Id == profileId);
                if (profile is null)
                {
                    error = "该引擎已不存在，请刷新列表。";
                    return false;
                }
                if (!profile.SupportsVision || string.IsNullOrWhiteSpace(profile.VisionModel))
                {
                    error = $"「{profile.Name}」未配置图片模型，不能作为图片引擎。";
                    return false;
                }
            }
            config.VisionProfileId = profileId;
            SaveLocked(config);
            ApplyActiveToCore(config);
            error = string.Empty;
            return true;
        }
    }

    private static bool IsProfileExecutable(ProviderProfile profile, out string notReady)
    {
        if (profile.ResolvedExecutionKind == AiConnections.EngineExecutionKind.ChatGptDirect)
        { var ready = profile.ExecutionFacts.TextCapable; notReady = ready ? "" : "请登录 ChatGPT 并选择模型"; return ready; }
        if (profile.ResolvedExecutionKind != AiConnections.EngineExecutionKind.NativeApi)
        {
            var facts = profile.ExecutionFacts;
            var ready = facts.TextCapable && facts.CliConnection is { } connection &&
                !string.IsNullOrWhiteSpace(connection.ExecutablePath) && File.Exists(connection.ExecutablePath) &&
                (facts.ExecutionKind != AiConnections.EngineExecutionKind.OmpRpc || !string.IsNullOrWhiteSpace(connection.UpstreamProviderId));
            notReady = ready ? string.Empty : "本机工具连接未配置完整或入口已失效";
            return ready;
        }
        if (string.IsNullOrWhiteSpace(profile.TextModel))
        {
            notReady = "缺少文字模型";
            return false;
        }
        if (string.IsNullOrWhiteSpace(profile.ApiBaseUrl))
        {
            notReady = "缺少 Base URL";
            return false;
        }
        if (ProviderSettings.ClassifyEndpoint(profile.ApiBaseUrl) == EndpointClass.Internet &&
            !HasResolvableApiKey(profile))
        {
            notReady = "尚未配置密钥";
            return false;
        }
        notReady = string.Empty;
        return true;
    }

    /// <summary>
    /// Credential presence resolved EXACTLY like execution resolves it:
    /// the profile's own target first, then the legacy pre-profile target
    /// for the active profile. Readiness and execution must never disagree
    /// about whether a key exists.
    /// </summary>
    private static bool HasResolvableApiKey(ProviderProfile profile)
    {
        try
        {
            return CredentialStore.HasApiKey(ResolveCredentialTargetFor(profile));
        }
        catch (Exception exception) when (
            exception is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Vault unavailable: fall back to the direct target probe.
            return !string.IsNullOrWhiteSpace(profile.CredentialTarget) &&
                CredentialStore.HasApiKey(profile.CredentialTarget);
        }
    }

    /// <summary>
    /// The ONE readiness rule for "is this text engine complete and
    /// executable" (model, base URL, credential for internet services).
    /// Every surface — settings, quick switcher, the main-window empty state
    /// — must ask here instead of re-deriving its own definition.
    /// </summary>
    public static bool IsTextEngineExecutable(ProviderProfile profile) =>
        IsProfileExecutable(profile, out _);

    /// <summary>
    /// True only when at least one fully executable user text engine exists.
    /// This is NOT the same as "translation is possible": the built-in free
    /// engine is a fallback route, never a configured user engine, and an
    /// incomplete profile (missing model, URL or key) does not count.
    /// </summary>
    public static bool HasConfiguredUserEngine()
    {
        try
        {
            return Load().Profiles.Any(profile =>
                profile.SupportsText && IsProfileExecutable(profile, out _));
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Deletes a profile from the configuration and updates active/vision defaults.
    /// </summary>
    public static bool TryDeleteProfile(
        CoreProductConfig config,
        string profileId,
        out ProviderProfile? deletedProfile,
        out bool wasTextDefault,
        out bool wasVisionDefault)
    {
        deletedProfile = config.Profiles.FirstOrDefault(p => p.Id == profileId);
        if (deletedProfile is null)
        {
            wasTextDefault = false;
            wasVisionDefault = false;
            return false;
        }

        wasTextDefault = profileId == config.ActiveProfileId;
        wasVisionDefault = profileId == config.VisionProfileId;
        var nextDefault = config.Profiles.FirstOrDefault(p => p.Id != profileId && p.IsEnabled && p.SupportsText);

        config.Profiles.RemoveAll(p => p.Id == profileId);
        if (wasTextDefault)
        {
            config.ActiveProfileId = nextDefault?.Id ?? string.Empty;
        }
        if (nextDefault is null && !config.Profiles.Any(p => p.IsEnabled && p.SupportsText))
        {
            config.PreferFreeEngine = CanUseConfiguredFreeFallback();
        }
        if (wasVisionDefault)
        {
            config.VisionProfileId = null;
        }
        try
        {
            ApplyActiveToCore(config);
        }
        catch
        {
            // Pure unit tests may call TryDeleteProfile without an initialized native core.
        }
        PruneComparisonSettingsInStoreCore(config);
        return true;
    }

    /// <summary>
    /// Decides the final profile id and the credential target for a save
    /// BEFORE any key is written. A new profile mints its own per-profile
    /// target; editing keeps the existing profile's own target — so a
    /// DeepSeek/Gemini/Claude key can never land in the OpenAI default slot.
    /// </summary>
    public static (string ProfileId, string CredentialTarget) ResolveSaveTarget(
        CoreProductConfig config, string? editingProfileId)
    {
        if (editingProfileId is null)
        {
            var mintedId = $"p-{Guid.NewGuid().ToString("N")[..10]}";
            return (mintedId, $"PopGlot/provider/{mintedId}");
        }

        var existing = config.Profiles.FirstOrDefault(profile => profile.Id == editingProfileId);
        if (existing is null)
        {
            return (editingProfileId, $"PopGlot/provider/{editingProfileId}");
        }
        return (existing.Id,
            string.IsNullOrWhiteSpace(existing.CredentialTarget)
                ? $"PopGlot/provider/{existing.Id}"
                : existing.CredentialTarget);
    }

    /// <summary>
    /// Resolves the two runtime routes end to end. The text route is the
    /// configured default service; the vision route is the default vision
    /// service only when it is genuinely usable — with its own complete
    /// provider contract, model and credential.
    /// Never fabricates a route from an empty config.
    /// </summary>
    public static (ProviderRoute? Text, ProviderRoute? Vision) ResolveRoutes()
    {
        var config = Load();
        // Text and vision are independent legs. A user who routes TEXT through
        // the built-in free engine or a custom API (no HTTP text profile) can
        // still own a vision-capable engine for screenshots; returning early
        // here used to make the vision leg vanish with the text leg.
        ProviderRoute? textRoute = null;
        if (config.TryGetActiveProfile() is { } textProfile)
        {
            textRoute = new ProviderRoute(textProfile, ResolveCredentialTargetFor(textProfile));
        }

        ProviderRoute? visionRoute = null;
        if (config.TryGetVisionProfile() is { } visionProfile && IsVisionReady(visionProfile))
        {
            visionRoute = new ProviderRoute(visionProfile, ResolveCredentialTargetFor(visionProfile));
        }
        return (textRoute, visionRoute);
    }

    public static TextProfileResolution ResolveTextProfileById(string? profileId)
    {
        if (string.IsNullOrWhiteSpace(profileId))
        {
            return new TextProfileResolution(null, IsMissing: true, IsDisabled: false, "引擎 ID 不能为空");
        }
        var config = Load();
        var profile = config.Profiles.FirstOrDefault(p => string.Equals(p.Id, profileId.Trim(), StringComparison.Ordinal));
        if (profile is null)
        {
            return new TextProfileResolution(null, IsMissing: true, IsDisabled: false, "该 AI 服务在当前配置中不存在或已被删除");
        }
        var cloned = profile.Clone();
        var route = new ProviderRoute(cloned, ResolveCredentialTargetFor(cloned));
        if (!cloned.IsEnabled)
        {
            return new TextProfileResolution(route, IsMissing: false, IsDisabled: true, $"「{cloned.Name}」已在设置中停用");
        }
        if (!cloned.SupportsText)
        {
            return new TextProfileResolution(route, IsMissing: false, IsDisabled: false, $"「{cloned.Name}」未配置文字模型");
        }
        if (!IsProfileExecutable(cloned, out var notReady))
        {
            return new TextProfileResolution(route, IsMissing: false, IsDisabled: false, notReady);
        }
        return new TextProfileResolution(route, IsMissing: false, IsDisabled: false, null);
    }

    public static ProviderRoute? TryResolveTextRouteById(string? profileId)
    {
        var resolution = ResolveTextProfileById(profileId);
        return resolution is { IsMissing: false, Route: not null } ? resolution.Route : null;
    }

    /// <summary>
    /// Resolves the actual screenshot state machine once. Callers render or
    /// execute this result instead of reimplementing privacy/availability
    /// rules independently.
    ///
    /// The shell OBSERVES (endpoints, permissions, OCR packs, configured
    /// routes); the Rust domain DECIDES via the shared decision table
    /// (<see cref="CoreBridge.SelectRoute"/>) — the same table the Rust side
    /// exercises, so the two languages cannot drift.
    /// </summary>
    public static ResolvedRoute ResolveRoute(ProviderSettings settings, bool localOcrAvailable)
    {
        var providers = ResolveRoutes();
        // Any non-loopback vision service — LAN or internet — receives the
        // screenshot bytes, so the image leaves the device. "Local" means the
        // machine itself, never "somewhere on our network".
        var visionClass = providers.Vision is null
            ? EndpointClass.Internet
            : ProviderSettings.ClassifyEndpoint(providers.Vision.Profile.ApiBaseUrl);
        var visionLeavesDevice = providers.Vision is not null && visionClass != EndpointClass.Loopback;

        // Vision reachability mirrors the Rust from_settings contract: network
        // on, safe mode off, and a key wherever the profile needs one.
        var visionReachable = settings.NetworkEnabled && !settings.SafeDevMode;
        var visionCredentialPresent = providers.Vision is not null &&
            (providers.Vision.Profile.IsLocal ||
             !string.IsNullOrWhiteSpace(_credentialProbe(providers.Vision.CredentialTarget)));
        var visionConfigured = providers.Vision is not null && visionReachable && visionCredentialPresent;

        var config = Load();
        var textRouteAvailable = providers.Text is not null || IsFreeOrCustomTextRouteAvailable(config, settings);
        var facts = new ScreenshotRouteFacts(
            RequestedMode: settings.Mode.ToString(),
            VisionConfigured: visionConfigured,
            VisionEndpointClass: visionClass switch
            {
                EndpointClass.Loopback => "loopback",
                EndpointClass.PrivateNetwork => "private",
                _ => "internet",
            },
            ImageUploadAllowed: settings.AllowImageUploadInAuto,
            AllowLanEndpoints: providers.Vision?.Profile.AllowLanEndpoints ?? settings.AllowLanEndpoints,
            LocalOcrAvailable: localOcrAvailable,
            TextRouteAvailable: textRouteAvailable);

        var decision = CoreBridge.SelectRoute(facts);
        var pipeline = decision.SelectedMode switch
        {
            TranslationMode.VisionDirect => ScreenshotPipeline.VisionDirect,
            TranslationMode.VisionOcr => ScreenshotPipeline.VisionOcr,
            TranslationMode.LocalOcr => ScreenshotPipeline.LocalOcr,
            _ => ScreenshotPipeline.Unavailable,
        };
        // "auto_unavailable" means NO pipeline can run (no OCR engine and no
        // admitted vision route): the pipeline is Unavailable even though the
        // decision names LocalOcr as the non-existent fallback.
        if (decision.ReasonCode == "auto_unavailable" ||
            decision.ReasonCode == "forced_local_ocr_without_engine")
        {
            pipeline = ScreenshotPipeline.Unavailable;
        }
        // A decision whose selected mode still needs the vision route can only
        // render when that route actually exists (Auto might pick LocalOcr).
        var unusable =
            pipeline is ScreenshotPipeline.VisionDirect or ScreenshotPipeline.VisionOcr &&
            (providers.Vision is null || !visionConfigured);
        if (unusable)
        {
            pipeline = ScreenshotPipeline.Unavailable;
        }
        return new ResolvedRoute(
            providers.Text, providers.Vision, pipeline, decision.MayUploadImage, decision.ExplanationZh);
    }

    /// <summary>
    /// Credential probe for vision reachability. Resolved once per call; the
    /// seam exists so the isolated test host can redirect it to the in-memory
    /// vault.
    /// </summary>
    private static Func<string, string?> _credentialProbe = target => CredentialStore.LoadApiKey(target);

    /// <summary>
    /// Full vision readiness: a model must be named, and an internet service
    /// must hold a key. Loopback and LAN services may be keyless; LAN still
    /// needs its own permission at execution time. Capability state is layered
    /// on by the UI (verified or declared-unknown) because no catalog
    /// guarantees input modality.
    /// </summary>
    public static bool IsVisionReady(ProviderProfile profile)
    {
        if (!profile.IsEnabled || !profile.SupportsVision || string.IsNullOrWhiteSpace(profile.VisionModel))
        {
            return false;
        }
        if (ProviderSettings.ClassifyEndpoint(profile.ApiBaseUrl) != EndpointClass.Internet)
        {
            return true;
        }
        try
        {
            // Readiness and execution must resolve credentials identically.
            // Legacy installs may still hold the active profile's key in the
            // pre-profile target; rejecting vision before that fallback is
            // consulted makes a correctly configured dual-purpose service
            // appear unavailable while text translation still works.
            var resolvedTarget = ResolveCredentialTargetFor(profile);
            return CredentialStore.HasApiKey(resolvedTarget);
        }
        catch (Exception)
        {
            return false;
        }
    }

    internal static bool IsComparisonRefAvailable(
        ComparisonEngineRef reference,
        CoreProductConfig? config = null,
        ShellSettings? shell = null)
    {
        if (reference is null)
        {
            return false;
        }
        IReadOnlyList<CustomTranslationApiOptions>? customApis = null;
        if (reference.Kind == ComparisonEngineKind.CustomApi)
        {
            try
            {
                customApis = CustomTranslationApi.LoadAll();
            }
            catch
            {
                customApis = [];
            }
        }
        return IsComparisonRefAvailableCore(reference, config, shell, customApis);
    }

    internal static bool IsComparisonRefAvailable(
        ComparisonEngineRef reference,
        CoreProductConfig? config,
        ShellSettings? shell,
        IReadOnlyList<CustomTranslationApiOptions>? customApis)
    {
        if (reference is null)
        {
            return false;
        }
        return IsComparisonRefAvailableCore(reference, config, shell, customApis);
    }

    internal static void PruneComparisonSettingsInStore() =>
        PruneComparisonSettingsInStoreCore(configOverride: null);

    private static void PruneComparisonSettingsInStoreCore(CoreProductConfig? configOverride)
    {
        try
        {
            var current = ShellSettingsStore.Load();
            if (current.TranslationComparison is null)
            {
                return;
            }
            var config = configOverride ?? Load();
            var customApis = CustomTranslationApi.LoadAll();
            var pruned = current.TranslationComparison.PruneUnavailable(reference =>
                IsComparisonRefAvailableCore(reference, config, current, customApis));
            var persisted = ComparisonSettings.NormalizeForPersistence(pruned);
            if (AreComparisonSettingsEquivalent(persisted, current.TranslationComparison))
            {
                return;
            }

            ShellSettingsStore.Update(latest =>
            {
                if (latest.TranslationComparison is null)
                {
                    return latest;
                }
                var latestPruned = latest.TranslationComparison.PruneUnavailable(reference =>
                    IsComparisonRefAvailableCore(reference, config, latest, customApis));
                var latestPersisted = ComparisonSettings.NormalizeForPersistence(latestPruned);
                return AreComparisonSettingsEquivalent(latestPersisted, latest.TranslationComparison)
                    ? latest
                    : latest with { TranslationComparison = latestPersisted };
            });
        }
        catch
        {
            // Best-effort cleanup; must not crash callers on transient IO/test hosts.
        }
    }

    private static bool IsComparisonRefAvailableCore(
        ComparisonEngineRef reference,
        CoreProductConfig? config,
        ShellSettings? shell,
        IReadOnlyList<CustomTranslationApiOptions>? customApis)
    {
        var normalized = reference.Normalize();
        if (normalized is null)
        {
            return false;
        }
        switch (normalized.Kind)
        {
            case ComparisonEngineKind.Profile:
                config ??= Load();
                var profile = config.Profiles.FirstOrDefault(p =>
                    string.Equals(p.Id, normalized.Id, StringComparison.Ordinal));
                return profile is { IsEnabled: true, SupportsText: true } &&
                    (!profile.ExecutionFacts.IsManagedExecution || profile.ExecutionFacts.TextCapable);

            case ComparisonEngineKind.FreeProvider:
                if (!Enum.TryParse<FreeEngineProvider>(normalized.Id, ignoreCase: true, out var provider) ||
                    !ComparisonEngineRef.IsSupportedFreeProvider(provider))
                {
                    return false;
                }
                shell ??= ShellSettingsStore.Load();
                return !shell.IsFreeRouteDisabled(provider);

            case ComparisonEngineKind.CustomApi:
                customApis ??= CustomTranslationApi.LoadAll();
                var custom = customApis.FirstOrDefault(x =>
                    string.Equals(x.Id, normalized.Id, StringComparison.Ordinal));
                return custom is { IsEnabled: true };

            default:
                return false;
        }
    }

    private static bool AreComparisonSettingsEquivalent(ComparisonSettings? a, ComparisonSettings? b)
    {
        if (a is null && b is null) return true;
        if (a is null || b is null) return false;
        if (a.Enabled != b.Enabled) return false;
        var listA = a.Engines ?? [];
        var listB = b.Engines ?? [];
        if (listA.Count != listB.Count) return false;
        for (var i = 0; i < listA.Count; i++)
        {
            if (listA[i] != listB[i]) return false;
        }
        return true;
    }

    private static bool IsFreeOrCustomTextRouteAvailable(CoreProductConfig config, ProviderSettings settings)
    {
        if (!config.PreferFreeEngine)
        {
            return false;
        }
        try
        {
            var shell = ShellSettingsStore.Load();
            if (shell.FreeEngineProvider == FreeEngineProvider.Custom)
            {
                var custom = CustomTranslationApi.LoadActive(shell.ActiveCustomTranslationApiId);
                var key = CustomTranslationApi.LoadApiKeyFor(custom);
                return OutboundPolicy.TryAuthorizeCustomApi(settings, custom, key, out _, out _);
            }
            if (!OutboundPolicy.AllowsFreeEngine(settings, out _))
            {
                return false;
            }
            if (shell.FreeEngineProvider == FreeEngineProvider.Auto)
            {
                return !shell.IsFreeRouteDisabled(FreeEngineProvider.Google) ||
                       !shell.IsFreeRouteDisabled(FreeEngineProvider.Bing) ||

                       !shell.IsFreeRouteDisabled(FreeEngineProvider.MyMemory);
            }
            return !shell.IsFreeRouteDisabled(shell.FreeEngineProvider);
        }
        catch
        {
            return false;
        }
    }

    private static bool CanUseConfiguredFreeFallback()
    {
        try
        {
            var shell = ShellSettingsStore.Load();
            if (shell.FreeEngineConsent == FreeEngineConsent.Denied)
            {
                return false;
            }
            if (shell.FreeEngineProvider == FreeEngineProvider.Custom)
            {
                return CustomTranslationApi.LoadActive(shell.ActiveCustomTranslationApiId).IsEnabled;
            }
            if (shell.FreeEngineProvider == FreeEngineProvider.Auto)
            {
                return shell.HasAnyAutoFreeRouteEnabled();
            }
            // Do not auto-fall back to manual-only experimental routes unless already explicitly chosen
            return !shell.IsFreeRouteDisabled(shell.FreeEngineProvider) &&
                   Array.IndexOf(ShellSettings.AutoEligibleFreeProviders, shell.FreeEngineProvider) >= 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Resolves the credential target for a specific profile.</summary>
    public static string ResolveCredentialTargetFor(ProviderProfile profile)
    {
        if (profile.ExecutionFacts.IsManagedExecution || profile.CredentialCleared) return string.Empty;
        if (!CredentialOriginBinding.CanReuseStoredCredential(profile, profile.ApiBaseUrl))
        {
            return string.Empty;
        }
        return string.IsNullOrWhiteSpace(profile.CredentialTarget)
            ? $"PopGlot/provider/{profile.Id}"
            : profile.CredentialTarget;
    }

    /// <summary>
    /// Resolves where the active profile's API key lives.
    /// </summary>
    public static string ResolveActiveCredentialTarget()
    {
        try
        {
            var profile = Load().TryGetActiveProfile();
            if (profile is not null)
            {
                return ResolveCredentialTargetFor(profile);
            }
        }
        catch (Exception exception) when (
            exception is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }
        return string.Empty;
    }

    /// <summary>
    /// Sanitizes an imported <see cref="CoreProductConfig"/> against this installation's
    /// local state so cross-machine restores preserve portable service settings while
    /// never trusting foreign credential targets/origins, CLI executable paths/enablement,
    /// or ChatGPT Direct account bindings without local verification.
    /// </summary>
    internal static CoreProductConfig SanitizeImportedConfig(
        CoreProductConfig imported,
        CoreProductConfig? localCurrent,
        Func<string, bool>? hasApiKey = null,
        Func<string, bool>? hasDirectCredentials = null,
        Func<string, bool>? fileExists = null,
        Func<string, bool>? hasLocalDirectAccount = null)
    {
        ArgumentNullException.ThrowIfNull(imported);
        var sanitized = imported.Clone();
        var keyCheck = hasApiKey ?? CredentialStore.HasApiKey;
        var directCredCheck = hasDirectCredentials ?? AiConnections.ChatGptAccountStore.HasCredentials;
        var pathCheck = fileExists ?? File.Exists;
        var directAccountCheck = hasLocalDirectAccount ??
            (accountId => AiConnections.ChatGptAccountStore.List().Any(a => string.Equals(a.Id, accountId, StringComparison.Ordinal)));

        var localProfiles = localCurrent?.Profiles ?? [];
        var usedTargets = new HashSet<string>(
            localProfiles.Select(p => p.CredentialTarget).Where(t => !string.IsNullOrWhiteSpace(t)),
            StringComparer.Ordinal);

        foreach (var profile in sanitized.Profiles)
        {
            profile.LastTestOutcome = null;
            profile.LastTestedAtUtc = null;
            profile.LastTestFingerprint = null;

            var localById = localProfiles.FirstOrDefault(p =>
                string.Equals(p.Id, profile.Id, StringComparison.Ordinal));
            var execKind = profile.ResolvedExecutionKind;

            if (execKind is AiConnections.EngineExecutionKind.CodexAppServer or AiConnections.EngineExecutionKind.OmpRpc)
            {
                if (profile.CliConnection is { } cli)
                {
                    var localCliMatch = localById is not null &&
                        localById.ResolvedExecutionKind == execKind &&
                        localById.CliConnection is { Enabled: true } lc &&
                        !string.IsNullOrWhiteSpace(lc.ExecutablePath) &&
                        pathCheck(lc.ExecutablePath)
                        ? localById.CliConnection
                        : null;

                    if (localCliMatch is not null)
                    {
                        cli.ExecutablePath = localCliMatch.ExecutablePath;
                        cli.ExpectedVersion = localCliMatch.ExpectedVersion;
                        cli.Enabled = localCliMatch.Enabled;
                    }
                    else
                    {
                        cli.ExecutablePath = string.Empty;
                        cli.ExpectedVersion = string.Empty;
                        cli.Enabled = false;
                        cli.ModelCapability = null;
                        profile.IsEnabled = false;
                    }
                }
                profile.CredentialOrigin = string.Empty;
                profile.CredentialCleared = false;
                continue;
            }

            if (execKind == AiConnections.EngineExecutionKind.ChatGptDirect)
            {
                if (profile.DirectConnection is { } direct)
                {
                    var accountValid = !string.IsNullOrWhiteSpace(direct.AccountId) &&
                        directCredCheck(direct.AccountId) &&
                        (localById?.DirectConnection?.AccountId == direct.AccountId || directAccountCheck(direct.AccountId));
                    if (!accountValid)
                    {
                        direct.AccountId = string.Empty;
                        direct.Enabled = false;
                        profile.IsEnabled = false;
                    }
                }
                profile.CredentialOrigin = string.Empty;
                profile.CredentialCleared = false;
                continue;
            }

            if (execKind == AiConnections.EngineExecutionKind.NativeApi)
            {
                var localMatch = localProfiles.FirstOrDefault(p =>
                    !p.ExecutionFacts.IsManagedExecution &&
                    !p.CredentialCleared &&
                    ((!string.IsNullOrWhiteSpace(profile.CredentialTarget) &&
                      string.Equals(p.CredentialTarget, profile.CredentialTarget, StringComparison.Ordinal)) ||
                     (string.IsNullOrWhiteSpace(profile.CredentialTarget) &&
                      string.Equals(p.Id, profile.Id, StringComparison.Ordinal))) &&
                    CredentialOriginBinding.CanReuseStoredCredential(p, profile.ApiBaseUrl));

                bool hasLocalVerifiedKey = false;
                if (localMatch is not null && !string.IsNullOrWhiteSpace(localMatch.CredentialTarget))
                {
                    try { hasLocalVerifiedKey = keyCheck(localMatch.CredentialTarget); }
                    catch { hasLocalVerifiedKey = false; }
                }

                if (localMatch is not null && hasLocalVerifiedKey)
                {
                    profile.CredentialTarget = localMatch.CredentialTarget;
                    profile.CredentialOrigin = CredentialOriginBinding.NormalizeOrEmpty(profile.ApiBaseUrl);
                    profile.CredentialCleared = false;
                }
                else
                {
                    profile.CredentialOrigin = string.Empty;
                    profile.CredentialCleared = true;
                    profile.CredentialRevision++;

                    var candidateTarget = profile.CredentialTarget;
                    var targetOccupiedByOther = !string.IsNullOrWhiteSpace(candidateTarget) && usedTargets.Contains(candidateTarget);
                    var targetHasUnverifiedKey = false;
                    if (!string.IsNullOrWhiteSpace(candidateTarget))
                    {
                        try { targetHasUnverifiedKey = keyCheck(candidateTarget); }
                        catch { targetHasUnverifiedKey = true; }
                    }

                    if (string.IsNullOrWhiteSpace(candidateTarget) || targetOccupiedByOther || targetHasUnverifiedKey)
                    {
                        profile.CredentialTarget = $"PopGlot/provider/{profile.Id}-{Guid.NewGuid().ToString("N")[..8]}";
                    }
                }
                if (!string.IsNullOrWhiteSpace(profile.CredentialTarget))
                {
                    usedTargets.Add(profile.CredentialTarget);
                }
            }
        }

        sanitized.LegacyGlobalKeyMigrated = true;
        return sanitized;
    }

    /// <summary>
    /// Patches verification fields on the latest saved config. A missing engine
    /// is not reinserted. A connection or credential revision mismatch leaves
    /// the latest config untouched.
    /// </summary>
    public static VerificationApplyResult TryPatchVerification(
        VerificationLease lease,
        string outcome,
        DateTime testedAtUtc)
    {
        if (string.IsNullOrWhiteSpace(lease.ProfileId) || string.IsNullOrWhiteSpace(outcome))
        {
            return VerificationApplyResult.Stale;
        }

        lock (Gate)
        {
            var config = Load();
            var profile = config.Profiles.FirstOrDefault(item => item.Id == lease.ProfileId);
            if (profile is null)
            {
                return VerificationApplyResult.Missing;
            }

            if (profile.CredentialRevision != lease.CredentialRevision ||
                !string.Equals(
                    ProfileVerification.ConnectionVersion(profile),
                    lease.ConnectionVersion,
                    StringComparison.Ordinal))
            {
                return VerificationApplyResult.Stale;
            }

            profile.LastTestOutcome = outcome;
            profile.LastTestedAtUtc = testedAtUtc;
            profile.LastTestFingerprint = lease.EvidenceFingerprint;
            Save(config);
            return VerificationApplyResult.Applied;
        }
    }

    /// <summary>
    /// Drops verification evidence and advances the credential revision after
    /// the vault write has already succeeded. Throws when the config cannot
    /// be saved, leaving the previous cache in place.
    /// </summary>
    public static bool NoteCredentialChanged(string profileId, bool clearOrigin = false)
    {
        lock (Gate)
        {
            var config = Load();
            var profile = config.Profiles.FirstOrDefault(item => item.Id == profileId);
            if (profile is null)
            {
                return false;
            }

            if (clearOrigin)
            {
                profile.CredentialOrigin = string.Empty;
                profile.CredentialCleared = true;
            }
            else
            {
                profile.CredentialCleared = false;
            }
            profile.CredentialRevision++;
            profile.LastTestOutcome = null;
            profile.LastTestedAtUtc = null;
            profile.LastTestFingerprint = null;
            Save(config);
            return true;
        }
    }
}
