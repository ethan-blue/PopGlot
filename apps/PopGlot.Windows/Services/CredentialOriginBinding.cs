using System.Net;
using System.Net.Sockets;

namespace PopGlot.Windows.Services;

/// <summary>
/// Origin-scoped binding for stored API credentials. Stored keys are bound to
/// the canonical origin (scheme, canonical host, effective port) of the profile
/// URL they belong to, preventing draft edits or url changes from silently
/// replaying an existing API key against a different target origin.
/// </summary>
internal static class CredentialOriginBinding
{
    public static bool TryNormalizeOrigin(string? baseUrl, out string origin)
    {
        origin = string.Empty;
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            return false;
        }

        var text = baseUrl.Trim();
        if (!text.Contains("://", StringComparison.Ordinal))
        {
            if (ProviderSettings.IsLocalBaseUrl(text))
            {
                text = "http://" + text;
            }
            else
            {
                return false;
            }
        }

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri))
        {
            return false;
        }

        var scheme = uri.Scheme.ToLowerInvariant();
        if (scheme is not ("http" or "https"))
        {
            return false;
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            return false;
        }

        var rawHost = (string.IsNullOrWhiteSpace(uri.IdnHost) ? uri.DnsSafeHost : uri.IdnHost)
            .Trim()
            .TrimEnd('.')
            .ToLowerInvariant();
        if (string.IsNullOrEmpty(rawHost))
        {
            return false;
        }

        string canonicalHost;
        if (IPAddress.TryParse(rawHost, out var ip))
        {
            var canonicalIp = ip.ToString().ToLowerInvariant();
            canonicalHost = ip.AddressFamily == AddressFamily.InterNetworkV6
                ? $"[{canonicalIp}]"
                : canonicalIp;
        }
        else
        {
            canonicalHost = rawHost;
        }

        var port = uri.Port > 0
            ? uri.Port
            : (scheme == Uri.UriSchemeHttps ? 443 : 80);

        origin = $"{scheme}://{canonicalHost}:{port}";
        return true;
    }

    public static string NormalizeOrEmpty(string? baseUrl) =>
        TryNormalizeOrigin(baseUrl, out var origin) ? origin : string.Empty;

    public static string GetBoundOrigin(ProviderProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (profile.CredentialCleared)
        {
            return string.Empty;
        }
        if (!string.IsNullOrWhiteSpace(profile.CredentialOrigin))
        {
            return NormalizeOrEmpty(profile.CredentialOrigin);
        }

        // Legacy profiles saved before CredentialOrigin existed bind to their
        // persisted ApiBaseUrl origin.
        return NormalizeOrEmpty(profile.ApiBaseUrl);
    }

    public static bool AreSameOrigin(string? leftBaseUrl, string? rightBaseUrl) =>
        TryNormalizeOrigin(leftBaseUrl, out var left) &&
        TryNormalizeOrigin(rightBaseUrl, out var right) &&
        string.Equals(left, right, StringComparison.Ordinal);

    public static bool CanReuseStoredCredential(ProviderProfile? profile, string? targetBaseUrl)
    {
        if (profile is null || profile.ExecutionFacts.IsManagedExecution || profile.CredentialCleared)
        {
            return false;
        }

        var boundOrigin = GetBoundOrigin(profile);
        if (string.IsNullOrEmpty(boundOrigin))
        {
            return false;
        }

        return TryNormalizeOrigin(targetBaseUrl, out var targetOrigin) &&
               string.Equals(boundOrigin, targetOrigin, StringComparison.Ordinal);
    }

    public static string? ResolveDraftApiKey(
        string? typedKey,
        bool clearKey,
        ProviderProfile? existing,
        string? targetBaseUrl,
        Func<ProviderProfile, string?> loadStoredKey)
    {
        ArgumentNullException.ThrowIfNull(loadStoredKey);

        var cleanTyped = typedKey?.Trim();
        if (ProfileVerification.IsMaskNotAKey(cleanTyped))
        {
            cleanTyped = null;
        }

        if (clearKey)
        {
            return null;
        }

        if (!string.IsNullOrEmpty(cleanTyped))
        {
            return cleanTyped;
        }

        if (!CanReuseStoredCredential(existing, targetBaseUrl))
        {
            return null;
        }

        return loadStoredKey(existing!);
    }

    public static bool ValidateOriginChangeForSave(
        ProviderProfile? existing,
        string? targetBaseUrl,
        string? typedKey,
        bool clearKey,
        bool isLocal,
        bool hadStoredKeyForOldOrigin,
        out string error)
    {
        if (existing is null ||
            !hadStoredKeyForOldOrigin ||
            clearKey ||
            isLocal ||
            !string.IsNullOrEmpty(typedKey) ||
            CanReuseStoredCredential(existing, targetBaseUrl))
        {
            error = string.Empty;
            return true;
        }

        error = "服务地址已更换源，请填写新的 API Key，或先清除原密钥后再保存。";
        return false;
    }

    public static string ResolveSaveCredentialOrigin(
        ProviderProfile? existing,
        string? targetBaseUrl,
        bool keyWritten,
        bool clearKey,
        bool hadPreviousKey)
    {
        if (clearKey)
        {
            return string.Empty;
        }

        if (keyWritten)
        {
            return NormalizeOrEmpty(targetBaseUrl);
        }

        if (existing is not null && hadPreviousKey)
        {
            if (CanReuseStoredCredential(existing, targetBaseUrl))
            {
                return NormalizeOrEmpty(targetBaseUrl);
            }

            var bound = GetBoundOrigin(existing);
            return string.IsNullOrEmpty(bound) ? "unbound" : bound;
        }

        return string.Empty;
    }
}
