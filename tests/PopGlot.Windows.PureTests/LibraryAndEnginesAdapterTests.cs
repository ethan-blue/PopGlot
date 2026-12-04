using System.IO;
using PopGlot.Windows.Services;
using PopGlot.Windows.Services.AiConnections;

namespace PopGlot.Windows.PureTests;

internal static class LibraryAndEnginesAdapterTests
{
    private static void True(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    private static void Equal<T>(T expected, T actual, string message = "")
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException($"{message}: expected <{expected}>, got <{actual}>.");
        }
    }

    private sealed class Harness
    {
        public CoreProductConfig Config = new();
        public ShellSettings Shell = ShellSettings.Default with { FreeEngineConsent = FreeEngineConsent.Allowed };
        public ProviderSettings Core = new(
            3, ProviderType.OpenAiCompatible, "https://api.example.com/v1", "/chat/completions", "/chat/completions",
            "", "", new Dictionary<string, string>(), "2023-06-01", true, false, true,
            TranslationMode.Auto, false, false, false, false, false, "auto", "zh-CN", true, true);
        public Dictionary<string, string> Keys = new(StringComparer.Ordinal);
        public List<GlossaryEntry> Glossary = [];
        public List<CustomTranslationApiOptions> CustomApis = [];
        public string? ActiveCustomId;
        public ProviderSettings? LastTestedDraft;
        public string? LastTestedKey;
        public string? LastTestedCustomKey;
        public int CustomTestCalls;
        public bool FailCredentialWrite;
        public HistoryStore? History;
        public VocabularyStore? Vocab;
        /// <summary>Optional override for the managed (Codex/OMP/ChatGPT) connection test; default is a success.</summary>
        public Func<ProviderProfile, CancellationToken, Task<TranslationResponse>>? ManagedTest;
        /// <summary>Optional override for the upstream HTTP draft test; default is a success.</summary>
        public Func<ProviderSettings, string, Task<TranslationResponse>>? DraftTest;

        public LibraryAndEnginesAdapter CreateAdapter(string dir)
        {
            var history = new HistoryStore(Path.Combine(dir, "history.json"));
            var vocab = new VocabularyStore(Path.Combine(dir, "vocab.json"));
            History = history;
            Vocab = vocab;
            var deps = new LibraryAndEnginesDependencies
            {
                LoadConfig = () => Config,
                SaveApiProfile = (draft, editingId) =>
                {
                    var idx = Config.Profiles.FindIndex(p => p.Id == (editingId ?? draft.Id));
                    if (idx >= 0) Config.Profiles[idx] = draft.Clone();
                    else Config.Profiles.Add(draft.Clone());
                    return Config;
                },
                SetProfileEnabled = (id, enabled) =>
                {
                    var p = Config.Profiles.FirstOrDefault(x => x.Id == id);
                    if (p is not null) p.IsEnabled = enabled;
                    return Config;
                },
                SaveConfigAsync = cfg => { Config = cfg; return Task.CompletedTask; },
                ApplyActiveToCoreAsync = _ => Task.CompletedTask,
                ApplyLatestToCoreAsync = () => Task.CompletedTask,
                SwitchActiveProfile = id =>
                {
                    var p = Config.Profiles.FirstOrDefault(x => x.Id == id);
                    if (p is null || !p.IsEnabled) return (false, "引擎不可用");
                    Config.ActiveProfileId = id;
                    Config.PreferFreeEngine = false;
                    return (true, string.Empty);
                },
                SwitchToFreeEngine = fp =>
                {
                    Config.PreferFreeEngine = true;
                    Shell = Shell with { FreeEngineProvider = fp };
                    return (true, string.Empty);
                },
                SwitchToCustomApi = id =>
                {
                    var c = CustomApis.FirstOrDefault(x => x.Id == id);
                    if (c is null || !c.IsEnabled) return (false, "自定义接口不可用");
                    Config.PreferFreeEngine = true;
                    ActiveCustomId = id;
                    Shell = Shell with { FreeEngineProvider = FreeEngineProvider.Custom, ActiveCustomTranslationApiId = id };
                    return (true, string.Empty);
                },
                LoadShellSettings = () => Shell,
                UpdateShellSettings = fn => { Shell = fn(Shell); return Shell; },
                GetCoreSettings = () => Core,
                UpdateCoreSettingsAsync = fn => { Core = fn(Core); return Task.CompletedTask; },
                TestConnectionDraftAsync = (draft, key) =>
                {
                    LastTestedDraft = draft;
                    LastTestedKey = key;
                    if (DraftTest is not null) return DraftTest(draft, key);
                    return Task.FromResult(new TranslationResponse(
                        new TranslationResult("你好", "", "", [], []),
                        new ProviderDiagnostics(
                            "draft-test",
                            draft.ProviderType,
                            draft.TextEndpoint,
                            1,
                            200,
                            42,
                            ResponseHeadersMs: 12,
                            ModelId: draft.TextModel,
                            FinishReason: "stop",
                            EffectiveReasoning: draft.ReasoningLevel == "auto" ? "omitted/follow-service" : draft.ReasoningLevel,
                            UpstreamConfirmed: true,
                            HasResponseBody: true)));
                },
                TestManagedProfileAsync = (profile, ct) =>
                    ManagedTest?.Invoke(profile, ct) ?? Task.FromResult(new TranslationResponse(
                        new TranslationResult("你好", "", "", [], []),
                        null)),
                AssessGenerationPolicy = (settings, _) =>
                {
                    var level = ServiceDraftCoordinator.NormalizeReasoningLevel(settings.ReasoningLevel);
                    var model = settings.TextModel?.Trim() ?? string.Empty;
                    var compat = settings.CompatibleModelId?.Trim() ?? string.Empty;
                    var effectiveModel = string.IsNullOrEmpty(compat) ? model : compat;
                    var unknown = settings.CapabilityMode == GenerationCapabilityMode.FollowModel
                        && !effectiveModel.StartsWith("gpt-5", StringComparison.OrdinalIgnoreCase)
                        && !effectiveModel.StartsWith("glm-", StringComparison.OrdinalIgnoreCase)
                        && !effectiveModel.StartsWith("claude-", StringComparison.OrdinalIgnoreCase)
                        && !effectiveModel.StartsWith("gemini-", StringComparison.OrdinalIgnoreCase)
                        && !string.IsNullOrEmpty(effectiveModel);
                    var isValid = !(unknown && level is "low" or "medium" or "high");
                    return new GenerationPolicyAssessmentDto(
                        settings.ProviderType,
                        model,
                        settings.CapabilityMode,
                        string.IsNullOrEmpty(compat) ? (unknown ? "unknown_alias" : "known_model") : "compatible_model",
                        unknown ? "未知模型（默认跟随服务）" : "Mock Model Capability",
                        !unknown,
                        true,
                        unknown ? ["auto"] : ["auto", "off", "low", "medium", "high"],
                        level == "auto",
                        level == "auto" ? "跟随服务默认" : level,
                        level == "auto" ? "omitted/follow-service" : level,
                        "max_tokens",
                        false,
                        false,
                        0,
                        0,
                        512,
                        2000,
                        6712,
                        CoreBridge.MaxSegments,
                        isValid,
                        isValid ? null : "未识别模型默认跟随服务；如需强制思考请配置能力覆盖。",
                        []);
                },
                HasApiKey = target => Keys.ContainsKey(target),
                LoadApiKey = target => Keys.TryGetValue(target, out var v) ? v : null,
                SaveApiKey = (key, target) =>
                {
                    if (FailCredentialWrite) throw new IOException("Fixture credential write failed");
                    Keys[target] = key;
                },
                DeleteApiKey = target => Keys.Remove(target),
                LoadGlossary = () => Glossary.ToArray(),
                SaveGlossary = items => { Glossary = items.ToList(); return Glossary.ToArray(); },
                UpsertGlossary = item =>
                {
                    var idx = Glossary.FindIndex(g => string.Equals(g.SourceTerm, item.SourceTerm, StringComparison.OrdinalIgnoreCase));
                    if (idx >= 0) Glossary[idx] = item;
                    else Glossary.Add(item);
                    return Glossary.ToArray();
                },
                RemoveGlossary = term => Glossary.RemoveAll(g => string.Equals(g.SourceTerm, term, StringComparison.OrdinalIgnoreCase)) > 0,
                LoadCustomApis = () => CustomApis.ToArray(),
                SaveCustomApiEntry = (opts, makeActive) =>
                {
                    var id = string.IsNullOrWhiteSpace(opts.Id) || opts.Id == "__new__"
                        ? $"ca-{CustomApis.Count + 1}"
                        : opts.Id;
                    var saved = opts with { Id = id };
                    var idx = CustomApis.FindIndex(c => c.Id == id);
                    if (idx >= 0) CustomApis[idx] = saved;
                    else CustomApis.Add(saved);
                    if (makeActive || ActiveCustomId is null) ActiveCustomId = id;
                    return saved;
                },
                SetCustomApiEnabled = (id, enabled) =>
                {
                    var idx = CustomApis.FindIndex(c => c.Id == id);
                    if (idx >= 0) CustomApis[idx] = CustomApis[idx] with { IsEnabled = enabled };
                    return new CustomTranslationApiStore(ActiveCustomId, CustomApis.ToArray());
                },
                DeleteCustomApi = id =>
                {
                    CustomApis.RemoveAll(c => c.Id == id);
                    return new CustomTranslationApiStore(ActiveCustomId, CustomApis.ToArray());
                },
                LoadActiveCustomApi = preferredId =>
                    CustomApis.FirstOrDefault(c => c.Id == (preferredId ?? ActiveCustomId)) ?? new CustomTranslationApiOptions(),
                TestCustomApiAsync = (opts, key, auth, ct) =>
                {
                    CustomTestCalls++;
                    LastTestedCustomKey = key;
                    return Task.FromResult(new TranslationResponse(
                        new TranslationResult("你好世界", "", "", [], []),
                        null));
                },
            };
            return new LibraryAndEnginesAdapter(null, history, vocab, deps);
        }
    }

    /// <summary>
    /// The WebView2 library must offer the same undo the old WPF library had:
    /// a clear or delete offers one in-memory ticket, every state payload
    /// advertises it, and undo puts exactly the removed rows back.
    /// </summary>
    public static void LibraryUndoRoundTripsThroughAdapter(string root)
    {
        var dir = Path.Combine(root, $"le-undo-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        LibraryUndoJournal.ResetForTests();
        try
        {
            var h = new Harness();
            var adapter = h.CreateAdapter(dir);
            var alpha = new TranslationHistoryEntry(Guid.NewGuid(), DateTimeOffset.UtcNow, "workbench", "alpha", "一", "", []);
            var beta = new TranslationHistoryEntry(Guid.NewGuid(), DateTimeOffset.UtcNow, "workbench", "beta", "二", "", []);

            True(adapter.GetLibraryState().UndoTicketId is null, "no ticket before any delete");
            var empty = adapter.ClearHistory();
            True(empty.Ok && empty.UndoTicketId is null, "an empty clear offers nothing to undo");

            Equal(HistoryAddResult.Stored, h.History!.TryAdd(alpha, true), "alpha must be stored");
            Equal(HistoryAddResult.Stored, h.History.TryAdd(beta, true), "beta must be stored");
            h.History.Flush();

            h.History.TryAdd(alpha, true);
            h.History.TryAdd(beta, true);
            h.History.Flush();
            var cleared = adapter.ClearHistory();
            True(cleared.Ok && cleared.History.Count == 0, "clear must empty the list");
            var clearTicket = cleared.UndoTicketId;
            True(clearTicket is not null && cleared.UndoExpiresUtc > DateTime.UtcNow,
                "a clear that removed rows must offer a live undo ticket");
            Equal("已删除 2 条历史记录", cleared.UndoLabel, "the label names what will come back");
            Equal(cleared.UndoTicketId, adapter.GetLibraryState().UndoTicketId,
                "a plain state read must still advertise the live ticket");

            var undone = adapter.UndoLibrary(clearTicket.ToString());
            True(undone.Ok, $"undo must succeed: {undone.Message}");
            Equal(2, undone.History.Count, "both removed rows come back");
            True(undone.History.Any(x => x.Source == "alpha") && undone.History.Any(x => x.Source == "beta"),
                "the restored rows are the removed ones");
            True(undone.UndoTicketId is null, "a consumed ticket is gone");
            True(h.History.Load().Count == 2, "undo is written to disk, not just to the payload");

            var again = adapter.UndoLibrary(clearTicket.ToString());
            True(!again.Ok && (again.Message ?? string.Empty).Contains("失效", StringComparison.Ordinal),
                "a consumed ticket cannot be replayed");
            True(!adapter.UndoLibrary("not-a-guid").Ok, "a malformed ticket id is refused");

            var single = adapter.DeleteHistory(alpha.Id.ToString());
            True(single.Ok && single.History.Count == 1, "a single delete removes one row");
            var singleTicket = single.UndoTicketId;
            True(singleTicket is not null && single.UndoLabel == "已删除 1 条历史记录",
                "a single delete offers its own labelled ticket");
            var restoredSingle = adapter.UndoLibrary(singleTicket.ToString());
            True(restoredSingle.Ok && restoredSingle.History.Count == 2, "undo restores the deleted row");

            h.Vocab!.ToggleStar("gone", "删除", sourceLang: "en", targetLang: "zh-CN");
            var word = h.Vocab.GetAll().First(w => w.Word == "gone");
            var delVocab = adapter.DeleteVocab(word.Id.ToString());
            True(delVocab.Ok && delVocab.Vocab.All(w => w.Word != "gone"), "vocab delete removes the word");
            var vocabTicket = delVocab.UndoTicketId;
            True(vocabTicket is not null && delVocab.UndoLabel == "已移出 1 个词条",
                "a vocab delete offers a labelled ticket");
            var restoredVocab = adapter.UndoLibrary(vocabTicket.ToString());
            True(restoredVocab.Ok && restoredVocab.Vocab.Any(w => w.Word == "gone"), "undo restores the word");
        }
        finally
        {
            LibraryUndoJournal.ResetForTests();
        }
    }

    /// <summary>The row chip must carry the short label; the sentence stays in the toast.</summary>
    public static void EngineRowStatusUsesShortOutcomeLabel(string root)
    {
        var dir = Path.Combine(root, $"le-row-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var h = new Harness();
        var adapter = h.CreateAdapter(dir);
        var p = ProviderProfile.CreateOpenAi();
        p.Id = "row-timeout";
        p.Name = "Row";
        p.TextModel = "m";
        p.CredentialTarget = "PopGlot/provider/row-timeout";
        h.Keys[p.CredentialTarget] = "synthetic-test-only";
        p.LastTestOutcome = "timeout";
        p.LastTestedAtUtc = DateTime.UtcNow;
        p.LastTestFingerprint = ProfileVerification.EvidenceFingerprint(p, credentialAvailable: true);
        h.Config.Profiles.Add(p);

        var row = adapter.GetEnginesState().Profiles.First(x => x.Id == p.Id);
        Equal("timeout", row.LastTestOutcome, "valid evidence keeps its outcome");
        Equal("超时", row.StatusText, "the row chip shows the short label, not the sentence");
        Equal("danger", row.StatusTone);

        p.LastTestOutcome = ConnectionTestDiagnostics.OfflineOutcome;
        p.LastTestFingerprint = ProfileVerification.EvidenceFingerprint(p, credentialAvailable: true);
        row = adapter.GetEnginesState().Profiles.First(x => x.Id == p.Id);
        Equal("离线未发送", row.StatusText, "an offline refusal reads as offline, never as an address error");
    }

    /// <summary>
    /// A re-test of a saved engine must keep the recorded evidence honest: a managed
    /// failure replaces the earlier success (and keeps PopGlot's own guidance in the
    /// detail), a cancel proves nothing and is not recorded, and an HTTP 200 with an
    /// unusable body records "parse" instead of leaving "上次成功" on the row.
    /// </summary>
    public static async Task RetestFailuresReplaceRecordedSuccessAsync(string root)
    {
        var dir = Path.Combine(root, $"le-retest-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        // Verification evidence is patched through the real ProfileManager store, so the
        // profiles live there (isolated path) and the harness reads that store back.
        var previousOverride = ProfileManager.ConfigPathOverride;
        ProfileManager.ResetForTests();
        ProfileManager.ConfigPathOverride = Path.Combine(dir, "product-config.json");
        try
        {
            var managed = new ProviderProfile
            {
                Id = "mgd-retest",
                Name = "Codex CLI",
                ExecutionKind = "codex-app-server",
                CliConnection = new CliConnectionSettings { ModelId = "codex-1" },
                SupportsText = true,
                IsEnabled = true,
                ReasoningLevel = "auto",
            };
            var http = ProviderProfile.CreateOpenAi();
            http.Id = "http-retest";
            http.Name = "Http";
            http.TextModel = "m";
            http.CredentialTarget = "PopGlot/provider/http-retest";
            ProfileManager.Save(new CoreProductConfig { Profiles = [managed, http], ActiveProfileId = http.Id });

            var h = new Harness();
            h.Keys[http.CredentialTarget] = "synthetic-test-only";
            var adapter = h.CreateAdapter(dir);
            h.Config = ProfileManager.Load();
            var cmd = new TestEngineProfileCommand(managed.Id, managed.Name, "", "", "", "", null);
            var httpCmd = new TestEngineProfileCommand(http.Id, http.Name, http.ProviderType.ToString(), http.ApiBaseUrl, http.TextEndpoint, http.TextModel, null);
            EngineProfileDto Row(string id)
            {
                h.Config = ProfileManager.Load();
                return adapter.GetEnginesState().Profiles.First(x => x.Id == id);
            }

            var ok = await adapter.TestProfileAsync(cmd, "retest-ok");
            True(ok.Result.Ok, $"the managed success must pass: {ok.Result.Message}");
            Equal("ok", Row(managed.Id).LastTestOutcome, "success is recorded");

            h.ManagedTest = (_, _) => Task.FromException<TranslationResponse>(
                new InvalidOperationException("Codex 模型 codex-1 不支持关闭思考（none；支持：low）；请改用自动。"));
            var failed = await adapter.TestProfileAsync(cmd, "retest-fail");
            True(!failed.Result.Ok, "the managed failure must fail");
            Equal("fail", Row(managed.Id).LastTestOutcome, "a failed re-test of the saved configuration must replace the recorded success");
            True((failed.Result.Detail ?? string.Empty).Contains("不支持关闭思考", StringComparison.Ordinal),
                $"PopGlot's own managed guidance must stay in the detail: {failed.Result.Detail}");
            True((failed.Result.Message ?? string.Empty).Contains("连接测试未通过", StringComparison.Ordinal),
                "the toast keeps the fixed sentence");

            h.ManagedTest = (_, _) => Task.FromResult(new TranslationResponse(new TranslationResult("你好", "", "", [], []), null));
            True((await adapter.TestProfileAsync(cmd, "retest-ok-2")).Result.Ok, "second success must pass");
            h.ManagedTest = (_, _) => Task.FromException<TranslationResponse>(new OperationCanceledException("user cancelled"));
            var cancelled = await adapter.TestProfileAsync(cmd, "retest-cancel");
            True(!cancelled.Result.Ok && cancelled.Result.Outcome == "cancel", "a cancel is reported as cancelled");
            True((cancelled.Result.Detail ?? string.Empty).Contains("已取消", StringComparison.Ordinal),
                $"a cancel reads as cancelled, not as a generic failure: {cancelled.Result.Detail}");
            Equal("ok", Row(managed.Id).LastTestOutcome, "a cancel says nothing about the engine and must not replace the recorded success");

            var httpOk = await adapter.TestProfileAsync(httpCmd, "http-ok");
            True(httpOk.Result.Ok, $"the HTTP success must pass: {httpOk.Result.Message} / {httpOk.Result.Detail}");
            Equal("ok", Row(http.Id).LastTestOutcome, "HTTP success is recorded");
            h.DraftTest = (_, _) => Task.FromResult(new TranslationResponse(new TranslationResult("", "", "", [], []), null));
            var partial = await adapter.TestProfileAsync(httpCmd, "http-partial");
            True(!partial.Result.Ok && partial.Result.Outcome == "parse", "an HTTP 200 with an empty body is a parse failure");
            Equal("parse", Row(http.Id).LastTestOutcome, "an unusable re-test response must not leave the earlier success on the row");
        }
        finally
        {
            ProfileManager.ResetForTests();
            ProfileManager.ConfigPathOverride = previousOverride;
        }
    }

    public static async Task SaveAndTestCustomApiValidatesAndClearsLegacyKeysAsync(string root)
    {
        var dir = Path.Combine(root, $"le-custom-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var h = new Harness();
        var adapter = h.CreateAdapter(dir);

        var prevLoader = OutboundPolicy.SettingsLoader;
        try
        {
            OutboundPolicy.SettingsLoader = () => h.Shell;

            // Validation failures
            var badUrl = adapter.SaveCustomApi(new SaveCustomApiCommand(null, "Bad", "http://example.com/translate", "{\"q\":\"{text}\"}", "/out", "Authorization", "Bearer ", null, false, true, false));
            True(!badUrl.Ok, "non-loopback HTTP custom API must be rejected");

            var badQuery = adapter.SaveCustomApi(new SaveCustomApiCommand(null, "Query", "https://api.example.com/t?key=1", "{\"q\":\"{text}\"}", "/out", "Authorization", "Bearer ", null, false, true, false));
            True(!badQuery.Ok, "URL query parameters must be rejected");

            var badJson = adapter.SaveCustomApi(new SaveCustomApiCommand(null, "Json", "https://api.example.com/t", "{not-json}", "/out", "Authorization", "Bearer ", null, false, true, false));
            True(!badJson.Ok, "malformed JSON template must be rejected");

            var badPtr = adapter.SaveCustomApi(new SaveCustomApiCommand(null, "Ptr", "https://api.example.com/t", "{\"q\":\"{text}\"}", "no-leading-slash", "Authorization", "Bearer ", null, false, true, false));
            True(!badPtr.Ok, "JSON Pointer without leading slash must be rejected");

            var maskKey = adapter.SaveCustomApi(new SaveCustomApiCommand(null, "Mask", "http://127.0.0.1:1188/translate", "{\"text\":\"{text}\"}", "/data", "Authorization", "Bearer ", "••••••••", false, true, false));
            True(!maskKey.Ok, "masked placeholder API key must be rejected");

            // Valid create + key save + AffectedId
            var saved = adapter.SaveCustomApi(new SaveCustomApiCommand(
                null, "DeepLX", "http://127.0.0.1:1188/translate",
                "{\"text\":\"{text}\",\"source_lang\":\"{sourceUpper}\",\"target_lang\":\"{targetUpper}\"}",
                "/data", "Authorization", "Bearer ", "real-deeplx-token", false, true, false));
            True(saved.Ok, $"valid DeepLX must save: {saved.Message}");
            Equal("ca-1", saved.AffectedId, "AffectedId must identify newly created custom API");
            var dto = saved.CustomApis.Single(c => c.Id == "ca-1");
            True(dto.HasKey, "saved custom API must report HasKey=true");

            var alternate = new SaveCustomApiCommand(
                null, "Alternate", "http://127.0.0.1:1189/translate",
                "{\"text\":\"{text}\"}", "/data", "Authorization", "Bearer ",
                "fixture-alternate-token", false, true, true);
            var disabled = adapter.SaveCustomApi(alternate with { IsEnabled = false });
            True(!disabled.Ok && h.CustomApis.Count == 1, "a disabled draft cannot be made primary");
            h.FailCredentialWrite = true;
            var failedCredential = adapter.SaveCustomApi(alternate);
            h.FailCredentialWrite = false;
            True(!failedCredential.Ok, "a credential write failure must be visible");
            Equal("ca-1", h.ActiveCustomId, "an incomplete save must preserve the previous active custom API");
            adapter.DeleteCustomApi(failedCredential.AffectedId);

            // TestCustomApiAsync loads stored key via _deps when draft key is omitted
            var (testRes, _) = await adapter.TestCustomApiAsync(new TestCustomApiCommand(
                "ca-1", "DeepLX", "http://127.0.0.1:1188/translate",
                "{\"text\":\"{text}\"}", "/data", "Authorization", "Bearer ", null));
            True(testRes.Ok, $"TestCustomApiAsync must succeed: {testRes.Message}");
            Equal("real-deeplx-token", h.LastTestedCustomKey, "TestCustomApiAsync must resolve stored key via deps");
            Equal(1, h.CustomTestCalls, "exactly one test call must run");

            var (clearDraftTest, _) = await adapter.TestCustomApiAsync(new TestCustomApiCommand(
                "ca-1", "DeepLX", "http://127.0.0.1:1188/translate",
                "{\"text\":\"{text}\"}", "/data", "Authorization", "Bearer ", null, ClearKey: true));
            True(clearDraftTest.Ok && h.LastTestedCustomKey is null, "a clear-key draft must be tested without the saved key");
            True(h.Keys.ContainsValue("real-deeplx-token"), "testing a draft must not clear the saved key");

            // Offline policy blocks TestCustomApiAsync with zero calls
            h.Core = h.Core with { SafeDevMode = true, NetworkEnabled = false };
            var (offlineRes, _) = await adapter.TestCustomApiAsync(new TestCustomApiCommand(
                "ca-1", "DeepLX", "http://127.0.0.1:1188/translate",
                "{\"text\":\"{text}\"}", "/data", "Authorization", "Bearer ", null));
            True(!offlineRes.Ok && offlineRes.Outcome == "policy", "offline mode must block custom API test");
            Equal(2, h.CustomTestCalls, "blocked test must not invoke custom transport");

            // ClearKey removes BOTH primary and legacy credential targets
            var entry = h.CustomApis.Single(c => c.Id == "ca-1");
            h.Keys[entry.LegacyCredentialTarget] = "legacy-token";
            var cleared = adapter.SaveCustomApi(new SaveCustomApiCommand(
                "ca-1", "DeepLX", entry.Endpoint, entry.RequestTemplate, entry.ResponsePointer,
                entry.ApiKeyHeader, entry.ApiKeyPrefix, null, ClearKey: true, IsEnabled: true, MakePrimary: false));
            True(cleared.Ok, "ClearKey save must succeed");
            True(!cleared.CustomApis.Single(c => c.Id == "ca-1").HasKey, "HasKey must be false after clearing both primary and legacy keys");
            True(!h.Keys.ContainsKey(entry.CredentialTarget) && !h.Keys.ContainsKey(entry.LegacyCredentialTarget),
                "both CredentialTarget and LegacyCredentialTarget must be deleted");

            // DeleteCustomApi also clears legacy key
            h.Keys[entry.LegacyCredentialTarget] = "legacy-token-2";
            var deleted = adapter.DeleteCustomApi("ca-1");
            True(deleted.Ok && deleted.CustomApis.Count == 0, "DeleteCustomApi must remove entry");
            True(!h.Keys.ContainsKey(entry.LegacyCredentialTarget), "DeleteCustomApi must delete legacy credential target too");
        }
        finally
        {
            OutboundPolicy.SettingsLoader = prevLoader;
        }
    }

    public static void SaveComparisonHandlesBoundariesDedupCapStandbyAndCustomApis(string root)
    {
        var dir = Path.Combine(root, $"le-comp-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var h = new Harness();
        h.Config.Profiles.Add(new ProviderProfile
        {
            Id = "p-extra",
            Name = "Extra Profile",
            ProviderType = ProviderType.OpenAiCompatible,
            ApiBaseUrl = "https://api.example.com/v1",
            TextEndpoint = "/chat/completions",
            TextModel = "gpt-4o-mini",
            SupportsText = true,
            IsEnabled = true,
        });
        h.CustomApis.Add(new CustomTranslationApiOptions(Id: "ca-deeplx", Name: "DeepLX", Endpoint: "http://127.0.0.1:1188/translate", IsEnabled: true));
        var adapter = h.CreateAdapter(dir);

        // < 2 engines with enabled=true rejected
        var tooFew = adapter.SaveComparison(new SaveComparisonCommand(
            Enabled: true,
            Engines: [new SaveComparisonItemCommand("FreeProvider", "Google", true)]));
        True(!tooFew.Ok, "enabling comparison with < 2 engines must fail");

        // Dedup, cap at MaxEngines (6), standby persisted, injected CustomApi accepted
        var saved = adapter.SaveComparison(new SaveComparisonCommand(
            Enabled: true,
            Engines:
            [
                new SaveComparisonItemCommand("FreeProvider", "Google", true),
                new SaveComparisonItemCommand("FreeProvider", "google", false), // duplicate
                new SaveComparisonItemCommand("CustomApi", "ca-deeplx", false), // standby!
                new SaveComparisonItemCommand("FreeProvider", "Bing", true),
                new SaveComparisonItemCommand("FreeProvider", "Tencent", true),
                new SaveComparisonItemCommand("FreeProvider", "MyMemory", true),
                new SaveComparisonItemCommand("FreeProvider", "Yandex", true),
                new SaveComparisonItemCommand("Profile", "p-extra", true), // 7th valid -> dropped
            ]));
        True(saved.Ok, $"valid comparison save must succeed: {saved.Message}");
        True(saved.Comparison.Enabled, "comparison must be enabled");
        Equal(ComparisonSettings.MaxEngines, saved.Comparison.Selected.Count, "comparison must cap at 6 unique engines");
        Equal("ca-deeplx", saved.Comparison.Selected[1].Id, "injected custom API must be accepted via deps");
        True(!saved.Comparison.Selected[1].AutoExpand, "standby (AutoExpand=false) must persist");
    }

    public static async Task SaveAndTestProfileRoundTripsAdvancedFieldsAndManagedModelAsync(string root)
    {
        var dir = Path.Combine(root, $"le-prof-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var h = new Harness();
        var adapter = h.CreateAdapter(dir);

        var saved = await adapter.SaveProfileAsync(new SaveEngineProfileCommand(
            Id: null,
            Name: "Local Vision",
            ProviderType: nameof(ProviderType.OpenAiResponses),
            ApiBaseUrl: "http://192.168.1.25:11434/v1",
            TextEndpoint: "/responses",
            TextModel: "gpt-4.1-mini",
            ApiKey: "sk-test-1234567890",
            ClearKey: false,
            IsEnabled: true,
            MakePrimary: false,
            AllowLanEndpoints: true,
            ComparisonStandby: null,
            VisionEndpoint: "/v1/vision",
            VisionModel: "gpt-4.1-vision",
            SupportsVision: true,
            ReasoningLevel: "low",
            ContextTokens: 32768,
            OutputTokens: 2048,
            CapabilityMode: nameof(GenerationCapabilityMode.Effort),
            CompatibleModelId: "gpt-5-mini"));
        True(saved.Ok, $"SaveProfileAsync must succeed: {saved.Message}");
        True(!string.IsNullOrWhiteSpace(saved.AffectedId), "AffectedId must be returned");
        var p = saved.Profiles.Single(x => x.Id == saved.AffectedId);
        Equal("/v1/vision", p.VisionEndpoint, "VisionEndpoint must round-trip");
        Equal("gpt-4.1-vision", p.VisionModel, "VisionModel must round-trip");
        True(p.SupportsVision, "SupportsVision must round-trip");
        Equal("low", p.ReasoningLevel, "ReasoningLevel must round-trip");
        Equal(32768u, p.ContextTokens, "ContextTokens must round-trip");
        Equal(2048u, p.OutputTokens, "OutputTokens must round-trip");
        True(p.AllowLanEndpoints, "AllowLanEndpoints must round-trip");
        Equal(nameof(GenerationCapabilityMode.Effort), p.CapabilityMode, "CapabilityMode must round-trip");
        Equal("gpt-5-mini", p.CompatibleModelId, "CompatibleModelId must round-trip");

        // Unsaved draft test (new ReasoningLevel / CapabilityMode / CompatibleModelId) must use draft values
        // AND must not overwrite/stamp verification on the saved profile.
        var savedProfileObj = h.Config.Profiles.Single(x => x.Id == saved.AffectedId);
        savedProfileObj.LastTestOutcome = null;
        var (unsavedTest, _) = await adapter.TestProfileAsync(new TestEngineProfileCommand(
            Id: p.Id,
            Name: "Local Vision",
            ProviderType: nameof(ProviderType.OpenAiResponses),
            ApiBaseUrl: "http://192.168.1.25:11434/v1",
            TextEndpoint: "/responses",
            TextModel: "relay-alias-v1",
            ApiKey: null,
            AllowLanEndpoints: true,
            ReasoningLevel: "high",
            ContextTokens: 65536,
            OutputTokens: 4096,
            CapabilityMode: nameof(GenerationCapabilityMode.Toggle),
            CompatibleModelId: "glm-4.7"));
        True(unsavedTest.Ok, $"unsaved draft test must succeed: {unsavedTest.Message}");
        Equal("high", h.LastTestedDraft?.ReasoningLevel, "draft reasoning must reach request");
        Equal("relay-alias-v1", h.LastTestedDraft?.TextModel, "raw upstream model ID must remain untouched");
        Equal(GenerationCapabilityMode.Toggle, h.LastTestedDraft?.CapabilityMode);
        Equal("glm-4.7", h.LastTestedDraft?.CompatibleModelId);
        Equal("OpenAI Responses", unsavedTest.ProtocolLabel);
        Equal("relay-alias-v1", unsavedTest.ModelId);
        True(unsavedTest.HasResponseBody == true, "HasResponseBody must be reported");
        True(unsavedTest.UpstreamConfirmed == true, "UpstreamConfirmed must be reported");
        True(savedProfileObj.LastTestOutcome is null, "testing modified unsaved draft must not stamp old saved profile");

        // TestProfileAsync honors unsaved draft AllowLanEndpoints=true
        var (testRes, _) = await adapter.TestProfileAsync(new TestEngineProfileCommand(
            Id: null,
            Name: "Unsaved LAN",
            ProviderType: nameof(ProviderType.OpenAiCompatible),
            ApiBaseUrl: "http://192.168.1.99:11434/v1",
            TextEndpoint: "/chat/completions",
            TextModel: "qwen2.5:7b",
            ApiKey: "sk-lan-key",
            AllowLanEndpoints: true));
        True(testRes.Ok, $"TestProfileAsync must succeed: {testRes.Message}");
        True(h.LastTestedDraft?.AllowLanEndpoints == true, "TestProfileAsync must pass unsaved draft AllowLanEndpoints");

        // UpdateManagedProfileModelAsync for Direct & CLI connections + error paths
        h.Config.Profiles.Add(new ProviderProfile
        {
            Id = "mgd-direct",
            Name = "ChatGPT",
            ExecutionKind = "chatgpt-direct",
            DirectConnection = new DirectConnectionSettings { ModelId = "gpt-5-mini" },
            SupportsText = true,
            IsEnabled = true,
        });
        h.Config.Profiles.Add(new ProviderProfile
        {
            Id = "mgd-cli",
            Name = "Codex CLI",
            ExecutionKind = "codex-app-server",
            CliConnection = new CliConnectionSettings { ModelId = "codex-1" },
            SupportsText = true,
            IsEnabled = true,
        });

        var emptyErr = await adapter.UpdateManagedProfileModelAsync("mgd-direct", "   ");
        True(!emptyErr.Ok, "empty managed model must fail");

        var directUpd = await adapter.UpdateManagedProfileModelAsync("mgd-direct", "gpt-5");
        True(directUpd.Ok, "DirectConnection model update must succeed");
        Equal("gpt-5", h.Config.Profiles.Single(x => x.Id == "mgd-direct").DirectConnection!.ModelId);

        var cliUpd = await adapter.UpdateManagedProfileModelAsync("mgd-cli", "codex-2");
        True(cliUpd.Ok, "CliConnection model update must succeed");
        Equal("codex-2", h.Config.Profiles.Single(x => x.Id == "mgd-cli").CliConnection!.ModelId);
    }

    public static void ImportGlossaryCsvTextHandlesDuplicatesMalformedAndFormulas(string root)
    {
        var dir = Path.Combine(root, $"le-gl-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var h = new Harness();
        h.Glossary.Add(new GlossaryEntry("cache", "缓存", false, true));
        var adapter = h.CreateAdapter(dir);

        // Empty CSV fails cleanly without touching existing glossary
        var empty = adapter.ImportGlossaryCsvText("   \r\n", overwriteExisting: false);
        True(!empty.Ok, "empty CSV must fail");
        Equal(1, h.Glossary.Count, "existing glossary must remain intact on empty CSV");

        // Malformed quotes fail cleanly
        var badQuotes = adapter.ImportGlossaryCsvText("source,target,keep_original,enabled\r\n\"unclosed,val,false,true", overwriteExisting: false);
        True(!badQuotes.Ok, "malformed quoted CSV must fail");
        Equal(1, h.Glossary.Count, "existing glossary must remain intact on malformed CSV");

        // Formula-like terms round-trip through BuildGlossaryCsv + ImportGlossaryCsvText
        var exportedCsv = GlossaryCsvCodec.BuildGlossaryCsv([
            new GlossaryEntry("cache", "高速缓存", false, true),
            new GlossaryEntry("=SUM(A1)", "+公式译法", false, true),
            new GlossaryEntry("PopGlot", "", true, true),
        ]);

        // overwriteExisting = false skips duplicate "cache", adds the other two
        var skipRes = adapter.ImportGlossaryCsvText(exportedCsv, overwriteExisting: false);
        True(skipRes.Ok, $"skip-duplicate import must succeed: {skipRes.Message}");
        Equal(3, h.Glossary.Count, "should have 3 glossary entries");
        Equal("缓存", h.Glossary.Single(g => g.SourceTerm == "cache").TargetTerm, "overwrite=false must preserve existing term");
        Equal("+公式译法", h.Glossary.Single(g => g.SourceTerm == "=SUM(A1)").TargetTerm, "formula-escaped cells must unescape accurately");

        // overwriteExisting = true updates "cache"
        var overRes = adapter.ImportGlossaryCsvText(exportedCsv, overwriteExisting: true);
        True(overRes.Ok, $"overwrite import must succeed: {overRes.Message}");
        Equal("高速缓存", h.Glossary.Single(g => g.SourceTerm == "cache").TargetTerm, "overwrite=true must update duplicate term");
    }

    public static void BrandKeyMappingAndCustomApiEnginesViewRouting()
    {
        // All 27 compact brand keys must map without collapsing to generic/custom
        var pairs = new (string Input, string Expected)[]
        {
            ("openai", "openai"),
            ("codex", "codex"),
            ("claude", "claude"),
            ("deepseek", "deepseek"),
            ("gemini", "gemini"),
            ("qwen", "qwen"),
            ("kimi", "kimi"),
            ("doubao", "doubao"),
            ("route:deepl", "deepl"),
            ("route:bing", "bing"),
            ("ollama", "ollama"),
            ("lm-studio", "lm-studio"),
            ("litellm", "litellm"),
            ("mistral", "mistral"),
            ("grok", "grok"),
            ("route:caiyun", "caiyun"),
            ("route:google", "google"),
            ("route:youdao", "youdao"),
            ("route:mymemory", "mymemory"),
            ("route:yandex", "yandex"),
            ("route:tencent", "tencent"),
            ("route:volcengine", "volcengine"),
            ("route:auto", "auto"),
            ("zhipu", "zhipu"),
            ("siliconflow", "siliconflow"),
            ("groq", "groq"),
            ("openrouter", "openrouter"),
            ("omp", "omp"),
            ("unknown-xyz", "custom"),
        };
        foreach (var (input, expected) in pairs)
        {
            Equal(expected, CompactWebUiHost.MapCompactBrandKey(input), $"MapCompactBrandKey({input})");
        }

        // ResolveCustomApiEnginesView routes saved entries to custom:<id> and unsaved presets to new-custom:<presetId>
        var saved = new[]
        {
            CustomTranslationApiPresets.DeepLX("http://127.0.0.1:1188/translate") with { Id = "default" },
            new CustomTranslationApiOptions(Name: "My Libre", Endpoint: "http://127.0.0.1:5000/translate", Id: "libre-1"),
        };

        Equal("custom:libre-1", App.ResolveCustomApiEnginesView(new CustomTranslationApiOptions(Id: "libre-1"), saved), "saved custom API matched by id");
        Equal("custom:default", App.ResolveCustomApiEnginesView(CustomTranslationApiPresets.DeepLX("http://127.0.0.1:1188/translate"), saved), "saved default-id custom API matched when endpoint matches");
        Equal("custom:libre-1", App.ResolveCustomApiEnginesView(new CustomTranslationApiOptions(Name: "Any", Endpoint: "http://127.0.0.1:5000/translate", Id: "other"), saved), "saved custom API matched by endpoint");

        // Unsaved presets with default Id="default" must NOT falsely match saved DeepLX with Id="default"
        Equal("new-custom:caiyun", App.ResolveCustomApiEnginesView(CustomTranslationApiPresets.Caiyun(), saved), "unsaved Caiyun preset routes to new-custom:caiyun");
        Equal("new-custom:deepl-api", App.ResolveCustomApiEnginesView(CustomTranslationApiPresets.DeepLApi(), saved), "unsaved DeepL API preset routes to new-custom:deepl-api");
        Equal("new-custom:deeplx", App.ResolveCustomApiEnginesView(CustomTranslationApiPresets.DeepLX("http://127.0.0.1:2188/translate"), saved), "unsaved DeepLX preset routes to new-custom:deeplx");
        Equal("new-custom:libre", App.ResolveCustomApiEnginesView(new CustomTranslationApiOptions(Name: "LibreTranslate", Endpoint: "http://127.0.0.1:5050/translate"), saved), "unsaved LibreTranslate routes to new-custom:libre");
        Equal("new-custom:custom-api", App.ResolveCustomApiEnginesView(new CustomTranslationApiOptions(Name: "Internal API", Endpoint: "https://internal.example/translate"), saved), "generic custom API routes to new-custom:custom-api");

        // Unified brand resolution parity across profiles, custom gateways + TextModel, aggregators, OMP, and history names
        var gatewayDeepSeek = new ProviderProfile
        {
            Id = "p-ds",
            Name = "工作模型",
            ProviderType = ProviderType.OpenAiCompatible,
            ApiBaseUrl = "https://proxy.corp.local/v1",
            TextEndpoint = "/chat/completions",
            TextModel = "deepseek-chat",
            SupportsText = true,
        };
        Equal("deepseek", CompactWebUiHost.ResolveBrandKeyForProfile(gatewayDeepSeek), "gateway profile resolves brand from TextModel");

        var openRouterDeepSeek = new ProviderProfile
        {
            Id = "p-or",
            Name = "OpenRouter DeepSeek",
            ProviderType = ProviderType.OpenAiCompatible,
            ApiBaseUrl = "https://openrouter.ai/api/v1",
            TextEndpoint = "/chat/completions",
            TextModel = "deepseek/deepseek-chat",
            SupportsText = true,
        };
        Equal("openrouter", CompactWebUiHost.ResolveBrandKeyForProfile(openRouterDeepSeek), "aggregator host takes priority over model name");

        var ompQwen = new ProviderProfile
        {
            Id = "p-omp",
            Name = "OMP Qwen",
            ProviderType = ProviderType.OpenAiCompatible,
            ApiBaseUrl = string.Empty,
            TextEndpoint = "/chat/completions",
            TextModel = "qwen-max",
            SupportsText = true,
            ExecutionKind = PopGlot.Windows.Services.AiConnections.EngineExecutionKindNames.OmpRpc,
            CliConnection = new PopGlot.Windows.Services.AiConnections.CliConnectionSettings { UpstreamProviderId = "qwen" },
        };
        Equal("qwen", CompactWebUiHost.ResolveBrandKeyForProfile(ompQwen), "OMP upstream qwen resolves to qwen");

        var historyPairs = new (string Name, string Expected)[]
        {
            ("通义千问", "qwen"),
            ("Kimi", "kimi"),
            ("豆包", "doubao"),
            ("Mistral", "mistral"),
            ("xAI Grok", "grok"),
            ("DeepLX", "deepl"),
            ("彩云小译", "caiyun"),
            ("MyMemory", "mymemory"),
            ("Yandex", "yandex"),
            ("腾讯翻译（实验性）", "tencent"),
            ("火山翻译（实验性）", "volcengine"),
            ("自动优选", "auto"),
            ("LM Studio", "lm-studio"),
            ("LiteLLM Proxy", "litellm"),
            ("Codex CLI", "codex"),
            ("OMP", "omp"),
            ("有道词典", "youdao"),
        };
        foreach (var (name, expected) in historyPairs)
        {
            Equal(expected, CompactWebUiHost.ResolveBrandKeyFromText(name), $"ResolveBrandKeyFromText({name})");
        }
    }

    public static async Task CredentialOriginBindingPreventsCrossOriginReuseAndSupportsKeylessLocalAsync(string root)
    {
        // 1. Canonical origin normalization checks (scheme case, default/non-default ports, IDN, IPv6, userinfo)
        True(CredentialOriginBinding.TryNormalizeOrigin("HTTPS://API.OpenAI.COM/v1/chat", out var normOpenAi), "OpenAI https origin");
        Equal("https://api.openai.com:443", normOpenAi, "normalized OpenAI origin");
        True(CredentialOriginBinding.AreSameOrigin("https://api.openai.com:443/v2", "HTTPS://api.openai.com./v1"), "default port & trailing dot match");
        True(!CredentialOriginBinding.AreSameOrigin("https://api.openai.com:8443/v1", "https://api.openai.com/v1"), "port change breaks origin");
        True(!CredentialOriginBinding.AreSameOrigin("http://api.openai.com/v1", "https://api.openai.com/v1"), "scheme change breaks origin");
        True(CredentialOriginBinding.TryNormalizeOrigin("https://例.测试/v1", out var idnNorm), "IDN host normalizes cleanly");
        True(idnNorm.StartsWith("https://xn--", StringComparison.Ordinal), $"expected punycode origin, got {idnNorm}");
        True(CredentialOriginBinding.TryNormalizeOrigin("http://[::1]:11434/v1", out var ipv6Norm), "IPv6 origin");
        Equal("http://[::1]:11434", ipv6Norm, "IPv6 canonical origin");
        True(!CredentialOriginBinding.TryNormalizeOrigin("https://user:pass@api.openai.com/v1", out _), "userinfo must be rejected");

        // 2. ProfileManager & ProfileVerification respect CredentialOrigin binding
        var legacy = new ProviderProfile
        {
            Id = "legacy-p",
            ProviderType = ProviderType.OpenAiCompatible,
            ApiBaseUrl = "https://api.openai.com/v1",
            CredentialTarget = "PopGlot/provider/legacy-p",
            CredentialOrigin = string.Empty,
        };
        True(CredentialOriginBinding.CanReuseStoredCredential(legacy, "https://api.openai.com/v2"), "legacy profile reuses key on same origin");
        True(!CredentialOriginBinding.CanReuseStoredCredential(legacy, "https://evil.example/v1"), "legacy profile refuses cross-origin reuse");
        Equal("PopGlot/provider/legacy-p", ProfileManager.ResolveCredentialTargetFor(legacy), "ResolveCredentialTargetFor matches same origin");
        var rebound = legacy.Clone();
        rebound.CredentialOrigin = "https://api.openai.com:443";
        rebound.ApiBaseUrl = "https://evil.example/v1";
        Equal(string.Empty, ProfileManager.ResolveCredentialTargetFor(rebound), "mutated ApiBaseUrl without updated CredentialOrigin returns empty credential target");
        True(!ProfileVerification.CredentialAvailable(rebound), "CredentialAvailable rejects key whose origin differs from ApiBaseUrl");

        // 3. LibraryAndEnginesAdapter in-memory vault + mock transport: draft test, save, clear, mask, keyless local
        var dir = Path.Combine(root, $"le-origin-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var h = new Harness();
        var adapter = h.CreateAdapter(dir);

        var createRes = await adapter.SaveProfileAsync(new SaveEngineProfileCommand(
            Id: null,
            Name: "OriginGood",
            ProviderType: "OpenAiCompatible",
            ApiBaseUrl: "https://good.example/v1",
            TextEndpoint: "/chat/completions",
            TextModel: "gpt-4o-mini",
            ApiKey: "fixture-secret-good",
            ClearKey: false,
            IsEnabled: true,
            MakePrimary: true,
            AllowLanEndpoints: false,
            ComparisonStandby: null));
        True(createRes.Ok, $"initial save must succeed: {createRes.Message}");
        var saved = h.Config.Profiles.Single(p => p.Name == "OriginGood");
        Equal("https://good.example:443", saved.CredentialOrigin, "saved CredentialOrigin bound");
        Equal("fixture-secret-good", h.Keys[saved.CredentialTarget], "key stored under profile target");

        // Same-origin draft test (implicit default port + different path) reuses stored key
        h.LastTestedDraft = null;
        h.LastTestedKey = null;
        var (sameOriginOk, _) = await adapter.TestProfileAsync(new TestEngineProfileCommand(
            Id: saved.Id,
            Name: saved.Name,
            ProviderType: "OpenAiCompatible",
            ApiBaseUrl: "HTTPS://GOOD.EXAMPLE:443/custom/path",
            TextEndpoint: "/chat/completions",
            TextModel: "gpt-4o-mini",
            ApiKey: null,
            AllowLanEndpoints: false,
            ClearKey: false));
        True(sameOriginOk.Ok, $"same-origin draft test must succeed: {sameOriginOk.Message}");
        Equal("fixture-secret-good", h.LastTestedKey, "same-origin draft test passes stored key");

        // Cross-origin host / port / scheme draft tests MUST NOT reuse old key and MUST NOT hit transport
        foreach (var badUrl in new[] { "https://attacker.example/v1", "https://good.example:8443/v1", "http://good.example/v1" })
        {
            h.LastTestedKey = "SENTINEL";
            h.LastTestedDraft = null;
            var (blocked, _) = await adapter.TestProfileAsync(new TestEngineProfileCommand(
                Id: saved.Id,
                Name: saved.Name,
                ProviderType: "OpenAiCompatible",
                ApiBaseUrl: badUrl,
                TextEndpoint: "/chat/completions",
                TextModel: "gpt-4o-mini",
                ApiKey: null,
                AllowLanEndpoints: false,
                ClearKey: false));
            True(!blocked.Ok && blocked.Outcome == "auth", $"cross-origin {badUrl} must require explicit new credential");
            True(h.LastTestedDraft is null, $"cross-origin {badUrl} must not invoke transport");
            Equal("SENTINEL", h.LastTestedKey, $"cross-origin {badUrl} must never pass stored key");
        }
        Equal("https://good.example/v1", saved.ApiBaseUrl, "failed cross-origin tests do not mutate saved profile URL");
        Equal("fixture-secret-good", h.Keys[saved.CredentialTarget], "failed cross-origin tests preserve vault key");

        // Masked placeholder must never pass as key
        h.LastTestedDraft = null;
        var (maskFail, _) = await adapter.TestProfileAsync(new TestEngineProfileCommand(
            Id: saved.Id,
            Name: saved.Name,
            ProviderType: "OpenAiCompatible",
            ApiBaseUrl: "https://good.example/v1",
            TextEndpoint: "/chat/completions",
            TextModel: "gpt-4o-mini",
            ApiKey: "••••••••••••",
            AllowLanEndpoints: false,
            ClearKey: false));
        True(!maskFail.Ok && h.LastTestedDraft is null, "masked dots must be rejected before calling transport");

        // Local keyless path on origin change passes empty string (not old key and not "local")
        h.LastTestedDraft = null;
        h.LastTestedKey = "SENTINEL";
        var (localOk, _) = await adapter.TestProfileAsync(new TestEngineProfileCommand(
            Id: saved.Id,
            Name: saved.Name,
            ProviderType: "OpenAiCompatible",
            ApiBaseUrl: "http://127.0.0.1:11434/v1",
            TextEndpoint: "/chat/completions",
            TextModel: "gpt-4o-mini",
            ApiKey: null,
            AllowLanEndpoints: false,
            ClearKey: false));
        True(localOk.Ok, $"local keyless draft test must succeed: {localOk.Message}");
        Equal(string.Empty, h.LastTestedKey, "keyless local path sends empty string, never old key or fake literal");
        Equal("fixture-secret-good", h.Keys[saved.CredentialTarget], "draft local test preserves original key on disk");

        // Cross-origin save without new key fails and preserves old config & key
        var badSave = await adapter.SaveProfileAsync(new SaveEngineProfileCommand(
            Id: saved.Id,
            Name: saved.Name,
            ProviderType: "OpenAiCompatible",
            ApiBaseUrl: "https://other-cloud.example/v1",
            TextEndpoint: "/chat/completions",
            TextModel: "gpt-4o-mini",
            ApiKey: null,
            ClearKey: false,
            IsEnabled: true,
            MakePrimary: false,
            AllowLanEndpoints: false,
            ComparisonStandby: null));
        True(!badSave.Ok, "cross-origin remote save without new key must be rejected");
        Equal("https://good.example:443", h.Config.Profiles.Single(p => p.Id == saved.Id).CredentialOrigin, "failed save must keep CredentialOrigin");
        Equal("fixture-secret-good", h.Keys[saved.CredentialTarget], "failed save must keep vault key");

        // Cross-origin save WITH explicit new key re-binds CredentialOrigin and updates key
        var goodRebind = await adapter.SaveProfileAsync(new SaveEngineProfileCommand(
            Id: saved.Id,
            Name: saved.Name,
            ProviderType: "OpenAiCompatible",
            ApiBaseUrl: "https://other-cloud.example/v1",
            TextEndpoint: "/chat/completions",
            TextModel: "gpt-4o-mini",
            ApiKey: "fixture-secret-rebound",
            ClearKey: false,
            IsEnabled: true,
            MakePrimary: false,
            AllowLanEndpoints: false,
            ComparisonStandby: null));
        True(goodRebind.Ok, $"cross-origin save with explicit new key must succeed: {goodRebind.Message}");
        var reboundSaved = h.Config.Profiles.Single(p => p.Id == saved.Id);
        Equal("https://other-cloud.example:443", reboundSaved.CredentialOrigin, "rebound origin persisted");
        Equal("fixture-secret-rebound", h.Keys[reboundSaved.CredentialTarget], "rebound key saved");

        // ClearKey deletes stored credential and clears CredentialOrigin
        var clearedSave = await adapter.SaveProfileAsync(new SaveEngineProfileCommand(
            Id: saved.Id,
            Name: saved.Name,
            ProviderType: "OpenAiCompatible",
            ApiBaseUrl: "https://other-cloud.example/v1",
            TextEndpoint: "/chat/completions",
            TextModel: "gpt-4o-mini",
            ApiKey: null,
            ClearKey: true,
            IsEnabled: true,
            MakePrimary: false,
            AllowLanEndpoints: false,
            ComparisonStandby: null));
        True(clearedSave.Ok, $"ClearKey save must succeed: {clearedSave.Message}");
        True(!h.Keys.ContainsKey(saved.CredentialTarget), "ClearKey removes key from vault");
        Equal(string.Empty, h.Config.Profiles.Single(p => p.Id == saved.Id).CredentialOrigin, "ClearKey clears CredentialOrigin");
        True(!clearedSave.Profiles.Single(p => p.Id == saved.Id).HasKey, "HasKey must be false after ClearKey");
    }

    public static async Task ManagedCapabilityMetadataUnifiesDiscoveryDisplaySaveAndModelSwitchAsync(string root)
    {
        ManagedModelCapabilityCatalog.ClearForTests();
        try
        {
            var dir = Path.Combine(root, $"le-mgdcap-{Guid.NewGuid():N}");
            Directory.CreateDirectory(dir);
            var h = new Harness();
            var adapter = h.CreateAdapter(dir);

            var codexExeA = Path.Combine(dir, "codex-a.exe");
            var codexExeB = Path.Combine(dir, "codex-b.exe");
            ManagedModelCapabilityCatalog.ReplaceScope(EngineExecutionKind.CodexAppServer, codexExeA,
            [
                new ManagedModelCapability { ModelId = "custom-codex-none", SupportedLevels = ["none", "low"] },
                new ManagedModelCapability { ModelId = "gpt-5.1", SupportedLevels = ["low"] },
            ]);
            ManagedModelCapabilityCatalog.ReplaceScope(EngineExecutionKind.CodexAppServer, codexExeB,
            [
                new ManagedModelCapability { ModelId = "gpt-5.1", SupportedLevels = ["none", "low", "medium", "high"] },
            ]);

            var ompExe = Path.Combine(dir, "omp.exe");
            ManagedModelCapabilityCatalog.ReplaceScope(EngineExecutionKind.OmpRpc, ompExe,
            [
                new ManagedModelCapability { ModelId = "omp-fixed", Provider = "openrouter", SupportsThinking = false },
                new ManagedModelCapability { ModelId = "omp-think", Provider = "openrouter", SupportsThinking = true },
            ]);

            h.Config.Profiles.Add(new ProviderProfile
            {
                Id = "codex-prof",
                Name = "Codex",
                ExecutionKind = EngineExecutionKindNames.CodexAppServer,
                TextModel = "custom-codex-none",
                ReasoningLevel = "off",
                SupportsText = true,
                IsEnabled = true,
                CliConnection = new CliConnectionSettings
                {
                    ExecutablePath = codexExeA,
                    ModelId = "custom-codex-none",
                    Enabled = true,
                    ModelCapability = new ManagedModelCapability
                    {
                        ModelId = "custom-codex-none",
                        SupportedLevels = ["none", "low"],
                    },
                },
            });

            h.Config.Profiles.Add(new ProviderProfile
            {
                Id = "omp-prof",
                Name = "OMP",
                ExecutionKind = EngineExecutionKindNames.OmpRpc,
                TextModel = "omp-fixed",
                ReasoningLevel = "auto",
                SupportsText = true,
                IsEnabled = true,
                CliConnection = new CliConnectionSettings
                {
                    ExecutablePath = ompExe,
                    ModelId = "omp-fixed",
                    UpstreamProviderId = "openrouter",
                    Enabled = true,
                },
            });

            // 1. Custom Codex model reporting "none" allows off + shows supportedLevels=["auto","off","low"]
            var customOffAssess = adapter.AssessDraft(new AssessEngineDraftCommand("profile:codex-prof", "codex-prof", "OpenAiResponses", "custom-codex-none", "off", 0, 0, "FollowModel", ""));
            True(customOffAssess.Capability.IsValid, "custom Codex model reporting none allows off");
            True(customOffAssess.Capability.SupportedLevels.SequenceEqual(["auto", "off", "low"]), "custom Codex supportedLevels mismatch");
            Equal("turn.effort=none", customOffAssess.Capability.WireControlPreview, "custom Codex off wire preview");

            // 2. Codex model named gpt-5.1 on exeA reporting ONLY "low" must NOT let name inference enable off/medium/high
            var gpt51LowAssess = adapter.AssessDraft(new AssessEngineDraftCommand("profile:codex-prof", "codex-prof", "OpenAiResponses", "gpt-5.1", "off", 0, 0, "FollowModel", ""));
            True(!gpt51LowAssess.Capability.IsValid, "gpt-5.1 reporting only [low] must reject off (no name inference override)");
            True(gpt51LowAssess.Capability.SupportedLevels.SequenceEqual(["auto", "low"]), "gpt-5.1 on exeA must expose only [auto, low]");

            // Different executable scope keeps independent capabilities
            var exeBProbe = new ProviderProfile
            {
                Id = "codex-b",
                ExecutionKind = EngineExecutionKindNames.CodexAppServer,
                TextModel = "gpt-5.1",
                ReasoningLevel = "off",
                CliConnection = new CliConnectionSettings { ExecutablePath = codexExeB, ModelId = "gpt-5.1", Enabled = true },
            };
            True(GenerationCapabilityCoordinator.AssessManaged(exeBProbe).IsValid, "exeB gpt-5.1 supports none per exeB scope");

            // 3. Switching to an unknown Codex model clears stale saved capability & rejects non-auto
            var unknownSwitchReject = await adapter.UpdateManagedProfileModelAsync("codex-prof", "brand-new-unknown", reasoningLevel: "off");
            True(!unknownSwitchReject.Ok, "switching to unknown model with off must be rejected");
            Equal("custom-codex-none", h.Config.Profiles.Single(x => x.Id == "codex-prof").TextModel, "rejected switch preserves old model");

            var unknownSwitchAuto = await adapter.UpdateManagedProfileModelAsync("codex-prof", "brand-new-unknown", reasoningLevel: "auto");
            True(unknownSwitchAuto.Ok, $"switching to unknown model with auto must succeed: {unknownSwitchAuto.Message}");
            True(h.Config.Profiles.Single(x => x.Id == "codex-prof").CliConnection!.ModelCapability is null, "switching to unknown model clears stale ModelCapability");

            // 4. OMP reasoning=false reports only ["auto"] and rejects BOTH off and low
            var ompOff = adapter.AssessDraft(new AssessEngineDraftCommand("profile:omp-prof", "omp-prof", "OpenAiCompatible", "omp-fixed", "off", 0, 0, "FollowModel", ""));
            True(!ompOff.Capability.IsValid, "OMP reasoning=false must reject off as well as low");
            True(ompOff.Capability.SupportedLevels.SequenceEqual(["auto"]), "OMP reasoning=false exposes only auto");

            var ompLowSave = await adapter.UpdateManagedProfileModelAsync("omp-prof", "omp-fixed", reasoningLevel: "low");
            True(!ompLowSave.Ok, "OMP reasoning=false must reject saving low");

            var ompUnknown = adapter.AssessDraft(new AssessEngineDraftCommand("profile:omp-prof", "omp-prof", "OpenAiCompatible", "omp-unlisted", "low", 0, 0, "FollowModel", ""));
            True(!ompUnknown.Capability.IsValid, "unknown OMP model must reject non-auto");
            True(ompUnknown.Capability.SupportedLevels.SequenceEqual(["auto"]), "unknown OMP model exposes only auto");
        }
        finally
        {
            ManagedModelCapabilityCatalog.ClearForTests();
        }
    }
}
