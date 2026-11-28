using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using PopGlot.Windows.Services;

namespace PopGlot.Windows.Services;

internal enum BackupValidationStatus
{
    Valid,
    CorruptedJson,
    UnsupportedHigherVersion,
    Oversized,
    EmptyPackage,
}

internal sealed record BackupValidationResult(
    BackupValidationStatus Status,
    string Message,
    UserDataBackupPackage? Package);

internal sealed record BackupDiffSummary(
    int CurrentHistoryCount,
    int BackupHistoryCount,
    int CurrentVocabularyCount,
    int BackupVocabularyCount,
    bool HasSettings,
    string SummaryText);

internal sealed record UserDataBackupPackage(
    [property: JsonPropertyName("schema_version")] int SchemaVersion,
    [property: JsonPropertyName("app_version")] string AppVersion,
    [property: JsonPropertyName("created_at_utc")] DateTimeOffset CreatedAtUtc,
    [property: JsonPropertyName("history")] IReadOnlyList<TranslationHistoryEntry>? History,
    [property: JsonPropertyName("vocabulary")] IReadOnlyList<VocabularyWord>? Vocabulary,
    [property: JsonPropertyName("shell_settings")] ShellSettings? ShellSettings,
    [property: JsonPropertyName("product_config")] CoreProductConfig? ProductConfig,
    /// <summary>Custom (non built-in) prompt templates; null in schema v1 packages.</summary>
    [property: JsonPropertyName("prompt_templates")] IReadOnlyList<PromptTemplateDto>? PromptTemplates = null,
    /// <summary>Custom translation API list (metadata only — keys live in the OS credential store); null in schema v1 packages.</summary>
    [property: JsonPropertyName("custom_translation_apis")] CustomTranslationApiStore? CustomTranslationApis = null);

/// <summary>
/// Structured migration and recovery service for PopGlot user data (R08).
/// Enforces:
/// 1. Schema versioning and forward-compatibility checks;
/// 2. Strict zero-credential export;
/// 3. Size and entry budgets;
/// 4. Differential summary preview;
/// 5. Atomic restore with automated pre-commit backup and rollback on any failure.
/// </summary>
internal static class UserDataBackupService
{
    /// <summary>v2 adds custom prompt templates and the custom translation API list.</summary>
    public const int CurrentSchemaVersion = 2;

    /// <summary>
    /// The running build's version (e.g. "0.1.44"), read from the assembly so a
    /// backup never claims a stale hardcoded release. Falls back to "0.0.0"
    /// only when the assembly carries no version at all.
    /// </summary>
    public static string CurrentAppVersion { get; } =
        typeof(UserDataBackupService).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
    public const long MaxBackupPackageBytes = 32 * 1024 * 1024; // 32 MiB budget

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>
    /// Creates a complete, portable backup package.
    /// Strictly excludes any credentials or secrets.
    /// </summary>
    public static UserDataBackupPackage CreateBackup(
        HistoryStore? historyStore,
        VocabularyStore? vocabularyStore,
        ShellSettings? shellSettings = null,
        CoreProductConfig? productConfig = null,
        IReadOnlyList<PromptTemplateDto>? promptTemplates = null,
        CustomTranslationApiStore? customTranslationApis = null)
    {
        var history = historyStore?.Load() ?? [];
        var vocabulary = vocabularyStore?.GetAll() ?? [];

        // Only user-authored templates travel: built-ins ship with every build
        // and are protected from editing anyway.
        IReadOnlyList<PromptTemplateDto>? safePrompts = promptTemplates is null
            ? null
            : promptTemplates.Where(template => !template.IsBuiltIn).Select(template => template with { PastRevisions = null }).ToList();

        // The custom API list carries endpoint/template/header metadata only;
        // the key itself is bound to the endpoint inside the OS credential
        // store and is never part of any file PopGlot writes.
        CustomTranslationApiStore? safeCustomApis = customTranslationApis is null
            ? null
            : new CustomTranslationApiStore(customTranslationApis.ActiveId, customTranslationApis.Items.Select(item => item with { }).ToList());

        // Clone configs and ensure zero secrets
        ShellSettings? safeSettings = null;
        if (shellSettings is not null)
        {
            safeSettings = shellSettings with
            {
                TranslationComparison = ComparisonSettings.NormalizeForPersistence(shellSettings.TranslationComparison),
            };
        }

        CoreProductConfig? safeConfig = null;
        if (productConfig is not null)
        {
            safeConfig = productConfig.Clone();
            // CoreProductConfig never contains secrets, only profile metadata and credential targets.
        }

        return new UserDataBackupPackage(
            SchemaVersion: CurrentSchemaVersion,
            AppVersion: CurrentAppVersion,
            CreatedAtUtc: DateTimeOffset.UtcNow,
            History: history,
            Vocabulary: vocabulary,
            ShellSettings: safeSettings,
            ProductConfig: safeConfig,
            PromptTemplates: safePrompts,
            CustomTranslationApis: safeCustomApis);
    }

    /// <summary>
    /// Serializes a backup package to JSON string.
    /// </summary>
    public static string SerializeBackup(UserDataBackupPackage package)
    {
        ArgumentNullException.ThrowIfNull(package);
        // 0.1.35：备份包是会被拷贝到别处的文件，序列化后再过一道脱敏——
        // 只要里面出现了登记过的密钥原文，落盘的就是掩码。
        return SecretRedactor.Redact(JsonSerializer.Serialize(package, JsonOptions));
    }

    /// <summary>
    /// Validates a backup JSON payload against schema version, size limits, and parse integrity.
    /// Never crashes or modifies existing state on corrupt inputs.
    /// </summary>
    public static BackupValidationResult ValidateBackup(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new BackupValidationResult(
                BackupValidationStatus.EmptyPackage,
                "备份内容为空。",
                null);
        }

        var byteCount = Encoding.UTF8.GetByteCount(json);
        if (byteCount > MaxBackupPackageBytes)
        {
            return new BackupValidationResult(
                BackupValidationStatus.Oversized,
                $"备份包体积超过 32MiB 上限（当前 {byteCount / (1024 * 1024.0):F1}MiB），拒绝处理以保护内存与存储安全。",
                null);
        }

        UserDataBackupPackage? package;
        try
        {
            package = JsonSerializer.Deserialize<UserDataBackupPackage>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            return new BackupValidationResult(
                BackupValidationStatus.CorruptedJson,
                $"备份包格式损坏或不是有效的 JSON 文件：{ex.Message}",
                null);
        }

        if (package is null)
        {
            return new BackupValidationResult(
                BackupValidationStatus.CorruptedJson,
                "备份包未包含有效的根对象。",
                null);
        }

        if (package.SchemaVersion > CurrentSchemaVersion)
        {
            return new BackupValidationResult(
                BackupValidationStatus.UnsupportedHigherVersion,
                $"备份包版本（v{package.SchemaVersion}）高于当前软件支持版本（v{CurrentSchemaVersion}），请升级 PopGlot 后重试。",
                package);
        }

        return new BackupValidationResult(
            BackupValidationStatus.Valid,
            "备份包校验通过，结构完整。",
            package);
    }

    /// <summary>
    /// Computes differential summary preview between current stores and the backup package.
    /// </summary>
    public static BackupDiffSummary AnalyzeDifferences(
        UserDataBackupPackage package,
        HistoryStore? historyStore,
        VocabularyStore? vocabularyStore)
    {
        ArgumentNullException.ThrowIfNull(package);

        var currentHistoryCount = historyStore?.Load().Count ?? 0;
        var backupHistoryCount = package.History?.Count ?? 0;

        var currentVocabCount = vocabularyStore?.GetAll().Count ?? 0;
        var backupVocabCount = package.Vocabulary?.Count ?? 0;

        var sb = new StringBuilder();
        sb.Append($"历史记录: 备份包含 {backupHistoryCount} 条（当前 {currentHistoryCount} 条）；");
        sb.Append($"生词本: 备份包含 {backupVocabCount} 个词（当前 {currentVocabCount} 词）；");
        if (package.ShellSettings is not null)
        {
            sb.Append("包含快捷键与界面外观配置；");
            var comparison = ComparisonSettings.NormalizeOrEmpty(package.ShellSettings.TranslationComparison);
            if ((comparison.Engines?.Count ?? 0) > 0)
            {
                var statusLabel = comparison.IsComparisonActive ? "已启用" : "未启用";
                sb.Append($"包含多引擎对比组（{comparison.Engines!.Count} 个成员，{statusLabel}）；");
            }
        }
        if (package.ProductConfig is not null && package.ProductConfig.Profiles.Count > 0)
        {
            sb.Append($"包含 {package.ProductConfig.Profiles.Count} 个引擎服务配置（不含凭据）；");
        }
        if (package.PromptTemplates is { Count: > 0 } prompts)
        {
            sb.Append($"包含 {prompts.Count} 个自定义提示词模板；");
        }
        if (package.CustomTranslationApis is { Items.Count: > 0 } customApis)
        {
            sb.Append($"包含 {customApis.Items.Count} 个自定义翻译 API（不含密钥）；");
        }

        return new BackupDiffSummary(
            CurrentHistoryCount: currentHistoryCount,
            BackupHistoryCount: backupHistoryCount,
            CurrentVocabularyCount: currentVocabCount,
            BackupVocabularyCount: backupVocabCount,
            HasSettings: package.ShellSettings is not null || package.ProductConfig is not null
                || package.PromptTemplates is not null || package.CustomTranslationApis is not null,
            SummaryText: sb.ToString());
    }

    /// <summary>True when the package carries custom prompt templates that need an applier.</summary>
    internal static bool HasPromptTemplates(UserDataBackupPackage? package) =>
        package?.PromptTemplates is not null;

    /// <summary>True when the package carries a custom translation API list that needs an applier.</summary>
    internal static bool HasCustomTranslationApis(UserDataBackupPackage? package) =>
        package?.CustomTranslationApis is not null;

    /// <summary>
    /// Replaces the user-authored prompt templates with <paramref name="templates"/>:
    /// custom templates absent from the list are deleted, present ones are saved
    /// with their id preserved. Built-ins are never touched. Returns the custom
    /// templates that existed before, so a failed restore can put them back.
    /// </summary>
    internal static async Task<IReadOnlyList<PromptTemplateDto>> ApplyPromptTemplatesAsync(IReadOnlyList<PromptTemplateDto> templates)
    {
        var before = CoreBridge.ListPromptTemplates().Where(template => !template.IsBuiltIn).ToList();
        foreach (var gone in before.Where(template => templates.All(keep => keep.Id != template.Id)))
        {
            await CoreBridge.DeletePromptTemplateAsync(gone.Id).ConfigureAwait(false);
        }
        foreach (var template in templates.Where(template => !template.IsBuiltIn))
        {
            await CoreBridge.SavePromptTemplateAsync(template with { IsBuiltIn = false, PastRevisions = null }).ConfigureAwait(false);
        }
        return before;
    }

    internal static bool HasEngineConfiguration(CoreProductConfig? config) =>
        config is not null &&
        (config.Profiles.Count > 0 ||
         !string.IsNullOrWhiteSpace(config.ActiveProfileId) ||
         !string.IsNullOrWhiteSpace(config.VisionProfileId) ||
         config.PreferFreeEngine);

    /// <summary>
    /// Restores data from the backup package with atomic pre-backup and rollback guarantee.
    /// If writing any store encounters an error (disk full, lock, corrupt payload),
    /// previous state is immediately restored and an honest exception is thrown.
    /// </summary>
    public static void RestoreBackup(
        UserDataBackupPackage package,
        HistoryStore historyStore,
        VocabularyStore vocabularyStore,
        Action<ShellSettings>? applySettings = null,
        Action<CoreProductConfig>? applyProductConfig = null,
        Func<CoreProductConfig>? currentProductConfigProvider = null,
        Func<IReadOnlyList<PromptTemplateDto>, Task<IReadOnlyList<PromptTemplateDto>>>? applyPromptTemplates = null,
        Action<CustomTranslationApiStore>? applyCustomTranslationApis = null)
    {
        ArgumentNullException.ThrowIfNull(package);
        ArgumentNullException.ThrowIfNull(historyStore);
        ArgumentNullException.ThrowIfNull(vocabularyStore);

        if (package.SchemaVersion > CurrentSchemaVersion)
        {
            throw new InvalidOperationException(
                $"备份包版本（v{package.SchemaVersion}）高于当前软件支持版本（v{CurrentSchemaVersion}），无法恢复。");
        }

        if (HasEngineConfiguration(package.ProductConfig) && applyProductConfig is null)
        {
            throw new InvalidOperationException(
                "备份包含翻译引擎配置，但当前恢复入口无法应用引擎配置，恢复已终止。");
        }
        // Same honesty for the v2 sections: a package that carries custom
        // prompts or custom APIs must never be "restored" while silently
        // dropping them.
        if (HasPromptTemplates(package) && applyPromptTemplates is null)
        {
            throw new InvalidOperationException(
                "备份包含自定义提示词模板，但当前恢复入口无法应用提示词模板，恢复已终止。");
        }
        if (HasCustomTranslationApis(package) && applyCustomTranslationApis is null)
        {
            throw new InvalidOperationException(
                "备份包含自定义翻译 API，但当前恢复入口无法应用自定义翻译 API，恢复已终止。");
        }

        var timestamp = DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmssfff");
        var historyPreBak = historyStore.FilePath + $".pre-restore-{timestamp}.bak";
        var vocabPreBak = vocabularyStore.StoragePath + $".pre-restore-{timestamp}.bak";

        // Snapshot existing in-memory data for rollback
        var oldHistory = historyStore.Load();
        var oldVocab = vocabularyStore.GetAll();
        var oldProductConfig = package.ProductConfig is not null && currentProductConfigProvider is not null
            ? currentProductConfigProvider().Clone()
            : null;
        CustomTranslationApiStore? oldCustomApis = null;
        if (package.CustomTranslationApis is not null && applyCustomTranslationApis is not null)
        {
            try { oldCustomApis = CustomTranslationApi.LoadStore(); } catch (Exception) { oldCustomApis = null; }
        }

        var hasHistoryPreBak = false;
        var hasVocabPreBak = false;

        // 1. Create disk backup copies if files exist
        try
        {
            if (File.Exists(historyStore.FilePath))
            {
                File.Copy(historyStore.FilePath, historyPreBak, overwrite: true);
                hasHistoryPreBak = true;
            }
            if (File.Exists(vocabularyStore.StoragePath))
            {
                File.Copy(vocabularyStore.StoragePath, vocabPreBak, overwrite: true);
                hasVocabPreBak = true;
            }
        }
        catch (Exception ex)
        {
            try
            {
                if (hasHistoryPreBak && File.Exists(historyPreBak)) File.Delete(historyPreBak);
                if (hasVocabPreBak && File.Exists(vocabPreBak)) File.Delete(vocabPreBak);
            }
            catch
            {
            }
            throw new InvalidOperationException($"创建恢复前安全备份失败，恢复已终止，未对现有数据做任何修改：{ex.Message}", ex);
        }

        // 2. Perform restoration
        var historyRestored = false;
        var vocabRestored = false;
        var productConfigApplied = false;
        var promptsApplied = false;
        var customApisApplied = false;
        var historyRollbackConfirmed = true;
        var vocabRollbackConfirmed = true;
        var productConfigRollbackConfirmed = true;
        var promptsRollbackConfirmed = true;
        var customApisRollbackConfirmed = true;
        IReadOnlyList<PromptTemplateDto>? oldPrompts = null;

        try
        {
            if (package.History is not null)
            {
                historyRestored = historyStore.RestoreEntries(package.History);
                if (!historyRestored)
                {
                    throw new IOException("历史记录写入失败或超出容量限制。");
                }
            }

            if (package.Vocabulary is not null)
            {
                vocabRestored = vocabularyStore.RestoreWords(package.Vocabulary);
                if (!vocabRestored)
                {
                    throw new IOException("生词本写入失败、文件被锁定或超出容量限制。");
                }
            }

            // Flush store writes before applying config changes
            historyStore.Flush();
            vocabularyStore.Flush();

            // Apply product config before shell settings so any UI refresh in applySettings sees updated profiles
            if (package.ProductConfig is not null && applyProductConfig is not null)
            {
                applyProductConfig(package.ProductConfig);
                productConfigApplied = true;
            }

            if (package.CustomTranslationApis is not null && applyCustomTranslationApis is not null)
            {
                applyCustomTranslationApis(package.CustomTranslationApis);
                customApisApplied = true;
            }

            if (package.PromptTemplates is not null && applyPromptTemplates is not null)
            {
                oldPrompts = applyPromptTemplates(package.PromptTemplates).GetAwaiter().GetResult();
                promptsApplied = true;
            }

            if (package.ShellSettings is not null && applySettings is not null)
            {
                applySettings(package.ShellSettings);
            }
        }
        catch (Exception ex)
        {
            // 3. Rollback immediately and record per-item outcomes honestly
            var rollbackFailures = new List<string>();
            var preservedBackups = new List<string>();

            if (historyRestored)
            {
                historyRollbackConfirmed = false;
                try
                {
                    if (historyStore.RestoreEntries(oldHistory))
                    {
                        historyStore.Flush();
                        historyRollbackConfirmed = true;
                    }
                    else
                    {
                        rollbackFailures.Add("历史记录无法写回原内容");
                    }
                }
                catch (Exception rbEx)
                {
                    rollbackFailures.Add($"历史记录回滚失败（{rbEx.Message}）");
                }

                if (!historyRollbackConfirmed && hasHistoryPreBak && File.Exists(historyPreBak))
                {
                    preservedBackups.Add(historyPreBak);
                }
            }

            if (vocabRestored)
            {
                vocabRollbackConfirmed = false;
                try
                {
                    if (vocabularyStore.RestoreWords(oldVocab))
                    {
                        vocabularyStore.Flush();
                        vocabRollbackConfirmed = true;
                    }
                    else
                    {
                        rollbackFailures.Add("生词本无法写回原内容");
                    }
                }
                catch (Exception rbEx)
                {
                    rollbackFailures.Add($"生词本回滚失败（{rbEx.Message}）");
                }

                if (!vocabRollbackConfirmed && hasVocabPreBak && File.Exists(vocabPreBak))
                {
                    preservedBackups.Add(vocabPreBak);
                }
            }

            if (productConfigApplied && oldProductConfig is not null && applyProductConfig is not null)
            {
                productConfigRollbackConfirmed = false;
                try
                {
                    applyProductConfig(oldProductConfig);
                    productConfigRollbackConfirmed = true;
                }
                catch (Exception rbEx)
                {
                    rollbackFailures.Add($"翻译引擎配置回滚失败（{rbEx.Message}）");
                }
            }

            if (promptsApplied && oldPrompts is not null && applyPromptTemplates is not null)
            {
                promptsRollbackConfirmed = false;
                try
                {
                    applyPromptTemplates(oldPrompts).GetAwaiter().GetResult();
                    promptsRollbackConfirmed = true;
                }
                catch (Exception rbEx)
                {
                    rollbackFailures.Add($"自定义提示词模板回滚失败（{rbEx.Message}）");
                }
            }

            if (customApisApplied && oldCustomApis is not null && applyCustomTranslationApis is not null)
            {
                customApisRollbackConfirmed = false;
                try
                {
                    applyCustomTranslationApis(oldCustomApis);
                    customApisRollbackConfirmed = true;
                }
                catch (Exception rbEx)
                {
                    rollbackFailures.Add($"自定义翻译 API 回滚失败（{rbEx.Message}）");
                }
            }

            if (rollbackFailures.Count == 0 &&
                historyRollbackConfirmed &&
                vocabRollbackConfirmed &&
                productConfigRollbackConfirmed &&
                promptsRollbackConfirmed &&
                customApisRollbackConfirmed)
            {
                throw new InvalidOperationException(
                    $"数据恢复失败，已触发自动回滚保护，原数据已保留未被覆盖。错误：{ex.Message}", ex);
            }

            var backupHint = preservedBackups.Count > 0
                ? $" 恢复前备份副本已保留，可手动还原：{string.Join("；", preservedBackups)}。"
                : string.Empty;
            throw new InvalidOperationException(
                $"数据恢复失败，且自动回滚未能完整恢复原数据（{string.Join("；", rollbackFailures)}）。{backupHint}原始错误：{ex.Message}",
                ex);
        }
        finally
        {
            // Clean up pre-restore backup files ONLY when restore succeeded or rollback is confirmed
            try
            {
                if (historyRollbackConfirmed && hasHistoryPreBak && File.Exists(historyPreBak))
                {
                    File.Delete(historyPreBak);
                }
                if (vocabRollbackConfirmed && hasVocabPreBak && File.Exists(vocabPreBak))
                {
                    File.Delete(vocabPreBak);
                }
            }
            catch
            {
            }
        }
    }
}
