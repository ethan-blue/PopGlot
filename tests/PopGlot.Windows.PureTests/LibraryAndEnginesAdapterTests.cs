using System.IO;
using PopGlot.Windows.Sections;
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

        public LibraryAndEnginesAdapter CreateAdapter(string dir)
        {
            var history = new HistoryStore(Path.Combine(dir, "history.json"));
            var vocab = new VocabularyStore(Path.Combine(dir, "vocab.json"));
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
                    return Task.FromResult(new TranslationResponse(
                        new TranslationResult("你好", "", "", [], []),
                        null));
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
                new SaveComparisonItemCommand("FreeProvider", "Youdao", true),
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
            OutputTokens: 2048));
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
        var exportedCsv = LibrarySection.BuildGlossaryCsv([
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
}
