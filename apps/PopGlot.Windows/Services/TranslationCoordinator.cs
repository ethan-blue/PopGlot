using System.Diagnostics;
using System.Text;

namespace PopGlot.Windows.Services;

internal interface ITranslationExecutor
{
    ProviderSettings GetSettings();
    (ProviderRoute? Text, ProviderRoute? Vision) ResolveRoutes();
    ResolvedRoute ResolveScreenshotRoute(ProviderSettings settings, bool ocrAvailable);
    string? LoadApiKey(string target);
    bool IsOcrSupported { get; }
    Task<string> RecognizeOcrTextAsync(byte[] imageBytes, string sourceLang, CancellationToken cancellationToken = default);

    TranslationStreamSession StreamText(
        string? apiKey,
        string source,
        string sourceLang,
        string targetLang,
        string sessionId,
        long epoch,
        CancellationToken cancellationToken);

    /// <summary>
    /// 会话级显式锚点版本：同一会话的所有分段/重试必须传同一
    /// <see cref="PromptAnchorSnapshot"/>。默认实现转发旧链路（null 锚点 →
    /// Rust 在请求起点自行解析），既有执行器无需改动即可保持编译与行为。
    /// </summary>
    TranslationStreamSession StreamText(
        string? apiKey,
        string source,
        string sourceLang,
        string targetLang,
        string sessionId,
        long epoch,
        CancellationToken cancellationToken,
        PromptAnchorSnapshot? preferenceAnchor) =>
        StreamText(apiKey, source, sourceLang, targetLang, sessionId, epoch, cancellationToken);

    TranslationStreamSession StreamText(
        string? apiKey,
        string source,
        string sourceLang,
        string targetLang,
        string sessionId,
        long epoch,
        CancellationToken cancellationToken,
        PromptAnchorSnapshot? preferenceAnchor,
        long maxResponseBytes) =>
        StreamText(apiKey, source, sourceLang, targetLang, sessionId, epoch, cancellationToken, preferenceAnchor);

    TranslationStreamSession StreamTextDraft(
        ProviderSettings draftSettings,
        string apiKey,
        string source,
        string sourceLang,
        string targetLang,
        string sessionId,
        long epoch,
        CancellationToken cancellationToken);

    /// <summary>See <see cref="StreamText(string?, string, string, string, string, long, CancellationToken, PromptAnchorSnapshot?)"/>.</summary>
    TranslationStreamSession StreamTextDraft(
        ProviderSettings draftSettings,
        string apiKey,
        string source,
        string sourceLang,
        string targetLang,
        string sessionId,
        long epoch,
        CancellationToken cancellationToken,
        PromptAnchorSnapshot? preferenceAnchor) =>
        StreamTextDraft(draftSettings, apiKey, source, sourceLang, targetLang, sessionId, epoch, cancellationToken);

    TranslationStreamSession StreamTextDraft(
        ProviderSettings draftSettings,
        string apiKey,
        string source,
        string sourceLang,
        string targetLang,
        string sessionId,
        long epoch,
        CancellationToken cancellationToken,
        PromptAnchorSnapshot? preferenceAnchor,
        long maxResponseBytes) =>
        StreamTextDraft(draftSettings, apiKey, source, sourceLang, targetLang, sessionId, epoch, cancellationToken, preferenceAnchor);

    TranslationStreamSession StreamVisionDraft(
        ProviderSettings draftSettings,
        string textApiKey,
        string visionApiKey,
        byte[] image,
        string sourceLang,
        string targetLang,
        string sessionId,
        long epoch,
        CancellationToken cancellationToken);

    TranslationStreamSession StreamVisionDraft(
        ProviderSettings draftSettings,
        string textApiKey,
        string visionApiKey,
        byte[] image,
        string sourceLang,
        string targetLang,
        string sessionId,
        long epoch,
        CancellationToken cancellationToken,
        string? style,
        string? promptTemplate,
        string? preferenceNote) =>
        StreamVisionDraft(
            draftSettings, textApiKey, visionApiKey, image, sourceLang, targetLang,
            sessionId, epoch, cancellationToken);

    Task<TranslationResponse> TranslateFreeAsync(
        string source,
        string sourceLang,
        string targetLang,
        FreeEngineAuthorization authorization,
        CancellationToken cancellationToken);

    Task<TranslationResponse> TranslateFreeAsync(
        string source,
        string sourceLang,
        string targetLang,
        FreeEngineAuthorization authorization,
        CancellationToken cancellationToken,
        CustomTranslationApiOptions? customApiOptionsOverride) =>
        TranslateFreeAsync(source, sourceLang, targetLang, authorization, cancellationToken);

    TextProfileResolution ResolveComparisonProfileById(string profileId) =>
        ProfileManager.ResolveTextProfileById(profileId);

    IReadOnlyList<CustomTranslationApiOptions> LoadCustomApis() =>
        CustomTranslationApi.LoadAll();

    ShellSettings LoadShellSettings() =>
        ShellSettingsStore.Load();

    PromptTemplateDto? TryGetActivePromptTemplate()
    {
        try
        {
            return CoreBridge.GetActivePromptTemplate();
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Streams a typed reading task with a frozen route and style anchor.
    /// Implementations produce real visible body chunks plus one terminal
    /// response; tests may inject a controlled stream at this boundary.
    /// </summary>
    TranslationStreamSession StreamTextTask(
        string? apiKey,
        string source,
        string sourceLang,
        string targetLang,
        TextTaskKind task,
        string sessionId,
        long epoch,
        CancellationToken cancellationToken,
        ProviderSettings? routeSettings = null,
        PromptAnchorSnapshot? preferenceAnchor = null)
    {
        var buffer = new TranslationStreamBuffer(sessionId, sessionId, epoch);
        return CoreBridge.RunTextTaskStream(
            apiKey, source, sourceLang, targetLang, task, sessionId, sessionId, epoch, buffer,
            cancellationToken, routeSettings, preferenceAnchor);
    }
}

internal sealed class DefaultTranslationExecutor : ITranslationExecutor
{
    public ProviderSettings GetSettings() => CoreBridge.GetSettings();

    public (ProviderRoute? Text, ProviderRoute? Vision) ResolveRoutes() =>
        ProfileManager.ResolveRoutes();

    public ResolvedRoute ResolveScreenshotRoute(ProviderSettings settings, bool ocrAvailable) =>
        ProfileManager.ResolveRoute(settings, ocrAvailable);

    public string? LoadApiKey(string target) =>
        CredentialStore.LoadApiKey(target);

    public bool IsOcrSupported => WindowsOcrService.IsSupported;

    public Task<string> RecognizeOcrTextAsync(byte[] imageBytes, string sourceLang, CancellationToken cancellationToken = default) =>
        WindowsOcrService.RecognizeTextAsync(imageBytes, sourceLang, cancellationToken);

    public TranslationStreamSession StreamText(
        string? apiKey,
        string source,
        string sourceLang,
        string targetLang,
        string sessionId,
        long epoch,
        CancellationToken cancellationToken) =>
        CoreBridge.TranslateTextStream(
            apiKey, source, sourceLang, targetLang, $"{sessionId}-{Guid.NewGuid():N}", sessionId, epoch, null, cancellationToken);

    public TranslationStreamSession StreamText(
        string? apiKey,
        string source,
        string sourceLang,
        string targetLang,
        string sessionId,
        long epoch,
        CancellationToken cancellationToken,
        PromptAnchorSnapshot? preferenceAnchor) =>
        CoreBridge.TranslateTextStream(
            apiKey, source, sourceLang, targetLang, $"{sessionId}-{Guid.NewGuid():N}", sessionId, epoch, null, cancellationToken,
            preferenceAnchor);

    public TranslationStreamSession StreamText(
        string? apiKey,
        string source,
        string sourceLang,
        string targetLang,
        string sessionId,
        long epoch,
        CancellationToken cancellationToken,
        PromptAnchorSnapshot? preferenceAnchor,
        long maxResponseBytes)
    {
        var buffer = new TranslationStreamBuffer(
            sessionId, sessionId, epoch,
            maxBytes: Math.Clamp(maxResponseBytes, 1, TranslationStreamBuffer.DefaultMaxBytes));
        return CoreBridge.TranslateTextStream(
            apiKey, source, sourceLang, targetLang, $"{sessionId}-{Guid.NewGuid():N}", sessionId, epoch, buffer, cancellationToken,
            preferenceAnchor);
    }

    public TranslationStreamSession StreamTextDraft(
        ProviderSettings draftSettings,
        string apiKey,
        string source,
        string sourceLang,
        string targetLang,
        string sessionId,
        long epoch,
        CancellationToken cancellationToken) =>
        CoreBridge.TranslateTextDraftStream(
            draftSettings, apiKey, source, sourceLang, targetLang, $"{sessionId}-{Guid.NewGuid():N}", sessionId, epoch, null, cancellationToken);

    public TranslationStreamSession StreamTextDraft(
        ProviderSettings draftSettings,
        string apiKey,
        string source,
        string sourceLang,
        string targetLang,
        string sessionId,
        long epoch,
        CancellationToken cancellationToken,
        PromptAnchorSnapshot? preferenceAnchor) =>
        CoreBridge.TranslateTextDraftStream(
            draftSettings, apiKey, source, sourceLang, targetLang, $"{sessionId}-{Guid.NewGuid():N}", sessionId, epoch, null, cancellationToken,
            preferenceAnchor);

    public TranslationStreamSession StreamTextDraft(
        ProviderSettings draftSettings,
        string apiKey,
        string source,
        string sourceLang,
        string targetLang,
        string sessionId,
        long epoch,
        CancellationToken cancellationToken,
        PromptAnchorSnapshot? preferenceAnchor,
        long maxResponseBytes)
    {
        var buffer = new TranslationStreamBuffer(
            sessionId, sessionId, epoch,
            maxBytes: Math.Clamp(maxResponseBytes, 1, TranslationStreamBuffer.DefaultMaxBytes));
        return CoreBridge.TranslateTextDraftStream(
            draftSettings, apiKey, source, sourceLang, targetLang, $"{sessionId}-{Guid.NewGuid():N}", sessionId, epoch, buffer,
            cancellationToken, preferenceAnchor);
    }

    public TranslationStreamSession StreamVisionDraft(
        ProviderSettings draftSettings,
        string textApiKey,
        string visionApiKey,
        byte[] image,
        string sourceLang,
        string targetLang,
        string sessionId,
        long epoch,
        CancellationToken cancellationToken) =>
        CoreBridge.TranslateVisionDraftStream(
            draftSettings, textApiKey, visionApiKey, image, sourceLang, targetLang, $"{sessionId}-{Guid.NewGuid():N}", sessionId, epoch, null, cancellationToken);

    public TranslationStreamSession StreamVisionDraft(
        ProviderSettings draftSettings,
        string textApiKey,
        string visionApiKey,
        byte[] image,
        string sourceLang,
        string targetLang,
        string sessionId,
        long epoch,
        CancellationToken cancellationToken,
        string? style,
        string? promptTemplate,
        string? preferenceNote) =>
        CoreBridge.TranslateVisionDraftStream(
            draftSettings,
            textApiKey,
            visionApiKey,
            image,
            sourceLang,
            targetLang,
            $"{sessionId}-{Guid.NewGuid():N}",
            sessionId,
            epoch,
            null,
            cancellationToken,
            style: style,
            promptTemplate: promptTemplate,
            preferenceNote: preferenceNote);

    public Task<TranslationResponse> TranslateFreeAsync(
        string source,
        string sourceLang,
        string targetLang,
        FreeEngineAuthorization authorization,
        CancellationToken cancellationToken) =>
        TranslateFreeAsync(source, sourceLang, targetLang, authorization, cancellationToken, customApiOptionsOverride: null);

    public Task<TranslationResponse> TranslateFreeAsync(
        string source,
        string sourceLang,
        string targetLang,
        FreeEngineAuthorization authorization,
        CancellationToken cancellationToken,
        CustomTranslationApiOptions? customApiOptionsOverride) =>
        FreeTranslateService.TranslateAsync(
            source, sourceLang, targetLang, authorization, cancellationToken,
            customApiOptionsOverride: customApiOptionsOverride);
}

/// <summary>
/// Unified Translation Coordinator that mediates all translation entry points
/// (Selection, Screenshot, Manual, QuickSearch) through an authoritative
/// privacy, routing, error handling, and session tracking lifecycle.
/// </summary>
internal sealed partial class TranslationCoordinator
{
    /// <summary>
    /// Hard UTF-8 budget for the translated text retained by one text
    /// translation session. A provider response is already limited to 4 MiB;
    /// segmented input must not multiply that allowance by the segment count.
    /// </summary>
    internal const long MaxTextSessionOutputBytes = TranslationStreamBuffer.DefaultMaxBytes;

    private readonly IHistoryRepository? _history;
    private readonly IVocabularyRepository? _vocabulary;

    internal IHistoryRepository? HistoryRepository => _history;
    internal IVocabularyRepository? VocabularyRepository => _vocabulary;
    private readonly ITranslationExecutor _executor;
    private readonly ISettingsService? _settingsService;

    public TranslationCoordinator(
        IHistoryRepository? history = null,
        IVocabularyRepository? vocabulary = null,
        ITranslationExecutor? executor = null,
        ISettingsService? settingsService = null)
    {
        _history = history;
        _vocabulary = vocabulary;
        _executor = executor ?? new DefaultTranslationExecutor();
        _settingsService = settingsService;
    }

    public static TranslationCoordinator Instance { get; } = new(new HistoryStore(), new VocabularyStore());

    internal ProviderSettings GetCurrentSettings() => _executor.GetSettings();

    /// <summary>
    /// 文字线路判定的唯一事实来源：coordinator 的真实路由与 UI 的
    /// <c>TranslationStyleMenu.ProbeNextTextRoute</c> 共用同一个谓词，两者
    /// 不可能漂移。遗留的全局 <see cref="ProviderSettings.TargetsLocalRuntime"/>
    /// 必须保留：旧版单服务安装没有引擎档案、但全局设置指向本机运行时
    /// （Ollama/LM Studio），请求仍会走本地模型——若把这条线路误判为
    /// 内置免费引擎，风格选择器就会被错误禁用。
    /// </summary>
    internal static (bool HasConfiguredProvider, bool IsLocal) ResolveTextProviderCapability(
        ProviderSettings? textRuntimeSettings,
        string? textApiKey,
        ProviderSettings legacySettings) =>
        ResolveTextRouteCapability(textRuntimeSettings, textApiKey, legacySettings) is { } legacy
            ? (legacy.HasConfiguredProvider, legacy.IsLocal)
            : (false, false);

    /// <summary>
    /// P05: the typed text-route capability. The execution dimension is read
    /// from the PROFILE (a stable discriminator), never inferred from labels,
    /// file existence or <c>IsLocal</c>. A CLI-backed profile is a configured
    /// engine — it must never fall through to the free engine — and when its
    /// adapter is not enabled in this build it surfaces as
    /// <see cref="TextRouteCapability.ConfiguredButUnsupported"/> with an
    /// honest reason instead of a request.
    /// </summary>
    internal static TextRouteCapability ResolveTextRouteCapability(
        ProviderSettings? textRuntimeSettings,
        string? textApiKey,
        ProviderSettings legacySettings,
        ProviderProfile? textProfile = null)
    {
        if (textProfile is not null &&
            textProfile.ResolvedExecutionKind is not AiConnections.EngineExecutionKind.NativeApi)
        {
            var facts = textProfile.ExecutionFacts;
            if (!facts.TextCapable)
            {
                var reason = textProfile.ResolvedExecutionKind == AiConnections.EngineExecutionKind.Unknown
                    ? "该引擎使用当前版本不认识的后端类型；请更新 PopGlot 或改用 API 引擎。"
                    : textProfile.ResolvedExecutionKind == AiConnections.EngineExecutionKind.ChatGptDirect
                        ? "ChatGPT 直连尚未登录或没有选择模型；请在设置中重新授权并选择模型。"
                        : textProfile.ResolvedExecutionKind == AiConnections.EngineExecutionKind.OmpRpc
                            ? "OMP 连接未配置完整或已断开；请连接并选择提供方和模型。"
                            : "本机工具连接未配置完整、已断开或版本不兼容；请重新连接并选择模型。";
                return new TextRouteCapability(
                    HasConfiguredProvider: true,
                    IsLocal: false,
                    Execution: facts,
                    ConfiguredButUnsupported: true,
                    UnsupportedReasonZh: reason);
            }
            // CLI execution is NOT local inference: the model may be remote,
            // so the privacy route treats it as outbound-capable.
            return new TextRouteCapability(
                HasConfiguredProvider: true,
                IsLocal: false,
                Execution: facts,
                ConfiguredButUnsupported: false,
                UnsupportedReasonZh: null);
        }

        var isLocal = textRuntimeSettings?.TargetsLocalRuntime ?? legacySettings.TargetsLocalRuntime;
        var hasConfiguredProvider = (textRuntimeSettings is not null &&
            (textRuntimeSettings.TextIsConfigured || textRuntimeSettings.TargetsLocalRuntime))
            || !string.IsNullOrWhiteSpace(textApiKey)
            || isLocal;
        return new TextRouteCapability(
            hasConfiguredProvider,
            isLocal,
            Execution: null,
            ConfiguredButUnsupported: false,
            UnsupportedReasonZh: null);
    }

    /// <summary>
    /// 一个顶层翻译会话的 prompt 快照：身份（进入历史标注）+ 编译锚点（进入
    /// 本会话每一个 provider 请求）。Anchor 为 null 表示沿用旧默认 —— faithful
    /// 或编译失败时由 Rust 在请求起点自行解析，请求字节与旧链路完全一致。
    /// </summary>
    private sealed record PromptSessionSnapshot(
        string Id,
        string Name,
        ulong Revision,
        PromptAnchorSnapshot? Anchor);

    /// <summary>
    /// One identity+anchor snapshot of the active prompt template (local config
    /// read + local pure compile — zero network). Called exactly once per
    /// session at start, so an in-flight session keeps the style it began with
    /// even if the user switches templates afterwards. Returns null when no
    /// usable identity exists; labeling must never fail a translation.
    /// </summary>
    private static PromptSessionSnapshot? BuildPromptSessionSnapshot(
        string? sourceLang,
        string? targetLang)
    {
        try
        {
            var template = CoreBridge.GetActivePromptTemplate();
            if (template is null || string.IsNullOrWhiteSpace(template.Id))
            {
                return null;
            }
            // 会话起点一次性本地编译（Rust CompilePrompt 纯函数）：偏好正文由
            // Rust 生成，C# 绝不代传编辑器正文。faithful 不编译，锚点保持
            // null 与旧默认字节级等价。
            var anchor = CoreBridge.CompilePromptAnchor(template, sourceLang, targetLang);
            return new PromptSessionSnapshot(template.Id, template.Name, template.Revision, anchor);
        }
        catch (Exception)
        {
            // Bridge unavailable or core not initialized (e.g. tests):
            // provenance is best-effort metadata only.
            return null;
        }
    }

    /// <summary>
    /// Freezes the request-start template snapshot onto the session at most
    /// once and returns it: every provider segment and retry of this session
    /// must carry the SAME anchor, so a mid-flight template switch can never
    /// relabel or restyle the in-flight work. The free engine (no prompt of
    /// its own, source text never augmented) never reaches this method and
    /// stays metadata-free.
    /// </summary>
    private static PromptSessionSnapshot? AttachPromptTemplateSnapshot(
        TranslationSession session,
        string? sourceLang,
        string? targetLang)
    {
        if (session.PromptTemplateId is not null)
        {
            // already snapshotted for this session — switching mid-flight must not re-label it
            return null;
        }
        var snapshot = BuildPromptSessionSnapshot(sourceLang, targetLang);
        if (snapshot is null)
        {
            return null;
        }
        session.PromptTemplateId = snapshot.Id;
        session.PromptTemplateName = snapshot.Name;
        session.PromptTemplateRevision = snapshot.Revision;
        return snapshot;
    }

    /// <summary>
    /// The free engine runs the SAME protect → translate → restore contract as
    /// the configured providers: masking goes through the Rust FFI helper (one
    /// regex set, never a C# copy), and dropped, duplicated or unknown
    /// placeholders turn the result Partial with an explicit warning instead
    /// of a silent green success.
    /// </summary>
    private async Task<TranslationResponse> TranslateFreeWithTokenProtectionAsync(
        ProviderSettings settings,
        string source,
        string sourceLang,
        string targetLang,
        FreeEngineAuthorization authorization,
        CancellationToken cancellationToken,
        IProgress<TranslationStreamUpdate>? progress = null,
        TranslationSession? session = null,
        long epoch = 0,
        long startTimestampTicks = 0,
        CustomTranslationApiOptions? customApiOptionsOverride = null,
        Action<Task>? onTransportStarted = null,
        IReadOnlyCollection<FreeEngineProvider>? excludedAutoFreeProviders = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var selected = authorization.ResolvedProvider ?? FreeTranslateService.CurrentProvider();
        var resolved = selected == FreeEngineProvider.Auto
            ? FreeTranslateService.SelectAutoProvider(source, sourceLang, targetLang, excludedAutoFreeProviders) : selected;
        authorization = authorization.ForProvider(resolved, selected == FreeEngineProvider.Auto);
        if (resolved == FreeEngineProvider.Custom)
        {
            var customOptions = customApiOptionsOverride ?? CustomTranslationApi.Load();
            if (!customOptions.IsEnabled)
            {
                throw new TranslationErrorException(
                    TranslationErrorKind.Configuration,
                    $"自定义翻译 API「{customOptions.Name}」已在设置中停用。");
            }
            var customKey = CustomTranslationApi.LoadApiKeyFor(customOptions);
            if (!OutboundPolicy.TryAuthorizeCustomApi(settings, customOptions, customKey, out var customDenial, out var customAuth) ||
                customAuth is null)
            {
                throw new TranslationErrorException(
                    customDenial?.Kind ?? TranslationErrorKind.Configuration,
                    customDenial?.Message ?? "当前策略不允许使用该自定义翻译 API。");
            }
            authorization = customAuth;
            customApiOptionsOverride = customOptions;
        }
        // Plan against the actual recipient, not Google's URL budget when Auto chose Bing.
        // Freeze that recipient for all segments; configuration changes cannot reroute a tail.
        if (FreeTranslateService.NeedsBatching(source, resolved, out var chunkChars))
        {
            var plan = CoreBridge.PlanSegments(source, chunkChars, maxSegments: 36);
            if (plan.Mode == "segments" && plan.Segments is { Count: > 1 } batches)
            {
                return await TranslateFreeBatchedAsync(
                    settings, sourceLang, targetLang, authorization, batches,
                    progress, session, epoch, startTimestampTicks, cancellationToken,
                    customApiOptionsOverride, onTransportStarted);
            }
        }
        var single = await TranslateFreeSingleWithTokenProtectionAsync(
            settings, source, sourceLang, targetLang, authorization, cancellationToken,
            customApiOptionsOverride, onTransportStarted);
        if (progress is not null && session is not null)
        {
            progress.Report(new TranslationStreamUpdate(
                SessionId: session.SessionId,
                Epoch: epoch,
                Kind: TranslationStreamUpdateKind.Reset,
                Delta: string.Empty,
                AccumulatedText: string.Empty,
                AccumulatedCharCount: 0));
            progress.Report(new TranslationStreamUpdate(
                SessionId: session.SessionId,
                Epoch: epoch,
                Kind: TranslationStreamUpdateKind.Delta,
                Delta: single.Result.TranslatedText,
                AccumulatedText: single.Result.TranslatedText,
                AccumulatedCharCount: single.Result.TranslatedText.Length,
                Ttft: startTimestampTicks != 0
                    ? Stopwatch.GetElapsedTime(startTimestampTicks, Stopwatch.GetTimestamp())
                    : null,
                IsPartial: true));
        }
        return single;
    }

    private async Task<TranslationResponse> TranslateFreeBatchedAsync(
        ProviderSettings settings,
        string sourceLang,
        string targetLang,
        FreeEngineAuthorization authorization,
        IReadOnlyList<string> batches,
        IProgress<TranslationStreamUpdate>? progress,
        TranslationSession? session,
        long epoch,
        long startTimestampTicks,
        CancellationToken cancellationToken,
        CustomTranslationApiOptions? customApiOptionsOverride = null,
        Action<Task>? onTransportStarted = null)
    {
        var merged = new StringBuilder();
        var warnings = new List<string>();
        var protectedTerms = new List<string>();
        TranslationResponse? last = null;
        ulong elapsedTotal = 0;

        if (progress is not null && session is not null)
        {
            progress.Report(new TranslationStreamUpdate(
                SessionId: session.SessionId,
                Epoch: epoch,
                Kind: TranslationStreamUpdateKind.Reset,
                Delta: string.Empty,
                AccumulatedText: string.Empty,
                AccumulatedCharCount: 0));
        }

        for (var i = 0; i < batches.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TranslationResponse batchResponse;
            try
            {
                batchResponse = await TranslateFreeSingleWithTokenProtectionAsync(
                    settings, batches[i], sourceLang, targetLang, authorization, cancellationToken,
                    customApiOptionsOverride, onTransportStarted);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception) when (merged.Length > 0)
            {
                var partialResult = new TranslationResult(
                    merged.ToString(),
                    last?.Result.Phonetic ?? string.Empty,
                    string.Empty,
                    protectedTerms.Distinct(StringComparer.Ordinal).ToList(),
                    warnings.Append($"第 {i + 1}/{batches.Count} 段未完成，以下为已完成部分。").ToList(),
                    IsPartial: true);
                throw new SegmentSessionException(new TranslationResponse(
                    partialResult,
                    last?.Diagnostics is { } prevDiag ? prevDiag with { ElapsedMs = elapsedTotal } : null));
            }

            last = batchResponse;
            elapsedTotal += batchResponse.Diagnostics?.ElapsedMs ?? 0;
            merged.Append(batchResponse.Result.TranslatedText);
            warnings.AddRange(batchResponse.Result.Warnings);
            protectedTerms.AddRange(batchResponse.Result.ProtectedTerms);

            var accumulated = merged.ToString();
            if (progress is not null && session is not null)
            {
                session.TranslatedText = accumulated;
                if (session.Timing.FirstDeltaMs == 0 && startTimestampTicks != 0)
                {
                    session.Timing = session.Timing with
                    {
                        FirstDeltaMs = (ulong)Stopwatch.GetElapsedTime(startTimestampTicks).TotalMilliseconds,
                    };
                }
                progress.Report(new TranslationStreamUpdate(
                    SessionId: session.SessionId,
                    Epoch: epoch,
                    Kind: TranslationStreamUpdateKind.Delta,
                    Delta: batchResponse.Result.TranslatedText,
                    AccumulatedText: accumulated,
                    AccumulatedCharCount: accumulated.Length,
                    Ttft: startTimestampTicks != 0 ? Stopwatch.GetElapsedTime(startTimestampTicks) : null,
                    IsPartial: true));
            }

            if (batchResponse.Result.IsPartial || string.IsNullOrWhiteSpace(batchResponse.Result.TranslatedText))
            {
                return batchResponse with
                {
                    Result = batchResponse.Result with
                    {
                        TranslatedText = accumulated,
                        ProtectedTerms = protectedTerms.Distinct(StringComparer.Ordinal).ToList(),
                        Warnings = warnings.Append($"第 {i + 1}/{batches.Count} 段结果不完整，已保留前序片段。").ToList(),
                        IsPartial = true,
                    },
                    Diagnostics = last.Diagnostics is { } diag ? diag with { ElapsedMs = elapsedTotal } : null,
                };
            }
        }

        return last! with
        {
            Result = last.Result with
            {
                TranslatedText = merged.ToString(),
                ProtectedTerms = protectedTerms.Distinct(StringComparer.Ordinal).ToList(),
                Warnings = warnings,
                IsPartial = false,
            },
            Diagnostics = last.Diagnostics is { } finalDiag ? finalDiag with { ElapsedMs = elapsedTotal } : null,
        };
    }

    private async Task<TranslationResponse> TranslateFreeSingleWithTokenProtectionAsync(
        ProviderSettings settings,
        string source,
        string sourceLang,
        string targetLang,
        FreeEngineAuthorization authorization,
        CancellationToken cancellationToken,
        CustomTranslationApiOptions? customApiOptionsOverride = null,
        Action<Task>? onTransportStarted = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!settings.ProtectCodeTokens)
        {
            var unprotectedTask = customApiOptionsOverride is not null
                ? _executor.TranslateFreeAsync(source, sourceLang, targetLang, authorization, cancellationToken, customApiOptionsOverride)
                : _executor.TranslateFreeAsync(source, sourceLang, targetLang, authorization, cancellationToken);
            onTransportStarted?.Invoke(unprotectedTask);
            var unprotectedResponse = await unprotectedTask;
            cancellationToken.ThrowIfCancellationRequested();
            return unprotectedResponse;
        }

        var protectedText = CoreBridge.ProtectTokens(source);
        var protectedTask = customApiOptionsOverride is not null
            ? _executor.TranslateFreeAsync(protectedText.SanitizedText, sourceLang, targetLang, authorization, cancellationToken, customApiOptionsOverride)
            : _executor.TranslateFreeAsync(protectedText.SanitizedText, sourceLang, targetLang, authorization, cancellationToken);
        onTransportStarted?.Invoke(protectedTask);
        var response = await protectedTask;
        cancellationToken.ThrowIfCancellationRequested();
        if (protectedText.Tokens.Count == 0)
        {
            return response;
        }

        var restored = CoreBridge.RestoreTokens(response.Result.TranslatedText, protectedText.Tokens);
        var warnings = response.Result.Warnings.ToList();
        if (restored.DroppedTerms.Count > 0)
        {
            warnings.Add($"模型未在译文中保留这些代码元素：{string.Join("、", restored.DroppedTerms)}");
        }
        if (restored.DuplicatedTerms.Count > 0)
        {
            warnings.Add($"这些占位符在译文中重复出现，结果不完整：{string.Join("、", restored.DuplicatedTerms)}");
        }
        if (restored.UnknownPlaceholders.Count > 0)
        {
            warnings.Add($"译文中出现了本请求未发出的占位符：{string.Join("、", restored.UnknownPlaceholders)}");
        }

        return response with
        {
            Result = response.Result with
            {
                TranslatedText = restored.Text,
                ProtectedTerms = protectedText.Tokens.Select(token => token.Original).ToList(),
                Warnings = warnings,
                IsPartial = response.Result.IsPartial ||
                    restored.DroppedTerms.Count > 0 ||
                    restored.DuplicatedTerms.Count > 0 ||
                    restored.UnknownPlaceholders.Count > 0,
            },
        };
    }

    public async Task<TranslationSession> TranslateTextAsync(
        string source,
        string sourceLang,
        string targetLang,
        TranslationInputSource sourceKind,
        CancellationToken cancellationToken = default,
        Action<TranslationSessionStage>? onStageChanged = null,
        IProgress<TranslationStreamUpdate>? progress = null,
        long epoch = 0,
        InteractionTrace? trace = null,
        bool autoTriggered = false)
    {
        // A10: a fused app refuses new work instead of half-starting it.
        if (!RuntimeGate.NewWorkAllowed)
        {
            return new TranslationSession
            {
                InputSource = sourceKind,
                SourceText = source ?? string.Empty,
                Stage = TranslationSessionStage.Failed,
                AutoTriggered = autoTriggered,
                Error = new TranslationError(TranslationErrorKind.Unknown, RuntimeGate.RefusalZh, null),
            };
        }
        var session = new TranslationSession
        {
            InputSource = sourceKind,
            SourceText = source,
            SourceLanguage = sourceLang,
            TargetLanguage = targetLang,
            Stage = TranslationSessionStage.Created,
            Trace = trace,
            AutoTriggered = autoTriggered,
        };

        var totalStopwatch = Stopwatch.StartNew();

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var trimmed = source?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(trimmed))
            {
                session.Stage = TranslationSessionStage.Failed;
                session.Error = new TranslationError(
                    TranslationErrorKind.EmptyInput,
                    "翻译原文不能为空。",
                    "请输入或选择要翻译的文字。");
                onStageChanged?.Invoke(session.Stage);
                return session;
            }

            session.SourceText = trimmed;
            var normalizedSourceLanguage = LanguageCatalog.Normalize(sourceLang);
            var normalizedTargetLanguage = LanguageCatalog.Normalize(targetLang);
            var isChineseConversion = normalizedSourceLanguage == "zh-CN" && normalizedTargetLanguage == "zh-TW" ||
                normalizedSourceLanguage == "zh-TW" && normalizedTargetLanguage == "zh-CN";
            if (normalizedSourceLanguage != LanguageCatalog.Auto &&
                normalizedSourceLanguage == normalizedTargetLanguage && !isChineseConversion)
            {
                session.Stage = TranslationSessionStage.Failed;
                session.Error = new TranslationError(
                    TranslationErrorKind.SameLanguagePair,
                    "原文与目标语言相同，请更换语言方向。");
                onStageChanged?.Invoke(session.Stage);
                CloseInteractionTrace(session);
                return session;
            }
            session.Stage = TranslationSessionStage.Routing;
            onStageChanged?.Invoke(session.Stage);

            var settings = _executor.GetSettings();
            var (textRoute, _) = _executor.ResolveRoutes();
            // 没有生效的引擎档案（未配置，或快速切换器选了免费引擎）时，
            // 绝不从旧版默认凭据槽取 key：残留 key 会把空模型名的请求
            // 打到 Provider 上然后报「尚未配置文本模型」。旧版单服务安装
            // 由 ProfileManager 合成档案，不依赖这个回退。
            var textApiKey = textRoute is null || textRoute.Profile.ExecutionFacts.IsManagedExecution
                ? null
                : _executor.LoadApiKey(textRoute.CredentialTarget);
            var textRuntimeSettings = textRoute?.Profile.ToProviderSettings(settings);
            // 与 UI 侧 ProbeNextTextRoute 共用同一判定（含遗留
            // TargetsLocalRuntime 回退），两边永远一致；P05 起该判定消费
            // 档案上的类型化执行维度，绝不从标签/文件存在/IsLocal 推断。
            var capability = ResolveTextRouteCapability(
                textRuntimeSettings, textApiKey, settings, textRoute?.Profile);

            if (capability.ConfiguredButUnsupported)
            {
                // 配置了引擎但该后端未放行：如实失败，绝不落到免费引擎，
                // 也绝不把 CLI 档案当 HTTP 档案发出请求。
                session.Stage = TranslationSessionStage.Failed;
                session.Error = new TranslationError(
                    TranslationErrorKind.Configuration,
                    capability.UnsupportedReasonZh ?? "该引擎后端当前不可用。",
                    "可在设置中改用 API 引擎，或等待该工具连接验证完成。");
                onStageChanged?.Invoke(session.Stage);
                CloseInteractionTrace(session);
                return session;
            }
            session.TextEngineProfile = textRoute?.Profile.Clone();
            var (hasConfiguredProvider, isLocal) =
                (capability.HasConfiguredProvider, capability.IsLocal);
            trace?.Mark(TracePoint.RoutingEnded);

            if (settings.SafeDevMode || !settings.NetworkEnabled)
            {
                if (!isLocal)
                {
                    session.Stage = TranslationSessionStage.Failed;
                    session.Error = new TranslationError(
                        TranslationErrorKind.OfflineOnly,
                        "已开启安全离线模式或网络已关闭；未发送任何出网请求。",
                        "可在设置中配置本地模型 (如 Ollama/LM Studio)，或开启网络。");
                    onStageChanged?.Invoke(session.Stage);
                    return session;
                }
            }
            trace?.Mark(TracePoint.PolicyChecked);

            session.Stage = TranslationSessionStage.Translating;
            onStageChanged?.Invoke(session.Stage);

            var netStopwatch = Stopwatch.StartNew();
            var startTimestampTicks = Stopwatch.GetTimestamp();
            TranslationResponse response;

            if (hasConfiguredProvider)
            {
                // Request start: freeze the active template identity AND its
                // compiled anchor once, so every segment/retry of this session
                // and the final history entry carry the style this session
                // actually began with — a mid-flight template switch can
                // neither re-label nor restyle the in-flight work. The
                // free-engine branch below deliberately keeps the metadata
                // null and never compiles an anchor.
                var promptSnapshot = AttachPromptTemplateSnapshot(session, sourceLang, targetLang);
                session.Trace?.Mark(TracePoint.PromptPrepared);

                session.OutboundOccurred = !isLocal;
                session.PipelineKind = isLocal
                    ? TranslationPipelineKind.LocalModel
                    : TranslationPipelineKind.UserProvider;
                session.TextExecutor = textRoute?.Profile.ResolvedExecutionKind switch
                {
                    AiConnections.EngineExecutionKind.CodexAppServer => TranslationTextExecutor.CodexAppServer,
                    AiConnections.EngineExecutionKind.OmpRpc => TranslationTextExecutor.OmpRpc,
                    AiConnections.EngineExecutionKind.ChatGptDirect => TranslationTextExecutor.ChatGptDirect,
                    _ => isLocal ? TranslationTextExecutor.LocalModel : TranslationTextExecutor.UserProvider,
                };
                // snapshot 非 null 即已冻结身份并编译锚点；null 且首次快照失败
                // 视为 Unknown，诚实不承诺。
                session.PromptSupport = promptSnapshot is not null || session.PromptTemplateId is not null
                    ? TranslationPromptSupport.Applied
                    : TranslationPromptSupport.Unknown;
                session.PipelineLabel = textRoute?.Profile is { } activeTextProfile
                    ? TextRouteMenu.ShortName(activeTextProfile)
                    : (isLocal ? EngineWording.LocalModelName : DescribeProvider(textRuntimeSettings?.ProviderType ?? settings.ProviderType));

                response = await TranslateProviderTextAsync(
                    trimmed,
                    sourceLang,
                    targetLang,
                    textRuntimeSettings,
                    textApiKey,
                    session,
                    epoch,
                    startTimestampTicks,
                    promptSnapshot,
                    progress,
                    onStageChanged,
                    cancellationToken);
            }
            else
            {
                // The free web engine is an explicit, consented provider —
                // never a silent fallback. OutboundPolicy owns that decision
                // and issues the authorization the send boundary requires.
                if (!OutboundPolicy.AllowsFreeEngine(settings, out var freeDenial, out var freeAuth))
                {
                    session.Stage = TranslationSessionStage.Failed;
                    session.Error = freeDenial ?? new TranslationError(
                        TranslationErrorKind.NetworkDisabled,
                        "未允许出网翻译。",
                        "可在设置中配置自己的模型服务。");
                    onStageChanged?.Invoke(session.Stage);
                    return session;
                }

                session.OutboundOccurred = true;
                session.PipelineKind = TranslationPipelineKind.FreeEngine;
                session.TextExecutor = TranslationTextExecutor.FreeEngine;
                // 免费引擎没有 prompt 通道，外壳也绝不拼接风格文本：如实记录
                // 自定义风格未应用（OCR+免费文字同一事实，见下）。
                session.PromptSupport = TranslationPromptSupport.NotSupported;
                session.PipelineLabel = EngineWording.ActiveFreeEngineName();
                response = await TranslateFreeWithTokenProtectionAsync(
                    settings, trimmed, sourceLang, targetLang, freeAuth!, cancellationToken,
                    progress, session, epoch, startTimestampTicks);
                if (!string.IsNullOrWhiteSpace(response.OverrideEngineLabel))
                {
                    session.PipelineLabel = response.OverrideEngineLabel;
                }
            }

            netStopwatch.Stop();

            ApplyFinalResponse(
                session: session,
                response: response,
                sourceKind: sourceKind,
                epoch: epoch,
                progress: progress,
                onStageChanged: onStageChanged,
                networkElapsedMs: (ulong)netStopwatch.ElapsedMilliseconds,
                totalStopwatch: totalStopwatch,
                cancellationToken: cancellationToken);
            CloseInteractionTrace(session);

            return session;
        }
        catch (SegmentSessionException segmentFailure)
        {
            // Some segments translated, a later one failed or came back
            // incomplete: the fragments surface as Partial — visible, gated
            // away from history and every automatic side effect (T03).
            totalStopwatch.Stop();
            ApplyFinalResponse(
                session: session,
                response: segmentFailure.PartialResponse,
                sourceKind: sourceKind,
                epoch: epoch,
                progress: progress,
                onStageChanged: onStageChanged,
                networkElapsedMs: segmentFailure.PartialResponse.ElapsedMs,
                totalStopwatch: totalStopwatch,
                cancellationToken: cancellationToken);
            CloseInteractionTrace(session);
            return session;
        }
        catch (OperationCanceledException)
        {
            session.Stage = TranslationSessionStage.Cancelled;
            session.Error = new TranslationError(
                TranslationErrorKind.Cancelled,
                "翻译请求已取消。");
            progress?.Report(new TranslationStreamUpdate(
                SessionId: session.SessionId,
                Epoch: epoch,
                Kind: TranslationStreamUpdateKind.Delta,
                Delta: string.Empty,
                AccumulatedText: session.TranslatedText,
                AccumulatedCharCount: session.TranslatedText.Length,
                IsPartial: true,
                Message: "翻译请求已取消。"));
            onStageChanged?.Invoke(session.Stage);
            CloseInteractionTrace(session);
            return session;
        }
        catch (Exception ex)
        {
            session.Stage = TranslationSessionStage.Failed;
            session.Error = ClassifySessionException(ex, SessionHasConfiguredProvider(session));
            progress?.Report(new TranslationStreamUpdate(
                SessionId: session.SessionId,
                Epoch: epoch,
                Kind: TranslationStreamUpdateKind.Delta,
                Delta: string.Empty,
                AccumulatedText: session.TranslatedText,
                AccumulatedCharCount: session.TranslatedText.Length,
                IsPartial: true,
                Message: ex.Message));
            onStageChanged?.Invoke(session.Stage);
            CloseInteractionTrace(session);
            return session;
        }
    }

    /// <summary>
    /// P02: terminal close-out of the interaction timeline. Marks Completed
    /// for clean terminals, CancelObserved when cancellation was observed,
    /// records the session's real stage as the outcome label, and publishes
    /// the trace exactly once. Unknown stays absent — nothing is fabricated.
    /// </summary>
    private static void CloseInteractionTrace(TranslationSession session)
    {
        var trace = session.Trace;
        if (trace is null)
        {
            return;
        }
        switch (session.Stage)
        {
            case TranslationSessionStage.Completed:
            case TranslationSessionStage.Partial:
                trace.Mark(TracePoint.Completed);
                break;
            case TranslationSessionStage.Cancelled:
                trace.Mark(TracePoint.CancelObserved);
                break;
        }
        trace.SetOutcome(session.Stage.ToString().ToLowerInvariant());
        InteractionTraceCollector.Publish(trace);
    }

    private ProviderRoute? ResolveSummaryRoute(string? explicitProfileId)
    {
        var routes = _executor.ResolveRoutes();
        if (string.IsNullOrWhiteSpace(explicitProfileId))
        {
            return routes.Text is { } selected
                ? new ProviderRoute(selected.Profile.Clone(), selected.CredentialTarget)
                : null;
        }

        var trimmed = explicitProfileId.Trim();
        if (routes.Text is { } activeRoute && string.Equals(activeRoute.Profile.Id, trimmed, StringComparison.Ordinal))
        {
            return new ProviderRoute(activeRoute.Profile.Clone(), activeRoute.CredentialTarget);
        }
        var resolution = _executor.ResolveComparisonProfileById(trimmed);
        return resolution is { IsMissing: false, IsDisabled: false, Route: not null }
            ? new ProviderRoute(resolution.Route.Profile.Clone(), resolution.Route.CredentialTarget)
            : null;
    }

    public SummaryRequestSnapshot CreateSummarySnapshot(
        string source,
        string sourceLang,
        string targetLang,
        TextTaskKind taskKind,
        long generation,
        string? explicitProfileId = null)
    {
        var configVersion = ProfileManager.Revision;
        var settings = _executor.GetSettings();
        var textRoute = ResolveSummaryRoute(explicitProfileId);
        var engineId = textRoute?.Profile.Id ??
            (!string.IsNullOrWhiteSpace(explicitProfileId) ? explicitProfileId.Trim() : (settings.TargetsLocalRuntime ? "local" : "none"));
        var model = GetSummaryModel(textRoute?.Profile, settings);
        var prompt = BuildPromptSessionSnapshot(sourceLang, targetLang);
        if (configVersion != ProfileManager.Revision)
        {
            throw new OperationCanceledException("引擎已切换，请重新打开要点。");
        }
        var identity = new SummaryRequestIdentity(
            source,
            sourceLang,
            targetLang,
            taskKind,
            engineId,
            model,
            configVersion,
            prompt?.Id,
            prompt?.Revision,
            // 缓存键包含生成参数：思考程度或输出上限变化后不得复用旧要点。
            ServiceDraftCoordinator.NormalizeReasoningLevel(textRoute?.Profile.ReasoningLevel ?? settings.ReasoningLevel),
            textRoute?.Profile.ContextTokens ?? settings.ContextTokens,
            textRoute?.Profile.OutputTokens ?? settings.OutputTokens);
        return new SummaryRequestSnapshot(identity, generation, prompt?.Anchor);
    }

    private static string GetSummaryModel(ProviderProfile? profile, ProviderSettings settings) =>
        profile?.ResolvedExecutionKind switch
        {
            AiConnections.EngineExecutionKind.CodexAppServer or AiConnections.EngineExecutionKind.OmpRpc =>
                profile.CliConnection?.ModelId ?? string.Empty,
            AiConnections.EngineExecutionKind.ChatGptDirect =>
                profile.DirectConnection?.ModelId ?? string.Empty,
            _ => profile?.TextModel ?? settings.TextModel,
        };

    internal SummaryCapability EvaluateSummaryCapability(string? explicitProfileId = null)
    {
        var settings = _executor.GetSettings();
        var textRoute = ResolveSummaryRoute(explicitProfileId);
        var apiKey = textRoute is null || textRoute.Profile.ExecutionFacts.IsManagedExecution ? null : _executor.LoadApiKey(textRoute.CredentialTarget);
        var shell = ShellSettingsStore.Load();
        var preferFree = false;
        if (string.IsNullOrWhiteSpace(explicitProfileId))
        {
            try
            {
                preferFree = ProfileManager.Load().PreferFreeEngine;
            }
            catch
            {
            }
        }
        else if (textRoute is null)
        {
            return RouteCapabilityService.EvaluateForProfile(null, null, settings);
        }

        return RouteCapabilityService.Evaluate(
            textRoute?.Profile,
            preferFree,
            shell.FreeEngineConsent,
            apiKey,
            settings);
    }

    public async Task<TranslationResponse> RunSummaryTaskAsync(
        SummaryRequestSnapshot snapshot,
        CancellationToken cancellationToken = default,
        Action<string>? onDelta = null,
        string? explicitProfileId = null,
        Action<string, long, long>? onDeltaIncremental = null)
    {
        var trace = new InteractionTrace("summary");
        if (!RuntimeGate.NewWorkAllowed)
        {
            trace.SetOutcome("refused");
            InteractionTraceCollector.Publish(trace);
            throw new InvalidOperationException(RuntimeGate.RefusalZh);
        }
        cancellationToken.ThrowIfCancellationRequested();
        using var requestCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cancellationToken = requestCancellation.Token;
        var settings = _executor.GetSettings();
        trace.Mark(TracePoint.PolicyChecked);
        var textRoute = ResolveSummaryRoute(explicitProfileId);
        trace.Mark(TracePoint.RoutingEnded);
        var expectedEngineId = textRoute?.Profile.Id ??
            (!string.IsNullOrWhiteSpace(explicitProfileId) ? explicitProfileId.Trim() : (settings.TargetsLocalRuntime ? "local" : "none"));
        trace.RecordMetadata("route", textRoute?.Profile.ExecutionKind ?? (settings.TargetsLocalRuntime ? "local-http" : "unconfigured"));
        // The identity and cache key were captured before this method was
        // scheduled. If the user switched engines meanwhile, do not send the
        // old task through the new route or label/cache it under the old one.
        if (snapshot.Identity.ConfigVersion != ProfileManager.Revision ||
            !string.Equals(snapshot.Identity.EngineProfileId, expectedEngineId, StringComparison.Ordinal) ||
            !string.Equals(snapshot.Identity.ModelName, GetSummaryModel(textRoute?.Profile, settings), StringComparison.Ordinal))
        {
            trace.SetOutcome("cancelled_route_switch");
            InteractionTraceCollector.Publish(trace);
            throw new OperationCanceledException("引擎已切换，请重新打开要点。", cancellationToken);
        }
        var apiKey = textRoute is null || textRoute.Profile.ExecutionFacts.IsManagedExecution ? null : _executor.LoadApiKey(textRoute.CredentialTarget);
        var routeSettings = textRoute?.Profile.ToProviderSettings(settings) ?? settings;
        var isLocal = routeSettings?.TargetsLocalRuntime ?? settings.TargetsLocalRuntime;
        if (textRoute is null && (!string.IsNullOrWhiteSpace(explicitProfileId) || !isLocal))
        {
            trace.SetOutcome("needs_configuration");
            InteractionTraceCollector.Publish(trace);
            throw new InvalidOperationException("请先在设置中配置模型引擎，再使用要点。免费引擎或自定义 JSON 接口不能整理要点。");
        }

        try
        {
            TranslationResponse finalResponse;
            if (textRoute?.Profile.ExecutionFacts.IsManagedExecution == true)
            {
                trace.Mark(TracePoint.PromptPrepared);
                trace.Mark(TracePoint.TransportSubmitted);
                var stream = AiConnections.CliTranslationExecutor.Stream(textRoute.Profile, snapshot.Identity.Source,
                    snapshot.Identity.SourceLanguage, snapshot.Identity.TargetLanguage, snapshot.PreferenceAnchor, cancellationToken,
                    task: snapshot.Identity.TaskKind.ToString().ToLowerInvariant());
                finalResponse = await PumpSummaryDeltasAsync(stream, onDelta, requestCancellation, snapshot.Identity.ConfigVersion, trace, onDeltaIncremental);
            }
            else
            {
                var engineLabel = textRoute?.Profile is { } activeSummaryProfile
                    ? TextRouteMenu.ShortName(activeSummaryProfile)
                    : (isLocal ? EngineWording.LocalModelName : DescribeProvider(routeSettings?.ProviderType ?? settings.ProviderType));
                var sessionId = $"summary-{Guid.NewGuid():N}";
                trace.Mark(TracePoint.PromptPrepared);
                trace.Mark(TracePoint.TransportSubmitted);
                var streamedSession = _executor.StreamTextTask(
                    apiKey,
                    snapshot.Identity.Source,
                    snapshot.Identity.SourceLanguage,
                    snapshot.Identity.TargetLanguage,
                    snapshot.Identity.TaskKind,
                    sessionId,
                    snapshot.Generation,
                    cancellationToken,
                    routeSettings,
                    snapshot.PreferenceAnchor);
                var streamed = await PumpSummaryDeltasAsync(streamedSession, onDelta, requestCancellation, snapshot.Identity.ConfigVersion, trace, onDeltaIncremental);
                finalResponse = streamed with { OverrideEngineLabel = engineLabel };
            }

            trace.Mark(TracePoint.Completed);
            RecordResponseDiagnostics(trace, textRoute?.Profile, finalResponse);
            var incomplete = finalResponse.Result.IsPartial || string.IsNullOrWhiteSpace(finalResponse.Result.TranslatedText);
            trace.SetOutcome(incomplete
                ? (string.IsNullOrWhiteSpace(finalResponse.Result.TranslatedText) ? "empty" : "partial")
                : "completed");
            InteractionTraceCollector.Publish(trace);
            return finalResponse;
        }
        catch (OperationCanceledException)
        {
            trace.Mark(TracePoint.CancelObserved);
            trace.SetOutcome("cancelled");
            InteractionTraceCollector.Publish(trace);
            throw;
        }
        catch (Exception ex)
        {
            trace.Mark(TracePoint.Completed);
            trace.SetOutcome("failed");
            if (ex is TranslationErrorException tee)
            {
                trace.RecordMetadata("finishReason", $"error:{tee.Kind}");
            }
            InteractionTraceCollector.Publish(trace);
            throw;
        }
    }

    /// <summary>
    /// Pumps one streaming summary session: every drained chunk is the real
    /// model output accumulated so far. Cancellation stops the pump before
    /// the next drain, so no delta is surfaced after the request was
    /// cancelled; the terminal envelope still decides success/failure.
    /// </summary>
    private static async Task<TranslationResponse> PumpSummaryDeltasAsync(
        TranslationStreamSession streamSession,
        Action<string>? onDelta,
        CancellationTokenSource requestCancellation,
        int configVersion,
        InteractionTrace? trace = null,
        Action<string, long, long>? onDeltaIncremental = null)
    {
        var buffer = streamSession.Buffer;
        var completion = streamSession.Completion;
        var cancellationToken = requestCancellation.Token;

        try
        {
            while (!completion.IsCompleted)
            {
                if (configVersion != ProfileManager.Revision)
                {
                    requestCancellation.Cancel();
                }
                cancellationToken.ThrowIfCancellationRequested();
                if (buffer.TryDrainIncremental(out var delta, out var offset, out var total) && !string.IsNullOrEmpty(delta))
                {
                    trace?.Mark(TracePoint.FirstVisibleDeltaBuffered);
                    onDeltaIncremental?.Invoke(delta, offset, total);
                    if (onDelta is not null)
                    {
                        onDelta.Invoke(buffer.GetAccumulatedText());
                    }
                }
                var finished = await Task.WhenAny(completion, Task.Delay(40, cancellationToken));
                if (finished == completion)
                {
                    break;
                }
            }

            if (configVersion != ProfileManager.Revision)
            {
                requestCancellation.Cancel();
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (buffer.TryDrainIncremental(out var finalDelta, out var finalOffset, out var finalTotal) && !string.IsNullOrEmpty(finalDelta))
            {
                trace?.Mark(TracePoint.FirstVisibleDeltaBuffered);
                onDeltaIncremental?.Invoke(finalDelta, finalOffset, finalTotal);
                if (onDelta is not null)
                {
                    onDelta.Invoke(buffer.GetAccumulatedText());
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            return await completion.WaitAsync(cancellationToken);
        }
        finally
        {
            // A failed UI callback must not leave its model request running.
            // FFI owns its buffer handle until the native call has settled.
            if (!completion.IsCompleted)
            {
                requestCancellation.Cancel();
                _ = completion.ContinueWith(
                    failed => { _ = failed.Exception; },
                    CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
        }
    }

    public async Task<TranslationResponse> RunTextTaskAsync(
        string source,
        string sourceLang,
        string targetLang,
        TextTaskKind task,
        CancellationToken cancellationToken = default)
    {
        var snapshot = CreateSummarySnapshot(source, sourceLang, targetLang, task, 0);
        return await RunSummaryTaskAsync(snapshot, cancellationToken);
    }

    public async Task<TranslationSession> TranslateScreenshotAsync(
        byte[] imageBytes,
        string sourceLang,
        string targetLang,
        CancellationToken cancellationToken = default,
        Action<TranslationSessionStage>? onStageChanged = null,
        IProgress<TranslationStreamUpdate>? progress = null,
        long epoch = 0,
        InteractionTrace? trace = null)
    {
        // A10: a fused app refuses new work instead of half-starting it.
        if (!RuntimeGate.NewWorkAllowed)
        {
            return new TranslationSession
            {
                InputSource = TranslationInputSource.Screenshot,
                Stage = TranslationSessionStage.Failed,
                Error = new TranslationError(TranslationErrorKind.Unknown, RuntimeGate.RefusalZh, null),
            };
        }

        var session = new TranslationSession
        {
            InputSource = TranslationInputSource.Screenshot,
            SourceLanguage = sourceLang,
            TargetLanguage = targetLang,
            Stage = TranslationSessionStage.Created,
            Trace = trace,
        };

        var totalStopwatch = Stopwatch.StartNew();
        // Hoisted for the segment-session catch, which routes fragments into
        // ApplyFinalResponse with the real routing/OCR timings.
        var routingStopwatch = Stopwatch.StartNew();
        ulong ocrElapsedMs = 0;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (imageBytes is null || imageBytes.Length == 0)
            {
                session.Stage = TranslationSessionStage.Failed;
                session.Error = new TranslationError(
                    TranslationErrorKind.EmptyInput,
                    "截图数据为空。",
                    "请重新框选屏幕区域。");
                onStageChanged?.Invoke(session.Stage);
                return session;
            }

            // ---- Routing: an explicit state machine over resolved routes ----
            session.Stage = TranslationSessionStage.Routing;
            onStageChanged?.Invoke(session.Stage);

            var settings = _executor.GetSettings();
            var ocrAvailable = _executor.IsOcrSupported;
            var route = _executor.ResolveScreenshotRoute(settings, ocrAvailable);
            var textRoute = route.Text;
            var visionRoute = route.Vision;

            var textApiKey = textRoute is null || textRoute.Profile.ExecutionFacts.IsManagedExecution
                ? null
                : _executor.LoadApiKey(textRoute.CredentialTarget);
            var visionApiKey = visionRoute is null
                ? null
                : _executor.LoadApiKey(visionRoute.CredentialTarget);

            // These snapshots are the execution contract. Never reconstruct a
            // provider from CoreBridge's mirrored global settings after this
            // point: the selected text and vision profiles may be unrelated.
            var textRuntimeSettings = textRoute?.Profile.ToProviderSettings(settings);
            var visionRuntimeSettings = visionRoute is null
                ? null
                : visionRoute.Profile.ToProviderSettings(settings) with
                {
                    Mode = TranslationMode.VisionDirect,
                    AllowImageUploadInAuto = true,
                    VisionProvider = null,
                };
            routingStopwatch.Stop();
            trace?.Mark(TracePoint.RoutingEnded);
            trace?.Mark(TracePoint.PolicyChecked);

            // 复查修复 #1：截图管线的文本阶段（本地 OCR→文本、VisionOcr
            // 二段、全部回退分支）与主文本路径消费同一个类型化能力门——
            // CLI/Unknown 档案绝不被当作 HTTP 档案发送；门在 OCR/任何网络
            // 之前，失败零请求。
            session.TextEngineProfile = textRoute?.Profile.Clone();
            if (TextStageExecutionBlocked(textRoute?.Profile) is { } blocked)
            {
                session.Stage = TranslationSessionStage.Failed;
                session.Error = blocked;
                onStageChanged?.Invoke(session.Stage);
                CloseInteractionTrace(session);
                return session;
            }

            // Both routes dead: say what would fix it, before any pixel work.
            if (route.ScreenshotPipeline == ScreenshotPipeline.Unavailable)
            {
                session.Stage = TranslationSessionStage.Failed;
                session.Error = new TranslationError(
                    TranslationErrorKind.OcrFailed,
                    DescribeUnavailableScreenshotRoute(settings.Mode, route, ocrAvailable),
                    SuggestForUnavailableScreenshotRoute(settings.Mode, route, ocrAvailable));
                onStageChanged?.Invoke(session.Stage);
                CloseInteractionTrace(session);
                return session;
            }

            ulong networkElapsedMs = 0;
            var imageSentToProvider = false;
            var imageLeftDevice = false;
            TranslationResponse response;
            var pipelineLabel = EngineWording.LocalOcrStepName;
            var routingReason = route.ExplanationZh;

            if (route.ScreenshotPipeline is ScreenshotPipeline.VisionDirect or ScreenshotPipeline.VisionOcr &&
                visionRoute is not null)
            {
                session.Stage = TranslationSessionStage.Translating;
                onStageChanged?.Invoke(session.Stage);

                if (visionRuntimeSettings is null)
                {
                    throw new InvalidOperationException("所选图片服务没有可执行配置。");
                }

                var hasDistinctTextRoute = route.ScreenshotPipeline == ScreenshotPipeline.VisionOcr &&
                    textRoute is not null &&
                    !string.Equals(textRoute.Profile.Id, visionRoute.Profile.Id, StringComparison.Ordinal);

                TranslationStreamSession? activeVisionStream = null;
                try
                {
                    if (!hasDistinctTextRoute)
                    {
                        var visionResult = await ExecuteVisionDirectAsync(
                            session,
                            visionRoute,
                            visionRuntimeSettings,
                            visionApiKey,
                            imageBytes,
                            sourceLang,
                            targetLang,
                            epoch,
                            progress,
                            onStageChanged,
                            cancellationToken,
                            stream => activeVisionStream = stream);

                        response = visionResult.Response;
                        networkElapsedMs = visionResult.NetworkElapsedMs;
                        imageSentToProvider = visionResult.ImageSent;
                        imageLeftDevice = visionResult.ImageLeftDevice;
                        pipelineLabel = visionResult.PipelineLabel;
                    }
                    else
                    {
                        // 历史残留双段 VisionOcr（独立文本模型）：静默提取文字，不刷第一阶段译文上屏，
                        // 再流式输出唯一一次最终译文。
                        var probeSession = new TranslationSession
                        {
                            InputSource = TranslationInputSource.Screenshot,
                            SourceLanguage = sourceLang,
                            TargetLanguage = targetLang,
                            Stage = TranslationSessionStage.OcrRunning,
                        };
                        var probeStream = _executor.StreamVisionDraft(
                            visionRuntimeSettings,
                            string.Empty,
                            visionApiKey ?? string.Empty,
                            imageBytes,
                            sourceLang,
                            targetLang,
                            session.SessionId,
                            epoch,
                            cancellationToken);
                        activeVisionStream = probeStream;

                        imageSentToProvider = true;
                        imageLeftDevice = !visionRuntimeSettings.TargetsLocalRuntime;
                        var stage1Stopwatch = Stopwatch.StartNew();
                        var stage1Response = await PumpStreamAsync(
                            probeStream,
                            probeSession,
                            epoch,
                            Stopwatch.GetTimestamp(),
                            progress: null,
                            onStageChanged: null,
                            textPrefix: string.Empty,
                            cancellationToken);
                        stage1Stopwatch.Stop();
                        networkElapsedMs = (ulong)stage1Stopwatch.ElapsedMilliseconds;

                        var recognized = stage1Response.Result.Transcription?.Trim();
                        if (string.IsNullOrWhiteSpace(recognized))
                        {
                            throw new InvalidOperationException(
                                "视觉模型没有返回识别文字，无法交给文本模型翻译。可改用「视觉模型直译」，或换识别更稳的图片模型。");
                        }

                        session.SourceText = recognized;
                        session.Transcription = recognized;
                        (sourceLang, targetLang) = LanguageCatalog.ResolveSelectionDirection(recognized, sourceLang, targetLang);
                        session.SourceLanguage = sourceLang;
                        session.TargetLanguage = targetLang;
                        if (IsSameNonChinesePair(sourceLang, targetLang))
                        {
                            throw new TranslationErrorException(
                                TranslationErrorKind.SameLanguagePair,
                                "原文与目标语言相同，请更换语言方向。");
                        }

                        session.Stage = TranslationSessionStage.Translating;
                        onStageChanged?.Invoke(session.Stage);

                        var textStopwatch = Stopwatch.StartNew();
                        response = await TranslateRecognizedTextAsync(
                            session,
                            recognized,
                            sourceLang,
                            targetLang,
                            settings,
                            textRuntimeSettings,
                            textApiKey,
                            epoch,
                            progress,
                            onStageChanged,
                            cancellationToken);
                        textStopwatch.Stop();
                        networkElapsedMs += (ulong)textStopwatch.ElapsedMilliseconds;
                        var actualEngineLabel = ResolveTextEngineLabel(
                            session, textRoute, textRuntimeSettings, settings, response);
                        pipelineLabel = $"视觉识别 · {actualEngineLabel}";
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception visionError) when (
                    visionError is not SegmentSessionException &&
                    (activeVisionStream?.Buffer.DeltaCount ?? 0) == 0 &&
                    ocrAvailable &&
                    settings.Mode == TranslationMode.Auto)
                {
                    // Vision failed with zero visible delta, fall back to local
                    // OCR. A TEXT-phase segment failure never re-runs OCR: its
                    // fragments must stay visible as Partial instead.
                    progress?.Report(new TranslationStreamUpdate(
                        SessionId: session.SessionId,
                        Epoch: epoch,
                        Kind: TranslationStreamUpdateKind.Reset,
                        Delta: string.Empty,
                        AccumulatedText: string.Empty,
                        AccumulatedCharCount: 0));

                    session.Stage = TranslationSessionStage.OcrRunning;
                    onStageChanged?.Invoke(session.Stage);

                    var ocrStopwatch = Stopwatch.StartNew();
                    var recognized = await _executor.RecognizeOcrTextAsync(imageBytes, sourceLang, cancellationToken);
                    ocrStopwatch.Stop();
                    ocrElapsedMs = (ulong)ocrStopwatch.ElapsedMilliseconds;

                    if (string.IsNullOrWhiteSpace(recognized))
                    {
                        throw new InvalidOperationException(
                            "本机 OCR 没有识别出文字。换个更清晰、字号更大的区域再试；也可以到「Windows 设置 → 时间和语言 → 语言和区域」补装对应语言的「光学字符识别」，或在设置里允许截图走视觉模型。");
                    }

                    session.SourceText = recognized;
                    session.Transcription = recognized;
                    (sourceLang, targetLang) = LanguageCatalog.ResolveSelectionDirection(recognized, sourceLang, targetLang);
                    session.SourceLanguage = sourceLang;
                    session.TargetLanguage = targetLang;
                    if (IsSameNonChinesePair(sourceLang, targetLang))
                    {
                        throw new TranslationErrorException(
                            TranslationErrorKind.SameLanguagePair,
                            "原文与目标语言相同，请更换语言方向。");
                    }
                    routingReason = $"视觉模型失败（{visionError.Message}），已回退到本地 OCR。";

                    session.Stage = TranslationSessionStage.Translating;
                    onStageChanged?.Invoke(session.Stage);

                    var fallbackNetStopwatch = Stopwatch.StartNew();
                    response = await TranslateRecognizedTextAsync(
                        session,
                        recognized,
                        sourceLang,
                        targetLang,
                        settings,
                        textRuntimeSettings,
                        textApiKey,
                        epoch,
                        progress,
                        onStageChanged,
                        cancellationToken);
                    fallbackNetStopwatch.Stop();
                    networkElapsedMs = (ulong)fallbackNetStopwatch.ElapsedMilliseconds;

                    var actualEngineLabel = ResolveTextEngineLabel(
                        session, textRoute, textRuntimeSettings, settings, response);
                    pipelineLabel = EngineWording.LocalOcrPipelineLabel(actualEngineLabel);
                }
            }
            else
            {
                session.Stage = TranslationSessionStage.OcrRunning;
                onStageChanged?.Invoke(session.Stage);

                var ocrStopwatch = Stopwatch.StartNew();
                var recognized = await _executor.RecognizeOcrTextAsync(imageBytes, sourceLang, cancellationToken);
                ocrStopwatch.Stop();
                ocrElapsedMs = (ulong)ocrStopwatch.ElapsedMilliseconds;

                if (string.IsNullOrWhiteSpace(recognized))
                {
                    if (CanAutoFallbackToVision(settings, visionRoute, visionRuntimeSettings))
                    {
                        session.Stage = TranslationSessionStage.Translating;
                        onStageChanged?.Invoke(session.Stage);

                        var visionResult = await ExecuteVisionDirectAsync(
                            session,
                            visionRoute!,
                            visionRuntimeSettings!,
                            visionApiKey,
                            imageBytes,
                            sourceLang,
                            targetLang,
                            epoch,
                            progress,
                            onStageChanged,
                            cancellationToken);

                        response = visionResult.Response;
                        networkElapsedMs = visionResult.NetworkElapsedMs;
                        imageSentToProvider = visionResult.ImageSent;
                        imageLeftDevice = visionResult.ImageLeftDevice;
                        pipelineLabel = visionResult.PipelineLabel;
                        routingReason = "本机 OCR 未识别出文字，已自动回退使用视觉模型直译。";
                    }
                    else
                    {
                        throw new InvalidOperationException(
                            "本机 OCR 没有识别出文字。换个更清晰、字号更大的区域再试；也可以到「Windows 设置 → 时间和语言 → 语言和区域」补装对应语言的「光学字符识别」，或在设置里允许截图走视觉模型。");
                    }
                }
                else
                {
                    session.SourceText = recognized;
                    session.Transcription = recognized;
                    (sourceLang, targetLang) = LanguageCatalog.ResolveSelectionDirection(recognized, sourceLang, targetLang);
                    session.SourceLanguage = sourceLang;
                    session.TargetLanguage = targetLang;
                    if (IsSameNonChinesePair(sourceLang, targetLang))
                    {
                        throw new TranslationErrorException(
                            TranslationErrorKind.SameLanguagePair,
                            "原文与目标语言相同，请更换语言方向。");
                    }

                    session.Stage = TranslationSessionStage.Translating;
                    onStageChanged?.Invoke(session.Stage);

                    var localNetStopwatch = Stopwatch.StartNew();

                    response = await TranslateRecognizedTextAsync(
                        session,
                        recognized,
                        sourceLang,
                        targetLang,
                        settings,
                        textRuntimeSettings,
                        textApiKey,
                        epoch,
                        progress,
                        onStageChanged,
                        cancellationToken);

                    localNetStopwatch.Stop();
                    networkElapsedMs = (ulong)localNetStopwatch.ElapsedMilliseconds;
                    var actualEngineLabel = ResolveTextEngineLabel(
                        session, textRoute, textRuntimeSettings, settings, response);
                    pipelineLabel = EngineWording.LocalOcrPipelineLabel(actualEngineLabel);
                }
            }

            session.PipelineLabel = pipelineLabel;
            session.RoutingReason = routingReason;
            session.ImageSentToProvider = imageSentToProvider;
            session.ImageLeftDevice = imageLeftDevice;
            session.ImageUploaded = imageLeftDevice;
            var textLeavesDevice =
                session.TextEngineProfile?.ExecutionFacts.IsManagedExecution == true ||
                (textRuntimeSettings is not null && !textRuntimeSettings.TargetsLocalRuntime) ||
                session.TextExecutor == TranslationTextExecutor.FreeEngine;
            session.OutboundOccurred = imageLeftDevice || textLeavesDevice ||
                (textRuntimeSettings is null && !string.IsNullOrWhiteSpace(textApiKey));

            ApplyFinalResponse(
                session: session,
                response: response,
                sourceKind: TranslationInputSource.Screenshot,
                epoch: epoch,
                progress: progress,
                onStageChanged: onStageChanged,
                networkElapsedMs: networkElapsedMs,
                totalStopwatch: totalStopwatch,
                ocrElapsedMs: ocrElapsedMs,
                routingElapsedMs: (ulong)routingStopwatch.ElapsedMilliseconds,
                cancellationToken: cancellationToken);
            CloseInteractionTrace(session);

            return session;
        }
        catch (SegmentSessionException segmentFailure)
        {
            totalStopwatch.Stop();
            ApplyFinalResponse(
                session: session,
                response: segmentFailure.PartialResponse,
                sourceKind: TranslationInputSource.Screenshot,
                epoch: epoch,
                progress: progress,
                onStageChanged: onStageChanged,
                networkElapsedMs: segmentFailure.PartialResponse.ElapsedMs,
                totalStopwatch: totalStopwatch,
                ocrElapsedMs: ocrElapsedMs,
                routingElapsedMs: (ulong)routingStopwatch.ElapsedMilliseconds,
                cancellationToken: cancellationToken);
            CloseInteractionTrace(session);
            return session;
        }
        catch (OperationCanceledException)
        {
            session.Stage = TranslationSessionStage.Cancelled;
            session.Error = new TranslationError(
                TranslationErrorKind.Cancelled,
                "截图翻译已取消。");
            progress?.Report(new TranslationStreamUpdate(
                SessionId: session.SessionId,
                Epoch: epoch,
                Kind: TranslationStreamUpdateKind.Delta,
                Delta: string.Empty,
                AccumulatedText: session.TranslatedText,
                AccumulatedCharCount: session.TranslatedText.Length,
                IsPartial: true,
                Message: "截图翻译已取消。"));
            onStageChanged?.Invoke(session.Stage);
            CloseInteractionTrace(session);
            return session;
        }
        catch (Exception ex)
        {
            session.Stage = TranslationSessionStage.Failed;
            session.Error = ClassifySessionException(ex, SessionHasConfiguredProvider(session));
            progress?.Report(new TranslationStreamUpdate(
                SessionId: session.SessionId,
                Epoch: epoch,
                Kind: TranslationStreamUpdateKind.Delta,
                Delta: string.Empty,
                AccumulatedText: session.TranslatedText,
                AccumulatedCharCount: session.TranslatedText.Length,
                IsPartial: true,
                Message: ex.Message));
            onStageChanged?.Invoke(session.Stage);
            CloseInteractionTrace(session);
            return session;
        }
    }

    /// <summary>
    /// P05 复查修复 #1：截图管线文本阶段的类型化执行门。null=放行（走
    /// 原有判定）；非 null=如实失败文案。CLI 档案无论"未放行"还是"已放
    /// 行但截图路径尚无 CLI 通道"都不发送——绝不把 CLI/Unknown 档案当
    /// HTTP 档案执行，也绝不落回免费引擎。
    /// </summary>
    /// <summary>
    /// 截图线路「不可用」的如实文案：保留 Rust 路由表给出的具体原因
    /// （<see cref="ResolvedRoute.ExplanationZh"/>），而不是用一句笼统的
    /// 「没有可用的截图翻译线路」把它吞掉。用户在设置里明明有带图片模型的
    /// 引擎却被告知没有线路时，必须能看到是哪一段（视觉服务、上传授权、
    /// OCR 语言包）没有就绪。
    /// </summary>
    internal static string DescribeUnavailableScreenshotRoute(
        TranslationMode mode,
        ResolvedRoute route,
        bool ocrAvailable)
    {
        var reason = route.ExplanationZh?.Trim();
        var hasVisionService = route.Vision is not null;
        var modeName = mode switch
        {
            TranslationMode.LocalOcr => "本机识别文字",
            TranslationMode.VisionDirect => "视觉模型直接翻译图片",
            TranslationMode.VisionOcr => "视觉模型识别，文字模型翻译",
            _ => "自动选择",
        };
        if (mode == TranslationMode.VisionDirect || mode == TranslationMode.VisionOcr)
        {
            if (!hasVisionService)
            {
                return
                    $"截图翻译方式设为「{modeName}」，但当前没有可用的图片服务：{reason} " +
                    "文字线路切换到内置免费引擎或自定义 API 不会影响这里的视觉线路；图片服务跟随「设置 → 引擎」里已配置的默认引擎（需带图片模型）。";
            }
            return $"截图翻译方式设为「{modeName}」，但该图片服务当前不可用：{reason}";
        }
        if (mode == TranslationMode.LocalOcr)
        {
            return $"截图翻译方式设为「{modeName}」，但本机没有可用的 OCR 语言包：{reason}";
        }
        return $"没有可用的截图翻译线路：{reason}";
    }

    /// <summary>按当前模式与缺环给出最短的可操作建议，而不是把三条通用建议一起堆给用户。</summary>
    internal static string SuggestForUnavailableScreenshotRoute(
        TranslationMode mode,
        ResolvedRoute route,
        bool ocrAvailable)
    {
        var hasVisionService = route.Vision is not null;
        if (mode is TranslationMode.VisionDirect or TranslationMode.VisionOcr)
        {
            if (!hasVisionService)
            {
                return ocrAvailable
                    ? "任选其一：到「设置 → 引擎」给默认引擎选择图片模型；或把「设置 → 隐私与数据 → 截图翻译方式」改为「自动选择」/「本机识别文字」，用本机 OCR 识别后走当前文字线路。"
                    : "到「设置 → 引擎」给默认引擎选择图片模型；或安装 Windows OCR 语言包后改为「自动选择」。";
            }
            return route.ExplanationZh?.Contains("未允许截图离开设备", StringComparison.Ordinal) == true || !route.MayUploadImage
                ? "在「设置 → 隐私与数据」允许截图上传，或改用本机 OCR / 本地视觉服务。"
                : "检查该图片服务的地址、密钥与模型名，或换一个图片服务。";
        }
        if (mode == TranslationMode.LocalOcr)
        {
            return "安装 Windows OCR 语言包（设置 → 时间和语言 → 语言和区域 → 语言选项 → 光学字符识别），或把截图翻译方式改为「自动选择」。";
        }
        return
            "任选其一：安装 Windows OCR 语言包（设置 → 时间和语言 → 语言和区域 → 语言选项 → 光学字符识别）；" +
            "在「设置 → 引擎」配置并启用支持图片的模型；或在「设置 → 隐私与数据」中允许截图上传。";
    }

    private static TranslationError? TextStageExecutionBlocked(ProviderProfile? textProfile)
    {
        if (textProfile is null ||
            textProfile.ResolvedExecutionKind == AiConnections.EngineExecutionKind.NativeApi)
        {
            return null;
        }
        if (!textProfile.ExecutionFacts.TextCapable)
        {
            return new TranslationError(
                TranslationErrorKind.Configuration,
                textProfile.ResolvedExecutionKind == AiConnections.EngineExecutionKind.Unknown
                    ? "文字引擎使用当前版本不认识的后端类型；截图文字不会发送。"
                    : "本机工具连接尚未放行；截图文字不会发送。",
                "可在设置中改用 API 引擎作为文字引擎。");
        }
        return null;
    }

    /// <summary>
    /// 把已识别的截图文字送入统一文字翻译线路：优先文本服务草稿流，其次
    /// 全局文本设置，最后按授权使用内置免费引擎。本地 OCR 与视觉识别两
    /// 条管线在此汇合，避免两份几乎相同的分支漂移。
    /// </summary>
    private async Task<TranslationResponse> TranslateRecognizedTextAsync(
        TranslationSession session,
        string recognized,
        string sourceLang,
        string targetLang,
        ProviderSettings settings,
        ProviderSettings? textRuntimeSettings,
        string? textApiKey,
        long epoch,
        IProgress<TranslationStreamUpdate>? progress,
        Action<TranslationSessionStage>? onStageChanged,
        CancellationToken cancellationToken)
    {
        var startTicks = Stopwatch.GetTimestamp();

        if ((textRuntimeSettings is not null &&
                (textRuntimeSettings.TextIsConfigured || textRuntimeSettings.TargetsLocalRuntime))
            || !string.IsNullOrWhiteSpace(textApiKey) || (textRuntimeSettings?.TargetsLocalRuntime ?? false) || session.TextEngineProfile?.ExecutionFacts.TextCapable == true)
        {
            // Request start of the text phase: one identity + anchor snapshot
            // for this session, carried by every segment/retry below; the
            // free-engine fallback below stays metadata-free and never
            // compiles an anchor.
            var promptSnapshot = AttachPromptTemplateSnapshot(session, sourceLang, targetLang);

            MarkUserTextStage(session, textRuntimeSettings?.TargetsLocalRuntime ?? false, promptSnapshot);

            return await TranslateProviderTextAsync(
                recognized,
                sourceLang,
                targetLang,
                textRuntimeSettings,
                textApiKey,
                session,
                epoch,
                startTicks,
                promptSnapshot,
                progress,
                onStageChanged,
                cancellationToken);
        }

        if (!OutboundPolicy.AllowsFreeEngine(settings, out var freeDenial, out var freeAuth))
        {
            throw new InvalidOperationException(
                freeDenial is null ? "未允许出网翻译。" : $"{freeDenial.Message} {freeDenial.ActionableSuggestion}".Trim());
        }

        // OCR（本地或视觉识别）+ 免费文字：诚实记录 —— 文本阶段未应用自定义风格。
        MarkFreeTextStage(session);

        return await TranslateFreeWithTokenProtectionAsync(
            settings, recognized, sourceLang, targetLang, freeAuth!, cancellationToken,
            progress, session, epoch, startTicks);
    }

    /// <summary>
    /// Typed 路由标记（识别文字 → 用户文本通道，含本地运行时）：
    /// UI 据此分支，不再匹配 PipelineLabel 中文字符串。
    /// </summary>
    private static void MarkUserTextStage(
        TranslationSession session,
        bool textIsLocal,
        PromptSessionSnapshot? promptSnapshot)
    {
        session.PipelineKind = TranslationPipelineKind.OcrUserText;
        session.TextExecutor = session.TextEngineProfile?.ResolvedExecutionKind switch
        {
            AiConnections.EngineExecutionKind.CodexAppServer => TranslationTextExecutor.CodexAppServer,
            AiConnections.EngineExecutionKind.OmpRpc => TranslationTextExecutor.OmpRpc,
                    AiConnections.EngineExecutionKind.ChatGptDirect => TranslationTextExecutor.ChatGptDirect,
            _ => textIsLocal ? TranslationTextExecutor.LocalModel : TranslationTextExecutor.UserProvider,
        };
        session.PromptSupport = promptSnapshot is not null || session.PromptTemplateId is not null
            ? TranslationPromptSupport.Applied
            : TranslationPromptSupport.Unknown;
    }

    /// <summary>Typed 路由标记（识别文字 → 免费引擎）：风格未应用必须如实记录。</summary>
    private static void MarkFreeTextStage(TranslationSession session)
    {
        session.PipelineKind = TranslationPipelineKind.OcrFreeText;
        session.TextExecutor = TranslationTextExecutor.FreeEngine;
        session.PromptSupport = TranslationPromptSupport.NotSupported;
        session.PipelineLabel = EngineWording.ActiveFreeEngineName();
    }

    /// <summary>
    /// Total wall-clock budget for ONE translation session across all of its
    /// segments. Each request keeps its own internal timeout; this deadline
    /// only prevents 8 sequential requests from extending the session
    /// indefinitely. Expiry is surfaced as a typed timeout, distinct from user cancellation.
    /// </summary>
    internal static readonly TimeSpan SessionDeadline = TimeSpan.FromMinutes(10);

    /// <summary>预算拒绝文案：数字必须来自当次会话的真实块预算，不得硬编码。</summary>
    internal static string BuildSegmentBudgetMessage(int maxSegments, int maxSegmentChars) =>
        $"内容超出一次会话的翻译预算（最多 {maxSegments} 段、每段 {maxSegmentChars} 字符）。请缩短或分批提交。";

    /// <summary>
    /// Translates provider text with a session budget sized by the ENGINE's
    /// configured context window: whole sources stay ONE request; only a
    /// source that genuinely exceeds the budget is planned into ordered
    /// segments by the Rust planner and translated sequentially, with
    /// fragments visible if any segment fails. A rejected plan fails the
    /// session BEFORE anything is sent.
    /// </summary>
    /// <remarks>
    /// <paramref name="promptSnapshot"/> 是会话起点冻结的 prompt 快照：其锚点
    /// 显式传给本会话每一个分段请求（含 Rust 侧自动重试），多段/重试在途不变；
    /// null（faithful/编译失败/未快照）保持旧默认逐请求解析。
    /// </remarks>
    private async Task<TranslationResponse> TranslateProviderTextAsync(
        string source,
        string sourceLang,
        string targetLang,
        ProviderSettings? textRuntimeSettings,
        string? textApiKey,
        TranslationSession session,
        long epoch,
        long startTimestampTicks,
        PromptSessionSnapshot? promptSnapshot,
        IProgress<TranslationStreamUpdate>? progress,
        Action<TranslationSessionStage>? onStageChanged,
        CancellationToken cancellationToken,
        Action<TranslationStreamSession>? onStreamStarted = null)
    {
        // CLI 托管执行不经原生 HTTP 栈，引擎级生成参数不适用：按自动预算规划。
        var budget = session.TextEngineProfile?.ExecutionFacts.IsManagedExecution == true
            ? CoreBridge.PlanSessionBudget()
            : CoreBridge.PlanSessionBudget(textRuntimeSettings ?? _executor.GetSettings());
        var plan = CoreBridge.PlanSegments(source, budget.MaxSegmentChars, budget.MaxSegments);
        if (plan.RejectedReason is not null)
        {
            throw new InvalidOperationException(
                plan.RejectedReason == "oversized_code_block"
                    ? "内容里有一个超过单段预算的代码块，无法安全切分。请缩短该代码块后重试。"
                    : BuildSegmentBudgetMessage(budget.MaxSegments, budget.MaxSegmentChars));
        }

        var segments = plan.Mode == "segments"
            ? plan.Segments ?? [source]
            : new[] { source };
        // 同一会话所有分段共用同一锚点实例 —— 在途不变性由构造保证。
        var preferenceAnchor = promptSnapshot?.Anchor;

        // One request behaves exactly as before.
        if (segments.Count == 1)
        {
            session.Trace?.Mark(TracePoint.TransportSubmitted);
            var single = CreateTextStream(
                segments[0], sourceLang, targetLang, textRuntimeSettings, textApiKey,
                session.SessionId, epoch, preferenceAnchor, MaxTextSessionOutputBytes, cancellationToken, session.TextEngineProfile);
            onStreamStarted?.Invoke(single);
            return await PumpStreamAsync(
                single, session, epoch, startTimestampTicks, progress, onStageChanged,
                textPrefix: string.Empty, cancellationToken);
        }

        // Sequential segments under ONE deadline and cancellation token.
        using var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var deadline = segments.Count > 10
            ? TimeSpan.FromMinutes(Math.Clamp(segments.Count, 10, 25))
            : SessionDeadline;
        sessionCts.CancelAfter(deadline);

        var merged = new StringBuilder();
        long mergedBytes = 0;
        var explanations = new List<string>();
        var warnings = new List<string>();
        ulong networkMs = 0;
        TranslationResponse? lastSegment = null;

        for (var index = 0; index < segments.Count; index++)
        {
            sessionCts.Token.ThrowIfCancellationRequested();
            var segmentTicks = Stopwatch.GetTimestamp();
            var remainingOutputBytes = MaxTextSessionOutputBytes - mergedBytes;
            if (remainingOutputBytes <= 0)
            {
                warnings.Add(
                    $"本次翻译已达到 {MaxTextSessionOutputBytes / 1024 / 1024} MiB 输出上限；" +
                    $"已保留前 {index} 段，后续内容未继续请求。");
                throw new SegmentSessionException(
                    BuildSegmentResponse(merged, explanations, warnings, networkMs, session.TextEngineProfile, lastSegment, isPartial: true));
            }
            var streamSession = CreateTextStream(
                segments[index], sourceLang, targetLang, textRuntimeSettings, textApiKey,
                session.SessionId, epoch, preferenceAnchor, remainingOutputBytes, sessionCts.Token, session.TextEngineProfile);
            onStreamStarted?.Invoke(streamSession);
            session.Trace?.Mark(TracePoint.TransportSubmitted);

            TranslationResponse segmentResponse;
            try
            {
                segmentResponse = await PumpStreamAsync(
                    streamSession, session, epoch, segmentTicks, progress, onStageChanged,
                    textPrefix: merged.ToString(), sessionCts.Token);
            }
            catch (OperationCanceledException)
            {
                // Keep the current bounded fragment as well as earlier
                // completed segments. It remains visible but is never saved.
                session.TranslatedText = merged + streamSession.Buffer.GetAccumulatedText();
                if (!cancellationToken.IsCancellationRequested && sessionCts.IsCancellationRequested)
                    throw new TranslationErrorException(TranslationErrorKind.Timeout,
                        "翻译会话超过 10 分钟总时限，已停止。");
                throw;
            }
            catch (Exception)
            {
                // Completed fragments must remain visible as a Partial, never
                // vanish into a Failed-with-no-body state.
                var currentFragment = streamSession.Buffer.GetAccumulatedText();
                var visiblePartial = merged + currentFragment;
                session.TranslatedText = visiblePartial;
                if (visiblePartial.Length > 0)
                {
                    warnings.Add($"第 {index + 1} 段翻译失败，仅保留已返回片段。");
                    throw new SegmentSessionException(
                        BuildSegmentResponse(new StringBuilder(visiblePartial), explanations, warnings, networkMs, session.TextEngineProfile, lastSegment, isPartial: true));
                }
                throw;
            }

            lastSegment = segmentResponse;
            var result = segmentResponse.Result;
            networkMs += segmentResponse.ElapsedMs;
            var segmentIncomplete =
                result.IsPartial || string.IsNullOrWhiteSpace(result.TranslatedText);
            if (segmentIncomplete)
            {
                warnings.Add($"第 {index + 1} 段未完整返回。");
            }
            if (!string.IsNullOrWhiteSpace(result.Explanation))
            {
                explanations.Add(result.Explanation.Trim());
            }
            warnings.AddRange(result.Warnings);

            var segmentText = !string.IsNullOrWhiteSpace(result.TranslatedText)
                ? result.TranslatedText
                : streamSession.Buffer.GetAccumulatedText();
            var segmentBytes = Encoding.UTF8.GetByteCount(segmentText);
            if (segmentBytes > MaxTextSessionOutputBytes - mergedBytes)
            {
                warnings.Add(
                    $"第 {index + 1} 段输出使本次翻译超过 {MaxTextSessionOutputBytes / 1024 / 1024} MiB 上限；" +
                    $"已保留前 {index} 段，后续内容未继续请求。");
                session.TranslatedText = merged.ToString();
                throw new SegmentSessionException(
                    BuildSegmentResponse(merged, explanations, warnings, networkMs, session.TextEngineProfile, lastSegment, isPartial: true));
            }
            merged.Append(segmentText);
            mergedBytes += segmentBytes;
            session.TranslatedText = merged.ToString();

            // A visibly incomplete segment ends the session as Partial: the
            // following segments would glue onto an unreliable fragment.
            if (segmentIncomplete)
            {
                throw new SegmentSessionException(
                    BuildSegmentResponse(merged, explanations, warnings, networkMs, session.TextEngineProfile, lastSegment, isPartial: true));
            }
        }

        return BuildSegmentResponse(merged, explanations, warnings, networkMs, session.TextEngineProfile, lastSegment);
    }

    private TranslationStreamSession CreateTextStream(
        string segment,
        string sourceLang,
        string targetLang,
        ProviderSettings? textRuntimeSettings,
        string? textApiKey,
        string sessionId,
        long epoch,
        PromptAnchorSnapshot? preferenceAnchor,
        long maxResponseBytes,
        CancellationToken cancellationToken,
        ProviderProfile? engineProfile)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (engineProfile?.ExecutionFacts.IsManagedExecution == true)
            return AiConnections.CliTranslationExecutor.Stream(engineProfile, segment, sourceLang, targetLang, preferenceAnchor, cancellationToken, maxResponseBytes);
        if (textRuntimeSettings is not null &&
            (textRuntimeSettings.TextIsConfigured || textRuntimeSettings.TargetsLocalRuntime))
        {
            return _executor.StreamTextDraft(
                textRuntimeSettings,
                textApiKey ?? string.Empty,
                segment,
                sourceLang,
                targetLang,
                sessionId,
                epoch,
                cancellationToken,
                preferenceAnchor,
                maxResponseBytes);
        }
        return _executor.StreamText(
            textApiKey,
            segment,
            sourceLang,
            targetLang,
            sessionId,
            epoch,
            cancellationToken,
            preferenceAnchor,
            maxResponseBytes);
    }

    private static TranslationResponse BuildSegmentResponse(
        StringBuilder merged,
        IReadOnlyList<string> explanations,
        IReadOnlyList<string> warnings,
        ulong networkMs,
        ProviderProfile? engineProfile = null,
        TranslationResponse? lastSegment = null,
        bool isPartial = false) =>
        new(
            new TranslationResult(
                TranslatedText: merged.ToString(),
                Transcription: string.Empty,
                Explanation: string.Join("\n\n", explanations),
                ProtectedTerms: [],
                Warnings: warnings,
                IsPartial: isPartial),
            engineProfile?.ExecutionFacts.IsCliExecution == true ? null : new ProviderDiagnostics(
                RequestId: lastSegment?.Diagnostics?.RequestId ?? "segmented",
                ProviderType: lastSegment?.Diagnostics?.ProviderType ?? ProviderType.OpenAiCompatible,
                Endpoint: lastSegment?.Diagnostics?.Endpoint ?? string.Empty,
                Attempts: lastSegment?.Diagnostics?.Attempts ?? 1,
                StatusCode: lastSegment?.Diagnostics?.StatusCode ?? 200,
                ElapsedMs: networkMs,
                ResponseHeadersMs: lastSegment?.Diagnostics?.ResponseHeadersMs ?? 0,
                FirstWireEventMs: lastSegment?.Diagnostics?.FirstWireEventMs,
                FirstDeltaMs: lastSegment?.Diagnostics?.FirstDeltaMs,
                RetryDelayMs: lastSegment?.Diagnostics?.RetryDelayMs ?? 0),
            engineProfile?.Name,
            engineProfile?.ExecutionFacts.IsCliExecution == true
                // T9.33：按真实终态判定（非 partial 且正文非空），不再用
                // 「警告数=0」的旧语义——中性警告不等于未完成。
                ? new CliBackendDiagnostics(engineProfile.ExecutionKind, engineProfile.CliConnection?.ModelId, engineProfile.CliConnection?.ExpectedVersion, networkMs,
                    !isPartial && !string.IsNullOrWhiteSpace(merged.ToString()))
                : null);

    /// <summary>
    /// Some segments completed and one failed or returned incomplete: the
    /// fragments travel back to <see cref="ApplyFinalResponse"/> inside this
    /// response so they surface as Partial (visible, never persisted) instead
    /// of a body-less Failed.
    /// </summary>
    private sealed class SegmentSessionException(TranslationResponse partialResponse)
        : Exception("会话分段翻译未全部完成。")
    {
        public TranslationResponse PartialResponse { get; } = partialResponse;
    }

    private static async Task<TranslationResponse> PumpStreamAsync(
        TranslationStreamSession streamSession,
        TranslationSession session,
        long epoch,
        long startTimestampTicks,
        IProgress<TranslationStreamUpdate>? progress,
        Action<TranslationSessionStage>? onStageChanged,
        string textPrefix,
        CancellationToken cancellationToken)
    {
        var buffer = streamSession.Buffer;
        var completion = streamSession.Completion;

        var prefixLen = textPrefix.Length;

        try
        {
            while (!completion.IsCompleted)
            {
                if (cancellationToken.IsCancellationRequested) break;
                if (buffer.TryDrainIncremental(out var delta, out var startOffset, out var totalChars) && !string.IsNullOrEmpty(delta))
                {
                    if (session.Stage != TranslationSessionStage.Streaming)
                    {
                        session.Stage = TranslationSessionStage.Streaming;
                        // C10 结构化时间点：会话首个可见 delta 距请求起点的毫秒数。
                        // 只在仍为 0 时写（多段会话的后续分段不覆盖首段记录）。
                        if (session.Timing.FirstDeltaMs == 0)
                        {
                            session.Timing = session.Timing with
                            {
                                FirstDeltaMs = (ulong)Stopwatch.GetElapsedTime(startTimestampTicks).TotalMilliseconds,
                            };
                        }
                        // P02：同一事实的时间线点——泵排空出的首段「可见」delta
                        // （reasoning/usage 不算）。与 FirstDeltaMs 同源，但以
                        // 交互起点（热键/托盘）为原点，而非请求起点。
                        session.Trace?.Mark(TracePoint.FirstVisibleDeltaBuffered);
                        onStageChanged?.Invoke(session.Stage);
                    }
                    progress?.Report(TranslationStreamUpdate.CreateIncremental(
                        sessionId: session.SessionId,
                        epoch: epoch,
                        delta: delta,
                        deltaStartOffset: prefixLen + startOffset,
                        accumulatedCharCount: prefixLen + totalChars,
                        snapshotFactory: () => textPrefix + buffer.GetAccumulatedPrefix(totalChars),
                        ttft: buffer.GetTtft(startTimestampTicks),
                        isPartial: true));
                }

                var delayTask = Task.Delay(40, cancellationToken);
                var finished = await Task.WhenAny(completion, delayTask);
                if (finished == completion)
                {
                    break;
                }
                if (cancellationToken.IsCancellationRequested) break;
            }
            // Allow one bounded abort tick to retain an already-arriving final,
            // but never emit late deltas or wait indefinitely for ignored aborts.
            if (cancellationToken.IsCancellationRequested)
            {
                session.TranslatedText = textPrefix + buffer.GetAccumulatedText();
                if (!completion.IsCompleted) await Task.WhenAny(completion, Task.Delay(40));
                if (completion.IsCompletedSuccessfully)
                {
                    session.TranslatedText = textPrefix + completion.Result.Result.TranslatedText;
                }
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (buffer.TryDrainIncremental(out var finalDelta, out var finalOffset, out var finalTotal) && !string.IsNullOrEmpty(finalDelta))
            {
                if (session.Stage != TranslationSessionStage.Streaming)
                {
                    session.Stage = TranslationSessionStage.Streaming;
                    onStageChanged?.Invoke(session.Stage);
                }
                // 快速完成的会话在首轮轮询前就已完成：最终排空里的 delta 同样
                // 是「可见的首 delta」，FirstDeltaMs 不得漏记。
                if (session.Timing.FirstDeltaMs == 0)
                {
                    session.Timing = session.Timing with
                    {
                        FirstDeltaMs = (ulong)Stopwatch.GetElapsedTime(startTimestampTicks).TotalMilliseconds,
                    };
                }
                session.Trace?.Mark(TracePoint.FirstVisibleDeltaBuffered);
                progress?.Report(TranslationStreamUpdate.CreateIncremental(
                    sessionId: session.SessionId,
                    epoch: epoch,
                    delta: finalDelta,
                    deltaStartOffset: prefixLen + finalOffset,
                    accumulatedCharCount: prefixLen + finalTotal,
                    snapshotFactory: () => textPrefix + buffer.GetAccumulatedPrefix(finalTotal),
                    ttft: buffer.GetTtft(startTimestampTicks),
                    isPartial: true));
            }

            return await completion.WaitAsync(cancellationToken);
        }
        catch when (!cancellationToken.IsCancellationRequested)
        {
            session.TranslatedText = textPrefix + buffer.GetAccumulatedText();
            throw;
        }
    }

    private void ApplyFinalResponse(
        TranslationSession session,
        TranslationResponse response,
        TranslationInputSource sourceKind,
        long epoch,
        IProgress<TranslationStreamUpdate>? progress,
        Action<TranslationSessionStage>? onStageChanged,
        ulong networkElapsedMs,
        Stopwatch totalStopwatch,
        ulong ocrElapsedMs = 0,
        ulong routingElapsedMs = 0,
        CancellationToken cancellationToken = default) =>
        ApplyFinalResponseCore(
            session, response, sourceKind, epoch, progress, onStageChanged,
            networkElapsedMs, totalStopwatch, ocrElapsedMs, routingElapsedMs,
            cancellationToken, deferHistoryWrite: false);

    private void ApplyFinalResponseCore(
        TranslationSession session,
        TranslationResponse response,
        TranslationInputSource sourceKind,
        long epoch,
        IProgress<TranslationStreamUpdate>? progress,
        Action<TranslationSessionStage>? onStageChanged,
        ulong networkElapsedMs,
        Stopwatch totalStopwatch,
        ulong ocrElapsedMs,
        ulong routingElapsedMs,
        CancellationToken cancellationToken,
        bool deferHistoryWrite)
    {
        session.Stage = TranslationSessionStage.Finalizing;
        onStageChanged?.Invoke(session.Stage);

        // A final that arrives after the user cancelled (an executor may
        // return a complete response instead of throwing) is NOT a completion:
        // the text stays visible but the session lands on Cancelled and
        // nothing persists (T19/F03).
        if (cancellationToken.IsCancellationRequested)
        {
            // Populate text so partially-streamed content is replaced with the
            // complete response — the user can still read and copy it.
            session.TranslatedText = response.Result.TranslatedText;
            session.Stage = TranslationSessionStage.Cancelled;
            session.Error = new TranslationError(
                TranslationErrorKind.Cancelled,
                "翻译请求已取消。");
            onStageChanged?.Invoke(session.Stage);
            return; // WriteHistoryOnce is never reached → nothing persists.
        }

        session.TranslatedText = response.Result.TranslatedText;
        if (!string.IsNullOrEmpty(response.Result.Transcription))
        {
            session.Transcription = response.Result.Transcription;
        }
        if (string.IsNullOrEmpty(session.SourceText) && !string.IsNullOrEmpty(session.Transcription))
        {
            session.SourceText = session.Transcription;
        }

        session.Explanation = response.Result.Explanation;
        session.Phonetic = response.Result.Phonetic;
        session.ProtectedTerms = response.Result.ProtectedTerms;
        var qualityWarning = TranslationQuality.Check(
            session.SourceText, response.Result.TranslatedText, session.SourceLanguage, session.TargetLanguage);
        session.Warnings = qualityWarning is null
            ? response.Result.Warnings
            : [.. response.Result.Warnings, qualityWarning];

        // Executors set IsPartial for truncation or token-integrity loss.
        // Metadata/transport advisories alone do not make complete text partial.
        var incomplete =
            response.Result.IsPartial ||
            string.IsNullOrWhiteSpace(response.Result.TranslatedText);
        session.Stage = incomplete
            ? TranslationSessionStage.Partial
            : TranslationSessionStage.Completed;

        totalStopwatch.Stop();
        if (session.Trace is { } trace)
        {
            RecordResponseDiagnostics(trace, session.TextEngineProfile, response);
        }
        var effectiveFirstDeltaMs = session.Timing.FirstDeltaMs > 0
            ? session.Timing.FirstDeltaMs
            : (response.Diagnostics?.FirstDeltaMs ?? 0);
        session.Timing = new TranslationSessionTiming(
            OcrElapsedMs: ocrElapsedMs,
            RoutingElapsedMs: routingElapsedMs,
            NetworkElapsedMs: networkElapsedMs > 0 ? networkElapsedMs : response.ElapsedMs,
            TotalElapsedMs: (ulong)totalStopwatch.ElapsedMilliseconds,
            // C10：泵/面板已盖的章节戳不可被终态构造抹掉——原样携带。
            SelectionReadMs: session.Timing.SelectionReadMs,
            FirstDeltaMs: effectiveFirstDeltaMs,
            PaintedLagMs: session.Timing.PaintedLagMs);
        session.CompletedAt = DateTimeOffset.UtcNow;

        onStageChanged?.Invoke(session.Stage);

        if (!deferHistoryWrite)
        {
            WriteHistoryOnce(session, sourceKind);
        }
    }

    internal static void RecordResponseDiagnostics(
        InteractionTrace trace,
        ProviderProfile? profile,
        TranslationResponse response)
    {
        if (response.Diagnostics is { } diagnostics)
        {
            if (diagnostics.ResponseHeadersMs > 0)
            {
                trace.RecordExternalPhaseMs(nameof(TracePoint.ResponseHeaders), diagnostics.ResponseHeadersMs);
            }
            if (diagnostics.FirstWireEventMs is { } firstWireMs)
            {
                trace.RecordExternalPhaseMs(nameof(TracePoint.FirstWireEvent), firstWireMs);
            }
            if (diagnostics.FirstDeltaMs is { } firstDeltaMs)
            {
                trace.RecordExternalPhaseMs("RustFirstDelta", firstDeltaMs);
            }
            if (diagnostics.RetryDelayMs > 0)
            {
                trace.RecordExternalPhaseMs("RustRetryDelay", diagnostics.RetryDelayMs);
            }
            trace.RecordExternalPhaseMs("RustElapsed", diagnostics.ElapsedMs);
            trace.RecordExternalPhaseMs("RustAttempts", diagnostics.Attempts);

            trace.RecordMetadata("protocol", GenerationCapabilityCoordinator.DescribeProtocolName(
                diagnostics.ProviderType, profile?.ResolvedExecutionKind ?? AiConnections.EngineExecutionKind.NativeApi));
            if (!string.IsNullOrWhiteSpace(diagnostics.ModelId))
            {
                trace.RecordMetadata("model", diagnostics.ModelId);
            }
            trace.RecordMetadata("finishReason", diagnostics.FinishReason);
            trace.RecordMetadata("effectiveReasoning", diagnostics.EffectiveReasoning);
            trace.RecordMetadata("upstreamConfirmed", diagnostics.UpstreamConfirmed ? "true" : "false");
            trace.RecordMetadata("hasBody", diagnostics.HasResponseBody ? "true" : "false");
            if (diagnostics.StatusCode > 0)
            {
                trace.RecordMetadata("statusCode", diagnostics.StatusCode.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
        }
        if (response.CliDiagnostics is { } cliDiag)
        {
            if (cliDiag.RequestPreparationMs is { } prepMs)
            {
                trace.RecordExternalPhaseMs("CliPreparationMs", prepMs);
            }
            if (cliDiag.FirstProtocolDeltaMs is { } firstCliDelta)
            {
                trace.RecordExternalPhaseMs("CliFirstDeltaMs", firstCliDelta);
            }
            if (cliDiag.TurnElapsedMs is { } turnMs)
            {
                trace.RecordExternalPhaseMs("CliTurnElapsedMs", turnMs);
            }
            trace.RecordMetadata("protocol", GenerationCapabilityCoordinator.DescribeProtocolName(
                ProviderType.OpenAiResponses, profile?.ResolvedExecutionKind ?? AiConnections.EngineExecutionKind.CodexAppServer));
            trace.RecordMetadata("model", cliDiag.ModelId);
            trace.RecordMetadata("finishReason", cliDiag.FinishReason);
            trace.RecordMetadata("effectiveReasoning", cliDiag.EffectiveReasoning);
            if (cliDiag.UpstreamConfirmed is { } confirmed)
            {
                trace.RecordMetadata("upstreamConfirmed", confirmed ? "true" : "false");
            }
            if (cliDiag.HasResponseBody is { } hasBody)
            {
                trace.RecordMetadata("hasBody", hasBody ? "true" : "false");
            }
        }
        else if (response.DirectDiagnostics is { } directDiag)
        {
            if (directDiag.PreparationMs is { } prepMs)
            {
                trace.RecordExternalPhaseMs("DirectPreparationMs", prepMs);
            }
            if (directDiag.FirstProtocolDeltaMs is { } firstDirectDelta)
            {
                trace.RecordExternalPhaseMs("DirectFirstDeltaMs", firstDirectDelta);
            }
            trace.RecordMetadata("protocol", GenerationCapabilityCoordinator.DescribeProtocolName(
                ProviderType.OpenAiResponses, AiConnections.EngineExecutionKind.ChatGptDirect));
            trace.RecordMetadata("model", directDiag.ModelId);
            trace.RecordMetadata("finishReason", directDiag.FinishReason);
            trace.RecordMetadata("effectiveReasoning", directDiag.EffectiveReasoning);
            trace.RecordMetadata("upstreamConfirmed", directDiag.UpstreamConfirmed ? "true" : "false");
            trace.RecordMetadata("hasBody", directDiag.HasResponseBody ? "true" : "false");
        }
    }

    private void WriteHistoryOnce(TranslationSession session, TranslationInputSource sourceKind)
    {
        // Only complete, nonempty, manually-confirmed content enters history, once per session.
        if (session.AutoTriggered || !session.IsCleanCompletion || _history is null || session.HistoryCommitted)
        {
            return;
        }

        if (sourceKind == TranslationInputSource.Screenshot && string.IsNullOrWhiteSpace(session.SourceText))
        {
            return;
        }

        var shellSettings = _settingsService?.GetShellSettings() ?? ShellSettingsStore.Load();
        var kindLabel = sourceKind switch
        {
            TranslationInputSource.Selection => "划词",
            TranslationInputSource.Screenshot => "截图",
            TranslationInputSource.QuickSearch => "查词",
            _ => "输入",
        };
        var entry = new TranslationHistoryEntry(
            Guid.NewGuid(),
            DateTimeOffset.UtcNow,
            kindLabel,
            session.SourceText,
            session.TranslatedText,
            session.Explanation,
            session.ProtectedTerms,
            session.SourceLanguage,
            session.TargetLanguage,
            session.PromptTemplateId,
            session.PromptTemplateName,
            session.PromptTemplateRevision,
            ResolveHistoryEngineName(session));
        var addResult = _history.TryAdd(entry, shellSettings.HistoryEnabled);
        // "Committed" means the store actually accepted the entry — a failed
        // write must not let the session claim a save that never happened.
        if (addResult == HistoryAddResult.Stored)
        {
            session.HistoryCommitted = true;
        }
        else if (addResult == HistoryAddResult.Failed)
        {
            session.Warnings = [.. session.Warnings, "译文未保存到本机历史：写入失败。"];
        }
    }

    private static string? ResolveHistoryEngineName(TranslationSession session)
    {
        if (!string.IsNullOrWhiteSpace(session.PipelineLabel))
        {
            return session.PipelineLabel.Trim();
        }
        if (session.TextEngineProfile is { Name.Length: > 0 } profile)
        {
            return TextRouteMenu.ShortName(profile);
        }
        return null;
    }

    private static bool SessionHasConfiguredProvider(TranslationSession session) =>
        session.TextEngineProfile is not null ||
        session.PipelineKind is TranslationPipelineKind.UserProvider
            or TranslationPipelineKind.LocalModel
            or TranslationPipelineKind.VisionDirect
            or TranslationPipelineKind.OcrUserText;

    private static bool IsSameNonChinesePair(string sourceLang, string targetLang)
    {
        var normSrc = LanguageCatalog.Normalize(sourceLang);
        var normDst = LanguageCatalog.Normalize(targetLang);
        var isChineseConversion = normSrc == "zh-CN" && normDst == "zh-TW" ||
                                  normSrc == "zh-TW" && normDst == "zh-CN";
        return normSrc != LanguageCatalog.Auto && normSrc == normDst && !isChineseConversion;
    }

    private static bool CanAutoFallbackToVision(
        ProviderSettings settings,
        ProviderRoute? visionRoute,
        ProviderSettings? visionRuntimeSettings)
    {
        if (settings.Mode != TranslationMode.Auto ||
            visionRoute is null ||
            visionRuntimeSettings is null ||
            settings.SafeDevMode ||
            !settings.NetworkEnabled)
        {
            return false;
        }
        var endpointClass = ProviderSettings.ClassifyEndpoint(visionRoute.Profile.ApiBaseUrl);
        return endpointClass switch
        {
            EndpointClass.Loopback => true,
            EndpointClass.PrivateNetwork => visionRoute.Profile.AllowLanEndpoints && settings.AllowImageUploadInAuto,
            _ => settings.AllowImageUploadInAuto,
        };
    }

    private async Task<(TranslationResponse Response, ulong NetworkElapsedMs, string PipelineLabel, bool ImageSent, bool ImageLeftDevice)> ExecuteVisionDirectAsync(
        TranslationSession session,
        ProviderRoute visionRoute,
        ProviderSettings visionRuntimeSettings,
        string? visionApiKey,
        byte[] imageBytes,
        string sourceLang,
        string targetLang,
        long epoch,
        IProgress<TranslationStreamUpdate>? progress,
        Action<TranslationSessionStage>? onStageChanged,
        CancellationToken cancellationToken,
        Action<TranslationStreamSession>? onStreamStarted = null)
    {
        var promptSnapshot = AttachPromptTemplateSnapshot(session, sourceLang, targetLang);
        session.Trace?.Mark(TracePoint.PromptPrepared);
        var anchor = promptSnapshot?.Anchor;
        var styleName = anchor is not null && !string.IsNullOrWhiteSpace(promptSnapshot?.Name)
            ? promptSnapshot.Name
            : null;
        var promptTemplate = anchor?.Preference;

        var visionStreamSession = _executor.StreamVisionDraft(
            visionRuntimeSettings,
            string.Empty,
            visionApiKey ?? string.Empty,
            imageBytes,
            sourceLang,
            targetLang,
            session.SessionId,
            epoch,
            cancellationToken,
            style: styleName,
            promptTemplate: promptTemplate,
            preferenceNote: null);
        onStreamStarted?.Invoke(visionStreamSession);

        session.PipelineKind = TranslationPipelineKind.VisionDirect;
        session.TextExecutor = TranslationTextExecutor.None;
        session.PromptSupport = anchor is not null
            ? TranslationPromptSupport.Applied
            : TranslationPromptSupport.NotApplicable;

        var startTicks = Stopwatch.GetTimestamp();
        var netStopwatch = Stopwatch.StartNew();
        var response = await PumpStreamAsync(
            visionStreamSession,
            session,
            epoch,
            startTicks,
            progress,
            onStageChanged,
            textPrefix: string.Empty,
            cancellationToken);
        netStopwatch.Stop();

        var actualVisionLabel = ResolveVisionEngineLabel(visionRoute, visionRuntimeSettings);

        return (
            response,
            (ulong)netStopwatch.ElapsedMilliseconds,
            EngineWording.VisionPipelineLabel(actualVisionLabel),
            ImageSent: true,
            ImageLeftDevice: !visionRuntimeSettings.TargetsLocalRuntime);
    }

    private static string ResolveVisionEngineLabel(ProviderRoute visionRoute, ProviderSettings visionRuntimeSettings)
    {
        var name = TextRouteMenu.ShortName(visionRoute.Profile);
        if (!string.IsNullOrWhiteSpace(name))
        {
            return name;
        }
        return visionRuntimeSettings.TargetsLocalRuntime ? "本地视觉模型" : "视觉模型";
    }

    private static string ResolveTextEngineLabel(
        TranslationSession session,
        ProviderRoute? textRoute,
        ProviderSettings? textRuntimeSettings,
        ProviderSettings settings,
        TranslationResponse response)
    {
        if (!string.IsNullOrWhiteSpace(response.OverrideEngineLabel))
        {
            return response.OverrideEngineLabel;
        }
        if (textRoute?.Profile is { } activeProfile)
        {
            return TextRouteMenu.ShortName(activeProfile);
        }
        if (textRuntimeSettings?.TargetsLocalRuntime ?? settings.TargetsLocalRuntime)
        {
            return EngineWording.LocalModelName;
        }
        if (session.TextExecutor == TranslationTextExecutor.FreeEngine)
        {
            return EngineWording.ActiveFreeEngineName();
        }
        return DescribeProvider(textRuntimeSettings?.ProviderType ?? settings.ProviderType);
    }

    private static string DescribeProvider(ProviderType providerType) => providerType switch
    {
        ProviderType.OpenAiCompatible => "OpenAI 兼容服务",
        ProviderType.OpenAiResponses => "OpenAI 服务",
        ProviderType.AnthropicMessages => "Anthropic 服务",
        ProviderType.GeminiGenerateContent => "Gemini 服务",
        _ => providerType.ToString(),
    };

    internal static TranslationError ClassifyException(Exception ex) =>
        ClassifySessionException(ex, hasConfiguredProvider: false);

    private static TranslationError ClassifySessionException(Exception ex, bool hasConfiguredProvider)
    {
        var msg = ex.Message;
        if (ex is TranslationErrorException typedFailure)
        {
            return typedFailure.Kind switch
            {
                TranslationErrorKind.Cancelled => new(TranslationErrorKind.Cancelled, msg),
                TranslationErrorKind.Configuration => new(TranslationErrorKind.Configuration, msg,
                    "请在「设置 → 服务」检查当前引擎或接口配置。"),
                TranslationErrorKind.SameLanguagePair => new(TranslationErrorKind.SameLanguagePair, msg,
                    "请更换源语言或目标语言。"),
                TranslationErrorKind.OcrFailed => new(TranslationErrorKind.OcrFailed, msg,
                    "请框选更清晰的高对比度文字区域。"),
                TranslationErrorKind.EmptyInput => new(TranslationErrorKind.EmptyInput, msg,
                    "请输入或选择要翻译的文字。"),
                TranslationErrorKind.Sensitive => new(TranslationErrorKind.Sensitive, msg,
                    "已拦截疑似敏感内容，请确认后重试。"),
                TranslationErrorKind.Timeout => new(TranslationErrorKind.Timeout, msg,
                    "请检查连接状态后重试。", IsTransient: true),
                TranslationErrorKind.Transport => new(TranslationErrorKind.Transport, msg,
                    "请检查本机网络连接或代理后重试。", IsTransient: true),
                TranslationErrorKind.NetworkDisabled => new(TranslationErrorKind.NetworkDisabled, msg,
                    SuggestForNetworkDisabled(msg)),
                TranslationErrorKind.OfflineOnly => new(TranslationErrorKind.OfflineOnly, msg,
                    "可在设置中关闭安全离线模式或配置本地模型服务。"),
                TranslationErrorKind.RateLimited => new(TranslationErrorKind.RateLimited, msg,
                    "请稍候重试，或在设置中配置独立 API Key。", IsTransient: true),
                TranslationErrorKind.Unauthorized => new(TranslationErrorKind.Unauthorized, msg,
                    "请检查 API Key 是否正确或已过期。"),
                TranslationErrorKind.ServerError => new(TranslationErrorKind.ServerError, msg,
                    "上游模型服务返回异常或流式响应中断，请稍后重试，或在「设置 → 服务」切换备用引擎/模型。", IsTransient: true),
                TranslationErrorKind.ParseError => new(TranslationErrorKind.ParseError, msg,
                    hasConfiguredProvider
                        ? "上游服务返回了无法解析的数据格式，请检查 Base URL、接口路径与模型名称是否匹配对应协议，或稍后重试。"
                        : "服务返回了无法解析的响应，请稍候重试，或在设置中配置自己的模型服务。"),
                _ => new(TranslationErrorKind.Unknown, msg, "请检查网络或服务配置后重试。"),
            };
        }
        if (ex is FreeTranslateException freeFailure)
        {
            return freeFailure.Kind switch
            {
                FreeTranslateFailureKind.Configuration => new TranslationError(
                    TranslationErrorKind.Configuration, msg,
                    "请在「设置 → 服务」开启可用公共翻译线路或配置 AI 引擎。"),
                FreeTranslateFailureKind.RateLimited => new TranslationError(
                    TranslationErrorKind.RateLimited, msg,
                    "请稍候重试，或在设置中配置自己的模型服务。", IsTransient: true),
                FreeTranslateFailureKind.Unauthorized => new TranslationError(
                    TranslationErrorKind.Unknown, msg,
                    "内置免费引擎无需 API Key；请稍后重试，或在设置中配置自己的模型服务。"),
                FreeTranslateFailureKind.NetworkOrTimeout => new TranslationError(
                    msg.Contains("超过", StringComparison.Ordinal) ||
                    msg.Contains("timed out", StringComparison.OrdinalIgnoreCase)
                        ? TranslationErrorKind.Timeout
                        : TranslationErrorKind.Transport,
                    msg,
                    "请检查本机网络连接或代理后重试。",
                    IsTransient: true),
                FreeTranslateFailureKind.LongContent => new TranslationError(
                    TranslationErrorKind.InputTooLong, msg,
                    "请缩短内容，或在设置中配置自己的模型服务。"),
                FreeTranslateFailureKind.Unparsable => new TranslationError(
                    TranslationErrorKind.ParseError, msg,
                    "请稍候重试，或在设置中配置自己的模型服务。"),
                _ => new TranslationError(TranslationErrorKind.Unknown, msg,
                    "请稍后重试，或在设置中配置自己的模型服务。"),
            };
        }
        if (msg.Contains("429") || msg.Contains("限流") || msg.Contains("rate", StringComparison.OrdinalIgnoreCase))
        {
            return new TranslationError(TranslationErrorKind.RateLimited, msg,
                "请稍候重试，或在设置中配置独立 API Key。", IsTransient: true);
        }
        if (msg.Contains("401") || msg.Contains("403") || msg.Contains("Unauthorized"))
        {
            return new TranslationError(TranslationErrorKind.Unauthorized, msg,
                "请检查 API Key 是否正确或已过期。");
        }
        if (msg.Contains("OCR"))
        {
            return new TranslationError(TranslationErrorKind.OcrFailed, msg,
                "请框选更清晰的高对比度文字区域。");
        }
        return new TranslationError(TranslationErrorKind.Unknown, msg,
            "请检查网络或服务配置后重试。");
    }

    private static string SuggestForNetworkDisabled(string msg)
    {
        if (msg.Contains("局域网", StringComparison.Ordinal) ||
            msg.Contains("LAN", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("private", StringComparison.OrdinalIgnoreCase))
        {
            return "请在「设置 → 服务」为该引擎开启「允许局域网请求」权限，或改用本机/已授权服务。";
        }
        if (msg.Contains("上传", StringComparison.Ordinal) ||
            msg.Contains("截图", StringComparison.Ordinal) ||
            msg.Contains("image", StringComparison.OrdinalIgnoreCase))
        {
            return "请在「设置 → 隐私与数据」开启截图上传授权，或改用本地 OCR / 本机视觉模型。";
        }
        return "请在「设置 → 隐私与数据」开启允许连接云端服务，或在「设置 → 服务」配置本地模型。";
    }
}
