using System.Diagnostics;
using PopGlot.Windows.Services.AiConnections;

namespace PopGlot.Windows.Services;

internal sealed record LibraryHistoryItemDto(
    string Id,
    string CreatedAtIso,
    string TimeLabel,
    string SourceKind,
    string EngineName,
    string BrandKey,
    string Source,
    string Translation,
    string Explanation,
    string SourceLanguage,
    string TargetLanguage,
    string LanguagePair,
    string WorkbenchSourceTag,
    string WorkbenchTargetTag,
    IReadOnlyList<string> ProtectedTerms);

internal sealed record LibraryVocabItemDto(
    string Id,
    string CreatedAtIso,
    string TimeLabel,
    string Word,
    string Phonetic,
    string Translation,
    string Explanation,
    string SourceLanguage,
    string TargetLanguage,
    string LanguagePair,
    string WorkbenchSourceTag,
    string WorkbenchTargetTag,
    IReadOnlyList<string> Tags);

internal sealed record LibraryGlossaryItemDto(
    string SourceTerm,
    string TargetTerm,
    bool KeepOriginal,
    bool Enabled,
    string ScopeLabel);

internal sealed record LibraryCountsDto(int History, int Vocab, int Glossary);

internal sealed record LibraryQueryOptions(
    string? Tab = null,
    string? Query = null,
    int Offset = 0,
    int? Limit = null,
    bool Append = false);

internal sealed record LibraryStatePayload(
    string Type,
    string? RequestId,
    bool Ok,
    string? Message,
    IReadOnlyList<LibraryHistoryItemDto> History,
    IReadOnlyList<LibraryVocabItemDto> Vocab,
    IReadOnlyList<LibraryGlossaryItemDto> Glossary,
    LibraryCountsDto Counts,
    bool VocabularyReadOnly,
    string? VocabularyNotice,
    bool HistoryEnabled,
    string IncludedTab = "all",
    int Offset = 0,
    int? Limit = null,
    int? TotalMatched = null,
    bool HasMore = false,
    bool Append = false,
    string? Query = null,
    Guid? UndoTicketId = null,
    DateTime? UndoExpiresUtc = null,
    string? UndoLabel = null);

internal sealed record LibraryExportPayload(
    string Type,
    string? RequestId,
    bool Ok,
    string? Message,
    string Tab,
    string Format,
    string Content,
    string SuggestedFileName,
    int Count);

internal sealed record EngineTemplateDto(
    string PresetId,
    string Name,
    string BrandKey,
    string ProviderType,
    string ApiBaseUrl,
    string TextEndpoint,
    string DefaultModel,
    bool IsLocal,
    string? Hint);

internal sealed record EngineCapabilitySummaryDto(
    string EffectiveCapabilityMode,
    string CapabilitySource,
    string CapabilityLabel,
    bool SupportsThinkingControl,
    bool SupportsOff,
    IReadOnlyList<string> SupportedLevels,
    bool OmitsReasoningControl,
    string EffectiveLevelLabel,
    string WireControlPreview,
    string OutputCapField,
    bool SharesOutputBudget,
    bool UsesManualBudget,
    uint ManualThinkingBudget,
    uint MinRequiredOutputTokens,
    bool IsValid,
    string? ConflictReason,
    IReadOnlyList<string> Notes);

internal sealed record EnginesAssessmentPayload(
    string Type,
    string? RequestId,
    string? ViewKey,
    EngineCapabilitySummaryDto Capability);

internal sealed record EngineProfileDto(
    string Id,
    string Name,
    string ShortName,
    string BrandKey,
    string ExecutionKind,
    bool IsManagedExecution,
    string ProviderType,
    string ApiBaseUrl,
    string TextEndpoint,
    string TextModel,
    string VisionEndpoint,
    string VisionModel,
    bool SupportsVision,
    string ReasoningLevel,
    uint ContextTokens,
    uint OutputTokens,
    bool IsLocal,
    bool AllowLanEndpoints,
    bool IsEnabled,
    bool IsActive,
    bool HasKey,
    bool IsExecutable,
    string? NotReadyReason,
    string? LastTestOutcome,
    long? LastTestLatencyMs,
    string StatusText,
    string StatusTone,
    bool InComparison,
    bool ComparisonAutoExpand,
    string CapabilityMode = "FollowModel",
    string CompatibleModelId = "",
    EngineCapabilitySummaryDto? Capability = null,
    string CredentialOrigin = "");

internal sealed record EngineFreeRouteDto(
    string Id,
    string Name,
    string BrandKey,
    string Detail,
    bool IsEnabled,
    bool IsActive,
    bool? LastHealthOk,
    long? LastHealthLatencyMs,
    string? LastHealthMessage);

internal sealed record EngineCustomApiDto(
    string Id,
    string Name,
    string BrandKey,
    string Endpoint,
    string RequestTemplate,
    string ResponsePointer,
    string ApiKeyHeader,
    string ApiKeyPrefix,
    bool HasKey,
    bool IsEnabled,
    bool IsActive);

internal sealed record CustomApiPresetDto(
    string PresetId,
    string BrandKey,
    string Name,
    string Endpoint,
    string RequestTemplate,
    string ResponsePointer,
    string ApiKeyHeader,
    string ApiKeyPrefix,
    string Hint);

internal sealed record ComparisonEngineItemDto(
    string Kind,
    string Id,
    string CanonicalKey,
    string DisplayName,
    string Detail,
    string BrandKey,
    bool AutoExpand,
    bool IsExecutable,
    string? WarningText);

internal sealed record ComparisonConfigDto(
    bool Enabled,
    int MaxEngines,
    int MinActiveEngines,
    IReadOnlyList<ComparisonEngineItemDto> Selected,
    IReadOnlyList<ComparisonEngineItemDto> Candidates);

internal sealed record TrayHotkeysDto(
    string Selection,
    string Screenshot,
    string QuickSearch,
    string Workbench);

internal sealed record TrayEngineOptionDto(
    string Kind,
    string Id,
    string Name,
    string BrandKey,
    bool IsActive,
    bool IsExecutable);

internal sealed record TrayPreviewDto(
    string ActiveLabel,
    string ActiveDetail,
    string ActiveTone,
    bool IsComparison,
    bool OfflineMode,
    bool SafeDevMode,
    bool NetworkEnabled,
    TrayHotkeysDto Hotkeys,
    IReadOnlyList<TrayEngineOptionDto> QuickEngines);

internal sealed record EnginesStatePayload(
    string Type,
    string? RequestId,
    bool Ok,
    string? Message,
    IReadOnlyList<EngineTemplateDto> Templates,
    IReadOnlyList<CustomApiPresetDto> CustomApiPresets,
    IReadOnlyList<EngineProfileDto> Profiles,
    IReadOnlyList<EngineFreeRouteDto> FreeRoutes,
    IReadOnlyList<EngineCustomApiDto> CustomApis,
    ComparisonConfigDto Comparison,
    TrayPreviewDto Tray,
    string? AffectedId = null,
    string? LegacyCredentialNotice = null);

internal sealed record EngineTestResultPayload(
    string Type,
    string? RequestId,
    string? Id,
    bool Ok,
    string Outcome,
    long? LatencyMs,
    string Message,
    string? ProtocolLabel = null,
    string? ModelId = null,
    string? EffectiveReasoning = null,
    bool? HasResponseBody = null,
    bool? UpstreamConfirmed = null,
    string? FinishReason = null,
    ushort? StatusCode = null,
    string? Detail = null);

internal sealed record SaveEngineProfileCommand(
    string? Id,
    string Name,
    string ProviderType,
    string ApiBaseUrl,
    string TextEndpoint,
    string TextModel,
    string? ApiKey,
    bool ClearKey,
    bool IsEnabled,
    bool MakePrimary,
    bool? AllowLanEndpoints,
    bool? ComparisonStandby,
    string? VisionEndpoint = null,
    string? VisionModel = null,
    bool? SupportsVision = null,
    string? ReasoningLevel = null,
    uint? ContextTokens = null,
    uint? OutputTokens = null,
    string? CapabilityMode = null,
    string? CompatibleModelId = null);

internal sealed record SaveCustomApiCommand(
    string? Id,
    string Name,
    string Endpoint,
    string RequestTemplate,
    string ResponsePointer,
    string ApiKeyHeader,
    string ApiKeyPrefix,
    string? ApiKey,
    bool ClearKey,
    bool IsEnabled,
    bool MakePrimary);

internal sealed record TestCustomApiCommand(
    string? Id,
    string Name,
    string Endpoint,
    string RequestTemplate,
    string ResponsePointer,
    string ApiKeyHeader,
    string ApiKeyPrefix,
    string? ApiKey,
    bool ClearKey = false);

internal sealed record SaveComparisonItemCommand(
    string Kind,
    string Id,
    bool AutoExpand);

internal sealed record SaveComparisonCommand(
    bool Enabled,
    IReadOnlyList<SaveComparisonItemCommand> Engines);

internal sealed record TestEngineProfileCommand(
    string? Id,
    string Name,
    string ProviderType,
    string ApiBaseUrl,
    string TextEndpoint,
    string TextModel,
    string? ApiKey,
    bool? AllowLanEndpoints = null,
    bool ClearKey = false,
    string? ReasoningLevel = null,
    uint? ContextTokens = null,
    uint? OutputTokens = null,
    string? CapabilityMode = null,
    string? CompatibleModelId = null,
    bool? AllowInsecureTls = null);

internal sealed record AssessEngineDraftCommand(
    string? ViewKey,
    string? Id,
    string? ProviderType,
    string? TextModel,
    string? ReasoningLevel,
    uint? ContextTokens,
    uint? OutputTokens,
    string? CapabilityMode,
    string? CompatibleModelId);

internal sealed class LibraryAndEnginesDependencies
{
    public Func<ProviderSettings, bool, GenerationPolicyAssessmentDto>? AssessGenerationPolicy { get; init; }
    public Func<CoreProductConfig> LoadConfig { get; init; } = ProfileManager.Load;
    public Func<ProviderProfile, string?, CoreProductConfig> SaveApiProfile { get; init; } = ProfileManager.SaveApiProfile;
    public Func<string, bool, CoreProductConfig> SetProfileEnabled { get; init; } = ProfileManager.SetProfileEnabled;
    public Func<CoreProductConfig, Task> SaveConfigAsync { get; init; } = ProfileManager.SaveAsync;
    public Func<CoreProductConfig, Task> ApplyActiveToCoreAsync { get; init; } = ProfileManager.ApplyActiveToCoreAsync;
    public Func<Task> ApplyLatestToCoreAsync { get; init; } = ProfileManager.ApplyLatestToCoreAsync;
    public Func<string, (bool Ok, string Error)> SwitchActiveProfile { get; init; } =
        id => (ProfileManager.TrySwitchActiveProfile(id, out var err), err);
    public Func<FreeEngineProvider, (bool Ok, string Error)> SwitchToFreeEngine { get; init; } =
        p => (ProfileManager.TrySwitchToFreeEngine(p, out var err), err);
    public Func<string, (bool Ok, string Error)> SwitchToCustomApi { get; init; } =
        id => (ProfileManager.TrySwitchToCustomTranslationApi(id, out var err), err);
    public Func<ShellSettings> LoadShellSettings { get; init; } = () => ShellSettingsStore.Load();
    public Func<Func<ShellSettings, ShellSettings>, ShellSettings> UpdateShellSettings { get; init; } =
        fn => ShellSettingsStore.Update(fn);
    public Func<ProviderSettings> GetCoreSettings { get; init; } = CoreBridge.GetSettings;
    public Func<Func<ProviderSettings, ProviderSettings>, Task> UpdateCoreSettingsAsync { get; init; } =
        CoreBridge.UpdateSettingsAsync;
    public Func<ProviderSettings, string, Task<TranslationResponse>> TestConnectionDraftAsync { get; init; } =
        (draft, key) => CoreBridge.TestConnectionDraftAsync(draft, key);
    public Func<ProviderProfile, CancellationToken, Task<TranslationResponse>> TestManagedProfileAsync { get; init; } =
        (profile, ct) => CliTranslationExecutor.Stream(profile, "Hello world", "en", "zh", null, ct).Completion;
    public Func<FreeEngineProvider, bool, FreeEngineAuthorization?, Task<FreeTranslateService.FreeEngineHealth>> ProbeFreeRouteAsync { get; init; } =
        (provider, force, auth) => FreeTranslateService.GetHealthAsync(provider, force, auth);
    public Func<string, bool> HasApiKey { get; init; } = target => CredentialStore.HasApiKey(target);
    public Func<string, string?> LoadApiKey { get; init; } = target => CredentialStore.LoadApiKey(target);
    public Action<string, string> SaveApiKey { get; init; } = (key, target) => CredentialStore.SaveApiKey(key, target);
    public Action<string> DeleteApiKey { get; init; } = target => CredentialStore.DeleteApiKey(target);
    public Func<IReadOnlyList<GlossaryEntry>> LoadGlossary { get; init; } = GlossaryStore.Load;
    public Func<string?> GetLegacyCredentialNotice { get; init; } = ProfileManager.GetLegacyCredentialRebindNotice;
    public Func<IEnumerable<GlossaryEntry>, IReadOnlyList<GlossaryEntry>> SaveGlossary { get; init; } = GlossaryStore.Save;
    public Func<GlossaryEntry, IReadOnlyList<GlossaryEntry>> UpsertGlossary { get; init; } = GlossaryStore.Upsert;
    public Func<string, bool> RemoveGlossary { get; init; } = GlossaryStore.Remove;
    public Func<IReadOnlyList<CustomTranslationApiOptions>> LoadCustomApis { get; init; } = CustomTranslationApi.LoadAll;
    public Func<CustomTranslationApiOptions, bool, CustomTranslationApiOptions> SaveCustomApiEntry { get; init; } = CustomTranslationApi.SaveEntry;
    public Func<string, bool, CustomTranslationApiStore> SetCustomApiEnabled { get; init; } = CustomTranslationApi.SetEnabled;
    public Func<string, CustomTranslationApiStore> DeleteCustomApi { get; init; } = CustomTranslationApi.DeleteEntry;
    public Func<string?, CustomTranslationApiOptions> LoadActiveCustomApi { get; init; } = CustomTranslationApi.LoadActive;
    public Func<CustomTranslationApiOptions, string?, FreeEngineAuthorization, CancellationToken, Task<TranslationResponse>> TestCustomApiAsync { get; init; } =
        (options, key, auth, ct) => CustomTranslationApi.TranslateAsync(
            "Hello world", "en", "zh", auth, ct, options,
            keyOverride: key ?? string.Empty,
            clearKey: key is null);
}

internal sealed class LibraryAndEnginesAdapter
{

    private static readonly EngineTemplateDto[] BuiltInTemplates =
    [
        CreateTemplate("openai", "OpenAI", "openai", ProviderType.OpenAiCompatible, "https://api.openai.com/v1", "/chat/completions", "gpt-4o-mini", false),
        CreateTemplate("claude", "Anthropic Claude", "claude", ProviderType.AnthropicMessages, "https://api.anthropic.com", "/v1/messages", "claude-3-5-sonnet-latest", false),
        CreateTemplate("deepseek", "DeepSeek", "deepseek", ProviderType.OpenAiCompatible, "https://api.deepseek.com/v1", "/chat/completions", "deepseek-chat", false),
        CreateTemplate("gemini", "Google Gemini", "gemini", ProviderType.GeminiGenerateContent, "https://generativelanguage.googleapis.com", "/v1beta/models/{model}:generateContent", "gemini-2.5-flash", false),
        CreateTemplate("qwen", "通义千问", "qwen", ProviderType.OpenAiCompatible, "https://dashscope.aliyuncs.com/compatible-mode/v1", "/chat/completions", "qwen-plus", false),
        CreateTemplate("kimi", "Kimi", "kimi", ProviderType.OpenAiCompatible, "https://api.moonshot.cn/v1", "/chat/completions", "moonshot-v1-8k", false),
        CreateTemplate("doubao", "豆包火山", "doubao", ProviderType.OpenAiCompatible, "https://ark.cn-beijing.volces.com/api/v3", "/chat/completions", string.Empty, false),
        CreateTemplate("mistral", "Mistral", "mistral", ProviderType.OpenAiCompatible, "https://api.mistral.ai/v1", "/chat/completions", string.Empty, false),
        CreateTemplate("grok", "xAI Grok", "grok", ProviderType.OpenAiCompatible, "https://api.x.ai/v1", "/chat/completions", string.Empty, false),
        CreateTemplate("zhipu", "智谱 GLM", "zhipu", ProviderType.OpenAiCompatible, "https://open.bigmodel.cn/api/paas/v4", "/chat/completions", "glm-4-flash", false),
        CreateTemplate("siliconflow", "SiliconFlow", "siliconflow", ProviderType.OpenAiCompatible, "https://api.siliconflow.cn/v1", "/chat/completions", "Qwen/Qwen2.5-7B-Instruct", false),
        CreateTemplate("groq", "Groq", "groq", ProviderType.OpenAiCompatible, "https://api.groq.com/openai/v1", "/chat/completions", "llama-3.3-70b-versatile", false),
        CreateTemplate("openrouter", "OpenRouter", "openrouter", ProviderType.OpenAiCompatible, "https://openrouter.ai/api/v1", "/chat/completions", "openai/gpt-4o-mini", false),
        CreateTemplate("ollama", "Ollama（本地）", "ollama", ProviderType.OpenAiCompatible, "http://localhost:11434/v1", "/chat/completions", "qwen2.5:7b", true),
        CreateTemplate("lm-studio", "LM Studio（本地）", "lm-studio", ProviderType.OpenAiCompatible, "http://localhost:1234/v1", "/chat/completions", string.Empty, true),
        CreateTemplate("litellm", "LiteLLM Proxy", "litellm", ProviderType.OpenAiCompatible, "http://localhost:4000", "/chat/completions", string.Empty, true),
        CreateTemplate("custom", "自定义引擎", "custom", ProviderType.OpenAiCompatible, string.Empty, "/chat/completions", string.Empty, false),
    ];

    private static readonly CustomApiPresetDto[] BuiltInCustomApiPresets =
    [
        CreateCustomApiPreset("deeplx", "deepl", CustomTranslationApiPresets.DeepLX("http://127.0.0.1:1188/translate"),
            "兼容自建 DeepLX 接口；语言自动转换为大写 EN / ZH。"),
        CreateCustomApiPreset("deepl-api", "deepl", CustomTranslationApiPresets.DeepLApi(),
            "DeepL 官方 API（需自己的 API Key；Pro 用户请改用官方 Pro 地址）。"),
        CreateCustomApiPreset("caiyun", "caiyun", CustomTranslationApiPresets.Caiyun(),
            "彩云小译官方 JSON API（需填写自己的 Token）。"),
        CreateCustomApiPreset("libre", "custom", new CustomTranslationApiOptions(Name: "LibreTranslate", Endpoint: "http://127.0.0.1:5000/translate"),
            "兼容 LibreTranslate 及自建 JSON 翻译服务。"),
        CreateCustomApiPreset("custom-api", "custom", new CustomTranslationApiOptions(Name: "自定义翻译 API", Endpoint: string.Empty),
            "自定义 HTTP POST JSON 翻译接口，支持任意请求模板与 JSON Pointer 响应提取。"),
    ];

    private static CustomApiPresetDto CreateCustomApiPreset(string presetId, string brandKey, CustomTranslationApiOptions opts, string hint) =>
        new(
            PresetId: presetId,
            BrandKey: brandKey,
            Name: opts.Name,
            Endpoint: opts.Endpoint,
            RequestTemplate: opts.RequestTemplate,
            ResponsePointer: opts.ResponsePointer,
            ApiKeyHeader: opts.ApiKeyHeader,
            ApiKeyPrefix: opts.ApiKeyPrefix,
            Hint: hint);

    private static readonly FreeEngineProvider[] OrderedFreeProviders =
    [
        FreeEngineProvider.Auto,
        FreeEngineProvider.Google,
        FreeEngineProvider.Bing,

        FreeEngineProvider.MyMemory,
        FreeEngineProvider.Yandex,
        FreeEngineProvider.Tencent,
        FreeEngineProvider.Volcengine,
    ];

    private static readonly FreeEngineProvider[] ConcreteFreeProviders =
    [
        FreeEngineProvider.Google,
        FreeEngineProvider.Bing,

        FreeEngineProvider.MyMemory,
        FreeEngineProvider.Yandex,
        FreeEngineProvider.Tencent,
        FreeEngineProvider.Volcengine,
    ];

    private readonly IHistoryRepository _history;
    private readonly IVocabularyRepository _vocabulary;
    private readonly LibraryAndEnginesDependencies _deps;
    private readonly object _latencyGate = new();
    private readonly object _libraryCacheGate = new();
    private long _cachedHistoryRevision = -1;
    private IReadOnlyList<TranslationHistoryEntry> _cachedHistoryEntries = [];
    private long _cachedVocabRevision = -1;
    private IReadOnlyList<VocabularyWord> _cachedVocabEntries = [];
    private readonly Dictionary<string, long> _sessionProfileLatencies = new(StringComparer.Ordinal);
    private readonly Dictionary<FreeEngineProvider, FreeTranslateService.FreeEngineHealth> _sessionFreeHealth = new();

    public LibraryAndEnginesAdapter(
        TranslationCoordinator? coordinator = null,
        IHistoryRepository? historyOverride = null,
        IVocabularyRepository? vocabularyOverride = null,
        LibraryAndEnginesDependencies? dependencies = null)
    {
        _deps = dependencies ?? new LibraryAndEnginesDependencies();
        _history = historyOverride
            ?? coordinator?.HistoryRepository
            ?? new HistoryStore();
        _vocabulary = vocabularyOverride
            ?? coordinator?.VocabularyRepository
            ?? new VocabularyStore();
    }

    private static EngineTemplateDto CreateTemplate(
        string presetId,
        string name,
        string brandKey,
        ProviderType providerType,
        string baseUrl,
        string endpoint,
        string defaultModel,
        bool isLocal)
    {
        var hint = ModelCatalogService.CuratedFreePresets
            .FirstOrDefault(p => string.Equals(p.Id, presetId, StringComparison.OrdinalIgnoreCase))
            ?.FreeTierHint;
        return new EngineTemplateDto(
            presetId,
            name,
            brandKey,
            providerType.ToString(),
            baseUrl,
            endpoint,
            defaultModel,
            isLocal,
            hint);
    }

    // ==================== LIBRARY ====================

    private IReadOnlyList<TranslationHistoryEntry> GetCachedHistoryEntries()
    {
        if (_history is HistoryStore hs)
        {
            var rev = hs.Revision;
            lock (_libraryCacheGate)
            {
                if (_cachedHistoryRevision == rev)
                {
                    return _cachedHistoryEntries;
                }
            }
            var loaded = hs.Load();
            lock (_libraryCacheGate)
            {
                _cachedHistoryRevision = hs.Revision;
                _cachedHistoryEntries = loaded;
            }
            return loaded;
        }
        return _history.Load();
    }

    private IReadOnlyList<VocabularyWord> GetCachedVocabEntries()
    {
        if (_vocabulary is VocabularyStore vs)
        {
            var rev = vs.Revision;
            lock (_libraryCacheGate)
            {
                if (_cachedVocabRevision == rev)
                {
                    return _cachedVocabEntries;
                }
            }
            var loaded = vs.GetAll();
            lock (_libraryCacheGate)
            {
                _cachedVocabRevision = vs.Revision;
                _cachedVocabEntries = loaded;
            }
            return loaded;
        }
        return _vocabulary.GetAll();
    }

    public LibraryStatePayload GetLibraryState(
        string? requestId = null,
        bool ok = true,
        string? message = null,
        LibraryQueryOptions? options = null)
    {
        var normalizedTab = (options?.Tab ?? "all").Trim().ToLowerInvariant() switch
        {
            "history" => "history",
            "vocab" => "vocab",
            "glossary" => "glossary",
            _ => "all",
        };
        var query = options?.Query?.Trim();
        var hasQuery = !string.IsNullOrEmpty(query);
        var offset = Math.Max(0, options?.Offset ?? 0);
        var limit = options?.Limit is { } lim && lim > 0 ? lim : (int?)null;
        var append = options?.Append ?? false;

        var historyEntries = GetCachedHistoryEntries();
        var vocabEntries = GetCachedVocabEntries();
        var glossaryEntries = _deps.LoadGlossary();
        var shell = SafeLoadShellSettings();

        var totalHistory = historyEntries.Count;
        var totalVocab = vocabEntries.Count;
        var totalGlossary = glossaryEntries.Count;

        LibraryHistoryItemDto[] historyDtos = [];
        LibraryVocabItemDto[] vocabDtos = [];
        LibraryGlossaryItemDto[] glossaryDtos = [];
        int? totalMatched = null;
        var hasMore = false;

        if (normalizedTab is "all" or "history")
        {
            IEnumerable<TranslationHistoryEntry> filtered = historyEntries;
            if (hasQuery)
            {
                filtered = filtered.Where(e =>
                    e.Source.Contains(query!, StringComparison.OrdinalIgnoreCase) ||
                    e.Translation.Contains(query!, StringComparison.OrdinalIgnoreCase) ||
                    (e.EngineName ?? string.Empty).Contains(query!, StringComparison.OrdinalIgnoreCase));
            }

            if (normalizedTab == "history" && (limit.HasValue || offset > 0 || hasQuery))
            {
                var matchedList = filtered as IReadOnlyList<TranslationHistoryEntry> ?? filtered.ToList();
                totalMatched = matchedList.Count;
                var sliced = limit.HasValue
                    ? matchedList.Skip(offset).Take(limit.Value)
                    : matchedList.Skip(offset);
                historyDtos = sliced.Select(MapHistoryDto).ToArray();
                hasMore = offset + historyDtos.Length < matchedList.Count;
            }
            else
            {
                historyDtos = filtered.Select(MapHistoryDto).ToArray();
                if (normalizedTab == "history")
                {
                    totalMatched = historyDtos.Length;
                }
            }
        }

        if (normalizedTab is "all" or "vocab")
        {
            IEnumerable<VocabularyWord> filtered = vocabEntries;
            if (hasQuery)
            {
                filtered = filtered.Where(w =>
                    w.Word.Contains(query!, StringComparison.OrdinalIgnoreCase) ||
                    w.Translation.Contains(query!, StringComparison.OrdinalIgnoreCase) ||
                    (w.Explanation ?? string.Empty).Contains(query!, StringComparison.OrdinalIgnoreCase));
            }

            if (normalizedTab == "vocab" && (limit.HasValue || offset > 0 || hasQuery))
            {
                var matchedList = filtered as IReadOnlyList<VocabularyWord> ?? filtered.ToList();
                totalMatched = matchedList.Count;
                var sliced = limit.HasValue
                    ? matchedList.Skip(offset).Take(limit.Value)
                    : matchedList.Skip(offset);
                vocabDtos = sliced.Select(MapVocabDto).ToArray();
                hasMore = offset + vocabDtos.Length < matchedList.Count;
            }
            else
            {
                vocabDtos = filtered.Select(MapVocabDto).ToArray();
                if (normalizedTab == "vocab")
                {
                    totalMatched = vocabDtos.Length;
                }
            }
        }

        if (normalizedTab is "all" or "glossary")
        {
            IEnumerable<GlossaryEntry> filtered = glossaryEntries;
            if (hasQuery)
            {
                filtered = filtered.Where(g =>
                    g.SourceTerm.Contains(query!, StringComparison.OrdinalIgnoreCase) ||
                    g.TargetTerm.Contains(query!, StringComparison.OrdinalIgnoreCase));
            }

            if (normalizedTab == "glossary" && (limit.HasValue || offset > 0 || hasQuery))
            {
                var matchedList = filtered as IReadOnlyList<GlossaryEntry> ?? filtered.ToList();
                totalMatched = matchedList.Count;
                var sliced = limit.HasValue
                    ? matchedList.Skip(offset).Take(limit.Value)
                    : matchedList.Skip(offset);
                glossaryDtos = sliced.Select(MapGlossaryDto).ToArray();
                hasMore = offset + glossaryDtos.Length < matchedList.Count;
            }
            else
            {
                glossaryDtos = filtered.Select(MapGlossaryDto).ToArray();
                if (normalizedTab == "glossary")
                {
                    totalMatched = glossaryDtos.Length;
                }
            }
        }

        var vocabReadOnly = false;
        string? vocabNotice = null;
        if (_vocabulary is VocabularyStore vs && vs.LoadState != VocabularyLoadState.Ok)
        {
            vocabReadOnly = true;
            vocabNotice = vs.LoadState switch
            {
                VocabularyLoadState.TooLarge => "生词本文件超过 32MiB 上限，已进入只读保护。",
                VocabularyLoadState.Locked => "生词本文件被其他程序占用，已进入只读保护。",
                VocabularyLoadState.NoAccess => "生词本文件没有读取权限，已进入只读保护。",
                _ => "生词本文件已损坏并隔离备份，当前处于只读保护。",
            };
        }

        var undo = LibraryUndoJournal.Current(DateTime.UtcNow);

        return new LibraryStatePayload(
            Type: "library:state",
            RequestId: requestId,
            Ok: ok,
            Message: message,
            History: historyDtos,
            Vocab: vocabDtos,
            Glossary: glossaryDtos,
            Counts: new LibraryCountsDto(totalHistory, totalVocab, totalGlossary),
            VocabularyReadOnly: vocabReadOnly,
            VocabularyNotice: vocabNotice,
            HistoryEnabled: shell.HistoryEnabled,
            UndoTicketId: undo?.Id,
            UndoExpiresUtc: undo?.ExpiresUtc,
            UndoLabel: undo is null ? null : DescribeUndo(undo),
            IncludedTab: normalizedTab,
            Offset: offset,
            Limit: limit,
            TotalMatched: totalMatched,
            HasMore: hasMore,
            Append: append,
            Query: query);
    }

    private static LibraryHistoryItemDto MapHistoryDto(TranslationHistoryEntry e) => new(
        e.Id.ToString(),
        e.CreatedAt.ToString("O"),
        FormatTimeLabel(e.CreatedAt),
        FormatSourceKind(e.SourceKind),
        string.IsNullOrWhiteSpace(e.EngineName) ? FormatSourceKind(e.SourceKind) : e.EngineName!,
        ResolveBrandKeyForHistory(e.EngineName),
        e.Source,
        e.Translation,
        e.Explanation ?? string.Empty,
        e.SourceLanguage,
        e.TargetLanguage,
        $"{ShortLang(e.SourceLanguage)} → {ShortLang(e.TargetLanguage)}",
        ToWorkbenchLangTag(e.SourceLanguage, isSource: true),
        ToWorkbenchLangTag(e.TargetLanguage, isSource: false),
        e.ProtectedTerms ?? []);

    private static LibraryVocabItemDto MapVocabDto(VocabularyWord w) => new(
        w.Id.ToString(),
        w.CreatedAt.ToString("O"),
        FormatTimeLabel(w.CreatedAt),
        w.Word,
        string.IsNullOrWhiteSpace(w.Phonetic) ? "—" : w.Phonetic,
        w.Translation,
        w.Explanation ?? string.Empty,
        w.SourceLanguage,
        w.TargetLanguage,
        $"{ShortLang(w.SourceLanguage)} → {ShortLang(w.TargetLanguage)}",
        ToWorkbenchLangTag(w.SourceLanguage, isSource: true),
        ToWorkbenchLangTag(w.TargetLanguage, isSource: false),
        w.Tags ?? []);

    private static LibraryGlossaryItemDto MapGlossaryDto(GlossaryEntry g) => new(
        g.SourceTerm,
        g.KeepOriginal ? string.Empty : g.TargetTerm,
        g.KeepOriginal,
        g.Enabled,
        g.KeepOriginal ? "保留原文" : "全引擎");

    public LibraryStatePayload DeleteHistory(string? id, string? requestId = null, LibraryQueryOptions? options = null)
    {
        if (!Guid.TryParse(id, out var guid))
        {
            return GetLibraryState(requestId, ok: false, message: "无效的历史记录 ID。", options: options);
        }

        bool removed;
        if (_history is HistoryStore hs)
        {
            removed = hs.TryRemove(guid, out var entry);
            if (removed && entry is not null)
            {
                LibraryUndoJournal.OfferHistory([entry], DateTime.UtcNow);
            }
        }
        else
        {
            removed = _history.Remove(guid);
        }

        return GetLibraryState(
            requestId,
            ok: removed,
            message: removed ? "已删除该条历史记录。" : "未能删除：请确认历史记录仍存在且文件可写。",
            options: options);
    }

    public LibraryStatePayload ClearHistory(string? requestId = null, LibraryQueryOptions? options = null)
    {
        bool cleared;
        int clearedCount;
        if (_history is HistoryStore hs)
        {
            cleared = hs.TryClear(out var removed);
            clearedCount = removed.Count;
            if (cleared && clearedCount > 0)
            {
                LibraryUndoJournal.OfferHistory(removed, DateTime.UtcNow);
            }
        }
        else
        {
            clearedCount = _history.Load().Count;
            cleared = _history.Clear();
        }
        var msg = !cleared
            ? "清空历史记录失败，请确认文件可写。"
            : clearedCount == 0
                ? "历史记录已为空。"
                : $"已清空全部 {clearedCount} 条历史记录。";
        return GetLibraryState(
            requestId,
            ok: cleared,
            message: msg,
            options: options);
    }

    /// <summary>
    /// Restores the entries of the active undo ticket. A failed or partial
    /// write re-offers what is still missing so the user can retry; an expired
    /// ticket is reported honestly instead of claiming success.
    /// </summary>
    public LibraryStatePayload UndoLibrary(string? ticketId, string? requestId = null, LibraryQueryOptions? options = null)
    {
        if (!Guid.TryParse(ticketId, out var guid))
        {
            return GetLibraryState(requestId, ok: false, message: "无效的撤销凭据。", options: options);
        }

        var ticket = LibraryUndoJournal.Take(guid, DateTime.UtcNow);
        if (ticket is null)
        {
            return GetLibraryState(requestId, ok: false, message: "撤销已失效，无法恢复。", options: options);
        }

        if (ticket.Surface == LibrarySurface.History)
        {
            if (_history is not HistoryStore hs)
            {
                return GetLibraryState(requestId, ok: false, message: "当前历史存储不支持撤销。", options: options);
            }
            if (!hs.InsertMissing(ticket.HistoryItems, out var inserted, out var remaining))
            {
                LibraryUndoJournal.OfferHistory(ticket.HistoryItems, DateTime.UtcNow);
                return GetLibraryState(requestId, ok: false, message: "撤销没有写回。请确认历史文件可写后重试。", options: options);
            }
            if (remaining.Count > 0)
            {
                LibraryUndoJournal.OfferHistory(remaining, DateTime.UtcNow);
                return GetLibraryState(
                    requestId,
                    ok: true,
                    message: $"已恢复 {inserted} 条，{remaining.Count} 条因容量或内容限制未恢复。",
                    options: options);
            }
            return GetLibraryState(
                requestId,
                ok: true,
                message: inserted == 0 ? "这些条目已在历史中。" : $"已恢复 {inserted} 条历史记录。",
                options: options);
        }

        if (_vocabulary is not VocabularyStore vs ||
            !vs.InsertMissing(ticket.VocabularyItems, out var restored, out var vocabRemaining))
        {
            LibraryUndoJournal.OfferVocabulary(ticket.VocabularyItems, DateTime.UtcNow);
            return GetLibraryState(requestId, ok: false, message: "撤销没有写回。请确认生词本文件可写后重试。", options: options);
        }
        if (vocabRemaining.Count > 0)
        {
            LibraryUndoJournal.OfferVocabulary(vocabRemaining, DateTime.UtcNow);
            return GetLibraryState(
                requestId,
                ok: true,
                message: $"已恢复 {restored} 条，{vocabRemaining.Count} 条因容量或内容限制未恢复。",
                options: options);
        }
        return GetLibraryState(
            requestId,
            ok: true,
            message: restored == 0 ? "这些词条已在生词本中。" : $"已恢复 {restored} 条词条。",
            options: options);
    }

    private static string DescribeUndo(LibraryUndoTicket ticket) => ticket.Surface switch
    {
        LibrarySurface.History => ticket.HistoryItems.Count == 1
            ? "已删除 1 条历史记录"
            : $"已删除 {ticket.HistoryItems.Count} 条历史记录",
        LibrarySurface.Vocabulary => ticket.VocabularyItems.Count == 1
            ? "已移出 1 个词条"
            : $"已移出 {ticket.VocabularyItems.Count} 个词条",
        _ => "已删除",
    };

    public LibraryStatePayload DeleteVocab(string? id, string? requestId = null, LibraryQueryOptions? options = null)
    {
        if (!Guid.TryParse(id, out var guid))
        {
            return GetLibraryState(requestId, ok: false, message: "无效的生词记录 ID。", options: options);
        }
        if (_vocabulary is VocabularyStore readOnlyCheck && readOnlyCheck.LoadState != VocabularyLoadState.Ok)
        {
            return GetLibraryState(requestId, ok: false, message: "生词本当前处于只读保护，未删除任何词条。", options: options);
        }

        bool removed;
        if (_vocabulary is VocabularyStore vs)
        {
            removed = vs.TryTake(guid, out var word);
            if (removed && word is not null)
            {
                LibraryUndoJournal.OfferVocabulary([word], DateTime.UtcNow);
            }
        }
        else
        {
            removed = _vocabulary.Remove(guid);
        }

        return GetLibraryState(
            requestId,
            ok: removed,
            message: removed ? "已从生词本移出该词条。" : "未能移出：请确认词条仍存在且文件可写。",
            options: options);
    }

    public LibraryStatePayload RetryVocabLoad(string? requestId = null, LibraryQueryOptions? options = null)
    {
        if (_vocabulary is not VocabularyStore vs)
        {
            return GetLibraryState(requestId, ok: true, message: "当前生词本状态正常。", options: options);
        }
        var ok = vs.RetryLoad();
        return GetLibraryState(
            requestId,
            ok: ok,
            message: ok ? "生词本已重新加载。" : "生词本重试仍未成功；已保留当前列表。",
            options: options);
    }

    public LibraryStatePayload AddGlossary(string? sourceTerm, string? targetTerm, bool keepOriginal, string? requestId = null, LibraryQueryOptions? options = null)
    {
        var current = _deps.LoadGlossary();
        var validationError = GlossaryCsvCodec.ValidateGlossaryDraft(
            sourceTerm,
            targetTerm,
            keepOriginal,
            current,
            editingOriginalSource: null);
        if (validationError is not null)
        {
            return GetLibraryState(requestId, ok: false, message: validationError, options: options);
        }

        var clean = new GlossaryEntry(
            SourceTerm: sourceTerm!.Trim(),
            TargetTerm: keepOriginal ? string.Empty : (targetTerm?.Trim() ?? string.Empty),
            KeepOriginal: keepOriginal,
            Enabled: true);

        try
        {
            _deps.UpsertGlossary(clean);
            return GetLibraryState(requestId, ok: true, message: $"已添加术语「{clean.SourceTerm}」。", options: options);
        }
        catch (Exception ex)
        {
            return GetLibraryState(requestId, ok: false, message: $"保存术语失败：{SecretRedactor.Redact(ex.Message)}", options: options);
        }
    }

    public LibraryStatePayload UpdateGlossary(
        string? originalSourceTerm,
        string? sourceTerm,
        string? targetTerm,
        bool keepOriginal,
        string? requestId = null,
        LibraryQueryOptions? options = null)
    {
        if (string.IsNullOrWhiteSpace(originalSourceTerm))
        {
            return GetLibraryState(requestId, ok: false, message: "缺少要更新的原术语标识。", options: options);
        }

        var list = _deps.LoadGlossary().ToList();
        var index = list.FindIndex(item =>
            string.Equals(item.SourceTerm, originalSourceTerm.Trim(), StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            return GetLibraryState(requestId, ok: false, message: "该术语已不存在，请刷新列表。", options: options);
        }

        var validationError = GlossaryCsvCodec.ValidateGlossaryDraft(
            sourceTerm,
            targetTerm,
            keepOriginal,
            list,
            editingOriginalSource: list[index].SourceTerm);
        if (validationError is not null)
        {
            return GetLibraryState(requestId, ok: false, message: validationError, options: options);
        }

        var updated = list[index] with
        {
            SourceTerm = sourceTerm!.Trim(),
            TargetTerm = keepOriginal ? string.Empty : (targetTerm?.Trim() ?? string.Empty),
            KeepOriginal = keepOriginal,
        };
        list[index] = updated;

        try
        {
            _deps.SaveGlossary(list);
            return GetLibraryState(requestId, ok: true, message: $"已更新术语「{updated.SourceTerm}」。", options: options);
        }
        catch (Exception ex)
        {
            return GetLibraryState(requestId, ok: false, message: $"保存术语失败：{SecretRedactor.Redact(ex.Message)}", options: options);
        }
    }

    public LibraryStatePayload ToggleGlossary(string? sourceTerm, bool? enabled, string? requestId = null, LibraryQueryOptions? options = null)
    {
        if (string.IsNullOrWhiteSpace(sourceTerm))
        {
            return GetLibraryState(requestId, ok: false, message: "术语原文不能为空。", options: options);
        }

        var list = _deps.LoadGlossary().ToList();
        var index = list.FindIndex(item =>
            string.Equals(item.SourceTerm, sourceTerm.Trim(), StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            return GetLibraryState(requestId, ok: false, message: "该术语已不存在，请刷新列表。", options: options);
        }

        var nextEnabled = enabled ?? !list[index].Enabled;
        list[index] = list[index] with { Enabled = nextEnabled };

        try
        {
            _deps.SaveGlossary(list);
            return GetLibraryState(
                requestId,
                ok: true,
                message: $"术语「{list[index].SourceTerm}」{(nextEnabled ? "已启用" : "已停用")}。",
                options: options);
        }
        catch (Exception ex)
        {
            return GetLibraryState(requestId, ok: false, message: $"更新术语状态失败：{SecretRedactor.Redact(ex.Message)}", options: options);
        }
    }

    public LibraryStatePayload DeleteGlossary(string? sourceTerm, string? requestId = null, LibraryQueryOptions? options = null)
    {
        if (string.IsNullOrWhiteSpace(sourceTerm))
        {
            return GetLibraryState(requestId, ok: false, message: "术语原文不能为空。", options: options);
        }

        try
        {
            var removed = _deps.RemoveGlossary(sourceTerm.Trim());
            return GetLibraryState(
                requestId,
                ok: removed,
                message: removed ? $"已删除术语「{sourceTerm.Trim()}」。" : "未找到该术语，可能已被删除。",
                options: options);
        }
        catch (Exception ex)
        {
            return GetLibraryState(requestId, ok: false, message: $"删除术语失败：{SecretRedactor.Redact(ex.Message)}", options: options);
        }
    }

    public LibraryExportPayload ExportLibrary(string? tab, string? format, string? requestId = null)
    {
        var normalizedTab = (tab ?? "glossary").Trim().ToLowerInvariant();
        var normalizedFmt = (format ?? "json").Trim().ToLowerInvariant();

        if (normalizedTab == "history")
        {
            var entries = _history.Load();
            var (content, fileName) = normalizedFmt switch
            {
                "csv" => (_history.ExportToCsv(), "PopGlot_History.csv"),
                "md" or "markdown" => (_history.ExportToMarkdown(), "PopGlot_History.md"),
                _ => (System.Text.Json.JsonSerializer.Serialize(entries, ExportJsonOptions), "PopGlot_History.json"),
            };
            return new LibraryExportPayload("library:export", requestId, true, $"已生成 {entries.Count} 条历史记录导出内容。", "history", normalizedFmt, content, fileName, entries.Count);
        }

        if (normalizedTab == "vocab")
        {
            var words = _vocabulary.GetAll();
            var (content, fileName) = normalizedFmt switch
            {
                "anki" or "tsv" => (_vocabulary.ExportToAnkiTsv(), "PopGlot_Anki_Export.tsv"),
                "csv" => (_vocabulary.ExportToCsv(), "PopGlot_Vocabulary.csv"),
                "md" or "markdown" => (_vocabulary.ExportToMarkdown(), "PopGlot_Vocabulary.md"),
                _ => (System.Text.Json.JsonSerializer.Serialize(words, ExportJsonOptions), "PopGlot_Vocabulary.json"),
            };
            return new LibraryExportPayload("library:export", requestId, true, $"已生成 {words.Count} 条生词导出内容。", "vocab", normalizedFmt, content, fileName, words.Count);
        }

        var glossary = _deps.LoadGlossary();
        var (glContent, glFile) = normalizedFmt switch
        {
            "csv" => (GlossaryCsvCodec.BuildGlossaryCsv(glossary), "PopGlot_Glossary.csv"),
            _ => (System.Text.Json.JsonSerializer.Serialize(glossary, ExportJsonOptions), "PopGlot_Glossary.json"),
        };
        return new LibraryExportPayload("library:export", requestId, true, $"已生成 {glossary.Count} 条术语导出内容。", "glossary", normalizedFmt, glContent, glFile, glossary.Count);
    }

    public LibraryStatePayload ImportGlossaryCsvText(string csvText, bool overwriteExisting, string? requestId = null, LibraryQueryOptions? options = null)
    {
        var parsed = GlossaryCsvCodec.ParseGlossaryCsv(csvText);
        if (!parsed.Ok || parsed.ValidEntries.Count == 0)
        {
            var reason = string.IsNullOrWhiteSpace(parsed.ErrorDetail)
                ? parsed.Summary
                : $"{parsed.Summary} {parsed.ErrorDetail}";
            return GetLibraryState(requestId, ok: false, message: reason, options: options);
        }

        var existing = _deps.LoadGlossary().ToList();
        var indexBySource = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < existing.Count; i++)
        {
            indexBySource[existing[i].SourceTerm] = i;
        }

        var added = 0;
        var updated = 0;
        var skipped = 0;
        foreach (var item in parsed.ValidEntries)
        {
            if (indexBySource.TryGetValue(item.SourceTerm, out var idx))
            {
                if (overwriteExisting)
                {
                    existing[idx] = item;
                    updated++;
                }
                else
                {
                    skipped++;
                }
            }
            else if (existing.Count < 5_000)
            {
                indexBySource[item.SourceTerm] = existing.Count;
                existing.Add(item);
                added++;
            }
            else
            {
                skipped++;
            }
        }

        try
        {
            _deps.SaveGlossary(existing);
            var parts = new List<string> { $"新增 {added} 条" };
            if (updated > 0) parts.Add($"覆盖 {updated} 条");
            if (skipped > 0) parts.Add($"跳过 {skipped} 条");
            if (parsed.InvalidRowCount > 0) parts.Add($"忽略无效行 {parsed.InvalidRowCount} 条");
            return GetLibraryState(requestId, ok: true, message: $"术语导入完成：{string.Join("，", parts)}。", options: options);
        }
        catch (Exception ex)
        {
            return GetLibraryState(requestId, ok: false, message: $"导入术语失败：{SecretRedactor.Redact(ex.Message)}", options: options);
        }
    }

    private static readonly System.Text.Json.JsonSerializerOptions ExportJsonOptions = new() { WriteIndented = true };

    // ==================== ENGINES & TRAY ====================

    public EnginesStatePayload GetEnginesState(string? requestId = null, bool ok = true, string? message = null, string? affectedId = null)
    {
        var config = _deps.LoadConfig();
        var shell = SafeLoadShellSettings();
        var core = SafeGetCoreSettings();
        var customApis = _deps.LoadCustomApis();
        var comparison = ComparisonSettings.NormalizeOrEmpty(shell.TranslationComparison);
        var comparisonEngines = comparison.Engines ?? [];

        var profileDtos = config.Profiles.Select(p => BuildProfileDto(p, config, comparisonEngines)).ToArray();

        var freeDtos = OrderedFreeProviders.Select(provider =>
        {
            var enabled = !shell.IsFreeRouteDisabled(provider);
            var active = config.PreferFreeEngine && shell.FreeEngineProvider == provider;
            FreeTranslateService.FreeEngineHealth? health = null;
            lock (_latencyGate)
            {
                if (_sessionFreeHealth.TryGetValue(provider, out var cached))
                {
                    health = cached;
                }
            }
            if (health is null && FreeTranslateService.HasHealthResultFor(provider))
            {
                health = FreeTranslateService.LastHealthFor(provider);
            }

            return new EngineFreeRouteDto(
                provider.ToString(),
                EngineWording.NameFor(provider),
                ResolveBrandKeyForFree(provider),
                FreeRouteDetail(provider),
                enabled,
                active,
                health?.Ok,
                health?.LatencyMs,
                FormatFreeHealthMessage(health));
        }).ToArray();

        var activeCustomId = _deps.LoadActiveCustomApi(shell.ActiveCustomTranslationApiId).Id;
        var customDtos = customApis.Select(c => new EngineCustomApiDto(
            c.Id,
            c.Name,
            ResolveBrandKeyForCustom(c.Name, c.Endpoint),
            c.Endpoint,
            c.RequestTemplate,
            c.ResponsePointer,
            c.ApiKeyHeader,
            c.ApiKeyPrefix,
            SafeHasCustomApiKey(c),
            c.IsEnabled,
            config.PreferFreeEngine &&
            shell.FreeEngineProvider == FreeEngineProvider.Custom &&
            string.Equals(c.Id, activeCustomId, StringComparison.Ordinal))).ToArray();

        var comparisonDto = BuildComparisonConfig(config, shell, customApis, comparison);
        var tray = BuildTrayPreview(config, shell, core, customApis);

        return new EnginesStatePayload(
            Type: "engines:state",
            RequestId: requestId,
            Ok: ok,
            Message: message,
            Templates: BuiltInTemplates,
            CustomApiPresets: BuiltInCustomApiPresets,
            Profiles: profileDtos,
            FreeRoutes: freeDtos,
            CustomApis: customDtos,
            Comparison: comparisonDto,
            Tray: tray,
            AffectedId: affectedId,
            LegacyCredentialNotice: SafeGetLegacyCredentialNotice());
    }

    private string? SafeGetLegacyCredentialNotice()
    {
        try
        {
            return _deps.GetLegacyCredentialNotice();
        }
        catch
        {
            return null;
        }
    }

    private ComparisonConfigDto BuildComparisonConfig(
        CoreProductConfig config,
        ShellSettings shell,
        IReadOnlyList<CustomTranslationApiOptions> customApis,
        ComparisonSettings comparison)
    {
        var profileById = config.Profiles.ToDictionary(p => p.Id, StringComparer.Ordinal);
        var customById = customApis.ToDictionary(c => c.Id, StringComparer.Ordinal);

        var selectedList = (comparison.Engines ?? [])
            .Where(item => ProfileManager.IsComparisonRefAvailable(item, config, shell, customApis))
            .ToList();
        var selectedKeys = new HashSet<string>(selectedList.Select(x => x.CanonicalKey), StringComparer.Ordinal);
        var selected = new List<ComparisonEngineItemDto>(selectedList.Count);

        foreach (var item in selectedList)
        {
            if (TryDescribeComparisonItem(item, item.AutoExpand, config, profileById, customById, out var dto))
            {
                selected.Add(dto);
            }
        }

        var candidates = new List<ComparisonEngineItemDto>();
        foreach (var p in config.Profiles.Where(p => p.SupportsText && p.IsEnabled))
        {
            var r = ComparisonEngineRef.ForProfile(p.Id);
            if (selectedKeys.Contains(r.CanonicalKey)) continue;
            if (TryDescribeComparisonItem(r, true, config, profileById, customById, out var dto))
            {
                candidates.Add(dto);
            }
        }

        foreach (var fp in new[] { FreeEngineProvider.Auto, FreeEngineProvider.Google, FreeEngineProvider.Bing, FreeEngineProvider.MyMemory, FreeEngineProvider.Yandex, FreeEngineProvider.Tencent, FreeEngineProvider.Volcengine })
        {
            if (shell.IsFreeRouteDisabled(fp)) continue;
            var r = ComparisonEngineRef.ForFreeProvider(fp);
            if (selectedKeys.Contains(r.CanonicalKey)) continue;
            if (TryDescribeComparisonItem(r, true, config, profileById, customById, out var dto))
            {
                candidates.Add(dto);
            }
        }

        foreach (var c in customApis.Where(c => c.IsEnabled))
        {
            var r = ComparisonEngineRef.ForCustomApi(c.Id);
            if (selectedKeys.Contains(r.CanonicalKey)) continue;
            if (TryDescribeComparisonItem(r, true, config, profileById, customById, out var dto))
            {
                candidates.Add(dto);
            }
        }

        var enabled = comparison.Enabled && selected.Count >= ComparisonSettings.MinActiveEngines;
        return new ComparisonConfigDto(
            Enabled: enabled,
            MaxEngines: ComparisonSettings.MaxEngines,
            MinActiveEngines: ComparisonSettings.MinActiveEngines,
            Selected: selected,
            Candidates: candidates);
    }

    private bool TryDescribeComparisonItem(
        ComparisonEngineRef item,
        bool autoExpand,
        CoreProductConfig config,
        Dictionary<string, ProviderProfile> profileById,
        Dictionary<string, CustomTranslationApiOptions> customById,
        out ComparisonEngineItemDto dto)
    {
        switch (item.Kind)
        {
            case ComparisonEngineKind.Profile when profileById.TryGetValue(item.Id, out var p) && p.SupportsText && p.IsEnabled:
                var executable = IsProfileExecutableWithDeps(p, config, out var reason);
                var model = TextRouteMenu.ModelName(p);
                dto = new ComparisonEngineItemDto(
                    Kind: nameof(ComparisonEngineKind.Profile),
                    Id: p.Id,
                    CanonicalKey: item.CanonicalKey,
                    DisplayName: p.Name,
                    Detail: string.IsNullOrWhiteSpace(model) ? p.ApiBaseUrl : model,
                    BrandKey: ResolveBrandKeyForProfile(p),
                    AutoExpand: autoExpand,
                    IsExecutable: executable,
                    WarningText: executable ? null : reason);
                return true;

            case ComparisonEngineKind.FreeProvider when Enum.TryParse<FreeEngineProvider>(item.Id, true, out var fp) &&
                                                        ComparisonEngineRef.IsSupportedFreeProvider(fp):
                dto = new ComparisonEngineItemDto(
                    Kind: nameof(ComparisonEngineKind.FreeProvider),
                    Id: fp.ToString(),
                    CanonicalKey: item.CanonicalKey,
                    DisplayName: EngineWording.NameFor(fp),
                    Detail: FreeRouteDetail(fp),
                    BrandKey: ResolveBrandKeyForFree(fp),
                    AutoExpand: autoExpand,
                    IsExecutable: true,
                    WarningText: null);
                return true;

            case ComparisonEngineKind.CustomApi when customById.TryGetValue(item.Id, out var ca) && ca.IsEnabled:
                dto = new ComparisonEngineItemDto(
                    Kind: nameof(ComparisonEngineKind.CustomApi),
                    Id: ca.Id,
                    CanonicalKey: item.CanonicalKey,
                    DisplayName: ca.Name,
                    Detail: ca.Endpoint,
                    BrandKey: ResolveBrandKeyForCustom(ca.Name, ca.Endpoint),
                    AutoExpand: autoExpand,
                    IsExecutable: !string.IsNullOrWhiteSpace(ca.Endpoint),
                    WarningText: string.IsNullOrWhiteSpace(ca.Endpoint) ? "缺少接口地址" : null);
                return true;

            default:
                dto = null!;
                return false;
        }
    }

    private EngineProfileDto BuildProfileDto(
        ProviderProfile profile,
        CoreProductConfig config,
        IReadOnlyList<ComparisonEngineRef> comparisonEngines)
    {
        var isManaged = profile.ExecutionFacts.IsManagedExecution;
        var hasKey = !isManaged && SafeHasProfileKey(profile, config);
        var isActive = !config.PreferFreeEngine &&
            string.Equals(config.ActiveProfileId, profile.Id, StringComparison.Ordinal) &&
            profile.IsEnabled;
        var executable = IsProfileExecutableWithDeps(profile, config, out var notReadyReason);
        var compEntry = comparisonEngines.FirstOrDefault(e =>
            e.Kind == ComparisonEngineKind.Profile && string.Equals(e.Id, profile.Id, StringComparison.Ordinal));

        long? latencyMs = null;
        lock (_latencyGate)
        {
            if (_sessionProfileLatencies.TryGetValue(profile.Id, out var ms))
            {
                latencyMs = ms;
            }
        }

        var currentFingerprint = ProfileVerification.EvidenceFingerprint(
            profile,
            isManaged ? false : (profile.IsLocal || ProviderSettings.IsLocalBaseUrl(profile.ApiBaseUrl) || hasKey));
        var validEvidence = !string.IsNullOrWhiteSpace(profile.LastTestFingerprint) &&
            string.Equals(profile.LastTestFingerprint, currentFingerprint, StringComparison.Ordinal);
        var outcome = validEvidence ? profile.LastTestOutcome : null;

        string statusText;
        string statusTone;
        if (!profile.IsEnabled)
        {
            statusText = "已停用";
            statusTone = "dim";
        }
        else if (!executable)
        {
            statusText = notReadyReason ?? "待完善";
            statusTone = "warn";
        }
        else if (isActive)
        {
            statusText = "默认";
            statusTone = "ok";
        }
        else if (outcome == "ok")
        {
            statusText = latencyMs is { } ms ? $"{ms}ms" : "已连通";
            statusTone = "ok";
        }
        else if (!string.IsNullOrWhiteSpace(outcome))
        {
            statusText = ConnectionTestDiagnostics.ShortLabel(outcome);
            statusTone = "danger";
        }
        else if (compEntry is { AutoExpand: false })
        {
            statusText = "手动";
            statusTone = "dim";
        }
        else
        {
            statusText = "就绪";
            statusTone = "ok";
        }

        return new EngineProfileDto(
            Id: profile.Id,
            Name: profile.Name,
            ShortName: TextRouteMenu.ShortName(profile),
            BrandKey: ResolveBrandKeyForProfile(profile),
            ExecutionKind: profile.ExecutionKind,
            IsManagedExecution: isManaged,
            ProviderType: profile.ProviderType.ToString(),
            ApiBaseUrl: profile.ApiBaseUrl,
            TextEndpoint: profile.TextEndpoint,
            TextModel: TextRouteMenu.ModelName(profile),
            VisionEndpoint: profile.VisionEndpoint,
            VisionModel: profile.VisionModel,
            SupportsVision: profile.SupportsVision,
            ReasoningLevel: ServiceDraftCoordinator.NormalizeReasoningLevel(profile.ReasoningLevel),
            ContextTokens: profile.ContextTokens,
            OutputTokens: profile.OutputTokens,
            IsLocal: profile.IsLocal || ProviderSettings.IsLocalBaseUrl(profile.ApiBaseUrl),
            AllowLanEndpoints: profile.AllowLanEndpoints,
            IsEnabled: profile.IsEnabled,
            IsActive: isActive,
            HasKey: hasKey,
            IsExecutable: executable,
            NotReadyReason: notReadyReason,
            LastTestOutcome: outcome,
            LastTestLatencyMs: latencyMs,
            StatusText: statusText,
            StatusTone: statusTone,
            InComparison: compEntry is not null,
            ComparisonAutoExpand: compEntry?.AutoExpand ?? true,
            CapabilityMode: profile.CapabilityMode.ToString(),
            CompatibleModelId: profile.CompatibleModelId ?? string.Empty,
            Capability: SafeAssessProfileSummary(profile),
            CredentialOrigin: CredentialOriginBinding.GetBoundOrigin(profile));
    }

    private EngineCapabilitySummaryDto? SafeAssessProfileSummary(ProviderProfile profile)
    {
        try
        {
            var assessed = GenerationCapabilityCoordinator.AssessProfile(
                profile,
                _deps.GetCoreSettings(),
                _deps.AssessGenerationPolicy);
            return GenerationCapabilityCoordinator.ToCapabilitySummary(assessed);
        }
        catch
        {
            return null;
        }
    }

    public EnginesAssessmentPayload AssessDraft(AssessEngineDraftCommand cmd, string? requestId = null)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        var config = _deps.LoadConfig();
        var existing = !string.IsNullOrWhiteSpace(cmd.Id)
            ? config.Profiles.FirstOrDefault(p => string.Equals(p.Id, cmd.Id.Trim(), StringComparison.Ordinal))
            : null;
        var probe = existing is not null ? existing.Clone() : new ProviderProfile();
        if (!string.IsNullOrWhiteSpace(cmd.ProviderType) &&
            Enum.TryParse<ProviderType>(cmd.ProviderType, ignoreCase: true, out var pt))
        {
            probe.ProviderType = pt;
        }
        if (cmd.TextModel is not null)
        {
            var trimmedModel = cmd.TextModel.Trim();
            probe.TextModel = trimmedModel;
            if (probe.ResolvedExecutionKind == AiConnections.EngineExecutionKind.ChatGptDirect && probe.DirectConnection is not null)
            {
                probe.DirectConnection.ModelId = trimmedModel;
            }
            else if (probe.CliConnection is not null)
            {
                probe.CliConnection.ModelId = trimmedModel;
                probe.CliConnection.ModelCapability = ManagedModelCapabilityCatalog.ResolveForModelChange(
                    probe.ResolvedExecutionKind,
                    probe.CliConnection,
                    trimmedModel);
            }
        }
        if (cmd.ReasoningLevel is not null)
        {
            probe.ReasoningLevel = ServiceDraftCoordinator.NormalizeReasoningLevel(cmd.ReasoningLevel);
        }
        if (cmd.ContextTokens is { } ctx) probe.ContextTokens = ctx;
        if (cmd.OutputTokens is { } outTok) probe.OutputTokens = outTok;
        if (!string.IsNullOrWhiteSpace(cmd.CapabilityMode) &&
            Enum.TryParse<GenerationCapabilityMode>(cmd.CapabilityMode, ignoreCase: true, out var capMode))
        {
            probe.CapabilityMode = capMode;
        }
        if (cmd.CompatibleModelId is not null)
        {
            probe.CompatibleModelId = cmd.CompatibleModelId.Trim();
        }
        var assessment = GenerationCapabilityCoordinator.AssessProfile(
            probe,
            _deps.GetCoreSettings(),
            _deps.AssessGenerationPolicy);
        return new EnginesAssessmentPayload(
            "engines:assessment",
            requestId,
            cmd.ViewKey,
            GenerationCapabilityCoordinator.ToCapabilitySummary(assessment));
    }

    private TrayPreviewDto BuildTrayPreview(
        CoreProductConfig config,
        ShellSettings shell,
        ProviderSettings? core,
        IReadOnlyList<CustomTranslationApiOptions> customApis)
    {
        var offline = core is not null && (core.SafeDevMode || !core.NetworkEnabled);
        var comparison = ComparisonSettings.NormalizeOrEmpty(shell.TranslationComparison);
        string activeLabel;
        string activeDetail;
        string activeTone;

        if (comparison.IsComparisonActive)
        {
            var count = comparison.Engines?.Count ?? 0;
            activeLabel = $"对比 · {count} 路";
            activeDetail = $"多引擎对比（{count} 路）";
            activeTone = offline ? "warn" : "ok";
        }
        else
        {
            var activeProfile = config.TryGetActiveProfile();
            if (activeProfile is not null)
            {
                activeLabel = TextRouteMenu.ShortName(activeProfile);
                activeDetail = $"{activeProfile.Name} · {TextRouteMenu.ModelName(activeProfile)}";
                activeTone = IsProfileExecutableWithDeps(activeProfile, config, out _) ? "ok" : "warn";
            }
            else if (!config.PreferFreeEngine)
            {
                activeLabel = "未选择引擎";
                activeDetail = "当前仅剩手动线路，请手动选择";
                activeTone = "warn";
            }
            else if (shell.FreeEngineProvider == FreeEngineProvider.Custom)
            {
                var custom = _deps.LoadActiveCustomApi(shell.ActiveCustomTranslationApiId);
                activeLabel = string.IsNullOrWhiteSpace(custom.Name) ? "自定义 API" : custom.Name;
                activeDetail = custom.Endpoint;
                activeTone = "ok";
            }
            else
            {
                activeLabel = EngineWording.NameFor(shell.FreeEngineProvider);
                activeDetail = FreeRouteDetail(shell.FreeEngineProvider);
                activeTone = offline ? "warn" : "ok";
            }
        }

        var quick = new List<TrayEngineOptionDto>(4);
        var currentProfileId = !config.PreferFreeEngine ? config.TryGetActiveProfile()?.Id : null;
        if (currentProfileId is null && config.PreferFreeEngine)
        {
            quick.Add(new TrayEngineOptionDto(
                Kind: shell.FreeEngineProvider == FreeEngineProvider.Custom ? "custom" : "free",
                Id: shell.FreeEngineProvider == FreeEngineProvider.Custom
                    ? _deps.LoadActiveCustomApi(shell.ActiveCustomTranslationApiId).Id
                    : shell.FreeEngineProvider.ToString(),
                Name: activeLabel,
                BrandKey: shell.FreeEngineProvider == FreeEngineProvider.Custom ? "custom" : ResolveBrandKeyForFree(shell.FreeEngineProvider),
                IsActive: true,
                IsExecutable: !offline));
        }

        foreach (var profile in config.Profiles
                     .Where(p => p.IsEnabled && p.SupportsText)
                     .OrderByDescending(p => p.Id == currentProfileId)
                     .Take(currentProfileId is null ? 3 : 4))
        {
            quick.Add(new TrayEngineOptionDto(
                Kind: "profile",
                Id: profile.Id,
                Name: TextRouteMenu.ShortName(profile),
                BrandKey: ResolveBrandKeyForProfile(profile),
                IsActive: profile.Id == currentProfileId,
                IsExecutable: IsProfileExecutableWithDeps(profile, config, out _)));
        }

        if (quick.Count == 0)
        {
            foreach (var free in new[] { FreeEngineProvider.Google, FreeEngineProvider.Bing })
            {
                if (shell.IsFreeRouteDisabled(free)) continue;
                quick.Add(new TrayEngineOptionDto(
                    Kind: "free",
                    Id: free.ToString(),
                    Name: EngineWording.NameFor(free),
                    BrandKey: ResolveBrandKeyForFree(free),
                    IsActive: config.PreferFreeEngine && shell.FreeEngineProvider == free,
                    IsExecutable: !offline));
            }
        }

        return new TrayPreviewDto(
            ActiveLabel: activeLabel,
            ActiveDetail: activeDetail,
            ActiveTone: activeTone,
            IsComparison: comparison.IsComparisonActive,
            OfflineMode: offline,
            SafeDevMode: core?.SafeDevMode ?? false,
            NetworkEnabled: core?.NetworkEnabled ?? true,
            Hotkeys: new TrayHotkeysDto(
                Selection: shell.SelectionHotkey.DisplayName,
                Screenshot: shell.ScreenshotHotkey.DisplayName,
                QuickSearch: shell.QuickSearchHotkey.DisplayName,
                Workbench: shell.InterfaceWorkbenchHotkey.DisplayName),
            QuickEngines: quick);
    }

    public async Task<EnginesStatePayload> SaveProfileAsync(SaveEngineProfileCommand cmd, string? requestId = null)
    {
        if (cmd.MakePrimary && !cmd.IsEnabled)
            return GetEnginesState(requestId, ok: false, message: "请先启用此引擎，再设为默认翻译引擎。");
        ArgumentNullException.ThrowIfNull(cmd);

        var name = (cmd.Name ?? string.Empty).Trim();
        var baseUrl = (cmd.ApiBaseUrl ?? string.Empty).Trim();
        var textEndpoint = string.IsNullOrWhiteSpace(cmd.TextEndpoint) ? "/chat/completions" : cmd.TextEndpoint.Trim();
        var textModel = (cmd.TextModel ?? string.Empty).Trim();

        var validationError = ServiceDraftCoordinator.Validate(name, baseUrl);
        if (validationError is not null)
        {
            return GetEnginesState(requestId, ok: false, message: validationError);
        }

        if (!Enum.TryParse<ProviderType>(cmd.ProviderType, ignoreCase: true, out var providerType))
        {
            return GetEnginesState(requestId, ok: false, message: "不支持的协议类型，请重新选择 OpenAI / Anthropic / Gemini 协议。");
        }

        var typedKey = cmd.ApiKey?.Trim();
        if (ProfileVerification.IsMaskNotAKey(typedKey))
        {
            return GetEnginesState(requestId, ok: false, message: "占位符不是 API Key。请粘贴真实密钥，或留空保留已有密钥。");
        }

        var config = _deps.LoadConfig();
        var editingId = string.IsNullOrWhiteSpace(cmd.Id) ? null : cmd.Id.Trim();
        var existing = editingId is not null
            ? config.Profiles.FirstOrDefault(p => string.Equals(p.Id, editingId, StringComparison.Ordinal))
            : null;

        if (editingId is not null && existing is null)
        {
            return GetEnginesState(requestId, ok: false, message: "该引擎已被删除，请刷新列表。");
        }
        if (existing is not null && existing.ExecutionFacts.IsManagedExecution)
        {
            return GetEnginesState(requestId, ok: false, message: "托管连接（Codex/OMP/ChatGPT）请在上方直接更新执行模型。");
        }

        var (profileId, credentialTarget) = ProfileManager.ResolveSaveTarget(config, editingId);
        string? previousKey = null;
        var hadPreviousKey = false;
        try
        {
            previousKey = _deps.LoadApiKey(credentialTarget);
            hadPreviousKey = !string.IsNullOrEmpty(previousKey);
        }
        catch
        {
            return GetEnginesState(requestId, ok: false, message: "无法读取已保存的密钥。请检查凭据库后重试。");
        }

        var isLocal = ProviderSettings.IsLocalBaseUrl(baseUrl);
        var sameOrigin = existing is not null && CredentialOriginBinding.CanReuseStoredCredential(existing, baseUrl);
        var hadStoredKeyForOldOrigin = existing is not null && !string.IsNullOrEmpty(SafeLoadProfileKey(existing, config));
        if (!CredentialOriginBinding.ValidateOriginChangeForSave(
                existing,
                baseUrl,
                typedKey,
                cmd.ClearKey,
                isLocal,
                hadStoredKeyForOldOrigin,
                out var originChangeError))
        {
            return GetEnginesState(requestId, ok: false, message: originChangeError);
        }

        var keyChanged = false;
        var keyWritten = false;
        if (cmd.ClearKey)
        {
            if (hadPreviousKey)
            {
                _deps.DeleteApiKey(credentialTarget);
                keyChanged = true;
            }
        }
        else if (!string.IsNullOrEmpty(typedKey))
        {
            _deps.SaveApiKey(typedKey, credentialTarget);
            keyWritten = true;
            keyChanged = true;
        }

        var draft = existing is not null ? existing.Clone() : new ProviderProfile();
        draft.Id = profileId;
        draft.Name = name;
        draft.ProviderType = providerType;
        draft.ApiBaseUrl = baseUrl;
        draft.TextEndpoint = textEndpoint;
        if (cmd.VisionEndpoint is not null)
        {
            draft.VisionEndpoint = string.IsNullOrWhiteSpace(cmd.VisionEndpoint) ? textEndpoint : cmd.VisionEndpoint.Trim();
        }
        else if (existing is null)
        {
            draft.VisionEndpoint = textEndpoint;
        }
        draft.TextModel = textModel;
        draft.SupportsText = !string.IsNullOrWhiteSpace(textModel);
        if (cmd.VisionModel is not null)
        {
            var visionModel = cmd.VisionModel.Trim();
            draft.VisionModel = visionModel;
            draft.SupportsVision = cmd.SupportsVision ?? !string.IsNullOrWhiteSpace(visionModel);
        }
        else if (cmd.SupportsVision is { } sv)
        {
            draft.SupportsVision = sv;
        }
        if (cmd.ReasoningLevel is not null)
        {
            draft.ReasoningLevel = ServiceDraftCoordinator.NormalizeReasoningLevel(cmd.ReasoningLevel);
        }
        if (cmd.ContextTokens is { } ctxTokens)
        {
            draft.ContextTokens = ctxTokens;
        }
        if (cmd.OutputTokens is { } outTokens)
        {
            draft.OutputTokens = outTokens;
        }
        if (cmd.CapabilityMode is not null)
        {
            draft.CapabilityMode = Enum.TryParse<GenerationCapabilityMode>(cmd.CapabilityMode, ignoreCase: true, out var parsedMode)
                ? parsedMode
                : GenerationCapabilityMode.FollowModel;
        }
        if (cmd.CompatibleModelId is not null)
        {
            draft.CompatibleModelId = cmd.CompatibleModelId.Trim();
        }
        try
        {
            var assessment = GenerationCapabilityCoordinator.AssessProfile(
                draft,
                _deps.GetCoreSettings(),
                _deps.AssessGenerationPolicy);
            if (!assessment.IsValid)
            {
                if (keyChanged)
                {
                    TryRestoreCredential(credentialTarget, previousKey, hadPreviousKey);
                }
                return GetEnginesState(requestId, ok: false, message: assessment.ConflictReason ?? "当前生成参数或思考级别配置存在冲突，请调整后再保存。");
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException)
        {
            if (keyChanged)
            {
                TryRestoreCredential(credentialTarget, previousKey, hadPreviousKey);
            }
            return GetEnginesState(requestId, ok: false, message: ex.Message);
        }
        draft.CredentialTarget = credentialTarget;
        draft.CredentialOrigin = CredentialOriginBinding.ResolveSaveCredentialOrigin(
            existing,
            baseUrl,
            keyWritten,
            cmd.ClearKey,
            hadPreviousKey || hadStoredKeyForOldOrigin);
        draft.CredentialCleared = cmd.ClearKey || (!keyWritten && (existing?.CredentialCleared == true));
        draft.IsLocal = isLocal;
        draft.IsEnabled = cmd.IsEnabled;
        if (cmd.AllowLanEndpoints is { } allowLan)
        {
            draft.AllowLanEndpoints = allowLan;
        }
        draft.CredentialRevision = (existing?.CredentialRevision ?? 0) + (keyChanged ? 1 : 0);

        var credentialAvailable = isLocal || keyWritten || (sameOrigin && !cmd.ClearKey && hadStoredKeyForOldOrigin);
        var evidence = ProfileVerification.Decide(
            pending: null,
            pendingOutcome: null,
            pendingTestedAtUtc: null,
            existing: existing,
            draft: draft,
            keyWritten: keyChanged,
            credentialAvailable: credentialAvailable);
        draft.LastTestOutcome = evidence.Outcome;
        draft.LastTestedAtUtc = evidence.TestedAtUtc;
        draft.LastTestFingerprint = evidence.Fingerprint;

        try
        {
            await Task.Run(() => _deps.SaveApiProfile(draft, editingId)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            if (keyChanged)
            {
                TryRestoreCredential(credentialTarget, previousKey, hadPreviousKey);
            }
            return GetEnginesState(requestId, ok: false, message: $"保存失败：{SecretRedactor.Redact(ex.Message)}");
        }

        if (cmd.ComparisonStandby is { } standby)
        {
            UpdateComparisonStandby(profileId, standby);
        }

        try
        {
            await _deps.ApplyLatestToCoreAsync().ConfigureAwait(false);
        }
        catch
        {
            // Persisted successfully; best-effort core apply.
        }

        if (cmd.MakePrimary)
        {
            var (switched, switchErr) = _deps.SwitchActiveProfile(profileId);
            if (!switched)
            {
                return GetEnginesState(
                    requestId,
                    ok: true,
                    message: $"配置已保存，但未能设为默认：{switchErr}",
                    affectedId: draft.Id);
            }
            return GetEnginesState(requestId, ok: true, message: $"已保存并设「{draft.Name}」为默认引擎。", affectedId: draft.Id);
        }

        return GetEnginesState(requestId, ok: true, message: $"已保存「{draft.Name}」配置。", affectedId: draft.Id);
    }

    public EnginesStatePayload SetProfileEnabled(string? id, bool enabled, string? requestId = null)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return GetEnginesState(requestId, ok: false, message: "引擎 ID 不能为空。");
        }
        var trimmedId = id.Trim();
        var config = _deps.LoadConfig();
        var existing = config.Profiles.FirstOrDefault(p => string.Equals(p.Id, trimmedId, StringComparison.Ordinal));
        if (existing is null)
        {
            return GetEnginesState(requestId, ok: false, message: "该引擎已不存在，请刷新列表。");
        }

        var shell = SafeLoadShellSettings();
        var customApis = _deps.LoadCustomApis();
        if (!enabled && existing.IsEnabled && CountEnabledUsableEngines(config, shell, customApis) - 1 <= 0)
        {
            return GetEnginesState(requestId, ok: false, message: "至少保留 1 个启用中的翻译服务。");
        }

        var wasActive = !config.PreferFreeEngine &&
            string.Equals(config.ActiveProfileId, trimmedId, StringComparison.Ordinal);

        var updated = _deps.SetProfileEnabled(trimmedId, enabled);
        var profile = updated.Profiles.FirstOrDefault(p => string.Equals(p.Id, trimmedId, StringComparison.Ordinal));
        if (profile is null)
        {
            return GetEnginesState(requestId, ok: false, message: "该引擎已不存在，请刷新列表。");
        }

        var manualSelectionRequired = false;
        if (!enabled && wasActive)
        {
            var activeAfter = !updated.PreferFreeEngine
                ? updated.Profiles.FirstOrDefault(p =>
                    string.Equals(p.Id, updated.ActiveProfileId, StringComparison.Ordinal) &&
                    p.IsEnabled &&
                    p.SupportsText &&
                    !string.Equals(p.Id, trimmedId, StringComparison.Ordinal))
                : null;
            if (activeAfter is null)
            {
                manualSelectionRequired = !SwitchToFallbackActiveEngine(excludedProfileId: trimmedId);
            }
        }

        var msg = manualSelectionRequired
            ? $"「{profile.Name}」已停用；剩余线路仅支持手动选择，请在下方手动选择要使用的线路。"
            : $"「{profile.Name}」{(enabled ? "已启用" : "已停用")}。";
        return GetEnginesState(
            requestId,
            ok: true,
            message: msg);
    }

    public EnginesStatePayload ActivateEngine(string? kind, string? id, string? requestId = null)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return GetEnginesState(requestId, ok: false, message: "未指定要激活的引擎。");
        }

        var trimmedId = id.Trim();
        switch ((kind ?? "profile").Trim().ToLowerInvariant())
        {
            case "free":
                if (!Enum.TryParse<FreeEngineProvider>(trimmedId, ignoreCase: true, out var provider))
                {
                    return GetEnginesState(requestId, ok: false, message: "未知的公共翻译线路。");
                }
                var (freeOk, freeErr) = _deps.SwitchToFreeEngine(provider);
                return GetEnginesState(
                    requestId,
                    ok: freeOk,
                    message: freeOk ? $"已切换默认线路为 {EngineWording.NameFor(provider)}。" : freeErr);

            case "custom":
                var (customOk, customErr) = _deps.SwitchToCustomApi(trimmedId);
                return GetEnginesState(
                    requestId,
                    ok: customOk,
                    message: customOk ? "已切换到自定义翻译 API。" : customErr);

            default:
                var (profOk, profErr) = _deps.SwitchActiveProfile(trimmedId);
                var name = _deps.LoadConfig().Profiles
                    .FirstOrDefault(p => string.Equals(p.Id, trimmedId, StringComparison.Ordinal))?.Name ?? trimmedId;
                return GetEnginesState(
                    requestId,
                    ok: profOk,
                    message: profOk ? $"已切换默认引擎为「{name}」。" : profErr);
        }
    }

    public async Task<EnginesStatePayload> DeleteProfileAsync(string? id, string? requestId = null)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return GetEnginesState(requestId, ok: false, message: "引擎 ID 不能为空。");
        }

        var trimmedId = id.Trim();
        var config = _deps.LoadConfig();
        if (!ProfileManager.TryDeleteProfile(config, trimmedId, out var deleted, out var wasTextDefault, out _) || deleted is null)
        {
            return GetEnginesState(requestId, ok: false, message: "该引擎已不存在，请刷新列表。");
        }

        await _deps.SaveConfigAsync(config).ConfigureAwait(false);

        if (!string.IsNullOrWhiteSpace(deleted.CredentialTarget))
        {
            try
            {
                _deps.DeleteApiKey(deleted.CredentialTarget);
            }
            catch
            {
                // Vault cleanup failure must not break config deletion.
            }
        }

        lock (_latencyGate)
        {
            _sessionProfileLatencies.Remove(trimmedId);
        }

        var manualSelectionRequired = false;
        if (wasTextDefault)
        {
            if (config.PreferFreeEngine || config.TryGetActiveProfile() is null)
            {
                manualSelectionRequired = !SwitchToFallbackActiveEngine(excludedProfileId: trimmedId);
            }
            try
            {
                await _deps.ApplyActiveToCoreAsync(_deps.LoadConfig()).ConfigureAwait(false);
            }
            catch
            {
            }
        }

        return GetEnginesState(
            requestId,
            ok: true,
            message: manualSelectionRequired
                ? $"已移除引擎「{deleted.Name}」；剩余线路仅支持手动选择，请在下方手动选择要使用的线路。"
                : $"已移除引擎「{deleted.Name}」。");
    }

    public async Task<(EngineTestResultPayload Result, EnginesStatePayload State)> TestProfileAsync(
        TestEngineProfileCommand cmd,
        string? requestId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cmd);

        var profileId = string.IsNullOrWhiteSpace(cmd.Id) ? null : cmd.Id.Trim();
        var gateId = profileId ?? "web-draft-editor";
        if (!ConnectionTestRunner.TryEnter(gateId))
        {
            var busy = new EngineTestResultPayload("engines:test-result", requestId, profileId, false, "busy", null, "这个引擎正在测试，请稍候。");
            return (busy, GetEnginesState(requestId, ok: false, message: busy.Message));
        }

        try
        {
            var config = _deps.LoadConfig();
            var existing = profileId is not null
                ? config.Profiles.FirstOrDefault(p => string.Equals(p.Id, profileId, StringComparison.Ordinal))
                : null;

            if (existing is not null && existing.ExecutionFacts.IsManagedExecution)
            {
                var managedDraft = existing.Clone();
                if (!string.IsNullOrWhiteSpace(cmd.TextModel))
                {
                    var draftModel = cmd.TextModel.Trim();
                    managedDraft.TextModel = draftModel;
                    if (managedDraft.ResolvedExecutionKind == AiConnections.EngineExecutionKind.ChatGptDirect && managedDraft.DirectConnection is not null)
                    {
                        managedDraft.DirectConnection.ModelId = draftModel;
                    }
                    else if (managedDraft.CliConnection is not null)
                    {
                        managedDraft.CliConnection.ModelId = draftModel;
                        managedDraft.CliConnection.ModelCapability = ManagedModelCapabilityCatalog.ResolveForModelChange(
                            managedDraft.ResolvedExecutionKind,
                            managedDraft.CliConnection,
                            draftModel);
                    }
                }
                if (cmd.ReasoningLevel is not null)
                {
                    managedDraft.ReasoningLevel = ServiceDraftCoordinator.NormalizeReasoningLevel(cmd.ReasoningLevel);
                }
                var managedAssessment = GenerationCapabilityCoordinator.AssessManaged(managedDraft);
                if (!managedAssessment.IsValid)
                {
                    var conflict = managedAssessment.ConflictReason ?? "思考配置不受支持。";
                    return (new EngineTestResultPayload("engines:test-result", requestId, existing.Id, false, "policy", null, conflict,
                        ProtocolLabel: GenerationCapabilityCoordinator.DescribeProtocolName(ProviderType.OpenAiResponses, managedDraft.ResolvedExecutionKind),
                        ModelId: TextRouteMenu.ModelName(managedDraft),
                        EffectiveReasoning: managedAssessment.WireControlPreview,
                        HasResponseBody: false,
                        UpstreamConfirmed: false,
                        Detail: conflict),
                        GetEnginesState(requestId, ok: false, message: conflict));
                }

                var draftMatchesSaved = string.Equals(
                    ProfileVerification.EvidenceFingerprint(managedDraft, false),
                    ProfileVerification.EvidenceFingerprint(existing, false),
                    StringComparison.Ordinal);
                var sw = Stopwatch.StartNew();
                try
                {
                    var response = await _deps.TestManagedProfileAsync(managedDraft, cancellationToken).ConfigureAwait(false);
                    sw.Stop();
                    var summary = GenerationCapabilityCoordinator.SummarizeTestOutcome(managedDraft, null, response);
                    if (response.Result.IsPartial || string.IsNullOrWhiteSpace(response.Result.TranslatedText))
                    {
                        var failMsg = TranslationStatusText.FailureReason(response.Result.Warnings) ?? "连接测试未完整返回";
                        // A saved configuration that now answers incompletely must not keep its old success mark.
                        if (draftMatchesSaved)
                        {
                            var lease = ProfileVerification.Capture(existing, false);
                            ProfileManager.TryPatchVerification(lease, "fail", DateTime.UtcNow);
                        }
                        var failRes = new EngineTestResultPayload("engines:test-result", requestId, existing.Id, false, "fail", sw.ElapsedMilliseconds, failMsg,
                            summary.ProtocolLabel, summary.ModelId, summary.EffectiveReasoning, summary.HasBody, summary.UpstreamConfirmed, summary.FinishReason, summary.StatusCode, summary.Detail);
                        return (failRes, GetEnginesState(requestId, ok: false, message: failMsg));
                    }
                    if (draftMatchesSaved)
                    {
                        lock (_latencyGate) { _sessionProfileLatencies[existing.Id] = sw.ElapsedMilliseconds; }
                        var lease = ProfileVerification.Capture(existing, false);
                        ProfileManager.TryPatchVerification(lease, "ok", DateTime.UtcNow);
                    }
                    var okMsg = draftMatchesSaved
                        ? $"{managedDraft.Name} 连接正常（{TranslationElapsedText.ForMilliseconds(sw.ElapsedMilliseconds)}）"
                        : $"{managedDraft.Name}（未保存草稿）测试通过（{TranslationElapsedText.ForMilliseconds(sw.ElapsedMilliseconds)}）";
                    return (new EngineTestResultPayload("engines:test-result", requestId, existing.Id, true, "ok", sw.ElapsedMilliseconds, okMsg,
                        summary.ProtocolLabel, summary.ModelId, summary.EffectiveReasoning, summary.HasBody, summary.UpstreamConfirmed, summary.FinishReason, summary.StatusCode, summary.Detail),
                        GetEnginesState(requestId, ok: true, message: okMsg));
                }
                catch (Exception ex)
                {
                    sw.Stop();
                    var outcome = ConnectionTestDiagnostics.Classify(ex);
                    // Same contract as the HTTP path: a failed re-test of the saved configuration
                    // replaces the recorded evidence, except for a cancel, which proves nothing.
                    if (draftMatchesSaved && ConnectionTestDiagnostics.ShouldRecordEvidence(outcome))
                    {
                        var lease = ProfileVerification.Capture(existing, false);
                        ProfileManager.TryPatchVerification(lease, outcome, DateTime.UtcNow);
                    }
                    var detail = ConnectionTestDiagnostics.DescribeBackendDetail(ex, outcome);
                    var msg = $"{managedDraft.Name} · {ConnectionTestDiagnostics.DescribeBackendSummary(ex, outcome)}";
                    return (new EngineTestResultPayload("engines:test-result", requestId, existing.Id, false, outcome, sw.ElapsedMilliseconds, msg,
                        ProtocolLabel: GenerationCapabilityCoordinator.DescribeProtocolName(ProviderType.OpenAiResponses, managedDraft.ResolvedExecutionKind),
                        ModelId: TextRouteMenu.ModelName(managedDraft),
                        EffectiveReasoning: managedAssessment.WireControlPreview,
                        HasResponseBody: false,
                        UpstreamConfirmed: false,
                        Detail: detail),
                        GetEnginesState(requestId, ok: false, message: msg));
                }
            }

            var baseUrl = (cmd.ApiBaseUrl ?? existing?.ApiBaseUrl ?? string.Empty).Trim();
            var textModel = (cmd.TextModel ?? existing?.TextModel ?? string.Empty).Trim();
            var textEndpoint = string.IsNullOrWhiteSpace(cmd.TextEndpoint)
                ? (existing?.TextEndpoint ?? "/chat/completions")
                : cmd.TextEndpoint.Trim();
            if (!Enum.TryParse<ProviderType>(cmd.ProviderType, ignoreCase: true, out var providerType))
            {
                providerType = existing?.ProviderType ?? ProviderType.OpenAiCompatible;
            }
            var draftReasoning = cmd.ReasoningLevel is not null
                ? ServiceDraftCoordinator.NormalizeReasoningLevel(cmd.ReasoningLevel)
                : ServiceDraftCoordinator.NormalizeReasoningLevel(existing?.ReasoningLevel);
            var draftContext = cmd.ContextTokens ?? existing?.ContextTokens ?? 0;
            var draftOutput = cmd.OutputTokens ?? existing?.OutputTokens ?? 0;
            var draftCapMode = cmd.CapabilityMode is not null &&
                Enum.TryParse<GenerationCapabilityMode>(cmd.CapabilityMode, ignoreCase: true, out var parsedCap)
                    ? parsedCap
                    : existing?.CapabilityMode ?? GenerationCapabilityMode.FollowModel;
            var draftCompatibleModel = cmd.CompatibleModelId is not null
                ? cmd.CompatibleModelId.Trim()
                : (existing?.CompatibleModelId ?? string.Empty);

            var typedKey = cmd.ApiKey?.Trim();
            if (ProfileVerification.IsMaskNotAKey(typedKey))
            {
                const string maskMsg = "占位圆点不是 API Key，请粘贴真实密钥后再试。";
                return (new EngineTestResultPayload("engines:test-result", requestId, profileId, false, "auth", null, maskMsg),
                    GetEnginesState(requestId, ok: false, message: maskMsg));
            }

            var effectiveKey = CredentialOriginBinding.ResolveDraftApiKey(
                cmd.ApiKey,
                cmd.ClearKey,
                existing,
                baseUrl,
                prof => SafeLoadProfileKey(prof, config, baseUrl));
            var isLocal = ProviderSettings.IsLocalBaseUrl(baseUrl);

            if (string.IsNullOrWhiteSpace(baseUrl))
            {
                var msg = "请先填写 API Base URL。";
                return (new EngineTestResultPayload("engines:test-result", requestId, profileId, false, "endpoint", null, msg),
                    GetEnginesState(requestId, ok: false, message: msg));
            }
            if (string.IsNullOrWhiteSpace(textModel))
            {
                var msg = "请先填写默认模型名。";
                return (new EngineTestResultPayload("engines:test-result", requestId, profileId, false, "model", null, msg),
                    GetEnginesState(requestId, ok: false, message: msg));
            }
            if (string.IsNullOrWhiteSpace(effectiveKey) && !isLocal)
            {
                var msg = "需要 API Key（本地服务可留空）。";
                return (new EngineTestResultPayload("engines:test-result", requestId, profileId, false, "auth", null, msg),
                    GetEnginesState(requestId, ok: false, message: msg));
            }

            var core = _deps.GetCoreSettings();
            var draftProfile = existing is not null ? existing.Clone() : new ProviderProfile();
            draftProfile.ProviderType = providerType;
            draftProfile.ApiBaseUrl = baseUrl;
            draftProfile.TextEndpoint = textEndpoint;
            draftProfile.TextModel = textModel;
            draftProfile.SupportsText = true;
            draftProfile.AllowLanEndpoints = cmd.AllowLanEndpoints ?? existing?.AllowLanEndpoints ?? false;
            draftProfile.AllowInsecureTls = cmd.AllowInsecureTls ?? existing?.AllowInsecureTls ?? false;
            draftProfile.ReasoningLevel = draftReasoning;
            draftProfile.ContextTokens = draftContext;
            draftProfile.OutputTokens = draftOutput;
            draftProfile.CapabilityMode = draftCapMode;
            draftProfile.CompatibleModelId = draftCompatibleModel;

            var draftSettings = draftProfile.ToProviderSettings(core) with
            {
                ApiKeyConfigured = !string.IsNullOrWhiteSpace(effectiveKey) || isLocal,
            };
            var preAssessment = _deps.AssessGenerationPolicy is not null || NativeDllAvailableForDraftTest()
                ? SafeAssessHttp(draftSettings)
                : null;
            if (preAssessment is { IsValid: false })
            {
                var conflict = preAssessment.ConflictReason ?? "生成策略配置冲突。";
                return (new EngineTestResultPayload("engines:test-result", requestId, profileId, false, "policy", null, conflict,
                    ProtocolLabel: GenerationCapabilityCoordinator.DescribeProtocolName(providerType),
                    ModelId: textModel,
                    EffectiveReasoning: preAssessment.WireControlPreview,
                    HasResponseBody: false,
                    UpstreamConfirmed: false,
                    Detail: conflict),
                    GetEnginesState(requestId, ok: false, message: conflict));
            }

            var credentialAvailable = !string.IsNullOrWhiteSpace(effectiveKey) || isLocal;
            var draftMatchesSavedHttp = existing is not null &&
                string.IsNullOrWhiteSpace(typedKey) &&
                !cmd.ClearKey &&
                string.Equals(
                    ProfileVerification.EvidenceFingerprint(draftProfile, credentialAvailable),
                    ProfileVerification.EvidenceFingerprint(existing, credentialAvailable),
                    StringComparison.Ordinal);

            var watch = Stopwatch.StartNew();
            try
            {
                var response = await _deps.TestConnectionDraftAsync(
                    draftSettings,
                    string.IsNullOrWhiteSpace(effectiveKey) ? string.Empty : effectiveKey).ConfigureAwait(false);
                watch.Stop();
                var ms = watch.ElapsedMilliseconds;
                var summary = GenerationCapabilityCoordinator.SummarizeTestOutcome(draftProfile, draftSettings, response);

                if (response.Result.IsPartial || string.IsNullOrWhiteSpace(response.Result.TranslatedText))
                {
                    var incompleteMsg = TranslationStatusText.FailureReason(response.Result.Warnings)
                        ?? (string.IsNullOrWhiteSpace(response.Result.TranslatedText)
                            ? "上游返回了 HTTP 200 但响应正文为空。"
                            : "上游连接测试返回不完整。");
                    // HTTP 200 with an unusable body is a failed test of the saved configuration.
                    if (draftMatchesSavedHttp && existing is not null)
                    {
                        var lease = ProfileVerification.Capture(existing, credentialAvailable);
                        ProfileManager.TryPatchVerification(lease, "parse", DateTime.UtcNow);
                    }
                    var incPayload = new EngineTestResultPayload("engines:test-result", requestId, profileId, false, "parse", ms, incompleteMsg,
                        summary.ProtocolLabel, summary.ModelId, summary.EffectiveReasoning, summary.HasBody, summary.UpstreamConfirmed, summary.FinishReason, summary.StatusCode, summary.Detail);
                    return (incPayload, GetEnginesState(requestId, ok: false, message: incompleteMsg));
                }

                if (draftMatchesSavedHttp && existing is not null)
                {
                    lock (_latencyGate) { _sessionProfileLatencies[existing.Id] = ms; }
                    var lease = ProfileVerification.Capture(existing, credentialAvailable);
                    ProfileManager.TryPatchVerification(lease, "ok", DateTime.UtcNow);
                }

                var displayName = string.IsNullOrWhiteSpace(cmd.Name) ? (existing?.Name ?? "引擎") : cmd.Name.Trim();
                var okMsg = existing is not null && !draftMatchesSavedHttp
                    ? $"{displayName}（未保存草稿）测试正常（{TranslationElapsedText.ForMilliseconds(ms)}）"
                    : $"{displayName} 测速正常（{TranslationElapsedText.ForMilliseconds(ms)}）";
                return (new EngineTestResultPayload("engines:test-result", requestId, profileId, true, "ok", ms, okMsg,
                    summary.ProtocolLabel, summary.ModelId, summary.EffectiveReasoning, summary.HasBody, summary.UpstreamConfirmed, summary.FinishReason, summary.StatusCode, summary.Detail),
                    GetEnginesState(requestId, ok: true, message: okMsg));
            }
            catch (Exception ex)
            {
                watch.Stop();
                var outcome = ConnectionTestDiagnostics.Classify(ex);
                var ms = watch.ElapsedMilliseconds;
                if (draftMatchesSavedHttp && existing is not null && ConnectionTestDiagnostics.ShouldRecordEvidence(outcome))
                {
                    var lease = ProfileVerification.Capture(existing, credentialAvailable);
                    ProfileManager.TryPatchVerification(lease, outcome, DateTime.UtcNow);
                }
                var detail = ConnectionTestDiagnostics.DescribeDetail(ex, outcome);
                var displayName = string.IsNullOrWhiteSpace(cmd.Name) ? (existing?.Name ?? "引擎") : cmd.Name.Trim();
                var errMsg = $"{displayName} · {detail}";
                return (new EngineTestResultPayload("engines:test-result", requestId, profileId, false, outcome, ms, errMsg,
                    ProtocolLabel: GenerationCapabilityCoordinator.DescribeProtocolName(providerType),
                    ModelId: textModel,
                    EffectiveReasoning: preAssessment?.WireControlPreview ?? draftReasoning,
                    HasResponseBody: false,
                    UpstreamConfirmed: false,
                    Detail: detail),
                    GetEnginesState(requestId, ok: false, message: errMsg));
            }
        }
        finally
        {
            ConnectionTestRunner.Exit(gateId);
        }
    }

    public EnginesStatePayload ToggleFreeRoute(string? id, bool enabled, string? requestId = null)
    {
        if (!Enum.TryParse<FreeEngineProvider>(id, ignoreCase: true, out var provider) ||
            provider is FreeEngineProvider.Auto or FreeEngineProvider.Custom)
        {
            return GetEnginesState(requestId, ok: false, message: "该公共线路不支持单独启停。");
        }

        var config = _deps.LoadConfig();
        var shell = SafeLoadShellSettings();
        var customApis = _deps.LoadCustomApis();
        var wasEnabled = !shell.IsFreeRouteDisabled(provider);
        if (!enabled && wasEnabled && shell.FreeEngineConsent != FreeEngineConsent.Denied)
        {
            if (CountEnabledUsableEngines(config, shell, customApis) - 1 <= 0)
            {
                return GetEnginesState(requestId, ok: false, message: "至少保留 1 个启用中的翻译服务。");
            }
        }

        var wasActive = config.PreferFreeEngine && shell.FreeEngineProvider == provider;
        var updatedShell = _deps.UpdateShellSettings(s => s.WithFreeRouteEnabled(provider, enabled));

        var manualSelectionRequired = false;
        if (!enabled)
        {
            var anyAutoFreeLeft = updatedShell.HasAnyAutoFreeRouteEnabled();
            if (wasActive || (config.PreferFreeEngine && updatedShell.FreeEngineProvider == FreeEngineProvider.Auto && !anyAutoFreeLeft))
            {
                manualSelectionRequired = !SwitchToFallbackActiveEngine(excludedFreeProvider: provider);
            }
        }

        return GetEnginesState(
            requestId,
            ok: true,
            message: manualSelectionRequired
                ? $"公共线路「{EngineWording.NameFor(provider)}」已停用；剩余线路仅支持手动选择，请在下方手动选择要使用的线路。"
                : $"公共线路「{EngineWording.NameFor(provider)}」{(enabled ? "已启用" : "已停用")}。");
    }

    public async Task<(EngineTestResultPayload Result, EnginesStatePayload State)> ProbeFreeRouteAsync(
        string? id,
        string? requestId = null)
    {
        if (!Enum.TryParse<FreeEngineProvider>(id, ignoreCase: true, out var provider))
        {
            var err = new EngineTestResultPayload("engines:test-result", requestId, id, false, "invalid", null, "未知的公共翻译线路。");
            return (err, GetEnginesState(requestId, ok: false, message: err.Message));
        }

        var core = _deps.GetCoreSettings();
        if (!OutboundPolicy.AllowsFreeEngine(core, out var denial, out var authorization))
        {
            var deniedMsg = denial?.Message ?? "当前策略不允许探测公共翻译线路。";
            var denied = new EngineTestResultPayload("engines:test-result", requestId, provider.ToString(), false, "policy", null, deniedMsg);
            return (denied, GetEnginesState(requestId, ok: false, message: deniedMsg));
        }

        var health = await _deps.ProbeFreeRouteAsync(provider, true, authorization).ConfigureAwait(false);
        lock (_latencyGate)
        {
            _sessionFreeHealth[provider] = health;
        }

        var healthText = FormatFreeHealthMessage(health) ?? (health.Ok ? "连通" : "不可达");
        var msg = $"{EngineWording.NameFor(provider)} · {healthText}";
        var result = new EngineTestResultPayload(
            "engines:test-result",
            requestId,
            provider.ToString(),
            health.Ok,
            health.Ok ? "ok" : "unreachable",
            health.LatencyMs,
            msg);
        return (result, GetEnginesState(requestId, ok: health.Ok, message: msg));
    }

    public EnginesStatePayload SaveCustomApi(SaveCustomApiCommand cmd, string? requestId = null)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        if (cmd.MakePrimary && !cmd.IsEnabled)
            return GetEnginesState(requestId, ok: false, message: "请先启用此接口，再设为默认翻译引擎。");

        var typedKey = cmd.ApiKey?.Trim();
        if (ProfileVerification.IsMaskNotAKey(typedKey))
        {
            return GetEnginesState(requestId, ok: false, message: "占位符不是 API Key。请粘贴真实密钥，或留空保留已有密钥。");
        }

        var isNew = string.IsNullOrWhiteSpace(cmd.Id) || cmd.Id == "__new__";
        var previousEntry = !isNew
            ? _deps.LoadCustomApis().FirstOrDefault(c => string.Equals(c.Id, cmd.Id!.Trim(), StringComparison.Ordinal))
            : null;
        var options = new CustomTranslationApiOptions(
            Name: string.IsNullOrWhiteSpace(cmd.Name) ? "自定义翻译 API" : cmd.Name.Trim(),
            Endpoint: (cmd.Endpoint ?? string.Empty).Trim(),
            RequestTemplate: cmd.RequestTemplate ?? string.Empty,
            ResponsePointer: (cmd.ResponsePointer ?? string.Empty).Trim(),
            ApiKeyHeader: (cmd.ApiKeyHeader ?? string.Empty).Trim(),
            ApiKeyPrefix: cmd.ApiKeyPrefix ?? string.Empty,
            Id: isNew ? "__new__" : cmd.Id!.Trim(),
            IsEnabled: cmd.IsEnabled);

        try
        {
            var allowLan = SafeGetCoreSettings()?.AllowLanEndpoints ?? false;
            CustomTranslationApi.Validate(options, allowLan);
        }
        catch (Exception ex)
        {
            return GetEnginesState(requestId, ok: false, message: SecretRedactor.Redact(ex.Message));
        }

        CustomTranslationApiOptions saved;
        try
        {
            saved = _deps.SaveCustomApiEntry(options, false);
        }
        catch (Exception ex)
        {
            return GetEnginesState(requestId, ok: false, message: $"保存失败：{SecretRedactor.Redact(ex.Message)}");
        }

        try
        {
            if (cmd.ClearKey)
            {
                DeleteCustomApiCredentials(saved);
                if (previousEntry is not null &&
                    !string.Equals(previousEntry.CredentialTarget, saved.CredentialTarget, StringComparison.Ordinal))
                {
                    DeleteCustomApiCredentials(previousEntry);
                }
            }
            else if (!string.IsNullOrEmpty(typedKey))
            {
                _deps.SaveApiKey(typedKey, saved.CredentialTarget);
            }
        }
        catch (Exception ex)
        {
            return GetEnginesState(requestId, ok: false, message: $"配置已保存，但密钥写入失败：{SecretRedactor.Redact(ex.Message)}", affectedId: saved.Id);
        }

        if (cmd.MakePrimary)
        {
            var (ok, err) = _deps.SwitchToCustomApi(saved.Id);
            if (!ok)
            {
                return GetEnginesState(requestId, ok: true, message: $"已保存「{saved.Name}」，但未能设为默认：{err}", affectedId: saved.Id);
            }
            return GetEnginesState(requestId, ok: true, message: $"已保存并设「{saved.Name}」为默认线路。", affectedId: saved.Id);
        }

        return GetEnginesState(requestId, ok: true, message: $"已保存自定义接口「{saved.Name}」。", affectedId: saved.Id);
    }

    public async Task<(EngineTestResultPayload Result, EnginesStatePayload State)> TestCustomApiAsync(
        TestCustomApiCommand cmd,
        string? requestId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cmd);

        var options = new CustomTranslationApiOptions(
            Name: string.IsNullOrWhiteSpace(cmd.Name) ? "自定义翻译 API" : cmd.Name.Trim(),
            Endpoint: (cmd.Endpoint ?? string.Empty).Trim(),
            RequestTemplate: cmd.RequestTemplate ?? string.Empty,
            ResponsePointer: (cmd.ResponsePointer ?? string.Empty).Trim(),
            ApiKeyHeader: (cmd.ApiKeyHeader ?? string.Empty).Trim(),
            ApiKeyPrefix: cmd.ApiKeyPrefix ?? string.Empty,
            Id: string.IsNullOrWhiteSpace(cmd.Id) ? "__new__" : cmd.Id.Trim(),
            IsEnabled: true);

        try
        {
            var core = _deps.GetCoreSettings();
            CustomTranslationApi.Validate(options, core.AllowLanEndpoints);
            if (!OutboundPolicy.AllowsFreeEngine(core, out var denial, out var authorization))
            {
                var deniedMsg = denial?.Message ?? "当前策略不允许测试自定义翻译接口。";
                var denied = new EngineTestResultPayload("engines:test-result", requestId, cmd.Id, false, "policy", null, deniedMsg);
                return (denied, GetEnginesState(requestId, ok: false, message: deniedMsg));
            }

            var typedKey = cmd.ApiKey?.Trim();
            if (ProfileVerification.IsMaskNotAKey(typedKey)) typedKey = null;
            var effectiveKey = cmd.ClearKey ? null : typedKey;
            if (!cmd.ClearKey && string.IsNullOrEmpty(effectiveKey) && options.Id != "__new__")
                effectiveKey = SafeLoadCustomApiKey(options);

            var sw = Stopwatch.StartNew();
            var response = await _deps.TestCustomApiAsync(options, effectiveKey, authorization!, cancellationToken).ConfigureAwait(false);
            sw.Stop();
            var ms = response.Diagnostics?.ElapsedMs is { } diagMs && diagMs > 0 ? (long)diagMs : sw.ElapsedMilliseconds;
            var preview = (response.Result.TranslatedText ?? string.Empty).Trim();
            var msg = string.IsNullOrEmpty(preview)
                ? $"{options.Name} 连通（{ms}ms）"
                : $"{options.Name} 连通（{ms}ms）：{preview}";
            var okRes = new EngineTestResultPayload("engines:test-result", requestId, cmd.Id, true, "ok", ms, msg);
            return (okRes, GetEnginesState(requestId, ok: true, message: msg));
        }
        catch (OperationCanceledException)
        {
            var cancelRes = new EngineTestResultPayload("engines:test-result", requestId, cmd.Id, false, "cancelled", null, "测试已取消。");
            return (cancelRes, GetEnginesState(requestId, ok: false, message: cancelRes.Message));
        }
        catch (Exception ex)
        {
            var errMsg = $"{options.Name} · {SecretRedactor.Redact(ex.Message)}";
            var errRes = new EngineTestResultPayload("engines:test-result", requestId, cmd.Id, false, "error", null, errMsg);
            return (errRes, GetEnginesState(requestId, ok: false, message: errMsg));
        }
    }

    public EnginesStatePayload SaveComparison(SaveComparisonCommand cmd, string? requestId = null)
    {
        ArgumentNullException.ThrowIfNull(cmd);

        var config = _deps.LoadConfig();
        var shell = SafeLoadShellSettings();
        var customApis = _deps.LoadCustomApis();
        var refs = new List<ComparisonEngineRef>(ComparisonSettings.MaxEngines);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var item in cmd.Engines ?? [])
        {
            if (refs.Count >= ComparisonSettings.MaxEngines) break;
            if (!Enum.TryParse<ComparisonEngineKind>(item.Kind, ignoreCase: true, out var kind)) continue;
            if (string.IsNullOrWhiteSpace(item.Id)) continue;
            var candidate = new ComparisonEngineRef(kind, item.Id.Trim(), item.AutoExpand);
            if (!seen.Add(candidate.CanonicalKey)) continue;
            if (!ProfileManager.IsComparisonRefAvailable(candidate, config, shell, customApis)) continue;
            refs.Add(candidate);
        }

        if (cmd.Enabled && refs.Count < ComparisonSettings.MinActiveEngines)
        {
            return GetEnginesState(requestId, ok: false, message: $"开启多路对比至少需要选择 {ComparisonSettings.MinActiveEngines} 个可用引擎。");
        }

        var next = new ComparisonSettings(
            Enabled: cmd.Enabled && refs.Count >= ComparisonSettings.MinActiveEngines,
            Engines: refs);

        _deps.UpdateShellSettings(s => s with { TranslationComparison = next });
        var msg = next.IsComparisonActive
            ? $"已保存多路对比配置（{refs.Count} 路生效）。"
            : "已保存对比引擎列表（当前为单路模式）。";
        return GetEnginesState(requestId, ok: true, message: msg);
    }

    public async Task<EnginesStatePayload> UpdateManagedProfileModelAsync(
        string? id,
        string? modelId,
        string? requestId = null,
        string? reasoningLevel = null)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return GetEnginesState(requestId, ok: false, message: "引擎 ID 不能为空。");
        }

        var trimmedId = id.Trim();
        var trimmedModel = (modelId ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmedModel))
        {
            return GetEnginesState(requestId, ok: false, message: "模型名不能为空。");
        }

        var config = _deps.LoadConfig();
        var existing = config.Profiles.FirstOrDefault(p => string.Equals(p.Id, trimmedId, StringComparison.Ordinal));
        if (existing is null)
        {
            return GetEnginesState(requestId, ok: false, message: "该引擎已不存在，请刷新列表。");
        }

        var preview = existing.Clone();
        if (preview.ResolvedExecutionKind == EngineExecutionKind.ChatGptDirect && preview.DirectConnection is not null)
        {
            preview.DirectConnection.ModelId = trimmedModel;
            preview.TextModel = trimmedModel;
        }
        else if (preview.CliConnection is not null)
        {
            preview.CliConnection.ModelId = trimmedModel;
            preview.CliConnection.ModelCapability = ManagedModelCapabilityCatalog.ResolveForModelChange(
                preview.ResolvedExecutionKind,
                preview.CliConnection,
                trimmedModel);
            preview.TextModel = trimmedModel;
        }
        else
        {
            return GetEnginesState(requestId, ok: false, message: "此托管连接不支持修改模型。");
        }
        if (reasoningLevel is not null)
        {
            preview.ReasoningLevel = ServiceDraftCoordinator.NormalizeReasoningLevel(reasoningLevel);
        }
        var assessed = GenerationCapabilityCoordinator.AssessManaged(preview);
        if (!assessed.IsValid)
        {
            return GetEnginesState(requestId, ok: false, message: assessed.ConflictReason ?? "思考配置不受支持。");
        }

        if (existing.ResolvedExecutionKind == EngineExecutionKind.ChatGptDirect && existing.DirectConnection is not null)
        {
            existing.DirectConnection.ModelId = trimmedModel;
        }
        else if (existing.CliConnection is not null)
        {
            existing.CliConnection.ModelId = trimmedModel;
            existing.CliConnection.ModelCapability = ManagedModelCapabilityCatalog.ResolveForModelChange(
                existing.ResolvedExecutionKind,
                existing.CliConnection,
                trimmedModel);
        }
        existing.TextModel = trimmedModel;
        if (reasoningLevel is not null)
        {
            existing.ReasoningLevel = ServiceDraftCoordinator.NormalizeReasoningLevel(reasoningLevel);
        }

        await _deps.SaveConfigAsync(config).ConfigureAwait(false);
        return GetEnginesState(requestId, ok: true, message: $"已更新「{existing.Name}」配置（模型 {trimmedModel} · 思考 {existing.ReasoningLevel}）。");
    }

    private GenerationPolicyAssessmentDto? SafeAssessHttp(ProviderSettings settings)
    {
        try
        {
            return GenerationCapabilityCoordinator.AssessHttp(settings, _deps.AssessGenerationPolicy);
        }
        catch
        {
            return null;
        }
    }

    private static bool NativeDllAvailableForDraftTest() => true;

    public EnginesStatePayload ToggleCustomApi(string? id, bool enabled, string? requestId = null)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return GetEnginesState(requestId, ok: false, message: "自定义 API ID 不能为空。");
        }
        var trimmedId = id.Trim();
        var config = _deps.LoadConfig();
        var shell = SafeLoadShellSettings();
        var customApis = _deps.LoadCustomApis();
        var existing = customApis.FirstOrDefault(c => string.Equals(c.Id, trimmedId, StringComparison.Ordinal));
        if (existing is null)
        {
            return GetEnginesState(requestId, ok: false, message: "该自定义翻译 API 已不存在，请刷新列表。");
        }

        if (!enabled && existing.IsEnabled && CountEnabledUsableEngines(config, shell, customApis) - 1 <= 0)
        {
            return GetEnginesState(requestId, ok: false, message: "至少保留 1 个启用中的翻译服务。");
        }

        var activeCustomId = _deps.LoadActiveCustomApi(shell.ActiveCustomTranslationApiId).Id;
        var wasActive = config.PreferFreeEngine &&
            shell.FreeEngineProvider == FreeEngineProvider.Custom &&
            (string.Equals(trimmedId, activeCustomId, StringComparison.Ordinal) ||
             string.Equals(trimmedId, shell.ActiveCustomTranslationApiId, StringComparison.Ordinal));

        _deps.SetCustomApiEnabled(trimmedId, enabled);

        var manualSelectionRequired = false;
        if (!enabled && wasActive)
        {
            manualSelectionRequired = !SwitchToFallbackActiveEngine(excludedCustomApiId: trimmedId);
        }

        return GetEnginesState(
            requestId,
            ok: true,
            message: manualSelectionRequired
                ? "已停用自定义翻译 API；剩余线路仅支持手动选择，请在下方手动选择要使用的线路。"
                : (enabled ? "已启用自定义翻译 API。" : "已停用自定义翻译 API。"));
    }

    public EnginesStatePayload DeleteCustomApi(string? id, string? requestId = null)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return GetEnginesState(requestId, ok: false, message: "自定义 API ID 不能为空。");
        }
        var trimmedId = id.Trim();
        var config = _deps.LoadConfig();
        var shell = SafeLoadShellSettings();
        var customApis = _deps.LoadCustomApis();
        var existing = customApis.FirstOrDefault(c => string.Equals(c.Id, trimmedId, StringComparison.Ordinal));
        var activeCustomId = _deps.LoadActiveCustomApi(shell.ActiveCustomTranslationApiId).Id;
        var wasActive = config.PreferFreeEngine &&
            shell.FreeEngineProvider == FreeEngineProvider.Custom &&
            (string.Equals(trimmedId, activeCustomId, StringComparison.Ordinal) ||
             string.Equals(trimmedId, shell.ActiveCustomTranslationApiId, StringComparison.Ordinal));

        _deps.DeleteCustomApi(trimmedId);
        if (existing is not null)
        {
            try { DeleteCustomApiCredentials(existing); } catch { }
        }
        var manualSelectionRequired = false;
        if (wasActive)
        {
            manualSelectionRequired = !SwitchToFallbackActiveEngine(excludedCustomApiId: trimmedId);
        }
        return GetEnginesState(
            requestId,
            ok: true,
            message: manualSelectionRequired
                ? "已删除自定义翻译 API；剩余线路仅支持手动选择，请在下方手动选择要使用的线路。"
                : "已删除自定义翻译 API。");
    }

    public async Task<EnginesStatePayload> ToggleOfflineModeAsync(string? requestId = null)
    {
        var current = _deps.GetCoreSettings();
        var nextOffline = !(current.SafeDevMode || !current.NetworkEnabled);
        await _deps.UpdateCoreSettingsAsync(s => s with
        {
            SafeDevMode = nextOffline,
            NetworkEnabled = !nextOffline,
        }).ConfigureAwait(false);
        return GetEnginesState(
            requestId,
            ok: true,
            message: nextOffline ? "已开启纯本地离线模式（仅允许本机模型）。" : "已恢复联网翻译。");
    }

    // ==================== HELPERS ====================

    private static int CountEnabledUsableEngines(
        CoreProductConfig config,
        ShellSettings shell,
        IReadOnlyList<CustomTranslationApiOptions> customApis)
    {
        var count = config.Profiles.Count(p => p.IsEnabled);
        count += customApis.Count(c => c.IsEnabled);
        if (shell.FreeEngineConsent != FreeEngineConsent.Denied)
        {
            count += ConcreteFreeProviders.Count(fp => !shell.IsFreeRouteDisabled(fp));
        }
        return count;
    }

    private bool SwitchToFallbackActiveEngine(
        string? excludedProfileId = null,
        string? excludedCustomApiId = null,
        FreeEngineProvider? excludedFreeProvider = null)
    {
        var config = _deps.LoadConfig();
        var shell = SafeLoadShellSettings();
        var customApis = _deps.LoadCustomApis();

        foreach (var profile in config.Profiles)
        {
            if (!profile.IsEnabled || !profile.SupportsText) continue;
            if (excludedProfileId is not null && string.Equals(profile.Id, excludedProfileId, StringComparison.Ordinal)) continue;
            var (ok, _) = _deps.SwitchActiveProfile(profile.Id);
            if (ok) return true;
        }

        foreach (var custom in customApis)
        {
            if (!custom.IsEnabled) continue;
            if (excludedCustomApiId is not null && string.Equals(custom.Id, excludedCustomApiId, StringComparison.Ordinal)) continue;
            var (ok, _) = _deps.SwitchToCustomApi(custom.Id);
            if (ok) return true;
        }

        if (shell.FreeEngineConsent != FreeEngineConsent.Denied)
        {
            foreach (var fp in ShellSettings.AutoEligibleFreeProviders)
            {
                if (excludedFreeProvider == fp || shell.IsFreeRouteDisabled(fp)) continue;
                var (ok, _) = _deps.SwitchToFreeEngine(fp);
                if (ok) return true;
            }
        }

        if (config.PreferFreeEngine &&
            (shell.FreeEngineProvider == FreeEngineProvider.Auto ||
             shell.IsFreeRouteDisabled(shell.FreeEngineProvider) ||
             excludedFreeProvider == shell.FreeEngineProvider ||
             (shell.FreeEngineProvider == FreeEngineProvider.Custom && excludedCustomApiId is not null)))
        {
            config.PreferFreeEngine = false;
            config.ActiveProfileId = string.Empty;
            try
            {
                _deps.SaveConfigAsync(config).GetAwaiter().GetResult();
                _deps.ApplyActiveToCoreAsync(config).GetAwaiter().GetResult();
            }
            catch
            {
            }
        }
        return false;
    }

    private void UpdateComparisonStandby(string profileId, bool standby)
    {
        try
        {
            _deps.UpdateShellSettings(shell =>
            {
                if (shell.TranslationComparison is not { } comp || comp.Engines is null)
                {
                    return shell;
                }
                var updated = comp.Engines
                    .Select(e => e.Kind == ComparisonEngineKind.Profile &&
                                 string.Equals(e.Id, profileId, StringComparison.Ordinal)
                        ? e with { AutoExpand = !standby }
                        : e)
                    .ToList();
                return shell with { TranslationComparison = comp with { Engines = updated } };
            });
        }
        catch
        {
        }
    }

    private ShellSettings SafeLoadShellSettings()
    {
        try { return _deps.LoadShellSettings(); }
        catch { return ShellSettings.Default; }
    }

    private ProviderSettings? SafeGetCoreSettings()
    {
        try { return _deps.GetCoreSettings(); }
        catch { return null; }
    }

    private static string? FormatFreeHealthMessage(FreeTranslateService.FreeEngineHealth? health)
    {
        if (health is not { } h) return null;
        return h.Ok
            ? $"连通 ({h.LatencyMs}ms)"
            : SecretRedactor.Redact(string.IsNullOrWhiteSpace(h.Error) ? "暂时不可达" : h.Error!);
    }

    private bool SafeHasProfileKey(ProviderProfile profile, CoreProductConfig config)
    {
        try
        {
            if (profile.CredentialCleared || !CredentialOriginBinding.CanReuseStoredCredential(profile, profile.ApiBaseUrl))
            {
                return false;
            }
            var target = string.IsNullOrWhiteSpace(profile.CredentialTarget)
                ? $"PopGlot/provider/{profile.Id}"
                : profile.CredentialTarget;
            return _deps.HasApiKey(target);
        }
        catch
        {
            return false;
        }
    }

    private string? SafeLoadProfileKey(ProviderProfile profile, CoreProductConfig config, string? targetBaseUrl = null)
    {
        try
        {
            if (profile.CredentialCleared || !CredentialOriginBinding.CanReuseStoredCredential(profile, targetBaseUrl ?? profile.ApiBaseUrl))
            {
                return null;
            }
            var target = string.IsNullOrWhiteSpace(profile.CredentialTarget)
                ? $"PopGlot/provider/{profile.Id}"
                : profile.CredentialTarget;
            var key = _deps.LoadApiKey(target);
            return string.IsNullOrEmpty(key) ? null : key;
        }
        catch
        {
            return null;
        }
    }

    private bool IsProfileExecutableWithDeps(ProviderProfile profile, CoreProductConfig config, out string notReady)
    {
        if (profile.ResolvedExecutionKind == EngineExecutionKind.ChatGptDirect)
        {
            var ready = profile.ExecutionFacts.TextCapable;
            notReady = ready ? string.Empty : "请登录 ChatGPT 并选择模型";
            return ready;
        }
        if (profile.ResolvedExecutionKind != EngineExecutionKind.NativeApi)
        {
            var facts = profile.ExecutionFacts;
            var ready = facts.TextCapable && facts.CliConnection is { } connection &&
                        !string.IsNullOrWhiteSpace(connection.ExecutablePath) &&
                        System.IO.File.Exists(connection.ExecutablePath) &&
                        (facts.ExecutionKind != EngineExecutionKind.OmpRpc || !string.IsNullOrWhiteSpace(connection.UpstreamProviderId));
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
            !SafeHasProfileKey(profile, config))
        {
            notReady = "尚未配置密钥";
            return false;
        }
        notReady = string.Empty;
        return true;
    }

    private void TryRestoreCredential(string target, string? previousKey, bool hadPreviousKey)
    {
        try
        {
            if (hadPreviousKey && !string.IsNullOrEmpty(previousKey))
            {
                _deps.SaveApiKey(previousKey, target);
            }
            else
            {
                _deps.DeleteApiKey(target);
            }
        }
        catch
        {
        }
    }

    private static string FormatTimeLabel(DateTimeOffset createdAt)
    {
        var diff = DateTimeOffset.UtcNow - createdAt.ToUniversalTime();
        if (diff.TotalMinutes < 1) return "刚刚";
        if (diff.TotalMinutes < 60) return $"{(int)diff.TotalMinutes} 分钟前";
        if (diff.TotalHours < 24 && createdAt.ToLocalTime().Date == DateTime.Now.Date)
        {
            return createdAt.ToLocalTime().ToString("HH:mm");
        }
        return createdAt.ToLocalTime().ToString("MM-dd HH:mm");
    }

    private static string FormatSourceKind(string? kind) => (kind ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        "selection" => "划词",
        "screenshot" => "截图",
        "manual" => "工作台",
        "quicksearch" => "查词",
        _ => string.IsNullOrWhiteSpace(kind) ? "翻译" : kind!,
    };

    private static string ShortLang(string? code) => (code ?? "auto").Trim().ToLowerInvariant() switch
    {
        "" or "auto" => "AUTO",
        "zh-cn" or "zh" => "ZH",
        "zh-tw" => "TW",
        "en" or "en-us" or "en-gb" => "EN",
        "ja" or "jp" => "JA",
        "ko" or "kr" => "KO",
        "fr" => "FR",
        "de" => "DE",
        "es" => "ES",
        "pt" => "PT",
        "ru" => "RU",
        "it" => "IT",
        "ar" => "AR",
        "hi" => "HI",
        "th" => "TH",
        "vi" => "VI",
        var other => other.Length > 4 ? other[..4].ToUpperInvariant() : other.ToUpperInvariant(),
    };

    private static string ToWorkbenchLangTag(string? code, bool isSource)
    {
        var normalized = LanguageCatalog.Normalize(code);
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return isSource ? LanguageCatalog.Auto : "zh-CN";
        }
        if (!isSource && normalized == LanguageCatalog.Auto)
        {
            return "zh-CN";
        }
        return normalized;
    }

    private static string ResolveBrandKeyForHistory(string? engineName) =>
        CompactWebUiHost.ResolveBrandKeyFromText(engineName);

    private static string ResolveBrandKeyForProfile(ProviderProfile profile) =>
        CompactWebUiHost.ResolveBrandKeyForProfile(profile);

    private bool SafeHasCustomApiKey(CustomTranslationApiOptions custom)
    {
        try
        {
            if (_deps.HasApiKey(custom.CredentialTarget)) return true;
            var legacy = custom.LegacyCredentialTarget;
            return !string.Equals(legacy, custom.CredentialTarget, StringComparison.Ordinal) && _deps.HasApiKey(legacy);
        }
        catch
        {
            return false;
        }
    }

    private string? SafeLoadCustomApiKey(CustomTranslationApiOptions custom)
    {
        try
        {
            var primary = _deps.LoadApiKey(custom.CredentialTarget);
            if (!string.IsNullOrEmpty(primary)) return primary;
            var legacy = custom.LegacyCredentialTarget;
            if (!string.Equals(legacy, custom.CredentialTarget, StringComparison.Ordinal))
            {
                var legacyKey = _deps.LoadApiKey(legacy);
                if (!string.IsNullOrEmpty(legacyKey)) return legacyKey;
            }
            return null;
        }
        catch
        {
            return null;
        }
    }

    private void DeleteCustomApiCredentials(CustomTranslationApiOptions custom)
    {
        _deps.DeleteApiKey(custom.CredentialTarget);
        var legacy = custom.LegacyCredentialTarget;
        if (!string.Equals(legacy, custom.CredentialTarget, StringComparison.Ordinal))
        {
            _deps.DeleteApiKey(legacy);
        }
    }

    private static string ResolveBrandKeyForCustom(string? name, string? endpoint) =>
        CompactWebUiHost.ResolveBrandKeyForCustom(name, endpoint);

    private static string ResolveBrandKeyForFree(FreeEngineProvider provider) =>
        CompactWebUiHost.ResolveBrandKeyForFree(provider);

    private static string FreeRouteDetail(FreeEngineProvider provider) => provider switch
    {
        FreeEngineProvider.Auto => "按文本特征与健康度择一路由（免配置）",
        FreeEngineProvider.Google => "translate.google.com（免 Key，需可访问网络）",
        FreeEngineProvider.Bing => "edge.microsoft.com（免 Key，建议先测速）",
        FreeEngineProvider.Youdao => "dict.youdao.com（词典释义与短语）",
        FreeEngineProvider.MyMemory => "api.mymemory.translated.net（≤ 500 字节）",
        FreeEngineProvider.Yandex => "translate.yandex.net（手动句子翻译）",
        FreeEngineProvider.Tencent => "transmart.qq.com（免费网页接口 · 手动实验线路，非腾讯云 API）",
        FreeEngineProvider.Volcengine => "translate.volcengine.com（免费网页接口 · 手动实验线路，非豆包/方舟）",
        _ => string.Empty,
    };
}
