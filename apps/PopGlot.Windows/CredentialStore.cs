using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using PopGlot.Windows.Services;

namespace PopGlot.Windows;

internal sealed partial class CredentialStore : ICredentialVault
{
    public const string DefaultTargetName = "PopGlot/OpenAICompatibleApiKey";
    private const uint CredTypeGeneric = 1;
    private const uint CredPersistLocalMachine = 2;
    private const int MaxKeyCharacters = 2048;

    public static CredentialStore Instance { get; } = new();

    /// <summary>
    /// Test seam: when installed, every credential operation routes to this
    /// vault instead of Windows Credential Manager. Production leaves it null;
    /// the isolated test host installs an in-memory vault so tests can never
    /// read or write the user's real credentials. The read cache below is
    /// bypassed entirely while a vault is installed.
    /// </summary>
    internal static ICredentialVault? OverrideVault { get; set; }

    /// <summary>
    /// Test seam: replaces the Win32 <c>CredReadW</c> leg ONLY (writes and
    /// deletes still go to the real API, so this is only meaningful together
    /// with a vault-less test that never mutates). Production leaves it null.
    /// Returns null for "not found". Lets the pure host verify the cache
    /// without ever touching the Credential Manager.
    /// </summary>
    internal static Func<string, string?>? ReadThroughOverrideForTest { get; set; }

    // ---- Process-local read cache (Wave 1B) ---------------------------------
    // CredReadW is an LSA round trip (~50-150 µs, far more under AV/DPAPI
    // load) and the shell asks for the same key on every translation, every
    // UI render that shows a masked key and every connection test. A key is
    // process-wide and only ever changes through this class, so one entry
    // per target is enough:
    //   - Present=false             → tombstone: the store said "not found".
    //   - Present=true, Value≠null  → the exact string LoadApiKey returns.
    //   - Present=true, Value=null  → HasApiKey saw it; the blob is decoded
    //                                  lazily by the first LoadApiKey.
    //
    // Consistency: SaveApiKey / DeleteApiKey update or tombstone the entry
    // as part of the same operation, so no reader in this process can observe
    // a stale key after a write. An EXTERNAL writer (a second instance, the
    // Credential Manager control panel) is not observed until restart — the
    // same staleness a single-instance app already has. OverrideVault
    // bypasses the cache entirely so tests that swap the vault or mutate it
    // directly always see the vault's truth.
    private readonly record struct CachedCredential(bool Present, string? Value);

    private static readonly Lock CacheMutationGate = new();
    private static readonly ConcurrentDictionary<string, CachedCredential> ReadCache = new(StringComparer.Ordinal);
    private static long _mutationVersion;

    private static readonly CachedCredential Absent = new(Present: false, Value: null);
    private static readonly CachedCredential PresentUnloaded = new(Present: true, Value: null);

    /// <summary>Number of Win32 CredReadW calls the cache has spared since process start (diagnostic/test seam).</summary>
    internal static long CacheHitCount => Interlocked.Read(ref _cacheHitCount);

    private static long _cacheHitCount;

    internal static void ClearCacheForTests()
    {
        lock (CacheMutationGate)
        {
            Interlocked.Increment(ref _mutationVersion);
            ReadCache.Clear();
        }
    }

    private static void PublishMutation(string targetName, CachedCredential entry)
    {
        lock (CacheMutationGate)
        {
            Interlocked.Increment(ref _mutationVersion);
            ReadCache[targetName] = entry;
        }
    }

    private static void TryPublishReadThrough(string targetName, CachedCredential entry, long versionBeforeRead, bool upgradePresentUnloaded = false)
    {
        lock (CacheMutationGate)
        {
            if (Volatile.Read(ref _mutationVersion) != versionBeforeRead)
            {
                return;
            }
            if (upgradePresentUnloaded)
            {
                ReadCache[targetName] = entry;
            }
            else
            {
                ReadCache.TryAdd(targetName, entry);
            }
        }
    }

    public static void SaveApiKey(string apiKey, string targetName = DefaultTargetName)
    {
        if (OverrideVault is { } vault)
        {
            vault.SaveCredential(apiKey, targetName);
            return;
        }
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            DeleteApiKey(targetName);
            return;
        }
        if (apiKey.Length > MaxKeyCharacters)
        {
            throw new ArgumentException($"API Key 不能超过 {MaxKeyCharacters} 个字符。", nameof(apiKey));
        }

        // 0.1.35：真实密钥一出现就登记到脱敏器，之后任何文本（日志、导出、
        // Issue 正文、界面报错）里再出现这段字符串都会被替换成掩码。
        SecretRedactor.Register(apiKey);

        var secretBytes = Encoding.Unicode.GetBytes(apiKey);
        var secretPointer = Marshal.AllocCoTaskMem(secretBytes.Length);
        try
        {
            Marshal.Copy(secretBytes, 0, secretPointer, secretBytes.Length);
            var credential = new NativeCredential
            {
                Type = CredTypeGeneric,
                TargetName = targetName,
                CredentialBlobSize = (uint)secretBytes.Length,
                CredentialBlob = secretPointer,
                Persist = CredPersistLocalMachine,
                UserName = Environment.UserName,
            };
            if (!CredWrite(ref credential, 0))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "无法安全保存 API Key。");
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secretBytes);
            for (var index = 0; index < secretBytes.Length; index++)
            {
                Marshal.WriteByte(secretPointer, index, 0);
            }
            Marshal.FreeCoTaskMem(secretPointer);
        }
        // Only after CredWrite succeeded. The stored value is exactly the
        // string handed to us: LoadApiKey re-reads it as UTF-16 and trims
        // trailing NULs, which Encoding.Unicode.GetBytes never emits.
        PublishMutation(targetName, new CachedCredential(Present: true, Value: apiKey));
    }

    public static bool HasApiKey(string targetName = DefaultTargetName)
    {
        if (string.IsNullOrWhiteSpace(targetName))
        {
            return false;
        }
        if (OverrideVault is { } vault)
        {
            return vault.HasCredential(targetName);
        }
        if (ReadCache.TryGetValue(targetName, out var cached))
        {
            Interlocked.Increment(ref _cacheHitCount);
            return cached.Present;
        }
        var versionBeforeRead = Volatile.Read(ref _mutationVersion);
        if (ReadThroughOverrideForTest is { } readOverride)
        {
            var found = readOverride(targetName) is not null;
            TryPublishReadThrough(targetName, found ? PresentUnloaded : Absent, versionBeforeRead);
            return found;
        }
        if (!CredRead(targetName, CredTypeGeneric, 0, out var credentialPointer))
        {
            var error = Marshal.GetLastWin32Error();
            if (error == ErrorNotFound)
            {
                TryPublishReadThrough(targetName, Absent, versionBeforeRead);
                return false;
            }
            throw new Win32Exception(error, "无法读取 API Key 状态。");
        }
        CredFree(credentialPointer);
        // Present, blob not decoded: remember "present" so the next HasApiKey
        // is free; the first LoadApiKey fills in the value.
        TryPublishReadThrough(targetName, PresentUnloaded, versionBeforeRead);
        return true;
    }

    private const int ErrorNotFound = 1168;

    public static string? LoadApiKey(string targetName = DefaultTargetName)
    {
        if (string.IsNullOrWhiteSpace(targetName))
        {
            return null;
        }
        if (OverrideVault is { } vault)
        {
            return vault.LoadCredential(targetName);
        }
        if (ReadCache.TryGetValue(targetName, out var cached))
        {
            if (!cached.Present)
            {
                Interlocked.Increment(ref _cacheHitCount);
                return null;
            }
            if (cached.Value is not null)
            {
                Interlocked.Increment(ref _cacheHitCount);
                return cached.Value;
            }
            // Present but never decoded: fall through to the store once.
        }
        var versionBeforeRead = Volatile.Read(ref _mutationVersion);
        if (ReadThroughOverrideForTest is { } readOverride)
        {
            var overridden = readOverride(targetName);
            TryPublishReadThrough(
                targetName,
                overridden is null ? Absent : new CachedCredential(Present: true, Value: overridden),
                versionBeforeRead,
                upgradePresentUnloaded: true);
            return overridden;
        }
        if (!CredRead(targetName, CredTypeGeneric, 0, out var credentialPointer))
        {
            var error = Marshal.GetLastWin32Error();
            if (error == ErrorNotFound)
            {
                TryPublishReadThrough(targetName, Absent, versionBeforeRead);
                return null;
            }
            throw new Win32Exception(error, "无法读取 API Key。");
        }

        try
        {
            var credential = Marshal.PtrToStructure<NativeCredential>(credentialPointer);
            if (credential.CredentialBlob == 0 || credential.CredentialBlobSize == 0)
            {
                TryPublishReadThrough(targetName, Absent, versionBeforeRead);
                return null;
            }
            if (credential.CredentialBlobSize > MaxKeyCharacters * sizeof(char))
            {
                throw new InvalidOperationException("凭据管理器中的 API Key 超过安全大小上限。");
            }

            var secretBytes = new byte[credential.CredentialBlobSize];
            try
            {
                Marshal.Copy(credential.CredentialBlob, secretBytes, 0, secretBytes.Length);
                var apiKey = Encoding.Unicode.GetString(secretBytes).TrimEnd('\0');
                // 读取路径同样登记：升级后第一次读到旧密钥，日志与导出也
                // 必须知道要抹掉它。
                SecretRedactor.Register(apiKey);
                TryPublishReadThrough(
                    targetName,
                    new CachedCredential(Present: true, Value: apiKey),
                    versionBeforeRead,
                    upgradePresentUnloaded: true);
                return apiKey;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(secretBytes);
            }
        }
        finally
        {
            CredFree(credentialPointer);
        }
    }

    public static void DeleteApiKey(string targetName = DefaultTargetName)
    {
        if (string.IsNullOrWhiteSpace(targetName))
        {
            return;
        }
        if (OverrideVault is { } vault)
        {
            vault.DeleteCredential(targetName);
            return;
        }
        if (!CredDelete(targetName, CredTypeGeneric, 0))
        {
            var error = Marshal.GetLastWin32Error();
            if (error != ErrorNotFound)
            {
                throw new Win32Exception(error, "无法删除已保存的 API Key。");
            }
        }
        // Deleted (or already absent): the next read must answer "not found"
        // without a Win32 round trip, and must never resurrect the old value.
        PublishMutation(targetName, Absent);
    }

    // ICredentialVault implementation
    bool ICredentialVault.HasCredential(string target) => HasApiKey(target);
    string? ICredentialVault.LoadCredential(string target) => LoadApiKey(target);
    void ICredentialVault.SaveCredential(string secret, string target) => SaveApiKey(secret, target);
    void ICredentialVault.DeleteCredential(string target) => DeleteApiKey(target);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NativeCredential
    {
        public uint Flags;
        public uint Type;
        [MarshalAs(UnmanagedType.LPWStr)] public string TargetName;
        public nint Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint CredentialBlobSize;
        public nint CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public nint Attributes;
        public nint TargetAlias;
        [MarshalAs(UnmanagedType.LPWStr)] public string UserName;
    }

    #pragma warning disable SYSLIB1054
    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredWrite(ref NativeCredential credential, uint flags);

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredRead(string target, uint type, uint flags, out nint credential);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredDelete(string target, uint type, uint flags);

    [DllImport("advapi32.dll")]
    private static extern void CredFree(nint buffer);
    #pragma warning restore SYSLIB1054
}
