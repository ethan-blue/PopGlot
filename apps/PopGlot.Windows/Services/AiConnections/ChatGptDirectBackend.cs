using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace PopGlot.Windows.Services.AiConnections;

/// <summary>Official ChatGPT-plan Responses endpoint; no CLI process or backend-api calls.</summary>
internal sealed class ChatGptDirectBackend(DirectConnectionSettings connection, string reasoningLevel = "auto") : ICliBackend
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly string UserAgent = "PopGlot/" +
        typeof(ChatGptDirectBackend).Assembly.GetName().Version?.ToString(3);
    private readonly CancellationTokenSource _lifetime = new();
    private CliBackendRunDiagnostics? _lastDiagnostics;
    public ushort LastStatusCode { get; private set; }
    public CliBackendRunDiagnostics? LastRunDiagnostics => _lastDiagnostics;
    internal static bool SupportsNoneEffort(string? modelId)
    {
        if (string.IsNullOrWhiteSpace(modelId)) return false;
        var model = modelId.Trim().ToLowerInvariant();
        if (model.StartsWith("openai/", StringComparison.Ordinal)) model = model[7..];
        if (!model.StartsWith("gpt-5.", StringComparison.Ordinal)) return false;
        var rest = model[6..];
        var sep = rest.IndexOfAny(['-', '.']);
        var minorSpan = sep >= 0 ? rest.AsSpan(0, sep) : rest.AsSpan();
        return int.TryParse(minorSpan, out var minor) && minor >= 1;
    }

    private string? ResolveEffort()
    {
        var normalized = ServiceDraftCoordinator.NormalizeReasoningLevel(reasoningLevel);
        return normalized switch
        {
            "auto" => null,
            "off" => SupportsNoneEffort(connection.ModelId)
                ? "none"
                : throw new InvalidOperationException(
                    $"模型 {connection.ModelId} 不支持关闭思考（none）；请改用自动或 low/medium/high，不会静默降为 minimal。"),
            "low" or "medium" or "high" => normalized,
            _ => null,
        };
    }
    private async Task<HttpRequestMessage> RequestAsync(HttpMethod method, string path, CancellationToken ct)
    {
        DirectHttp.RequirePolicy();
        if (!connection.Enabled) throw new InvalidOperationException("ChatGPT 直连未启用。");
        var token = await ChatGptOAuth.AccessTokenAsync(connection.AccountId, ct).ConfigureAwait(false);
        var request = new HttpRequestMessage(method, "https://api.openai.com/v1" + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.UserAgent.ParseAdd(UserAgent);
        return request;
    }
    public Task<CliAccountStatus> CheckAccountAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested(); DirectHttp.RequirePolicy();
        return Task.FromResult(new CliAccountStatus(ChatGptAccountStore.HasCredentials(connection.AccountId)
            ? CliConnectionState.PendingRequestVerification : CliConnectionState.NeedsLogin, null,
            "ChatGPT 官方授权直连；模型请求能力由测试翻译确认。"));
    }
    public async Task<IReadOnlyList<CliModel>> ListModelsAsync(CancellationToken ct)
    {
        using var request = await RequestAsync(HttpMethod.Get, "/models", ct).ConfigureAwait(false);
        var result = await DirectHttp.JsonAsync(request, ct).ConfigureAwait(false);
        var models = new List<CliModel>();
        if (result.TryGetProperty("models", out var backendModels) && backendModels.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in backendModels.EnumerateArray())
            {
                if (item.TryGetProperty("visibility", out var vis) && vis.GetString() != "list") continue;
                if (!item.TryGetProperty("slug", out var slugEl) || slugEl.GetString() is not { Length: > 0 } id) continue;
                var display = item.TryGetProperty("display_name", out var dn) ? dn.GetString() : null;
                models.Add(new(id, string.IsNullOrWhiteSpace(display) ? id : display));
                if (models.Count > 1000) throw new InvalidOperationException("模型列表超过上限。");
            }
        }
        else if (result.TryGetProperty("data", out var openAiModels) && openAiModels.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in openAiModels.EnumerateArray())
            {
                if (!item.TryGetProperty("id", out var idEl) || idEl.GetString() is not { Length: > 0 } id) continue;
                var display = item.TryGetProperty("display_name", out var dn) ? dn.GetString()
                    : item.TryGetProperty("name", out var nm) ? nm.GetString() : null;
                models.Add(new(id, string.IsNullOrWhiteSpace(display) ? id : display));
                if (models.Count > 1000) throw new InvalidOperationException("模型列表超过上限。");
            }
        }
        else
        {
            throw new InvalidOperationException("模型列表返回格式无法识别。");
        }
        return models;
    }
    public async Task RunAsync(string instructions, string payload, Action<string> delta, CancellationToken ct, Action? promptSubmitted = null)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetime.Token);
        using var request = await RequestAsync(HttpMethod.Post, "/responses", linked.Token).ConfigureAwait(false);
        var effort = ResolveEffort();
        var bodyMap = new Dictionary<string, object?>
        {
            ["model"] = connection.ModelId,
            ["instructions"] = instructions,
            ["input"] = new[] { new { role = "user", content = payload } },
            ["store"] = false,
            ["stream"] = true,
        };
        if (effort is not null)
        {
            bodyMap["reasoning"] = new { effort };
        }
        var effectiveReasoningLabel = effort is null ? "omitted/follow-service" : $"reasoning.effort={effort}";
        _lastDiagnostics = new CliBackendRunDiagnostics(null, effectiveReasoningLabel, false, false);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(bodyMap);
        if (bytes.Length > 12 * 1024 * 1024) throw new InvalidOperationException("请求内容超过上限。");
        request.Content = new ByteArrayContent(bytes); request.Content.Headers.ContentType = new("application/json");
        DirectHttp.RequirePolicy();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        promptSubmitted?.Invoke();
        using var response = await DirectHttp.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false);
        var headersMs = (ulong)watch.ElapsedMilliseconds;
        LastStatusCode = (ushort)response.StatusCode;
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException(response.StatusCode == System.Net.HttpStatusCode.TooManyRequests
            ? "ChatGPT 计划额度不足或请求限流，请稍后重试。" : "ChatGPT 未接受请求，请检查授权、模型和额度。");
        using var stream = await response.Content.ReadAsStreamAsync(linked.Token).ConfigureAwait(false);
        var buffer = new byte[8192]; using var frame = new MemoryStream(); var data = new StringBuilder(); long total = 0;
        bool receivedText = false; string? responseId = null; ulong? firstWireMs = null;
        bool Dispatch()
        {
            if (data.Length == 0) return false;
            var text = data.ToString(); data.Clear();
            firstWireMs ??= (ulong)watch.ElapsedMilliseconds;
            if (text == "[DONE]") throw new InvalidOperationException("直连响应缺少完成事件。");
            using var document = JsonDocument.Parse(text); var root = document.RootElement; var type = root.GetProperty("type").GetString();
            if (type == "response.created") responseId = root.GetProperty("response").GetProperty("id").GetString();
            if (root.TryGetProperty("response_id", out var id) && responseId is not null && id.GetString() != responseId)
                throw new InvalidOperationException("直连响应身份不匹配。");
            if (type is "response.failed" or "response.incomplete" or "error")
            {
                _lastDiagnostics = new CliBackendRunDiagnostics(type, effectiveReasoningLabel, false, receivedText, headersMs, firstWireMs);
                throw new InvalidOperationException("ChatGPT 未完成请求，请检查额度、模型权限或网络后重试。");
            }
            if (type is "response.function_call_arguments.delta" or "response.custom_tool_call_input.delta")
                throw new InvalidOperationException("翻译通道收到了工具调用，已停止请求。");
            if (type is "response.output_item.added" or "response.output_item.done")
            {
                var item = root.GetProperty("item"); var itemType = item.GetProperty("type").GetString();
                if (itemType is not ("message" or "reasoning")) throw new InvalidOperationException("翻译通道收到了非文字操作。");
            }
            if (type == "response.output_text.delta") { receivedText = true; delta(root.GetProperty("delta").GetString() ?? ""); }
            if (type != "response.completed") return false;
            var completed = root.GetProperty("response");
            var completedStatus = completed.GetProperty("status").GetString();
            if (completedStatus != "completed" || responseId is not null && completed.GetProperty("id").GetString() != responseId)
            {
                _lastDiagnostics = new CliBackendRunDiagnostics(completedStatus ?? "incomplete", effectiveReasoningLabel, false, receivedText, headersMs, firstWireMs);
                throw new InvalidOperationException("ChatGPT 请求没有完成。");
            }
            if (!receivedText && completed.TryGetProperty("output", out var output))
                foreach (var item in output.EnumerateArray())
                    if (item.GetProperty("type").GetString() == "message")
                        foreach (var content in item.GetProperty("content").EnumerateArray())
                            if (content.GetProperty("type").GetString() == "output_text") { receivedText = true; delta(content.GetProperty("text").GetString() ?? ""); }
            _lastDiagnostics = new CliBackendRunDiagnostics("completed", effectiveReasoningLabel, true, receivedText, headersMs, firstWireMs);
            if (!receivedText) throw new InvalidOperationException("ChatGPT 没有返回文字。");
            return true;
        }
        while (true)
        {
            var count = await stream.ReadAsync(buffer, linked.Token).ConfigureAwait(false); if (count == 0) break;
            total += count; if (total > JsonLineTransport.MaxCumulativeBytes) throw new InvalidOperationException("直连响应超过上限。");
            for (var i = 0; i < count; i++)
            {
                if (buffer[i] != '\n')
                { frame.WriteByte(buffer[i]); if (frame.Length > 1024 * 1024) throw new InvalidOperationException("直连事件超过上限。"); continue; }
                var line = StrictUtf8.GetString(frame.GetBuffer(), 0, (int)frame.Length).TrimEnd('\r'); frame.SetLength(0);
                if (line.Length == 0) { if (Dispatch()) return; }
                else if (line.StartsWith("data:", StringComparison.Ordinal))
                {
                    if (data.Length > 0) data.Append('\n'); data.Append(line[5..].TrimStart(' '));
                    if (data.Length > 1024 * 1024) throw new InvalidOperationException("直连事件超过上限。");
                }
            }
            DirectHttp.RequirePolicy();
        }
        throw new InvalidOperationException("直连响应提前结束，未标记为成功。");
    }
    public void Dispose() { _lifetime.Cancel(); _lifetime.Dispose(); }
}
