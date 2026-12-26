using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PopGlot.Windows.Services;

/// <summary>A user-selected JSON translation endpoint, not an AI/chat protocol.</summary>
internal sealed record CustomTranslationApiOptions(
    string Name = "自定义翻译 API",
    string Endpoint = "",
    string RequestTemplate = "{\"q\":\"{text}\",\"source\":\"{sourceBase}\",\"target\":\"{targetBase}\",\"format\":\"text\"}",
    string ResponsePointer = "/translatedText",
    string ApiKeyHeader = "Authorization",
    string ApiKeyPrefix = "Bearer ",
    string Id = "default",
    bool IsEnabled = true)
{
    internal string CredentialTarget
    {
        get
        {
            var idPart = string.IsNullOrWhiteSpace(Id) ? "default" : Id.Trim();
            var endpointHash = Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes((Endpoint ?? string.Empty).Trim())));
            return $"PopGlot/custom-translation/{idPart}/{endpointHash[..16]}";
        }
    }

    internal string LegacyCredentialTarget => "PopGlot/custom-translation/" +
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes((Endpoint ?? string.Empty).Trim())))[..24];
}

internal sealed record CustomTranslationApiStore(
    string? ActiveId,
    IReadOnlyList<CustomTranslationApiOptions> Items);

internal static partial class CustomTranslationApi
{
    private static readonly object StoreGate = new();
    private static int _revision;
    internal static int Revision => Volatile.Read(ref _revision);

    private static string? _cachedSourcePath;
    private static string? _cachedListPath;
    private static string? _cachedLegacyPath;
    private static DateTime _cachedLastWriteUtc;
    private static long _cachedLength = long.MinValue;
    private static CustomTranslationApiStore? _cachedStore;

    private static string ConfigPath => Path.Combine(StoragePaths.CoreConfigDirectory, "custom-translation-api.json");
    private static string ListConfigPath => Path.Combine(StoragePaths.CoreConfigDirectory, "custom-translation-api-list.json");
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    internal static Func<CustomTranslationApiOptions>? OptionsLoaderForTest { get; set; }

    /// <summary>Path of the most recent corrupt custom API config backup, if any.</summary>
    internal static string? LastQuarantinePath { get; private set; }

    internal static void InvalidateCacheForTests()
    {
        lock (StoreGate)
        {
            _cachedSourcePath = null;
            _cachedListPath = null;
            _cachedLegacyPath = null;
            _cachedLastWriteUtc = default;
            _cachedLength = long.MinValue;
            _cachedStore = null;
            LastQuarantinePath = null;
            Interlocked.Increment(ref _revision);
        }
    }

    private static CustomTranslationApiOptions NormalizeEntry(CustomTranslationApiOptions item, string? fallbackId = null)
    {
        var id = string.IsNullOrWhiteSpace(item.Id) ? (fallbackId ?? Guid.NewGuid().ToString("N")[..8]) : item.Id.Trim();
        var name = string.IsNullOrWhiteSpace(item.Name) ? "自定义翻译 API" : item.Name.Trim();
        return item with { Id = id, Name = name };
    }

    internal static CustomTranslationApiStore LoadStoreStrict()
    {
        lock (StoreGate)
        {
            var listPath = ListConfigPath;
            var legacyPath = ConfigPath;

            if (File.Exists(listPath))
            {
                var store = JsonSerializer.Deserialize<CustomTranslationApiStore>(File.ReadAllText(listPath))
                    ?? throw new JsonException("自定义翻译 API 配置文件格式无效。");
                var seen = new HashSet<string>(StringComparer.Ordinal);
                var items = new List<CustomTranslationApiOptions>();
                foreach (var raw in store.Items ?? [])
                {
                    var normalized = NormalizeEntry(raw);
                    if (seen.Add(normalized.Id))
                    {
                        items.Add(normalized);
                    }
                }
                var activeId = !string.IsNullOrWhiteSpace(store.ActiveId) && items.Any(x => x.Id == store.ActiveId)
                    ? store.ActiveId
                    : items.FirstOrDefault(x => x.IsEnabled)?.Id ?? items.FirstOrDefault()?.Id;
                return new CustomTranslationApiStore(activeId, items.AsReadOnly());
            }

            if (File.Exists(legacyPath))
            {
                var legacy = JsonSerializer.Deserialize<CustomTranslationApiOptions>(File.ReadAllText(legacyPath))
                    ?? throw new JsonException("旧版自定义翻译 API 配置文件格式无效。");
                if (!string.IsNullOrWhiteSpace(legacy.Endpoint))
                {
                    var normalized = NormalizeEntry(legacy, "default");
                    return new CustomTranslationApiStore(normalized.Id, [normalized]);
                }
            }

            return new CustomTranslationApiStore(null, []);
        }
    }

    internal static CustomTranslationApiStore LoadStore()
    {
        lock (StoreGate)
        {
            var listPath = ListConfigPath;
            var legacyPath = ConfigPath;

            if (File.Exists(listPath))
            {
                try
                {
                    var info = new FileInfo(listPath);
                    var lastWriteUtc = info.LastWriteTimeUtc;
                    var length = info.Length;
                    if (_cachedStore is not null &&
                        string.Equals(_cachedSourcePath, listPath, StringComparison.OrdinalIgnoreCase) &&
                        _cachedLastWriteUtc == lastWriteUtc &&
                        _cachedLength == length)
                    {
                        return _cachedStore;
                    }

                    var store = JsonSerializer.Deserialize<CustomTranslationApiStore>(File.ReadAllText(listPath));
                    if (store is not null)
                    {
                        var seen = new HashSet<string>(StringComparer.Ordinal);
                        var items = new List<CustomTranslationApiOptions>();
                        foreach (var raw in store.Items ?? [])
                        {
                            var normalized = NormalizeEntry(raw);
                            if (seen.Add(normalized.Id))
                            {
                                items.Add(normalized);
                            }
                        }
                        var activeId = !string.IsNullOrWhiteSpace(store.ActiveId) && items.Any(x => x.Id == store.ActiveId)
                            ? store.ActiveId
                            : items.FirstOrDefault(x => x.IsEnabled)?.Id ?? items.FirstOrDefault()?.Id;
                        var resolved = new CustomTranslationApiStore(activeId, items.AsReadOnly());
                        _cachedSourcePath = listPath;
                        _cachedListPath = listPath;
                        _cachedLegacyPath = legacyPath;
                        _cachedLastWriteUtc = lastWriteUtc;
                        _cachedLength = length;
                        _cachedStore = resolved;
                        return resolved;
                    }
                }
                catch (JsonException)
                {
                    QuarantineCorruptFileLocked(listPath);
                    return new CustomTranslationApiStore(null, []);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return new CustomTranslationApiStore(null, []);
                }
            }

            if (File.Exists(legacyPath))
            {
                try
                {
                    var info = new FileInfo(legacyPath);
                    var lastWriteUtc = info.LastWriteTimeUtc;
                    var length = info.Length;
                    if (_cachedStore is not null &&
                        string.Equals(_cachedSourcePath, legacyPath, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(_cachedListPath, listPath, StringComparison.OrdinalIgnoreCase) &&
                        _cachedLastWriteUtc == lastWriteUtc &&
                        _cachedLength == length)
                    {
                        return _cachedStore;
                    }

                    var legacy = JsonSerializer.Deserialize<CustomTranslationApiOptions>(File.ReadAllText(legacyPath));
                    if (legacy is not null && !string.IsNullOrWhiteSpace(legacy.Endpoint))
                    {
                        var normalized = NormalizeEntry(legacy, "default");
                        var resolved = new CustomTranslationApiStore(normalized.Id, [normalized]);
                        _cachedSourcePath = legacyPath;
                        _cachedListPath = listPath;
                        _cachedLegacyPath = legacyPath;
                        _cachedLastWriteUtc = lastWriteUtc;
                        _cachedLength = length;
                        _cachedStore = resolved;
                        return resolved;
                    }
                }
                catch (JsonException)
                {
                    QuarantineCorruptFileLocked(legacyPath);
                    return new CustomTranslationApiStore(null, []);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return new CustomTranslationApiStore(null, []);
                }
            }

            if (_cachedStore is not null &&
                _cachedSourcePath is null &&
                string.Equals(_cachedListPath, listPath, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(_cachedLegacyPath, legacyPath, StringComparison.OrdinalIgnoreCase) &&
                _cachedLength == -1)
            {
                return _cachedStore;
            }

            var empty = new CustomTranslationApiStore(null, []);
            _cachedSourcePath = null;
            _cachedListPath = listPath;
            _cachedLegacyPath = legacyPath;
            _cachedLastWriteUtc = default;
            _cachedLength = -1;
            _cachedStore = empty;
            return empty;
        }
    }

    private static void WriteStoreLocked(CustomTranslationApiStore store)
    {
        var listPath = ListConfigPath;
        AtomicFileWriter.WriteText(listPath, JsonSerializer.Serialize(store, JsonOptions));
        try
        {
            var info = new FileInfo(listPath);
            _cachedSourcePath = listPath;
            _cachedListPath = listPath;
            _cachedLegacyPath = ConfigPath;
            _cachedLastWriteUtc = info.LastWriteTimeUtc;
            _cachedLength = info.Length;
            _cachedStore = store with { Items = store.Items.ToList().AsReadOnly() };
        }
        catch (IOException)
        {
            _cachedStore = null;
        }
        Interlocked.Increment(ref _revision);
    }

    internal static string? LoadApiKeyFor(CustomTranslationApiOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var primary = CredentialStore.LoadApiKey(options.CredentialTarget);
        if (!string.IsNullOrEmpty(primary))
        {
            return primary;
        }
        var legacyTarget = options.LegacyCredentialTarget;
        if (!string.Equals(legacyTarget, options.CredentialTarget, StringComparison.Ordinal))
        {
            var legacy = CredentialStore.LoadApiKey(legacyTarget);
            if (!string.IsNullOrEmpty(legacy))
            {
                return legacy;
            }
        }
        return primary;
    }

    internal static IReadOnlyList<CustomTranslationApiOptions> LoadAll()
    {
        if (OptionsLoaderForTest is { } loader)
        {
            return [loader()];
        }
        return LoadStore().Items;
    }

    internal static CustomTranslationApiOptions LoadActive(string? preferredId = null)
    {
        if (OptionsLoaderForTest is { } loader)
        {
            return loader();
        }
        var store = LoadStore();
        if (store.Items.Count == 0)
        {
            return new CustomTranslationApiOptions();
        }
        if (!string.IsNullOrWhiteSpace(preferredId))
        {
            var matched = store.Items.FirstOrDefault(x => string.Equals(x.Id, preferredId, StringComparison.Ordinal));
            if (matched is not null && matched.IsEnabled)
            {
                return matched;
            }
        }
        if (!string.IsNullOrWhiteSpace(store.ActiveId))
        {
            var storeActive = store.Items.FirstOrDefault(x => string.Equals(x.Id, store.ActiveId, StringComparison.Ordinal));
            if (storeActive is not null && storeActive.IsEnabled)
            {
                return storeActive;
            }
        }
        return store.Items.FirstOrDefault(x => x.IsEnabled) ?? new CustomTranslationApiOptions();
    }

    internal static CustomTranslationApiOptions Load()
    {
        if (OptionsLoaderForTest is { } loader)
        {
            return loader();
        }
        string? preferredId = null;
        try { preferredId = OutboundPolicy.SettingsLoader().ActiveCustomTranslationApiId; }
        catch { }
        return LoadActive(preferredId);
    }

    /// <summary>
    /// Strict mutation loader: propagates IO/access errors so a transient lock
    /// never wipes other saved APIs, and quarantines corrupt JSON before
    /// allowing recovery so the user is never permanently locked out.
    /// Callers hold StoreGate.
    /// </summary>
    private static CustomTranslationApiStore LoadStoreForMutationLocked()
    {
        try
        {
            return LoadStoreStrict();
        }
        catch (JsonException)
        {
            var corruptPath = File.Exists(ListConfigPath) ? ListConfigPath : ConfigPath;
            QuarantineCorruptFileLocked(corruptPath);
            return new CustomTranslationApiStore(null, []);
        }
    }

    private static void QuarantineCorruptFileLocked(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return;
            }
            byte[] originalHash;
            using (var original = File.OpenRead(path))
            {
                originalHash = SHA256.HashData(original);
            }
            var directory = Path.GetDirectoryName(path) ?? ".";
            var prefix = Path.GetFileName(path) + ".corrupt-";
            foreach (var existing in Directory.EnumerateFiles(directory, prefix + "*"))
            {
                try
                {
                    using var candidate = File.OpenRead(existing);
                    if (SHA256.HashData(candidate).AsSpan().SequenceEqual(originalHash))
                    {
                        LastQuarantinePath = existing;
                        return;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
            var basePath = $"{path}.corrupt-{DateTimeOffset.UtcNow:yyyyMMddHHmmssfff}";
            var quarantinePath = basePath;
            for (var suffix = 2; File.Exists(quarantinePath); suffix++)
            {
                quarantinePath = $"{basePath}-{suffix}";
            }
            File.Copy(path, quarantinePath, overwrite: false);
            LastQuarantinePath = quarantinePath;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    internal static void Save(CustomTranslationApiOptions options) => SaveEntry(options, setActive: true);

    internal static CustomTranslationApiOptions SaveEntry(CustomTranslationApiOptions options, bool setActive = false)
    {
        var allowLan = OutboundPolicy.TryResolveLiveSettings()?.AllowLanEndpoints ?? false;
        Validate(options, allowLan);
        lock (StoreGate)
        {
            var store = LoadStoreForMutationLocked();
            var items = store.Items.ToList();
            var incomingId = string.IsNullOrWhiteSpace(options.Id) || options.Id == "__new__"
                ? Guid.NewGuid().ToString("N")[..8]
                : options.Id.Trim();
            var normalized = NormalizeEntry(options with { Id = incomingId }, incomingId);
            var existingIdx = items.FindIndex(x => string.Equals(x.Id, normalized.Id, StringComparison.Ordinal));
            if (existingIdx >= 0)
            {
                items[existingIdx] = normalized;
            }
            else
            {
                items.Add(normalized);
            }
            var activeId = setActive || string.IsNullOrWhiteSpace(store.ActiveId) ? normalized.Id : store.ActiveId;
            WriteStoreLocked(new CustomTranslationApiStore(activeId, items));
            return normalized;
        }
    }

    internal static CustomTranslationApiStore SetEnabled(string id, bool enabled)
    {
        CustomTranslationApiStore updated;
        var changed = false;
        lock (StoreGate)
        {
            var store = LoadStoreForMutationLocked();
            var items = store.Items.ToList();
            var idx = items.FindIndex(x => string.Equals(x.Id, id, StringComparison.Ordinal));
            if (idx < 0)
            {
                return store;
            }
            items[idx] = items[idx] with { IsEnabled = enabled };
            var nextActiveId = store.ActiveId;
            if (!enabled && string.Equals(store.ActiveId, id, StringComparison.Ordinal))
            {
                nextActiveId = items.FirstOrDefault(x => x.IsEnabled)?.Id ?? store.ActiveId;
            }
            updated = new CustomTranslationApiStore(nextActiveId, items);
            WriteStoreLocked(updated);
            changed = true;
        }
        if (changed && !enabled)
        {
            ProfileManager.PruneComparisonSettingsInStore();
        }
        return updated;
    }

    /// <summary>
    /// Replaces the whole list with <paramref name="store"/> (normalized: ids
    /// deduplicated, active id validated). Used by backup restore only; the
    /// endpoint-bound keys stay in the OS credential store and are not part of
    /// this call. Returns the store that was actually written.
    /// </summary>
    internal static CustomTranslationApiStore RestoreStore(CustomTranslationApiStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        lock (StoreGate)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var items = new List<CustomTranslationApiOptions>();
            foreach (var raw in store.Items ?? [])
            {
                var normalized = NormalizeEntry(raw);
                if (seen.Add(normalized.Id))
                {
                    items.Add(normalized);
                }
            }
            var activeId = !string.IsNullOrWhiteSpace(store.ActiveId) && items.Any(x => x.Id == store.ActiveId)
                ? store.ActiveId
                : items.FirstOrDefault(x => x.IsEnabled)?.Id ?? items.FirstOrDefault()?.Id;
            var updated = new CustomTranslationApiStore(activeId, items);
            WriteStoreLocked(updated);
            return updated;
        }
    }

    internal static CustomTranslationApiStore DeleteEntry(string id)
    {
        CustomTranslationApiStore updated;
        lock (StoreGate)
        {
            var store = LoadStoreForMutationLocked();
            var items = store.Items.Where(x => !string.Equals(x.Id, id, StringComparison.Ordinal)).ToList();
            var nextActiveId = string.Equals(store.ActiveId, id, StringComparison.Ordinal)
                ? items.FirstOrDefault(x => x.IsEnabled)?.Id ?? items.FirstOrDefault()?.Id
                : store.ActiveId;
            updated = new CustomTranslationApiStore(nextActiveId, items);
            WriteStoreLocked(updated);
        }
        ProfileManager.PruneComparisonSettingsInStore();
        return updated;
    }

    internal static void Validate(CustomTranslationApiOptions options, bool allowLanEndpoints = false)
    {
        if (options.Name is null || options.Endpoint is null || options.RequestTemplate is null ||
            options.ResponsePointer is null || options.ApiKeyHeader is null || options.ApiKeyPrefix is null)
            throw new ArgumentException("自定义接口配置字段不能为 null。");
        if (!Uri.TryCreate(options.Endpoint, UriKind.Absolute, out var uri) ||
            !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Fragment))
            throw new ArgumentException("请填写 HTTPS 完整请求地址；仅本机回环地址允许 HTTP，不允许 URL 用户名密码或片段。");
        var endpointClass = ProviderSettings.ClassifyEndpoint(options.Endpoint);
        if (endpointClass == EndpointClass.PrivateNetwork && !allowLanEndpoints)
            throw new ArgumentException("局域网自定义翻译接口需要开启「允许局域网请求」权限。");
        if (uri.Scheme != "https" && !(uri.Scheme == "http" && endpointClass is EndpointClass.Loopback or EndpointClass.PrivateNetwork))
            throw new ArgumentException("请填写 HTTPS 完整请求地址；仅本机回环（或已授权的局域网）地址允许 HTTP，不允许 URL 用户名密码或片段。");
        if (options.Endpoint.Length > 2048 || options.RequestTemplate.Length > 32768 || options.ResponsePointer.Length > 1024)
            throw new ArgumentException("自定义接口配置超出长度限制。");
        if (!string.IsNullOrEmpty(uri.Query))
            throw new ArgumentException("请将请求参数放在 JSON 请求体中，不要在 URL 查询参数中存放密钥或正文。");
        if (JsonNode.Parse(options.RequestTemplate) is not JsonObject)
            throw new ArgumentException("请求模板必须是 JSON 对象。");
        if (!options.RequestTemplate.Contains("{text}", StringComparison.Ordinal))
            throw new ArgumentException("请求模板必须包含 {text}，否则不会发送待译文本。");
        if (options.ResponsePointer.Length > 0 && !options.ResponsePointer.StartsWith('/'))
            throw new ArgumentException("响应路径使用 JSON Pointer，例如 /translatedText 或 /data/0/text。");
        var header = options.ApiKeyHeader;
        if (header.Length > 128 || header.Any(c => !(char.IsAsciiLetterOrDigit(c) || c == '-')) ||
            header.Equals("Host", StringComparison.OrdinalIgnoreCase) ||
            header.Equals("Cookie", StringComparison.OrdinalIgnoreCase) ||
            header.StartsWith("Proxy-", StringComparison.OrdinalIgnoreCase) ||
            header.StartsWith("Content-", StringComparison.OrdinalIgnoreCase) ||
            options.ApiKeyPrefix.Contains('\r') || options.ApiKeyPrefix.Contains('\n'))
            throw new ArgumentException("密钥请求头或前缀无效。使用 Authorization / Bearer 或 X-Api-Key 等字段。");
    }

    [GeneratedRegex(@"\{(text|source|target|sourceBase|targetBase|sourceUpper|targetUpper|apiKey)\}", RegexOptions.CultureInvariant)]
    private static partial Regex TemplatePlaceholderRegex();

    internal static string BuildBody(CustomTranslationApiOptions options, string text, string source, string target, string key)
    {
        var body = JsonNode.Parse(options.RequestTemplate)!;
        var sourceIsAuto = string.Equals(
            LanguageCatalog.Normalize(source),
            LanguageCatalog.Auto,
            StringComparison.OrdinalIgnoreCase);
        // Single-pass expansion: user text containing {apiKey} must remain literal,
        // never be expanded a second time into a credential.
        string Replace(string value) => TemplatePlaceholderRegex().Replace(value, match => match.Groups[1].Value switch
            {
                "text" => text, "source" => source, "target" => target, "apiKey" => key,
                "sourceBase" => source.Split('-')[0], "targetBase" => target.Split('-')[0],
                "sourceUpper" => source.Split('-')[0].ToUpperInvariant(),
                "targetUpper" => target.Split('-')[0].ToUpperInvariant(), _ => match.Value,
            });
        void Visit(JsonNode? node)
        {
            if (node is JsonObject obj)
            {
                foreach (var pair in obj.ToArray())
                {
                    if (pair.Value is JsonValue v && v.TryGetValue<string>(out var s))
                    {
                        if (sourceIsAuto && s is "{source}" or "{sourceBase}" or "{sourceUpper}")
                        {
                            obj.Remove(pair.Key);
                            continue;
                        }
                        obj[pair.Key] = Replace(s);
                    }
                    else Visit(pair.Value);
                }
            }
            else if (node is JsonArray arr)
            {
                for (var i = 0; i < arr.Count; i++)
                {
                    if (arr[i] is JsonValue v && v.TryGetValue<string>(out var s)) arr[i] = Replace(s);
                    else Visit(arr[i]);
                }
            }
        }
        Visit(body);
        return body.ToJsonString();
    }

    internal static string ParseResponse(string json, string pointer)
    {
        using var doc = JsonDocument.Parse(json);
        var value = doc.RootElement;
        foreach (var part in pointer.Split('/').Skip(1))
        {
            var key = part.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);
            if (value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var property)) value = property;
            else if (value.ValueKind == JsonValueKind.Array && int.TryParse(key, out var i) && i >= 0 && i < value.GetArrayLength()) value = value[i];
            else throw new InvalidOperationException("响应中没有配置的译文字段，请检查 JSON Pointer。");
        }
        if (value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(value.GetString()))
            throw new InvalidOperationException("译文字段为空或不是字符串；未把 HTTP 成功当成翻译成功。");
        return value.GetString()!;
    }

    internal static async Task<TranslationResponse> TranslateAsync(string text, string source, string target,
        FreeEngineAuthorization authorization, CancellationToken cancellationToken,
        CustomTranslationApiOptions? optionsOverride = null, string? keyOverride = null, bool clearKey = false)
    {
        var options = optionsOverride ?? Load();
        if (!options.IsEnabled)
        {
            throw new TranslationErrorException(
                TranslationErrorKind.Configuration,
                $"自定义翻译 API「{options.Name}」已在设置中停用。");
        }
        var key = clearKey
            ? string.Empty
            : (keyOverride is not null ? keyOverride : LoadApiKeyFor(options) ?? string.Empty);
        if (!OutboundPolicy.TryAuthorizeCustomApi(authorization.Settings, options, key, out var denial, out _))
        {
            throw new TranslationErrorException(
                denial?.Kind ?? TranslationErrorKind.Configuration,
                denial?.Message ?? "当前策略不允许使用该自定义翻译 API。");
        }
        SecretRedactor.Register(key);
        using var request = new HttpRequestMessage(HttpMethod.Post, options.Endpoint)
        {
            Content = new StringContent(BuildBody(options, text, source, target, key), Encoding.UTF8, "application/json"),
        };
        if (!string.IsNullOrEmpty(key) && !string.IsNullOrEmpty(options.ApiKeyHeader))
            request.Headers.Add(options.ApiKeyHeader, options.ApiKeyPrefix + key);
        if (!authorization.TryClaimSend(out var refusal)) throw new InvalidOperationException(refusal);
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var client = FreeTranslateService.GetActiveHttpClient();
        using var response = FreeTranslateService.HttpSenderOverride is { } sender
            ? await sender(request, cancellationToken).ConfigureAwait(false)
            : await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"自定义翻译 API 返回 HTTP {(int)response.StatusCode}；请检查地址、密钥和服务状态。");
        // Keep responses bounded even without Content-Length, and include body reads in the request cancellation budget.
        await using var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var output = new MemoryStream();
        var buffer = new byte[16384];
        int count;
        while ((count = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (output.Length + count > FreeTranslateService.MaxResponseBytes)
                throw new InvalidOperationException("自定义翻译响应超过 4 MiB，已停止读取。");
            output.Write(buffer, 0, count);
        }
        var translated = ParseResponse(Encoding.UTF8.GetString(output.ToArray()), options.ResponsePointer);
        return new TranslationResponse(new TranslationResult(translated, "", "", [], []),
            new ProviderDiagnostics("custom-translation", ProviderType.OpenAiCompatible,
                new Uri(options.Endpoint).Host, 1, (ushort)response.StatusCode,
                (ulong)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds),
            OverrideEngineLabel: string.IsNullOrWhiteSpace(options.Name) ? "自定义翻译 API" : options.Name);
    }
}
