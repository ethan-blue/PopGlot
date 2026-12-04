using System.Diagnostics;

namespace PopGlot.Windows.Services;

internal sealed partial class TranslationCoordinator
{
    private static readonly SemaphoreSlim ComparisonTransportGate =
        new(ComparisonSettings.MaxEngines, ComparisonSettings.MaxEngines);

    internal static int AvailableComparisonSlotsForTest => ComparisonTransportGate.CurrentCount;
    internal TimeSpan ComparisonQueueTimeout { get; init; } = TimeSpan.FromSeconds(30);

    internal IReadOnlyList<ComparisonRouteSnapshot> ResolveComparisonRoutes(
        ComparisonSettings? explicitSettings = null)
    {
        var settings = _executor.GetSettings();
        var shell = _settingsService?.GetShellSettings() ?? _executor.LoadShellSettings();
        var comparison = ComparisonSettings.NormalizeOrEmpty(explicitSettings ?? shell.TranslationComparison);
        var entries = comparison.Engines ?? [];
        if (entries.Count == 0)
        {
            return [];
        }

        var customApis = _executor.LoadCustomApis();
        var candidates = new List<(
            ComparisonRouteSnapshot Snapshot,
            string BaseLabel,
            string? ModelOrHostHint,
            string? FullProfileName)>(entries.Count);

        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            switch (entry.Kind)
            {
                case ComparisonEngineKind.Profile:
                {
                    var res = _executor.ResolveComparisonProfileById(entry.Id);
                    if (res.IsMissing || res.Route is null)
                    {
                        candidates.Add((
                            new ComparisonRouteSnapshot(
                                Index: i,
                                Reference: entry,
                                DisplayName: "已移除服务",
                                FullName: $"已移除的 AI 服务 ({entry.Id})",
                                ShortDetail: "服务已不存在",
                                IsMissing: true,
                                IsDisabled: false,
                                SupportsSummary: false,
                                BlockError: new TranslationError(
                                    TranslationErrorKind.Configuration,
                                    "该 AI 引擎已不存在或已被删除。",
                                    "可在「设置 → 服务 → 多引擎对比」中移除或重新选择。")),
                            BaseLabel: "已移除服务",
                            ModelOrHostHint: null,
                            FullProfileName: null));
                        continue;
                    }

                    var profile = res.Route.Profile.Clone();
                    var credTarget = res.Route.CredentialTarget;
                    var baseLabel = TextRouteMenu.ShortName(profile);
                    var model = GetSummaryModel(profile, settings);
                    var compactModel = TextRouteMenu.CompactModelName(model);
                    var fullName = string.IsNullOrWhiteSpace(model)
                        ? profile.Name
                        : $"{profile.Name} · {model}";

                    TranslationError? blockError = null;
                    if (res.IsDisabled)
                    {
                        blockError = new TranslationError(
                            TranslationErrorKind.Configuration,
                            res.NotReadyReason ?? $"「{profile.Name}」已在设置中停用。",
                            "可在「设置 → 服务」重新启用，或将其移出多引擎对比组。");
                    }
                    else if (!string.IsNullOrWhiteSpace(res.NotReadyReason))
                    {
                        blockError = new TranslationError(
                            TranslationErrorKind.Configuration,
                            $"「{profile.Name}」尚未就绪：{res.NotReadyReason}。",
                            "可在「设置 → 服务」补全模型、地址或密钥后再试。");
                    }
                    else
                    {
                        var runtimeSettings = profile.ToProviderSettings(settings) with
                        {
                            AllowLanEndpoints = profile.AllowLanEndpoints,
                        };
                        var apiKey = profile.ExecutionFacts.IsManagedExecution
                            ? null
                            : _executor.LoadApiKey(credTarget);
                        var capability = ResolveTextRouteCapability(runtimeSettings, apiKey, settings, profile);
                        if (capability.ConfiguredButUnsupported)
                        {
                            blockError = new TranslationError(
                                TranslationErrorKind.Configuration,
                                capability.UnsupportedReasonZh ?? "该引擎后端当前不可用。",
                                "可在设置中改用 API 引擎，或等待工具连接完成。");
                        }
                        else if ((settings.SafeDevMode || !settings.NetworkEnabled) && !capability.IsLocal)
                        {
                            blockError = new TranslationError(
                                TranslationErrorKind.OfflineOnly,
                                "已开启安全离线模式或网络已关闭；未发送任何出网请求。",
                                "可在设置中配置本地模型 (如 Ollama/LM Studio)，或开启网络。");
                        }
                        else if (profile.ResolvedExecutionKind == AiConnections.EngineExecutionKind.NativeApi &&
                                 ProviderSettings.ClassifyEndpoint(profile.ApiBaseUrl) == EndpointClass.PrivateNetwork &&
                                 !(profile.AllowLanEndpoints || settings.AllowLanEndpoints))
                        {
                            blockError = new TranslationError(
                                TranslationErrorKind.Configuration,
                                $"「{profile.Name}」使用局域网地址，但尚未开启「允许局域网请求」。",
                                "可在「设置 → 服务」为该引擎开启局域网访问权限。");
                        }
                    }

                    candidates.Add((
                        new ComparisonRouteSnapshot(
                            Index: i,
                            Reference: entry,
                            DisplayName: baseLabel,
                            FullName: fullName,
                            ShortDetail: model,
                            IsMissing: false,
                            IsDisabled: res.IsDisabled,
                            SupportsSummary: blockError is null && profile.SupportsText,
                            Profile: profile,
                            CredentialTarget: credTarget,
                            BlockError: blockError,
                            OutboundPossible: !profile.ToProviderSettings(settings).TargetsLocalRuntime),
                        BaseLabel: baseLabel,
                        ModelOrHostHint: string.IsNullOrWhiteSpace(compactModel) ? null : compactModel,
                        FullProfileName: profile.Name));
                    break;
                }

                case ComparisonEngineKind.FreeProvider:
                {
                    if (!Enum.TryParse<FreeEngineProvider>(entry.Id, ignoreCase: true, out var provider) ||
                        !ComparisonEngineRef.IsSupportedFreeProvider(provider))
                    {
                        candidates.Add((
                            new ComparisonRouteSnapshot(
                                Index: i,
                                Reference: entry,
                                DisplayName: "无效线路",
                                FullName: entry.Id,
                                ShortDetail: string.Empty,
                                IsMissing: true,
                                IsDisabled: false,
                                SupportsSummary: false,
                                BlockError: new TranslationError(
                                    TranslationErrorKind.Configuration,
                                    $"公共线路「{entry.Id}」不能加入多引擎对比。",
                                    "请重新选择可用的公共翻译引擎。")),
                            BaseLabel: "无效线路",
                            ModelOrHostHint: null,
                            FullProfileName: null));
                        continue;
                    }

                    var disabled = shell.IsFreeRouteDisabled(provider);
                    TranslationError? blockError = null;
                    if (disabled)
                    {
                        blockError = new TranslationError(
                            TranslationErrorKind.Configuration,
                            $"公共翻译「{EngineWording.DisplayNameFor(provider)}」已在设置中停用。",
                            "可在「设置 → 服务」重新启用，或将其移出多引擎对比组。");
                    }
                    else if (!OutboundPolicy.AllowsFreeEngine(settings, out var denial, out _))
                    {
                        blockError = denial ?? new TranslationError(
                            TranslationErrorKind.NetworkDisabled,
                            "当前策略不允许使用公共翻译引擎；未发送任何请求。");
                    }

                    var label = EngineWording.NameFor(provider);
                    candidates.Add((
                        new ComparisonRouteSnapshot(
                            Index: i,
                            Reference: entry,
                            DisplayName: label,
                            FullName: EngineWording.DisplayNameFor(provider),
                            ShortDetail: label,
                            IsMissing: false,
                            IsDisabled: disabled,
                            SupportsSummary: false,
                            FreeProvider: provider,
                            BlockError: blockError,
                            OutboundPossible: true),
                        BaseLabel: label,
                        ModelOrHostHint: null,
                        FullProfileName: null));
                    break;
                }

                case ComparisonEngineKind.CustomApi:
                {
                    var custom = customApis.FirstOrDefault(x => string.Equals(x.Id, entry.Id, StringComparison.Ordinal));
                    if (custom is null)
                    {
                        candidates.Add((
                            new ComparisonRouteSnapshot(
                                Index: i,
                                Reference: entry,
                                DisplayName: "已移除接口",
                                FullName: $"已移除的自定义 API ({entry.Id})",
                                ShortDetail: "接口已不存在",
                                IsMissing: true,
                                IsDisabled: false,
                                SupportsSummary: false,
                                BlockError: new TranslationError(
                                    TranslationErrorKind.Configuration,
                                    "该自定义翻译 API 已不存在或已被删除。",
                                    "可在「设置 → 服务 → 多引擎对比」中移除。")),
                            BaseLabel: "已移除接口",
                            ModelOrHostHint: null,
                            FullProfileName: null));
                        continue;
                    }

                    var customSnapshot = custom with { };
                    var baseLabel = string.IsNullOrWhiteSpace(customSnapshot.Name)
                        ? "自定义 API"
                        : customSnapshot.Name.Trim();
                    var host = Uri.TryCreate(customSnapshot.Endpoint, UriKind.Absolute, out var uri)
                        ? uri.Host
                        : null;
                    var key = _executor.LoadApiKey(customSnapshot.CredentialTarget);
                    if (string.IsNullOrEmpty(key))
                    {
                        key = _executor.LoadApiKey(customSnapshot.LegacyCredentialTarget);
                    }
                    TranslationError? blockError = null;
                    if (!OutboundPolicy.TryAuthorizeCustomApi(settings, customSnapshot, key, out var denial, out _))
                    {
                        blockError = denial;
                    }

                    candidates.Add((
                        new ComparisonRouteSnapshot(
                            Index: i,
                            Reference: entry,
                            DisplayName: baseLabel,
                            FullName: host is null ? baseLabel : $"{baseLabel} ({host})",
                            ShortDetail: host ?? customSnapshot.Endpoint,
                            IsMissing: false,
                            IsDisabled: !customSnapshot.IsEnabled,
                            SupportsSummary: false,
                            CustomApi: customSnapshot,
                            BlockError: blockError,
                            OutboundPossible: true),
                        BaseLabel: baseLabel,
                        ModelOrHostHint: host,
                        FullProfileName: null));
                    break;
                }
            }
        }

        return DisambiguateRouteLabels(candidates);
    }

    private static IReadOnlyList<ComparisonRouteSnapshot> DisambiguateRouteLabels(
        List<(ComparisonRouteSnapshot Snapshot, string BaseLabel, string? ModelOrHostHint, string? FullProfileName)> candidates)
    {
        var labels = candidates.Select(c => c.BaseLabel).ToArray();

        // Pass 1: duplicate base labels -> append model short name or custom host.
        var dupGroups = labels
            .Select((label, idx) => (label, idx))
            .GroupBy(x => x.label, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1);
        foreach (var group in dupGroups)
        {
            foreach (var (_, idx) in group)
            {
                var hint = candidates[idx].ModelOrHostHint;
                if (!string.IsNullOrWhiteSpace(hint) &&
                    !labels[idx].Contains(hint, StringComparison.OrdinalIgnoreCase))
                {
                    labels[idx] = $"{labels[idx]} · {hint}";
                }
            }
        }

        // Pass 2: still duplicate -> use full profile Name when distinct.
        dupGroups = labels
            .Select((label, idx) => (label, idx))
            .GroupBy(x => x.label, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1);
        foreach (var group in dupGroups)
        {
            foreach (var (_, idx) in group)
            {
                var full = candidates[idx].FullProfileName;
                if (!string.IsNullOrWhiteSpace(full) &&
                    !string.Equals(full, candidates[idx].BaseLabel, StringComparison.OrdinalIgnoreCase))
                {
                    var hint = candidates[idx].ModelOrHostHint;
                    labels[idx] = string.IsNullOrWhiteSpace(hint) || full.Contains(hint, StringComparison.OrdinalIgnoreCase)
                        ? full
                        : $"{full} · {hint}";
                }
            }
        }

        // Pass 3: deterministic positional suffix for any remaining collision.
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < labels.Length; i++)
        {
            var raw = labels[i];
            if (!seen.TryGetValue(raw, out var count))
            {
                seen[raw] = 1;
            }
            else
            {
                seen[raw] = count + 1;
                labels[i] = $"{raw} ({count + 1})";
            }
        }

        var result = new List<ComparisonRouteSnapshot>(candidates.Count);
        for (var i = 0; i < candidates.Count; i++)
        {
            result.Add(candidates[i].Snapshot with { DisplayName = labels[i] });
        }
        return result;
    }

    private PromptSessionSnapshot? BuildComparisonPromptSnapshot(string? sourceLang, string? targetLang)
    {
        var template = _executor.TryGetActivePromptTemplate();
        if (template is null || string.IsNullOrWhiteSpace(template.Id))
        {
            return null;
        }
        if (string.Equals(template.Id, CoreBridge.FaithfulTemplateId, StringComparison.Ordinal))
        {
            // Explicit empty anchor stops FFI resolve_active_preference so a
            // mid-flight style switch never affects later segments or routes.
            return new PromptSessionSnapshot(
                template.Id,
                template.Name,
                template.Revision,
                new PromptAnchorSnapshot(string.Empty, template.Id, template.Revision));
        }

        var anchor = CoreBridge.CompilePromptAnchor(template, sourceLang, targetLang);
        return new PromptSessionSnapshot(template.Id, template.Name, template.Revision, anchor);
    }

    internal async Task<ComparisonBatchResult> TranslateComparisonTextAsync(
        string source,
        string sourceLang,
        string targetLang,
        TranslationInputSource sourceKind,
        IReadOnlyList<ComparisonRouteSnapshot>? resolvedRoutes = null,
        long epoch = 0,
        long attemptId = 1,
        IProgress<ComparisonSlotUpdate>? progress = null,
        CancellationToken cancellationToken = default,
        InteractionTrace? trace = null)
    {
        var routes = resolvedRoutes ?? ResolveComparisonRoutes();
        var trimmed = source?.Trim() ?? string.Empty;
        if (!RuntimeGate.NewWorkAllowed)
        {
            return BuildUniformFailedBatch(
                epoch, attemptId, routes, trimmed, sourceLang, targetLang, sourceKind, 0,
                new TranslationError(TranslationErrorKind.Unknown, RuntimeGate.RefusalZh, null), progress);
        }
        if (string.IsNullOrEmpty(trimmed))
        {
            return BuildUniformFailedBatch(
                epoch, attemptId, routes, trimmed, sourceLang, targetLang, sourceKind, 0,
                new TranslationError(TranslationErrorKind.EmptyInput, "翻译原文不能为空。", "请输入或选择要翻译的文字。"), progress);
        }
        var normSrc = LanguageCatalog.Normalize(sourceLang);
        var normDst = LanguageCatalog.Normalize(targetLang);
        var isChineseConversion = normSrc == "zh-CN" && normDst == "zh-TW" ||
                                  normSrc == "zh-TW" && normDst == "zh-CN";
        if (normSrc != LanguageCatalog.Auto && normSrc == normDst && !isChineseConversion)
        {
            return BuildUniformFailedBatch(
                epoch, attemptId, routes, trimmed, sourceLang, targetLang, sourceKind, 0,
                new TranslationError(TranslationErrorKind.SameLanguagePair, "原文与目标语言相同，请更换语言方向。"), progress);
        }

        var promptSnapshot = BuildComparisonPromptSnapshot(sourceLang, targetLang);
        return await RunComparisonBatchAsync(
            routes, trimmed, sourceLang, targetLang, sourceKind, promptSnapshot,
            epoch, attemptId, transcription: null, ocrElapsedMs: 0, progress, trace, cancellationToken);
    }

    internal async Task<ComparisonBatchResult> TranslateComparisonScreenshotAsync(
        byte[] imageBytes,
        string sourceLang,
        string targetLang,
        IReadOnlyList<ComparisonRouteSnapshot>? resolvedRoutes = null,
        Action<string>? onOcrRecognized = null,
        long epoch = 0,
        long attemptId = 1,
        IProgress<ComparisonSlotUpdate>? progress = null,
        CancellationToken cancellationToken = default,
        InteractionTrace? trace = null)
    {
        var routes = resolvedRoutes ?? ResolveComparisonRoutes();
        if (!RuntimeGate.NewWorkAllowed)
        {
            return BuildUniformFailedBatch(
                epoch, attemptId, routes, string.Empty, sourceLang, targetLang,
                TranslationInputSource.Screenshot, 0,
                new TranslationError(TranslationErrorKind.Unknown, RuntimeGate.RefusalZh, null), progress);
        }
        if (imageBytes is null || imageBytes.Length == 0)
        {
            return BuildUniformFailedBatch(
                epoch, attemptId, routes, string.Empty, sourceLang, targetLang,
                TranslationInputSource.Screenshot, 0,
                new TranslationError(TranslationErrorKind.EmptyInput, "截图数据为空。", "请重新框选屏幕区域。"), progress);
        }
        if (!_executor.IsOcrSupported)
        {
            return BuildUniformFailedBatch(
                epoch, attemptId, routes, string.Empty, sourceLang, targetLang,
                TranslationInputSource.Screenshot, 0,
                new TranslationError(
                    TranslationErrorKind.OcrFailed,
                    "多引擎对比截图固定使用本机 OCR，但当前系统未检测到可用的 Windows OCR 语言包；未发送任何翻译请求。",
                    "请安装对应语言的 Windows OCR 语言包，或在浮窗线路菜单关闭「多引擎对比」以使用视觉模型直译。"),
                progress);
        }

        var ocrSw = Stopwatch.StartNew();
        string recognized;
        try
        {
            recognized = await _executor.RecognizeOcrTextAsync(imageBytes, sourceLang, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return BuildUniformCancelledBatch(
                epoch, attemptId, routes, string.Empty, sourceLang, targetLang,
                TranslationInputSource.Screenshot, 0, "截图识别已取消。", progress);
        }
        catch (Exception ex)
        {
            return BuildUniformFailedBatch(
                epoch, attemptId, routes, string.Empty, sourceLang, targetLang,
                TranslationInputSource.Screenshot, (ulong)ocrSw.ElapsedMilliseconds,
                new TranslationError(
                    TranslationErrorKind.OcrFailed,
                    ex.Message,
                    "请框选更清晰的区域重试，或关闭多引擎对比后使用视觉模型。"),
                progress);
        }
        ocrSw.Stop();
        var ocrMs = (ulong)ocrSw.ElapsedMilliseconds;

        var trimmed = recognized?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return BuildUniformFailedBatch(
                epoch, attemptId, routes, string.Empty, sourceLang, targetLang,
                TranslationInputSource.Screenshot, ocrMs,
                new TranslationError(
                    TranslationErrorKind.OcrFailed,
                    "本机 OCR 没有识别出文字，已跳过多引擎发送。",
                    "换个更清晰、字号更大的区域再试；如需图片模型直接识图，可在菜单中临时关闭「多引擎对比」。"),
                progress);
        }

        (sourceLang, targetLang) = LanguageCatalog.ResolveSelectionDirection(trimmed, sourceLang, targetLang);
        if (IsSameNonChinesePair(sourceLang, targetLang))
        {
            return BuildUniformFailedBatch(
                epoch, attemptId, routes, trimmed, sourceLang, targetLang,
                TranslationInputSource.Screenshot, ocrMs,
                new TranslationError(TranslationErrorKind.SameLanguagePair, "原文与目标语言相同，请更换语言方向。"),
                progress);
        }

        onOcrRecognized?.Invoke(trimmed);

        var promptSnapshot = BuildComparisonPromptSnapshot(sourceLang, targetLang);
        return await RunComparisonBatchAsync(
            routes, trimmed, sourceLang, targetLang, TranslationInputSource.Screenshot,
            promptSnapshot, epoch, attemptId, transcription: trimmed, ocrElapsedMs: ocrMs,
            progress, trace, cancellationToken);
    }

    internal async Task<TranslationSession> RetryComparisonRouteAsync(
        ComparisonRouteSnapshot route,
        string source,
        string sourceLang,
        string targetLang,
        TranslationInputSource sourceKind,
        long epoch,
        long attemptId,
        IProgress<ComparisonSlotUpdate>? progress = null,
        CancellationToken cancellationToken = default,
        string? transcription = null,
        ulong ocrElapsedMs = 0,
        bool commitHistoryIfEligible = false,
        IReadOnlyCollection<FreeEngineProvider>? excludedAutoFreeProviders = null)
    {
        var promptSnapshot = BuildComparisonPromptSnapshot(sourceLang, targetLang);
        var session = await ExecuteComparisonSlotAsync(
            route,
            source.Trim(),
            sourceLang,
            targetLang,
            sourceKind,
            promptSnapshot,
            epoch,
            attemptId,
            transcription,
            ocrElapsedMs,
            progress,
            trace: null,
            cancellationToken,
            excludedAutoFreeProviders);

        if (!cancellationToken.IsCancellationRequested &&
            commitHistoryIfEligible &&
            session.IsCleanCompletion)
        {
            WriteHistoryOnce(session, sourceKind);
        }
        return session;
    }

    internal static HashSet<FreeEngineProvider>? CollectConcreteFreeProviders(
        IReadOnlyList<ComparisonRouteSnapshot> routes)
    {
        HashSet<FreeEngineProvider>? providers = null;
        foreach (var candidateRoute in routes)
        {
            if (candidateRoute.BlockError is null &&
                candidateRoute.FreeProvider is { } concrete &&
                concrete is not FreeEngineProvider.Auto and not FreeEngineProvider.Custom)
            {
                providers ??= new HashSet<FreeEngineProvider>();
                providers.Add(concrete);
            }
        }
        return providers;
    }

    private async Task<ComparisonBatchResult> RunComparisonBatchAsync(
        IReadOnlyList<ComparisonRouteSnapshot> routes,
        string source,
        string sourceLang,
        string targetLang,
        TranslationInputSource sourceKind,
        PromptSessionSnapshot? promptSnapshot,
        long epoch,
        long attemptId,
        string? transcription,
        ulong ocrElapsedMs,
        IProgress<ComparisonSlotUpdate>? progress,
        InteractionTrace? trace,
        CancellationToken cancellationToken)
    {
        if (routes.Count == 0)
        {
            return new ComparisonBatchResult(epoch, source, sourceLang, targetLang, sourceKind, ocrElapsedMs, routes, [], false);
        }

        foreach (var route in routes)
        {
            var initialStage = route.BlockError is not null
                ? ComparisonSlotStage.Blocked
                : (!route.Reference.AutoExpand ? ComparisonSlotStage.Standby : ComparisonSlotStage.Waiting);
            progress?.Report(new ComparisonSlotUpdate(
                Epoch: epoch,
                SlotIndex: route.Index,
                AttemptId: attemptId,
                Reference: route.Reference,
                Stage: initialStage));
        }

        var peerConcreteFreeProviders = CollectConcreteFreeProviders(routes);
        var slotTasks = new Task<TranslationSession>[routes.Count];
        for (var i = 0; i < routes.Count; i++)
        {
            var route = routes[i];
            if (route.BlockError is null && !route.Reference.AutoExpand)
            {
                var standbySession = new TranslationSession
                {
                    SessionId = $"cmp-{epoch}-{route.Index}-{attemptId}-standby",
                    InputSource = sourceKind,
                    SourceText = source,
                    Transcription = transcription ?? string.Empty,
                    SourceLanguage = sourceLang,
                    TargetLanguage = targetLang,
                    Stage = TranslationSessionStage.Created,
                    PipelineLabel = route.DisplayName,
                };
                ReportTerminal(progress, epoch, route, attemptId, ComparisonSlotStage.Standby, standbySession);
                slotTasks[i] = Task.FromResult(standbySession);
                continue;
            }

            slotTasks[i] = ExecuteComparisonSlotAsync(
                route,
                source,
                sourceLang,
                targetLang,
                sourceKind,
                promptSnapshot,
                epoch,
                attemptId,
                transcription,
                ocrElapsedMs,
                progress,
                i == 0 ? trace : null,
                cancellationToken,
                route.FreeProvider == FreeEngineProvider.Auto ? peerConcreteFreeProviders : null);
        }

        var historyCommitted = false;
        for (var i = 0; i < slotTasks.Length; i++)
        {
            var candidate = await slotTasks[i].ConfigureAwait(false);
            if (!cancellationToken.IsCancellationRequested &&
                !historyCommitted &&
                candidate.IsCleanCompletion &&
                !candidate.AutoTriggered)
            {
                WriteHistoryOnce(candidate, sourceKind);
                historyCommitted = candidate.HistoryCommitted;
                break;
            }
        }

        var sessions = await Task.WhenAll(slotTasks).ConfigureAwait(false);
        return new ComparisonBatchResult(
            Epoch: epoch,
            SourceText: source,
            SourceLanguage: sourceLang,
            TargetLanguage: targetLang,
            InputSource: sourceKind,
            OcrElapsedMs: ocrElapsedMs,
            Routes: routes,
            SlotSessions: sessions,
            HistoryCommitted: historyCommitted);
    }

    private async Task<TranslationSession> ExecuteComparisonSlotAsync(
        ComparisonRouteSnapshot route,
        string source,
        string sourceLang,
        string targetLang,
        TranslationInputSource sourceKind,
        PromptSessionSnapshot? promptSnapshot,
        long epoch,
        long attemptId,
        string? transcription,
        ulong ocrElapsedMs,
        IProgress<ComparisonSlotUpdate>? progress,
        InteractionTrace? trace,
        CancellationToken cancellationToken,
        IReadOnlyCollection<FreeEngineProvider>? excludedAutoFreeProviders = null)
    {
        var session = new TranslationSession
        {
            SessionId = $"cmp-{epoch}-{route.Index}-{attemptId}-{Guid.NewGuid():N}",
            InputSource = sourceKind,
            SourceText = source,
            Transcription = transcription ?? string.Empty,
            SourceLanguage = sourceLang,
            TargetLanguage = targetLang,
            Stage = TranslationSessionStage.Created,
            PipelineLabel = route.DisplayName,
            Trace = trace,
        };

        if (!RuntimeGate.NewWorkAllowed)
        {
            session.Stage = TranslationSessionStage.Failed;
            session.Error = new TranslationError(TranslationErrorKind.Unknown, RuntimeGate.RefusalZh, null);
            ReportTerminal(progress, epoch, route, attemptId, ComparisonSlotStage.Failed, session);
            return session;
        }

        if (route.BlockError is { } preBlocked)
        {
            session.Stage = TranslationSessionStage.Failed;
            session.Error = preBlocked;
            ReportTerminal(progress, epoch, route, attemptId, ComparisonSlotStage.Blocked, session);
            return session;
        }

        var acquired = false;
        Task? pendingTransportCompletion = null;
        var permitReleased = 0;
        void ReleasePermitOnce()
        {
            if (Interlocked.Exchange(ref permitReleased, 1) == 0)
            {
                ComparisonTransportGate.Release();
            }
        }

        var totalStopwatch = Stopwatch.StartNew();
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            acquired = await ComparisonTransportGate.WaitAsync(ComparisonQueueTimeout, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (!acquired)
            {
                session.Stage = TranslationSessionStage.Failed;
                session.Error = new TranslationError(TranslationErrorKind.Timeout,
                    "等待翻译引擎空闲超时，请重试。");
                CloseInteractionTrace(session);
                ReportTerminal(progress, epoch, route, attemptId, ComparisonSlotStage.Failed, session);
                return session;
            }

            var settings = _executor.GetSettings();
            var startTicks = Stopwatch.GetTimestamp();
            var netStopwatch = Stopwatch.StartNew();

            var streamAdapter = new Progress<TranslationStreamUpdate>(update =>
            {
                progress?.Report(new ComparisonSlotUpdate(
                    Epoch: epoch,
                    SlotIndex: route.Index,
                    AttemptId: attemptId,
                    Reference: route.Reference,
                    Stage: ComparisonSlotStage.Streaming,
                    StreamUpdate: update));
            });

            TranslationResponse response;
            switch (route.Reference.Kind)
            {
                case ComparisonEngineKind.Profile:
                {
                    if (route.Profile is null)
                    {
                        throw new InvalidOperationException("找不到对比组对应的 AI 服务配置。");
                    }
                    var profile = route.Profile.Clone();
                    var runtimeSettings = profile.ToProviderSettings(settings) with
                    {
                        AllowLanEndpoints = profile.AllowLanEndpoints,
                    };
                    var apiKey = profile.ExecutionFacts.IsManagedExecution
                        ? null
                        : _executor.LoadApiKey(route.CredentialTarget ?? ProfileManager.ResolveCredentialTargetFor(profile));
                    var cap = ResolveTextRouteCapability(runtimeSettings, apiKey, settings, profile);
                    if (cap.ConfiguredButUnsupported)
                    {
                        throw new TranslationErrorException(TranslationErrorKind.Unknown, cap.UnsupportedReasonZh ?? "该引擎后端当前不可用。");
                    }
                    if ((settings.SafeDevMode || !settings.NetworkEnabled) && !cap.IsLocal)
                    {
                        throw new TranslationErrorException(TranslationErrorKind.OfflineOnly, "已开启安全离线模式或网络已关闭；未发送任何出网请求。");
                    }

                    session.TextEngineProfile = profile;
                    session.OutboundOccurred = !cap.IsLocal;
                    session.PipelineKind = sourceKind == TranslationInputSource.Screenshot
                        ? TranslationPipelineKind.OcrUserText
                        : (cap.IsLocal ? TranslationPipelineKind.LocalModel : TranslationPipelineKind.UserProvider);
                    session.TextExecutor = profile.ResolvedExecutionKind switch
                    {
                        AiConnections.EngineExecutionKind.CodexAppServer => TranslationTextExecutor.CodexAppServer,
                        AiConnections.EngineExecutionKind.OmpRpc => TranslationTextExecutor.OmpRpc,
                        AiConnections.EngineExecutionKind.ChatGptDirect => TranslationTextExecutor.ChatGptDirect,
                        _ => cap.IsLocal ? TranslationTextExecutor.LocalModel : TranslationTextExecutor.UserProvider,
                    };
                    if (promptSnapshot is not null)
                    {
                        session.PromptTemplateId = promptSnapshot.Id;
                        session.PromptTemplateName = promptSnapshot.Name;
                        session.PromptTemplateRevision = promptSnapshot.Revision;
                        session.PromptSupport = TranslationPromptSupport.Applied;
                    }
                    else
                    {
                        session.PromptSupport = TranslationPromptSupport.Unknown;
                    }
                    session.PipelineLabel = route.DisplayName;
                    session.Stage = TranslationSessionStage.Translating;

                    response = await TranslateProviderTextAsync(
                        source,
                        sourceLang,
                        targetLang,
                        runtimeSettings,
                        apiKey,
                        session,
                        epoch,
                        startTicks,
                        promptSnapshot,
                        streamAdapter,
                        onStageChanged: null,
                        cancellationToken,
                        onStreamStarted: streamSession =>
                        {
                            pendingTransportCompletion = streamSession.Completion;
                        }).ConfigureAwait(false);
                    break;
                }

                case ComparisonEngineKind.FreeProvider:
                {
                    var freeProvider = route.FreeProvider ?? throw new InvalidOperationException("无效的公共翻译引擎。");
                    if (!OutboundPolicy.AllowsFreeEngine(settings, out var denial, out var baseAuth) || baseAuth is null)
                    {
                        var reason = denial?.Message ?? "当前策略不允许使用公共翻译引擎。";
                        throw new TranslationErrorException(
                            denial?.Kind == TranslationErrorKind.NetworkDisabled
                                ? TranslationErrorKind.OfflineOnly
                                : TranslationErrorKind.Unknown,
                            reason);
                    }
                    var freeAuth = baseAuth.ForProvider(freeProvider);
                    session.OutboundOccurred = true;
                    session.PipelineKind = sourceKind == TranslationInputSource.Screenshot
                        ? TranslationPipelineKind.OcrFreeText
                        : TranslationPipelineKind.FreeEngine;
                    session.TextExecutor = TranslationTextExecutor.FreeEngine;
                    session.PromptSupport = TranslationPromptSupport.NotSupported;
                    session.PipelineLabel = route.DisplayName;
                    session.Stage = TranslationSessionStage.Translating;

                    response = await TranslateFreeWithTokenProtectionAsync(
                        settings,
                        source,
                        sourceLang,
                        targetLang,
                        freeAuth,
                        cancellationToken,
                        streamAdapter,
                        session,
                        epoch,
                        startTicks,
                        customApiOptionsOverride: null,
                        onTransportStarted: task => pendingTransportCompletion = task,
                        excludedAutoFreeProviders: freeProvider == FreeEngineProvider.Auto ? excludedAutoFreeProviders : null).ConfigureAwait(false);
                    break;
                }

                case ComparisonEngineKind.CustomApi:
                {
                    var liveCustom = _executor.LoadCustomApis()
                        .FirstOrDefault(x => string.Equals(x.Id, route.Reference.Id, StringComparison.Ordinal));
                    if (liveCustom is null)
                    {
                        throw new InvalidOperationException("该自定义翻译 API 已不存在或已被删除。");
                    }
                    var entry = liveCustom with { };
                    var key = _executor.LoadApiKey(entry.CredentialTarget);
                    if (string.IsNullOrEmpty(key))
                    {
                        key = _executor.LoadApiKey(entry.LegacyCredentialTarget);
                    }
                    if (!OutboundPolicy.TryAuthorizeCustomApi(settings, entry, key, out var denial, out var customAuth) || customAuth is null)
                    {
                        throw new TranslationErrorException(
                            denial?.Kind == TranslationErrorKind.NetworkDisabled
                                ? TranslationErrorKind.OfflineOnly
                                : TranslationErrorKind.Unknown,
                            denial?.Message ?? "当前策略不允许使用该自定义翻译 API。");
                    }

                    session.OutboundOccurred = true;
                    session.PipelineKind = sourceKind == TranslationInputSource.Screenshot
                        ? TranslationPipelineKind.OcrFreeText
                        : TranslationPipelineKind.FreeEngine;
                    session.TextExecutor = TranslationTextExecutor.FreeEngine;
                    session.PromptSupport = TranslationPromptSupport.NotSupported;
                    session.PipelineLabel = route.DisplayName;
                    session.Stage = TranslationSessionStage.Translating;

                    response = await TranslateFreeWithTokenProtectionAsync(
                        settings,
                        source,
                        sourceLang,
                        targetLang,
                        customAuth,
                        cancellationToken,
                        streamAdapter,
                        session,
                        epoch,
                        startTicks,
                        customApiOptionsOverride: entry,
                        onTransportStarted: task => pendingTransportCompletion = task).ConfigureAwait(false);
                    break;
                }

                default:
                    throw new InvalidOperationException("不支持的对比引擎类型。");
            }

            netStopwatch.Stop();
            ApplyFinalResponseCore(
                session: session,
                response: response,
                sourceKind: sourceKind,
                epoch: epoch,
                progress: null,
                onStageChanged: null,
                networkElapsedMs: (ulong)netStopwatch.ElapsedMilliseconds,
                totalStopwatch: totalStopwatch,
                ocrElapsedMs: ocrElapsedMs,
                routingElapsedMs: 0,
                cancellationToken: cancellationToken,
                deferHistoryWrite: true);
            session.PipelineLabel = route.FreeProvider == FreeEngineProvider.Auto &&
                                    !string.IsNullOrWhiteSpace(response.OverrideEngineLabel)
                ? response.OverrideEngineLabel
                : route.DisplayName;
            CloseInteractionTrace(session);

            var slotStage = session.Stage switch
            {
                TranslationSessionStage.Completed => ComparisonSlotStage.Completed,
                TranslationSessionStage.Partial => ComparisonSlotStage.Partial,
                TranslationSessionStage.Cancelled => ComparisonSlotStage.Cancelled,
                _ => ComparisonSlotStage.Failed,
            };
            ReportTerminal(progress, epoch, route, attemptId, slotStage, session);
            return session;
        }
        catch (SegmentSessionException segmentFailure)
        {
            totalStopwatch.Stop();
            ApplyFinalResponseCore(
                session: session,
                response: segmentFailure.PartialResponse,
                sourceKind: sourceKind,
                epoch: epoch,
                progress: null,
                onStageChanged: null,
                networkElapsedMs: segmentFailure.PartialResponse.ElapsedMs,
                totalStopwatch: totalStopwatch,
                ocrElapsedMs: ocrElapsedMs,
                routingElapsedMs: 0,
                cancellationToken: cancellationToken,
                deferHistoryWrite: true);
            session.PipelineLabel = route.FreeProvider == FreeEngineProvider.Auto &&
                                    !string.IsNullOrWhiteSpace(segmentFailure.PartialResponse.OverrideEngineLabel)
                ? segmentFailure.PartialResponse.OverrideEngineLabel
                : route.DisplayName;
            CloseInteractionTrace(session);
            var slotStage = session.Stage == TranslationSessionStage.Cancelled
                ? ComparisonSlotStage.Cancelled
                : ComparisonSlotStage.Partial;
            ReportTerminal(progress, epoch, route, attemptId, slotStage, session);
            return session;
        }
        catch (OperationCanceledException)
        {
            session.Stage = TranslationSessionStage.Cancelled;
            session.Error = new TranslationError(TranslationErrorKind.Cancelled, "翻译请求已取消。");
            CloseInteractionTrace(session);
            ReportTerminal(progress, epoch, route, attemptId, ComparisonSlotStage.Cancelled, session);
            return session;
        }
        catch (Exception ex)
        {
            session.Stage = TranslationSessionStage.Failed;
            session.Error = ClassifySessionException(ex, route.Profile is not null);
            CloseInteractionTrace(session);
            ReportTerminal(progress, epoch, route, attemptId, ComparisonSlotStage.Failed, session);
            return session;
        }
        finally
        {
            if (acquired)
            {
                if (pendingTransportCompletion is { IsCompleted: false } inFlight)
                {
                    // Do not free the bounded semaphore until underlying transport actually settles.
                    _ = inFlight.ContinueWith(
                        _ => ReleasePermitOnce(),
                        CancellationToken.None,
                        TaskContinuationOptions.ExecuteSynchronously,
                        TaskScheduler.Default);
                }
                else
                {
                    ReleasePermitOnce();
                }
            }
        }
    }

    private static ComparisonBatchResult BuildUniformFailedBatch(
        long epoch,
        long attemptId,
        IReadOnlyList<ComparisonRouteSnapshot> routes,
        string source,
        string sourceLang,
        string targetLang,
        TranslationInputSource sourceKind,
        ulong ocrElapsedMs,
        TranslationError error,
        IProgress<ComparisonSlotUpdate>? progress)
    {
        var sessions = new TranslationSession[routes.Count];
        for (var i = 0; i < routes.Count; i++)
        {
            var route = routes[i];
            var session = new TranslationSession
            {
                SessionId = $"cmp-{epoch}-{route.Index}-{attemptId}-err",
                InputSource = sourceKind,
                SourceText = source,
                SourceLanguage = sourceLang,
                TargetLanguage = targetLang,
                PipelineLabel = route.DisplayName,
                Timing = new TranslationSessionTiming(OcrElapsedMs: ocrElapsedMs),
                Stage = TranslationSessionStage.Failed,
                Error = error,
            };
            sessions[i] = session;
            ReportTerminal(progress, epoch, route, attemptId, ComparisonSlotStage.Failed, session);
        }
        return new ComparisonBatchResult(epoch, source, sourceLang, targetLang, sourceKind, ocrElapsedMs, routes, sessions, false);
    }

    private static ComparisonBatchResult BuildUniformCancelledBatch(
        long epoch,
        long attemptId,
        IReadOnlyList<ComparisonRouteSnapshot> routes,
        string source,
        string sourceLang,
        string targetLang,
        TranslationInputSource sourceKind,
        ulong ocrElapsedMs,
        string message,
        IProgress<ComparisonSlotUpdate>? progress)
    {
        var sessions = new TranslationSession[routes.Count];
        for (var i = 0; i < routes.Count; i++)
        {
            var route = routes[i];
            var session = new TranslationSession
            {
                SessionId = $"cmp-{epoch}-{route.Index}-{attemptId}-cancel",
                InputSource = sourceKind,
                SourceText = source,
                SourceLanguage = sourceLang,
                TargetLanguage = targetLang,
                PipelineLabel = route.DisplayName,
                Timing = new TranslationSessionTiming(OcrElapsedMs: ocrElapsedMs),
                Stage = TranslationSessionStage.Cancelled,
                Error = new TranslationError(TranslationErrorKind.Cancelled, message),
            };
            sessions[i] = session;
            ReportTerminal(progress, epoch, route, attemptId, ComparisonSlotStage.Cancelled, session);
        }
        return new ComparisonBatchResult(epoch, source, sourceLang, targetLang, sourceKind, ocrElapsedMs, routes, sessions, false);
    }

    private static void ReportTerminal(
        IProgress<ComparisonSlotUpdate>? progress,
        long epoch,
        ComparisonRouteSnapshot route,
        long attemptId,
        ComparisonSlotStage stage,
        TranslationSession session)
    {
        progress?.Report(new ComparisonSlotUpdate(
            Epoch: epoch,
            SlotIndex: route.Index,
            AttemptId: attemptId,
            Reference: route.Reference,
            Stage: stage,
            TerminalSession: session));
    }
}
