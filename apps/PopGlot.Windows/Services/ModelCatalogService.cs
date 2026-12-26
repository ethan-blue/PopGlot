using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace PopGlot.Windows.Services;

/// <summary>Tri-state capability. Never guessed from a model name.</summary>
internal enum CapabilityState
{
    Supported,
    Unsupported,
    Unknown,
}

/// <summary>
/// One model as the provider's catalog declares it. A catalog that carries no
/// input-modality information yields <see cref="CapabilityState.Unknown"/> —
/// the UI must then ask the user to confirm or verify before treating the
/// model as vision-capable.
/// </summary>
internal sealed record ModelDescriptor(
    string Id,
    CapabilityState TextGeneration,
    CapabilityState VisionInput,
    string CapabilitySource);

internal sealed record ModelCatalogResult(
    IReadOnlyList<ModelDescriptor> Models,
    Uri Endpoint,
    long ElapsedMs,
    string ProviderKind);

internal sealed record FreeModelProviderPreset(
    string Id,
    string DisplayName,
    string Description,
    string BaseUrl,
    ProviderType ProviderType,
    string TextEndpoint,
    string DefaultModel,
    bool RequiresApiKey,
    string FreeTierHint,
    string? EnvVarName,
    bool IsLocalRuntime,
    bool IsDomestic);

/// <summary>Loads the models exposed by the provider draft without saving it.</summary>
internal static class ModelCatalogService
{
    private const long MaxResponseBytes = 1_048_576;

    public static IReadOnlyList<FreeModelProviderPreset> CuratedFreePresets { get; } =
    [
        new(
            Id: "siliconflow",
            DisplayName: "SiliconFlow（硅基流动）",
            Description: "国内直连开源模型平台，注册含免费额度",
            BaseUrl: "https://api.siliconflow.cn/v1",
            ProviderType: ProviderType.OpenAiCompatible,
            TextEndpoint: "/chat/completions",
            DefaultModel: "Qwen/Qwen2.5-7B-Instruct",
            RequiresApiKey: true,
            FreeTierHint: "部分小参数开源模型永久免费，国内直连低延迟",
            EnvVarName: "SILICONFLOW_API_KEY",
            IsLocalRuntime: false,
            IsDomestic: true),
        new(
            Id: "groq",
            DisplayName: "Groq",
            Description: "低延迟推理服务，提供每日免费额度",
            BaseUrl: "https://api.groq.com/openai/v1",
            ProviderType: ProviderType.OpenAiCompatible,
            TextEndpoint: "/chat/completions",
            DefaultModel: "llama-3.1-8b-instant",
            RequiresApiKey: true,
            FreeTierHint: "免费开发者额度，适合实时输入翻译",
            EnvVarName: "GROQ_API_KEY",
            IsLocalRuntime: false,
            IsDomestic: false),
        new(
            Id: "openrouter",
            DisplayName: "OpenRouter",
            Description: "模型聚合平台，支持带 :free 后缀的免费模型",
            BaseUrl: "https://openrouter.ai/api/v1",
            ProviderType: ProviderType.OpenAiCompatible,
            TextEndpoint: "/chat/completions",
            DefaultModel: "meta-llama/llama-3.2-3b-instruct:free",
            RequiresApiKey: true,
            FreeTierHint: "内置多款 :free 免费模型",
            EnvVarName: "OPENROUTER_API_KEY",
            IsLocalRuntime: false,
            IsDomestic: false),
        new(
            Id: "zhipu",
            DisplayName: "智谱 GLM",
            Description: "国内直连，glm-4-flash 长期免费调用",
            BaseUrl: "https://open.bigmodel.cn/api/paas/v4",
            ProviderType: ProviderType.OpenAiCompatible,
            TextEndpoint: "/chat/completions",
            DefaultModel: "glm-4-flash",
            RequiresApiKey: true,
            FreeTierHint: "glm-4-flash 免费，无需代理直连",
            EnvVarName: "ZHIPU_API_KEY",
            IsLocalRuntime: false,
            IsDomestic: true),
        new(
            Id: "ollama",
            DisplayName: "Ollama（本地）",
            Description: "本机运行开源模型，离线免费无密钥",
            BaseUrl: "http://localhost:11434/v1",
            ProviderType: ProviderType.OpenAiCompatible,
            TextEndpoint: "/chat/completions",
            DefaultModel: "",
            RequiresApiKey: false,
            FreeTierHint: "本机离线运行，零成本",
            EnvVarName: null,
            IsLocalRuntime: true,
            IsDomestic: true),
        new(
            Id: "lm-studio",
            DisplayName: "LM Studio（本地）",
            Description: "本机桌面端模型服务，离线免费无密钥",
            BaseUrl: "http://localhost:1234/v1",
            ProviderType: ProviderType.OpenAiCompatible,
            TextEndpoint: "/chat/completions",
            DefaultModel: "",
            RequiresApiKey: false,
            FreeTierHint: "本机离线运行，零成本",
            EnvVarName: null,
            IsLocalRuntime: true,
            IsDomestic: true),
    ];

    internal static async Task<ModelCatalogResult> FetchAsync(
        ProviderSettings settings,
        string apiKey,
        CancellationToken cancellationToken = default,
        HttpMessageHandler? testHandler = null,
        TimeSpan? wholeRequestTimeout = null)
    {
        var endpointClass = ProviderSettings.ClassifyEndpoint(settings.ApiBaseUrl);
        if (endpointClass != EndpointClass.Loopback)
        {
            if (settings.SafeDevMode)
            {
                throw new InvalidOperationException("安全离线模式已开启；未发送远程模型列表请求。");
            }
            if (!settings.NetworkEnabled)
            {
                throw new InvalidOperationException("网络翻译未启用；未发送远程模型列表请求。");
            }
            if (endpointClass == EndpointClass.PrivateNetwork && !settings.AllowLanEndpoints)
            {
                throw new InvalidOperationException("该模型目录位于局域网的另一台设备；需在设置中单独允许局域网模型后才会访问。");
            }
        }

        var adapter = CatalogAdapter.For(settings);
        var (uri, request) = adapter.BuildRequest(settings, apiKey);
        using var ownedRequest = request;
        var stopwatch = Stopwatch.StartNew();
        var timeout = wholeRequestTimeout ?? TimeSpan.FromSeconds(15);
        using var ownedClient = testHandler is not null
            ? new HttpClient(testHandler) { Timeout = Timeout.InfiniteTimeSpan }
            : null;
        var httpClient = ownedClient ?? ProxyHttpClientFactory.GetClient(
            ProxyConfig.FromCurrentSettings(),
            TimeSpan.FromSeconds(5),
            timeout);
        // Bound the ENTIRE exchange (headers + streamed body read) with one
        // linked CTS so a server that stalls after sending HTTP 200 headers
        // cannot pin ReadCappedAsync indefinitely.
        using var wholeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        wholeCts.CancelAfter(timeout);
        var wholeToken = wholeCts.Token;

        string json;
        try
        {
            // ResponseHeadersRead: the body (possibly gzip/brotli decompressed by
            // the handler) must never be buffered wholesale by HttpClient — the
            // 1 MiB cap is enforced below on the decoded stream itself, with or
            // without a Content-Length header.
            using var response = await httpClient.SendAsync(
                ownedRequest,
                HttpCompletionOption.ResponseHeadersRead,
                wholeToken).ConfigureAwait(false);

            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                throw new InvalidOperationException("密钥无效或没有权限（HTTP 401），无法读取模型列表。");
            }
            if (response.StatusCode == HttpStatusCode.Forbidden)
            {
                throw new InvalidOperationException("服务拒绝了模型列表请求（HTTP 403）。");
            }
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                throw new InvalidOperationException("模型列表请求被限流（HTTP 429），请稍后再试。");
            }
            response.EnsureSuccessStatusCode();

            // Header-level fast rejection; a lying or absent Content-Length is
            // still bounded by the streamed read below.
            var contentLength = response.Content.Headers.ContentLength;
            if (contentLength is > MaxResponseBytes)
            {
                throw new InvalidOperationException("模型列表响应超过 1 MiB 上限，已拒绝处理。");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(wholeToken).ConfigureAwait(false);
            json = await ReadCappedAsync(stream, MaxResponseBytes, wholeToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested &&
                                                    (wholeCts.IsCancellationRequested || ex.InnerException is TimeoutException))
        {
            throw new TimeoutException(
                $"读取模型列表超时（{Math.Max(1, (int)Math.Ceiling(timeout.TotalSeconds))} 秒），请检查网络或代理设置。",
                ex);
        }

        stopwatch.Stop();

        var models = adapter.Parse(json);
        return new ModelCatalogResult(
            models,
            uri,
            stopwatch.ElapsedMilliseconds,
            adapter.Kind);
    }

    /// <summary>
    /// Reads at most <paramref name="maxBytes"/> decompressed bytes from the
    /// stream; a single byte more is rejected, so a server cannot expand a
    /// small (or chunked / length-less) response past the 1 MiB budget.
    /// </summary>
    private static async Task<string> ReadCappedAsync(
        Stream stream,
        long maxBytes,
        CancellationToken cancellationToken)
    {
        var buffer = new byte[81920];
        using var payload = new MemoryStream();
        long total = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken)) > 0)
        {
            total += read;
            if (total > maxBytes)
            {
                throw new InvalidOperationException("模型列表响应超过 1 MiB 上限，已拒绝处理。");
            }
            payload.Write(buffer, 0, read);
        }
        return Encoding.UTF8.GetString(payload.GetBuffer(), 0, (int)payload.Length);
    }

    internal static Uri BuildModelsUri(string baseUrl, ProviderType providerType)
    {
        var settings = CoreBridge.GetSettings() with
        {
            ProviderType = providerType,
            ApiBaseUrl = baseUrl,
        };
        return CatalogAdapter.For(settings).BuildRequest(settings, string.Empty).Endpoint;
    }

    internal static IReadOnlyList<string> ParseModels(string json, ProviderType providerType)
    {
        var settings = CoreBridge.GetSettings() with { ProviderType = providerType };
        return CatalogAdapter.For(settings).Parse(json)
            .Select(model => model.Id)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();
    }
}

/// <summary>
/// Protocol-specific catalog access. Each adapter owns the list URL, the
/// auth headers and the response shape; none of them invent capabilities.
/// </summary>
internal interface ICatalogAdapter
{
    string Kind { get; }

    (Uri Endpoint, HttpRequestMessage Request) BuildRequest(
        ProviderSettings settings, string apiKey);

    IReadOnlyList<ModelDescriptor> Parse(string json);
}

internal static class CatalogAdapter
{
    private static readonly HashSet<string> SensitiveHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "authorization",
        "proxy-authorization",
        "cookie",
        "set-cookie",
        "x-api-key",
        "api-key",
        "x-goog-api-key",
    };

    internal static bool IsSensitiveHeader(string headerName) =>
        !string.IsNullOrWhiteSpace(headerName) && SensitiveHeaders.Contains(headerName.Trim());

    internal static void ApplySafeExtraHeaders(
        HttpRequestMessage request,
        IEnumerable<KeyValuePair<string, string>> extraHeaders)
    {
        foreach (var header in extraHeaders)
        {
            if (string.IsNullOrWhiteSpace(header.Key) || IsSensitiveHeader(header.Key))
            {
                continue;
            }
            request.Headers.TryAddWithoutValidation(header.Key.Trim(), header.Value);
        }
    }

    internal static ICatalogAdapter For(ProviderSettings settings) => settings.ProviderType switch
    {
        ProviderType.GeminiGenerateContent => new GeminiCatalogAdapter(),
        ProviderType.AnthropicMessages => new AnthropicCatalogAdapter(),
        _ => new OpenAiCompatibleCatalogAdapter(),
    };

    internal static Uri BuildUri(string baseUrl, string path, string? query = null, bool allowLanEndpoints = false)
    {
        var trimmed = baseUrl.Trim().TrimEnd('/');
        if (!trimmed.Contains("://", StringComparison.Ordinal))
        {
            trimmed = "https://" + trimmed;
        }
        var full = trimmed + (path.StartsWith('/') ? path : "/" + path) + (query ?? string.Empty);
        var uri = new Uri(full, UriKind.Absolute);
        if (uri.Scheme == Uri.UriSchemeHttp)
        {
            var endpointClass = ProviderSettings.ClassifyEndpoint(uri.GetLeftPart(UriPartial.Authority));
            if (endpointClass == EndpointClass.Internet ||
                (endpointClass == EndpointClass.PrivateNetwork && !allowLanEndpoints))
            {
                throw new InvalidOperationException("公网或未授权的局域网模型目录必须使用 HTTPS。");
            }
        }
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
        {
            throw new InvalidOperationException("模型目录只支持 HTTP(S) 地址。");
        }
        return uri;
    }

    internal static string AppendPathOnce(string baseUrl, string versionPrefix, string suffix)
    {
        var trimmed = baseUrl.Trim().TrimEnd('/');
        return trimmed.EndsWith(versionPrefix, StringComparison.OrdinalIgnoreCase)
            ? suffix
            : versionPrefix + suffix;
    }
}

/// <summary>
/// OpenAI-compatible catalog: GET {base}/models with a bearer token. The
/// response carries ids only — no input modality — so every model reports
/// Unknown vision capability.
/// </summary>
internal sealed class OpenAiCompatibleCatalogAdapter : ICatalogAdapter
{
    public string Kind => "OpenAI 兼容";

    public (Uri Endpoint, HttpRequestMessage Request) BuildRequest(
        ProviderSettings settings, string apiKey)
    {
        var uri = CatalogAdapter.BuildUri(settings.ApiBaseUrl, "/models", allowLanEndpoints: settings.AllowLanEndpoints);
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }
        CatalogAdapter.ApplySafeExtraHeaders(request, settings.ExtraHeaders);
        return (uri, request);
    }

    public IReadOnlyList<ModelDescriptor> Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var data = document.RootElement.GetProperty("data");
        var models = new List<ModelDescriptor>();
        foreach (var item in data.EnumerateArray())
        {
            var id = item.GetProperty("id").GetString();
            if (!string.IsNullOrWhiteSpace(id))
            {
                models.Add(new ModelDescriptor(
                    id, CapabilityState.Unknown, CapabilityState.Unknown, $"{Kind} /models（无模态信息）"));
            }
        }
        return models;
    }
}

/// <summary>
/// Gemini catalog: GET {base}/v1beta/models with the key as a query
/// parameter. supportedGenerationMethods says which actions exist, not which
/// input modalities a model accepts, so vision stays Unknown.
/// </summary>
internal sealed class GeminiCatalogAdapter : ICatalogAdapter
{
    public string Kind => "Gemini";

    public (Uri Endpoint, HttpRequestMessage Request) BuildRequest(
        ProviderSettings settings, string apiKey)
    {
        var path = CatalogAdapter.AppendPathOnce(settings.ApiBaseUrl, "/v1beta", "/models");
        var uri = CatalogAdapter.BuildUri(settings.ApiBaseUrl, path, "?pageSize=1000", allowLanEndpoints: settings.AllowLanEndpoints);
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            request.Headers.TryAddWithoutValidation("x-goog-api-key", apiKey);
        }
        CatalogAdapter.ApplySafeExtraHeaders(request, settings.ExtraHeaders);
        return (uri, request);
    }

    public IReadOnlyList<ModelDescriptor> Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var models = new List<ModelDescriptor>();
        foreach (var item in document.RootElement.GetProperty("models").EnumerateArray())
        {
            var name = item.GetProperty("name").GetString();
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }
            var id = name.StartsWith("models/", StringComparison.Ordinal) ? name["models/".Length..] : name;
            var actions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (item.TryGetProperty("supportedGenerationMethods", out var methods))
            {
                foreach (var method in methods.EnumerateArray())
                {
                    if (method.GetString() is { } value)
                    {
                        actions.Add(value);
                    }
                }
            }
            // generateContent presence proves the model exists for generation;
            // it says nothing about image inputs, so vision stays Unknown.
            var text = actions.Count == 0 || actions.Contains("generateContent")
                ? CapabilityState.Unknown
                : CapabilityState.Unsupported;
            if (text != CapabilityState.Unsupported)
            {
                models.Add(new ModelDescriptor(id, text, CapabilityState.Unknown, $"{Kind} supportedGenerationMethods"));
            }
        }
        return models;
    }
}

/// <summary>
/// Anthropic catalog: GET {base}/v1/models with x-api-key and the
/// anthropic-version header. The response carries display metadata only.
/// </summary>
internal sealed class AnthropicCatalogAdapter : ICatalogAdapter
{
    public string Kind => "Anthropic";

    public (Uri Endpoint, HttpRequestMessage Request) BuildRequest(
        ProviderSettings settings, string apiKey)
    {
        var path = CatalogAdapter.AppendPathOnce(settings.ApiBaseUrl, "/v1", "/models");
        var uri = CatalogAdapter.BuildUri(settings.ApiBaseUrl, path, "?limit=1000", allowLanEndpoints: settings.AllowLanEndpoints);
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            request.Headers.TryAddWithoutValidation("x-api-key", apiKey);
        }
        request.Headers.TryAddWithoutValidation(
            "anthropic-version",
            string.IsNullOrWhiteSpace(settings.AnthropicVersion) ? "2023-06-01" : settings.AnthropicVersion);
        CatalogAdapter.ApplySafeExtraHeaders(request, settings.ExtraHeaders);
        return (uri, request);
    }

    public IReadOnlyList<ModelDescriptor> Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var models = new List<ModelDescriptor>();
        foreach (var item in document.RootElement.GetProperty("data").EnumerateArray())
        {
            var id = item.GetProperty("id").GetString();
            if (!string.IsNullOrWhiteSpace(id))
            {
                models.Add(new ModelDescriptor(
                    id, CapabilityState.Unknown, CapabilityState.Unknown, $"{Kind} /v1/models（无模态信息）"));
            }
        }
        return models;
    }
}
