using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace PopGlot.Windows.Services;

internal sealed record UpdateCheckResult(
    bool Ok,
    bool UpToDate,
    string CurrentVersion,
    string? LatestVersion = null,
    string? ReleaseUrl = null,
    string? InstallerName = null,
    string? Error = null);

/// <summary>
/// 应用内更新检查（0.1.35，Level 3 的第一档：<b>只提示，不静默</b>）。
///
/// 只做一件事：读 GitHub Releases 的 latest，把「有没有新版、版本号多少、
/// 发布页在哪」如实告诉用户。下载与安装完全交给用户——本服务不下载任何
/// 文件、不替换任何文件、不触碰用户数据。
/// </summary>
internal static class UpdateService
{
    public const string RepositoryOwner = "ethan-blue";
    public const string RepositoryName = "PopGlot";
    internal const int MaxResponseBytes = 1024 * 1024;

    /// <summary>GitHub Releases API：只读公开信息，不需要任何令牌。</summary>
    internal const string LatestReleaseEndpoint =
        "https://api.github.com/repos/ethan-blue/PopGlot/releases/latest";

    internal const string ReleasesPageUrl = "https://github.com/ethan-blue/PopGlot/releases/latest";

    /// <summary>Test seam: replaces the HTTP boundary. Production leaves it null.</summary>
    internal static Func<string, CancellationToken, Task<string?>>? HttpGetOverride { get; set; }

    public static string CurrentVersion =>
        typeof(UpdateService).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    public static async Task<UpdateCheckResult> CheckAsync(CancellationToken cancellationToken = default)
    {
        var current = CurrentVersion;
        try
        {
            var live = OutboundPolicy.TryResolveLiveSettings();
            if (live is { SafeDevMode: true } || live is { NetworkEnabled: false } ||
                (HttpGetOverride is null && live is null))
            {
                return new UpdateCheckResult(false, true, current, Error: "离线或安全模式下跳过更新检查。");
            }

            var json = HttpGetOverride is { } getter
                ? await getter(LatestReleaseEndpoint, cancellationToken).ConfigureAwait(false)
                : await FetchLatestReleaseJsonAsync(cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(json))
            {
                return new UpdateCheckResult(false, true, current, Error: "没有读到发布信息。");
            }

            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var tag = root.TryGetProperty("tag_name", out var tagElement)
                ? tagElement.GetString()
                : null;
            var latest = Normalize(tag);
            var releaseUrl = root.TryGetProperty("html_url", out var urlElement)
                ? urlElement.GetString()
                : ReleasesPageUrl;

            // 安装包资产名：只做展示与提示，不参与任何自动下载。
            string? installerName = null;
            if (root.TryGetProperty("assets", out var assets) &&
                assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    if (!asset.TryGetProperty("name", out var nameElement))
                    {
                        continue;
                    }
                    var name = nameElement.GetString();
                    if (name is not null && name.EndsWith("-setup.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        installerName = name;
                        break;
                    }
                }
            }

            if (latest is null)
            {
                return new UpdateCheckResult(false, true, current, Error: "发布信息里没有可识别的版本号。");
            }

            return new UpdateCheckResult(
                true,
                !IsNewer(latest, current),
                current,
                latest,
                releaseUrl,
                installerName);
        }
        catch (OperationCanceledException)
        {
            return new UpdateCheckResult(false, true, current, Error: "检查已取消。");
        }
        catch (Exception exception)
        {
            // 更新检查是增值功能：网络不通、被墙、API 限流都不能打扰用户。
            return new UpdateCheckResult(false, true, current, Error: exception.Message);
        }
    }

    /// <summary>把 "v0.1.35" / "0.1.35" 规范成 "0.1.35"。</summary>
    internal static string? Normalize(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag))
        {
            return null;
        }
        var trimmed = tag.Trim();
        if (trimmed.StartsWith('v') || trimmed.StartsWith('V'))
        {
            trimmed = trimmed[1..];
        }
        return trimmed.Length == 0 ? null : trimmed;
    }

    private static async Task<string> FetchLatestReleaseJsonAsync(CancellationToken cancellationToken)
    {
        using var wholeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        wholeCts.CancelAfter(TimeSpan.FromSeconds(10));
        var ct = wholeCts.Token;

        var client = ProxyHttpClientFactory.GetClient(
            ProxyConfig.FromCurrentSettings(),
            TimeSpan.FromSeconds(5),
            TimeSpan.FromSeconds(10));
        using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseEndpoint);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("PopGlot", CurrentVersion));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

        using var response = await client.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is > MaxResponseBytes)
        {
            throw new InvalidOperationException("更新信息响应超过大小上限。");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var payload = new MemoryStream();
        var buffer = new byte[16384];
        int read;
        while ((read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            if (payload.Length + read > MaxResponseBytes)
            {
                throw new InvalidOperationException("更新信息响应超过大小上限。");
            }
            payload.Write(buffer, 0, read);
        }
        return Encoding.UTF8.GetString(payload.GetBuffer(), 0, (int)payload.Length);
    }

    /// <summary>
    /// 纯数字点分段比较（忽略 -rc.1 之类的预发布后缀之外的差异）。
    /// 任一侧无法解析时保守返回 false——宁可漏报，不可谎报。
    /// </summary>
    internal static bool IsNewer(string candidate, string current)
    {
        static bool TryParseParts(string value, out int[] parsed)
        {
            parsed = [];
            if (string.IsNullOrWhiteSpace(value))
            {
                return false;
            }
            var head = value.Split('-', 2)[0];
            var segments = head.Split('.');
            if (segments.Length == 0)
            {
                return false;
            }
            var buffer = new int[Math.Max(3, segments.Length)];
            for (var index = 0; index < segments.Length; index++)
            {
                if (!int.TryParse(segments[index], NumberStyles.None, CultureInfo.InvariantCulture, out var number))
                {
                    return false;
                }
                buffer[index] = number;
            }
            parsed = buffer;
            return true;
        }

        if (!TryParseParts(candidate, out var left) || !TryParseParts(current, out var right))
        {
            return false;
        }

        var length = Math.Max(left.Length, right.Length);
        for (var index = 0; index < length; index++)
        {
            var a = index < left.Length ? left[index] : 0;
            var b = index < right.Length ? right[index] : 0;
            if (a != b)
            {
                return a > b;
            }
        }
        return false;
    }
}
