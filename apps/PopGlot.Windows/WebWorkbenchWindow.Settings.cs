using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using PopGlot.Windows.Services;

namespace PopGlot.Windows;

internal sealed partial class WebWorkbenchWindow
{
    private static readonly HotkeyBinding InvalidHotkeySentinel = new(0, uint.MaxValue);

    private sealed record BackupPreviewEntry(
        string Token,
        string FilePath,
        string FileName,
        UserDataBackupPackage Package);

    private readonly SemaphoreSlim _settingsWriteGate = new(1, 1);
    private readonly object _backupPreviewGate = new();
    private BackupPreviewEntry? _pendingBackupPreview;

    internal Func<ShellSettings, ShellApplyOutcome>? ApplyShellSettingsCallback { get; init; }
    internal Action<bool>? SetHotkeysSuspendedCallback { get; init; }
    internal Func<IReadOnlyCollection<HotkeyBinding>>? OwnedHotkeysCallback { get; init; }
    internal Action<bool>? SelectFixedRegionCallback { get; init; }
    internal Action? PreviewFixedRegionCallback { get; init; }
    internal Action? ClearFixedRegionCallback { get; init; }
    internal Action<string>? SwitchFixedRegionCallback { get; init; }
    internal HistoryStore? SettingsHistoryStore { get; init; }
    internal VocabularyStore? SettingsVocabularyStore { get; init; }
    internal Func<string?>? BackupSavePathPicker { get; init; }
    internal Func<string?>? BackupOpenPathPicker { get; init; }

    partial void HandleSettingsMessage(JsonElement request, ref bool handled)
    {
        if (handled) return;
        if (!request.TryGetProperty("action", out var actionProp) || actionProp.ValueKind != JsonValueKind.String)
        {
            return;
        }
        var action = actionProp.GetString();
        if (string.IsNullOrEmpty(action) || !action.StartsWith("settings:", StringComparison.Ordinal))
        {
            return;
        }

        handled = true;
        var cloned = request.Clone();
        _ = HandleSettingsMessageAsync(action, cloned);
    }

    private async Task HandleSettingsMessageAsync(string action, JsonElement request)
    {
        var requestId = ReadOptionalString(request, "requestId");
        var token = _lifetime.Token;
        if (token.IsCancellationRequested) return;

        try
        {
            switch (action)
            {
                case "settings:suspendHotkeys":
                {
                    var suspended = ReadOptionalBool(request, "suspended") ?? false;
                    await Dispatcher.InvokeAsync(() => SetHotkeysSuspendedCallback?.Invoke(suspended));
                    break;
                }

                case "settings:load":
                    await RunSerializedSettingsAsync(() =>
                    {
                        PostLibraryEnginesMessage(BuildSettingsStatePayload(requestId, ok: true), token);
                        return Task.CompletedTask;
                    }, token);
                    break;

                case "settings:updateGeneral":
                    await RunSerializedSettingsAsync(() => HandleUpdateGeneralAsync(request, requestId, token), token);
                    break;

                case "settings:setHotkey":
                    try
                    {
                        // Apply the new set while recording has released the old keys.
                        await RunSerializedSettingsAsync(() => HandleSetHotkeyAsync(request, requestId, token), token);
                    }
                    finally
                    {
                        // Also restore the previous set after a rejected or invalid recording.
                        await Dispatcher.InvokeAsync(() => SetHotkeysSuspendedCallback?.Invoke(false));
                    }
                    break;

                case "settings:resetHotkeys":
                    await RunSerializedSettingsAsync(() => HandleResetHotkeysAsync(requestId, token), token);
                    break;

                case "settings:fixedRegionAction":
                    await HandleFixedRegionActionAsync(request, requestId, token);
                    break;

                case "settings:updatePrivacy":
                    await RunSerializedSettingsAsync(() => HandleUpdatePrivacyAsync(request, requestId, token), token);
                    break;

                case "settings:activatePrompt":
                    await RunSerializedSettingsAsync(() => HandleActivatePromptAsync(request, requestId, token), token);
                    break;

                case "settings:savePrompt":
                    await RunSerializedSettingsAsync(() => HandleSavePromptAsync(request, requestId, token), token);
                    break;

                case "settings:deletePrompt":
                    await RunSerializedSettingsAsync(() => HandleDeletePromptAsync(request, requestId, token), token);
                    break;

                case "settings:backupExport":
                    await HandleBackupExportAsync(requestId, token);
                    break;

                case "settings:backupPreview":
                    await HandleBackupPreviewAsync(requestId, token);
                    break;

                case "settings:backupCancel":
                    lock (_backupPreviewGate)
                    {
                        _pendingBackupPreview = null;
                    }
                    PostLibraryEnginesMessage(new { type = "settings:backupCancelled", requestId, ok = true }, token);
                    break;

                case "settings:backupImport":
                    await HandleBackupImportAsync(request, requestId, token);
                    break;

                case "settings:loadHelpArticle":
                {
                    var file = ReadOptionalString(request, "file") ?? HelpArticles[0].File;
                    PostLibraryEnginesMessage(BuildHelpArticlePayload(file, requestId), token);
                    break;
                }

                default:
                    PostLibraryEnginesMessage(BuildSettingsStatePayload(requestId, ok: false, message: "不支持的设置操作。"), token);
                    break;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            PostLibraryEnginesMessage(BuildSettingsStatePayload(requestId, ok: false, message: SecretRedactor.Redact(ex.Message)), token);
        }
    }

    private async Task RunSerializedSettingsAsync(Func<Task> action, CancellationToken token)
    {
        await _settingsWriteGate.WaitAsync(token);
        try
        {
            await action();
        }
        finally
        {
            _settingsWriteGate.Release();
        }
    }

    private async Task<(bool Ok, string? Error)> ApplyUpdatedShellAsync(Func<ShellSettings, ShellSettings> mutator)
    {
        ShellSettings? previous = null;
        ShellSettings next;
        try
        {
            next = ShellSettingsStore.Update(latest =>
            {
                previous = latest;
                var candidate = mutator(latest);
                var validationError = candidate.ValidateHotkeys();
                if (validationError is not null)
                {
                    throw new InvalidOperationException(validationError);
                }
                return candidate;
            });
        }
        catch (Exception ex)
        {
            return (false, SecretRedactor.Redact(ex.Message));
        }

        return await Dispatcher.InvokeAsync(() => ApplyPersistedShellSettings(previous!, next));
    }

    private (bool Ok, string? Error) ApplyUpdatedShellSyncOnDispatcher(ShellSettings next)
    {
        var validationError = next.ValidateHotkeys();
        if (validationError is not null)
        {
            return (false, validationError);
        }

        var applyWork = () =>
        {
            ShellSettings previous;
            try
            {
                previous = ShellSettingsStore.Load();
            }
            catch
            {
                previous = ShellSettings.Default;
            }

            try
            {
                ShellSettingsStore.Save(next);
            }
            catch (Exception ex)
            {
                return (false, SecretRedactor.Redact(ex.Message));
            }

            return ApplyPersistedShellSettings(previous, next);
        };

        return Dispatcher.CheckAccess() ? applyWork() : Dispatcher.Invoke(applyWork);
    }

    private (bool Ok, string? Error) ApplyPersistedShellSettings(ShellSettings previous, ShellSettings next)
    {
        string error;
        var recoverRuntime = false;
        try
        {
            var outcome = ApplyRuntimeShellSettings(next);
            if (outcome.Applied) return (true, null);
            error = string.IsNullOrWhiteSpace(outcome.ConflictDetail)
                ? "快捷键服务无法应用此设置。"
                : $"快捷键服务无法应用此设置（{outcome.ConflictDetail}）。";
        }
        catch (Exception ex)
        {
            error = $"应用设置失败（{SecretRedactor.Redact(ex.Message)}）。";
            recoverRuntime = true;
        }

        try
        {
            ShellSettingsStore.Save(previous);
        }
        catch (Exception ex)
        {
            return (false, $"{error}恢复原配置失败（{SecretRedactor.Redact(ex.Message)}）。");
        }

        if (recoverRuntime)
        {
            try
            {
                if (!ApplyRuntimeShellSettings(previous).Applied)
                    return (false, $"{error}原配置已写回，重新应用原设置失败。");
            }
            catch (Exception ex)
            {
                return (false, $"{error}原配置已写回，重新应用原设置失败（{SecretRedactor.Redact(ex.Message)}）。");
            }
        }
        return (false, $"{error}已恢复原配置。");
    }

    private ShellApplyOutcome ApplyRuntimeShellSettings(ShellSettings settings)
    {
        if (ApplyShellSettingsCallback is { } apply) return apply(settings);
        InterfaceKeys.Apply(settings);
        ThemeService.Apply(settings.Theme);
        App.SyncNetworkProxyToCore(settings);
        return ShellApplyOutcome.Ok();
    }

    private async Task HandleUpdateGeneralAsync(JsonElement request, string? requestId, CancellationToken token)
    {
        var key = ReadOptionalString(request, "key");
        if (string.IsNullOrWhiteSpace(key))
        {
            PostLibraryEnginesMessage(BuildSettingsStatePayload(requestId, ok: false, message: "缺少通用设置项标识。"), token);
            return;
        }

        if (string.Equals(key, "startWithWindows", StringComparison.Ordinal))
        {
            var desiredOpt = ReadOptionalBool(request, "value");
            if (desiredOpt is not { } desired)
            {
                PostLibraryEnginesMessage(BuildSettingsStatePayload(requestId, ok: false, message: "缺少开关状态参数。"), token);
                return;
            }
            var prev = ShellSettingsStore.Load();
            var (ok, err) = await ApplyUpdatedShellAsync(s => s with { StartWithWindows = desired });
            if (!ok)
            {
                PostLibraryEnginesMessage(BuildSettingsStatePayload(requestId, ok: false, message: err), token);
                return;
            }
            if (!App.SuppressStartupForTests)
            {
                var stateBefore = await StartupRegistration.ReadStateAsync(desired);
                var plan = StartupRegistration.PlanSaveAction(stateBefore);
                var regOk = await Task.Run(() => StartupRegistration.ExecuteSaveAction(plan));
                if (!regOk)
                {
                    _ = await ApplyUpdatedShellAsync(s => s with { StartWithWindows = prev.StartWithWindows });
                    PostLibraryEnginesMessage(BuildSettingsStatePayload(requestId, ok: false, message: "更新系统开机自启项未成功，已恢复原状态。"), token);
                    return;
                }
            }
            PostLibraryEnginesMessage(BuildSettingsStatePayload(requestId, ok: true, message: "已保存"), token);
            return;
        }

        if (string.Equals(key, "proxyMode", StringComparison.Ordinal))
        {
            var rawMode = (ReadOptionalString(request, "value") ?? string.Empty).Trim().ToLowerInvariant();
            NetworkProxyMode parsedMode;
            switch (rawMode)
            {
                case "system": parsedMode = NetworkProxyMode.System; break;
                case "direct": parsedMode = NetworkProxyMode.Direct; break;
                case "custom": parsedMode = NetworkProxyMode.Custom; break;
                default:
                    PostLibraryEnginesMessage(BuildSettingsStatePayload(requestId, ok: false, message: "无效的网络代理模式。"), token);
                    return;
            }

            var passedCustomUrl = ReadOptionalString(request, "customProxyUrl");
            string? validatedCustomUrl = null;
            if (parsedMode == NetworkProxyMode.Custom)
            {
                var candidate = passedCustomUrl ?? ShellSettingsStore.Load().CustomProxyUrl;
                if (string.IsNullOrWhiteSpace(candidate))
                {
                    PostLibraryEnginesMessage(BuildSettingsStatePayload(requestId, ok: false, message: "请输入代理地址，例如 http://127.0.0.1:7890 或 socks5://127.0.0.1:7891"), token);
                    return;
                }
                if (!App.TryValidateCustomProxyUrl(candidate, out validatedCustomUrl) || validatedCustomUrl is null)
                {
                    PostLibraryEnginesMessage(BuildSettingsStatePayload(requestId, ok: false, message: "代理地址格式无效，请使用 http://、https://、socks5:// 或 socks5h:// 并包含端口。"), token);
                    return;
                }
            }
            else if (passedCustomUrl is not null)
            {
                if (string.IsNullOrWhiteSpace(passedCustomUrl))
                {
                    validatedCustomUrl = null;
                }
                else if (App.TryValidateCustomProxyUrl(passedCustomUrl, out var validPassed))
                {
                    validatedCustomUrl = validPassed;
                }
                else
                {
                    PostLibraryEnginesMessage(BuildSettingsStatePayload(requestId, ok: false, message: "代理地址格式无效，请使用 http://、https://、socks5:// 或 socks5h:// 并包含端口。"), token);
                    return;
                }
            }

            var (proxyOk, proxyErr) = await ApplyUpdatedShellAsync(s => s with
            {
                NetworkProxyMode = parsedMode,
                CustomProxyUrl = parsedMode == NetworkProxyMode.Custom
                    ? ShellSettings.PreserveProxyCredentials(validatedCustomUrl, s.CustomProxyUrl)
                    : (passedCustomUrl is not null ? ShellSettings.PreserveProxyCredentials(validatedCustomUrl, s.CustomProxyUrl) : s.CustomProxyUrl),
            });
            PostLibraryEnginesMessage(BuildSettingsStatePayload(requestId, ok: proxyOk, message: proxyOk ? null : proxyErr), token);
            return;
        }

        if (string.Equals(key, "customProxyUrl", StringComparison.Ordinal))
        {
            var rawUrl = ReadOptionalString(request, "value");
            var activateCustom = ReadOptionalBool(request, "activateCustom") == true;
            if (string.IsNullOrWhiteSpace(rawUrl))
            {
                PostLibraryEnginesMessage(BuildSettingsStatePayload(requestId, ok: false, message: "请输入代理地址，例如 http://127.0.0.1:7890 或 socks5://127.0.0.1:7891"), token);
                return;
            }
            if (!App.TryValidateCustomProxyUrl(rawUrl, out var normalizedProxyUrl) || normalizedProxyUrl is null)
            {
                PostLibraryEnginesMessage(BuildSettingsStatePayload(requestId, ok: false, message: "代理地址格式无效，请使用 http://、https://、socks5:// 或 socks5h:// 并包含端口。"), token);
                return;
            }

            var (proxyOk, proxyErr) = await ApplyUpdatedShellAsync(s => s with
            {
                NetworkProxyMode = activateCustom ? NetworkProxyMode.Custom : s.NetworkProxyMode,
                CustomProxyUrl = ShellSettings.PreserveProxyCredentials(normalizedProxyUrl, s.CustomProxyUrl),
            });
            PostLibraryEnginesMessage(BuildSettingsStatePayload(
                requestId,
                ok: proxyOk,
                message: proxyOk ? $"已应用自定义代理：{normalizedProxyUrl}" : proxyErr), token);
            return;
        }

        if (string.Equals(key, "theme", StringComparison.Ordinal))
        {
            var rawTheme = (ReadOptionalString(request, "value") ?? string.Empty).Trim().ToLowerInvariant();
            ThemePreference? parsedTheme = rawTheme switch
            {
                "light" => ThemePreference.Light,
                "dark" => ThemePreference.Dark,
                "system" => ThemePreference.System,
                _ => null,
            };
            if (parsedTheme is not { } themeVal)
            {
                PostLibraryEnginesMessage(BuildSettingsStatePayload(requestId, ok: false, message: "无效的主题选项。"), token);
                return;
            }
            var (themeOk, themeErr) = await ApplyUpdatedShellAsync(s => s with { Theme = themeVal });
            PostLibraryEnginesMessage(BuildSettingsStatePayload(requestId, ok: themeOk, message: themeOk ? null : themeErr), token);
            return;
        }

        if (key is not ("closeMainWindowToTray" or "closePanelOnFocusLoss" or "copyTranslationAutomatically"
            or "floatingTriggerEnabled" or "doubleCopyTranslateEnabled" or "liveTranslateEnabled" or "checkUpdatesEnabled"))
        {
            PostLibraryEnginesMessage(BuildSettingsStatePayload(requestId, ok: false, message: "未知通用设置项。"), token);
            return;
        }

        var boolValue = ReadOptionalBool(request, "value");
        if (boolValue is not { } enabledVal)
        {
            PostLibraryEnginesMessage(BuildSettingsStatePayload(requestId, ok: false, message: "缺少开关状态参数。"), token);
            return;
        }

        var (saved, saveErr) = await ApplyUpdatedShellAsync(s => key switch
        {
            "closeMainWindowToTray" => s with { CloseMainWindowToTray = enabledVal },
            "closePanelOnFocusLoss" => s with { ClosePanelOnFocusLoss = enabledVal },
            "copyTranslationAutomatically" => s with { CopyTranslationAutomatically = enabledVal },
            "floatingTriggerEnabled" => s with { FloatingTriggerEnabled = enabledVal },
            "doubleCopyTranslateEnabled" => s with { DoubleCopyTranslateEnabled = enabledVal },
            "liveTranslateEnabled" => s with { LiveTranslateEnabled = enabledVal },
            "checkUpdatesEnabled" => s with { CheckUpdatesEnabled = enabledVal },
            _ => s,
        });

        PostLibraryEnginesMessage(BuildSettingsStatePayload(requestId, ok: saved, message: saved ? null : saveErr), token);
    }

    private async Task HandleSetHotkeyAsync(JsonElement request, string? requestId, CancellationToken token)
    {
        var slot = ReadOptionalString(request, "slot");
        var bindingText = ReadOptionalString(request, "binding");
        var explicitUnbind = ReadOptionalBool(request, "unbind") == true;
        if (string.IsNullOrWhiteSpace(slot) ||
            slot is not (
                "selection" or "screenshot" or "fixedRegion" or "quickSearch" or "showWindow" or "closePanel" or
                "ifTranslate" or "ifCopyResult" or "ifRetry" or "ifStar" or "ifSpeak" or "ifModel" or
                "ifStyle" or "ifSwap" or "ifClear" or "ifWorkbench" or "ifLibrary" or "ifEngines" or
                "ifSettings" or "ifTheme"))
        {
            PostLibraryEnginesMessage(BuildSettingsStatePayload(requestId, ok: false, message: "未知快捷键槽位。"), token);
            return;
        }

        var trimmed = bindingText?.Trim() ?? string.Empty;
        var isExplicitUnbind = explicitUnbind ||
            string.Equals(trimmed, "none", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "disabled", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "未设置", StringComparison.Ordinal);

        if (!isExplicitUnbind && string.IsNullOrEmpty(trimmed))
        {
            PostLibraryEnginesMessage(BuildSettingsStatePayload(requestId, ok: false, message: "快捷键不能为空；如需解绑请按 Backspace。"), token);
            return;
        }

        HotkeyBinding parsed;
        if (isExplicitUnbind)
        {
            parsed = HotkeyBinding.UnsetBinding;
        }
        else
        {
            parsed = HotkeyBinding.Parse(trimmed, InvalidHotkeySentinel);
            if (parsed == InvalidHotkeySentinel || parsed.IsUnset || !parsed.IsValid)
            {
                PostLibraryEnginesMessage(BuildSettingsStatePayload(requestId, ok: false, message: "快捷键需包含 Ctrl / Alt / Win 修饰键（或 F1–F24 / PrintScreen）。"), token);
                return;
            }
        }

        var (ok, err) = await ApplyUpdatedShellAsync(s => slot switch
        {
            "selection" => s with { SelectionHotkey = parsed },
            "screenshot" => s with { ScreenshotHotkey = parsed },
            "fixedRegion" => s with { FixedRegionHotkey = parsed },
            "quickSearch" => s with { QuickSearchHotkey = parsed },
            "showWindow" => s with { ShowWindowHotkey = parsed },
            "closePanel" => s with { CloseHotkey = parsed },
            "ifTranslate" => s with { InterfaceTranslateHotkey = parsed },
            "ifCopyResult" => s with { InterfaceCopyResultHotkey = parsed },
            "ifRetry" => s with { InterfaceRetryHotkey = parsed },
            "ifStar" => s with { InterfaceStarHotkey = parsed },
            "ifSpeak" => s with { InterfaceSpeakHotkey = parsed },
            "ifModel" => s with { InterfaceModelHotkey = parsed },
            "ifStyle" => s with { InterfaceStyleHotkey = parsed },
            "ifSwap" => s with { InterfaceSwapHotkey = parsed },
            "ifClear" => s with { InterfaceClearHotkey = parsed },
            "ifWorkbench" => s with { InterfaceWorkbenchHotkey = parsed },
            "ifLibrary" => s with { InterfaceLibraryHotkey = parsed },
            "ifEngines" => s with { InterfaceEnginesHotkey = parsed },
            "ifSettings" => s with { InterfaceSettingsHotkey = parsed },
            "ifTheme" => s with { InterfaceThemeHotkey = parsed },
            _ => s,
        });

        PostLibraryEnginesMessage(BuildSettingsStatePayload(
            requestId,
            ok,
            message: ok ? (parsed.IsUnset ? "已解绑快捷键" : "快捷键已生效") : (err ?? "该快捷键已被系统或其他软件占用")), token);
    }

    private async Task HandleResetHotkeysAsync(string? requestId, CancellationToken token)
    {
        await Dispatcher.InvokeAsync(() => SetHotkeysSuspendedCallback?.Invoke(false));
        var (ok, err) = await ApplyUpdatedShellAsync(s => s with
        {
            SelectionHotkey = HotkeyBinding.SelectionDefault,
            ScreenshotHotkey = HotkeyBinding.ScreenshotDefault,
            FixedRegionHotkey = HotkeyBinding.FixedRegionDefault,
            QuickSearchHotkey = HotkeyBinding.QuickSearchDefault,
            ShowWindowHotkey = HotkeyBinding.ShowWindowDefault,
            CloseHotkey = HotkeyBinding.CloseDefault,
            InterfaceTranslateHotkey = HotkeyBinding.InterfaceTranslateDefault,
            InterfaceCopyResultHotkey = HotkeyBinding.InterfaceCopyResultDefault,
            InterfaceRetryHotkey = HotkeyBinding.InterfaceRetryDefault,
            InterfaceStarHotkey = HotkeyBinding.InterfaceStarDefault,
            InterfaceSpeakHotkey = HotkeyBinding.InterfaceSpeakDefault,
            InterfaceModelHotkey = HotkeyBinding.InterfaceModelDefault,
            InterfaceStyleHotkey = HotkeyBinding.InterfaceStyleDefault,
            InterfaceSwapHotkey = HotkeyBinding.InterfaceSwapDefault,
            InterfaceClearHotkey = HotkeyBinding.InterfaceClearDefault,
            InterfaceWorkbenchHotkey = HotkeyBinding.InterfaceWorkbenchDefault,
            InterfaceLibraryHotkey = HotkeyBinding.InterfaceLibraryDefault,
            InterfaceEnginesHotkey = HotkeyBinding.InterfaceEnginesDefault,
            InterfaceSettingsHotkey = HotkeyBinding.InterfaceSettingsDefault,
            InterfaceThemeHotkey = HotkeyBinding.InterfaceThemeDefault,
        });
        PostLibraryEnginesMessage(BuildSettingsStatePayload(requestId, ok, message: ok ? "已恢复默认快捷键" : err), token);
    }

    private async Task HandleFixedRegionActionAsync(JsonElement request, string? requestId, CancellationToken token)
    {
        var kind = ReadOptionalString(request, "kind");
        await Dispatcher.InvokeAsync(() =>
        {
            switch (kind)
            {
                case "select":
                    SelectFixedRegionCallback?.Invoke(false);
                    break;
                case "preview":
                    PreviewFixedRegionCallback?.Invoke();
                    break;
                case "clear":
                    ClearFixedRegionCallback?.Invoke();
                    break;
                case "switch":
                    var id = ReadOptionalString(request, "id");
                    if (!string.IsNullOrWhiteSpace(id)) SwitchFixedRegionCallback?.Invoke(id);
                    break;
            }
        });
        PostLibraryEnginesMessage(BuildSettingsStatePayload(requestId, ok: true), token);
    }

    private async Task HandleUpdatePrivacyAsync(JsonElement request, string? requestId, CancellationToken token)
    {
        var key = ReadOptionalString(request, "key");
        if (string.IsNullOrWhiteSpace(key))
        {
            PostLibraryEnginesMessage(BuildSettingsStatePayload(requestId, ok: false, message: "缺少隐私设置项标识。"), token);
            return;
        }

        var boolValue = ReadOptionalBool(request, "value");
        if (boolValue is not { } value)
        {
            PostLibraryEnginesMessage(BuildSettingsStatePayload(requestId, ok: false, message: "缺少开关状态参数。"), token);
            return;
        }

        switch (key)
        {
            case "offlineMode":
            {
                await CoreBridge.UpdateSettingsAsync(s => s with
                {
                    SafeDevMode = value,
                    NetworkEnabled = !value,
                });
                await Dispatcher.InvokeAsync(() =>
                {
                    PushStateSync(retranslate: false);
                    RouteChanged?.Invoke();
                });
                PostLibraryEnginesMessage(BuildSettingsStatePayload(requestId, ok: true), token);
                return;
            }
            case "allowImageUpload":
            {
                await CoreBridge.UpdateSettingsAsync(s => s with
                {
                    AllowImageUploadInAuto = value,
                });
                PostLibraryEnginesMessage(BuildSettingsStatePayload(requestId, ok: true), token);
                return;
            }
            case "historyEnabled":
            {
                var (ok, err) = await ApplyUpdatedShellAsync(s => s with { HistoryEnabled = value });
                PostLibraryEnginesMessage(BuildSettingsStatePayload(requestId, ok, message: ok ? null : err), token);
                return;
            }
            case "cloudSpeechEnabled":
            {
                var (ok, err) = await ApplyUpdatedShellAsync(s => s with { CloudSpeechEnabled = value });
                PostLibraryEnginesMessage(BuildSettingsStatePayload(requestId, ok, message: ok ? null : err), token);
                return;
            }
            case "freeEngineAllowed":
            case "freeEngineConsent":
            {
                var (ok, err) = await ApplyUpdatedShellAsync(s => s with
                {
                    FreeEngineConsent = value ? FreeEngineConsent.Allowed : FreeEngineConsent.Denied,
                });
                if (!ok)
                {
                    PostLibraryEnginesMessage(BuildSettingsStatePayload(requestId, ok: false, message: err ?? "保存公共翻译权限失败。"), token);
                    return;
                }
                await Dispatcher.InvokeAsync(() =>
                {
                    PushStateSync(retranslate: false);
                    RouteChanged?.Invoke();
                });
                PostLibraryEnginesMessage(BuildSettingsStatePayload(requestId, ok: true), token);
                return;
            }
            default:
                PostLibraryEnginesMessage(BuildSettingsStatePayload(requestId, ok: false, message: "未知的隐私设置项。"), token);
                return;
        }
    }

    private async Task HandleActivatePromptAsync(JsonElement request, string? requestId, CancellationToken token)
    {
        var id = ReadOptionalString(request, "id");
        if (string.IsNullOrWhiteSpace(id))
        {
            PostLibraryEnginesMessage(BuildSettingsStatePayload(requestId, ok: false, message: "缺少风格模板标识。"), token);
            return;
        }
        await CoreBridge.SetActivePromptTemplateAsync(id);
        Interlocked.Increment(ref _styleVersion);
        await Dispatcher.InvokeAsync(() => PushStateSync(retranslate: false));
        PostLibraryEnginesMessage(BuildSettingsStatePayload(requestId, ok: true, message: "已切换译文风格"), token);
    }

    private async Task HandleSavePromptAsync(JsonElement request, string? requestId, CancellationToken token)
    {
        var id = ReadOptionalString(request, "id");
        var name = (ReadOptionalString(request, "name") ?? string.Empty).Trim();
        var instruction = (ReadOptionalString(request, "instruction") ?? string.Empty).Trim();
        var description = (ReadOptionalString(request, "description") ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(instruction))
        {
            PostLibraryEnginesMessage(BuildSettingsStatePayload(requestId, ok: false, message: "请填写模板名称与翻译指令。"), token);
            return;
        }

        var existing = string.IsNullOrWhiteSpace(id)
            ? null
            : CoreBridge.ListPromptTemplates().FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.Ordinal));

        var dto = new PromptTemplateDto(
            Id: existing?.Id ?? $"custom-{Guid.NewGuid():N}"[..16],
            Name: name,
            Description: description,
            Instruction: instruction,
            Domain: existing?.Domain ?? string.Empty,
            Audience: existing?.Audience ?? string.Empty,
            Enabled: true,
            IsBuiltIn: false,
            Revision: existing?.Revision ?? 1,
            CreatedAt: existing?.CreatedAt ?? 0,
            UpdatedAt: existing?.UpdatedAt ?? 0,
            PastRevisions: existing?.PastRevisions);

        var savedDto = await CoreBridge.SavePromptTemplateAsync(dto, token);
        await CoreBridge.SetActivePromptTemplateAsync(savedDto.Id, token);
        Interlocked.Increment(ref _styleVersion);
        await Dispatcher.InvokeAsync(() => PushStateSync(retranslate: false));
        PostLibraryEnginesMessage(BuildSettingsStatePayload(requestId, ok: true, message: "已保存并启用风格模板"), token);
    }

    private async Task HandleDeletePromptAsync(JsonElement request, string? requestId, CancellationToken token)
    {
        var id = ReadOptionalString(request, "id");
        if (string.IsNullOrWhiteSpace(id))
        {
            PostLibraryEnginesMessage(BuildSettingsStatePayload(requestId, ok: false, message: "缺少风格模板标识。"), token);
            return;
        }
        await CoreBridge.DeletePromptTemplateAsync(id);
        Interlocked.Increment(ref _styleVersion);
        await Dispatcher.InvokeAsync(() => PushStateSync(retranslate: false));
        PostLibraryEnginesMessage(BuildSettingsStatePayload(requestId, ok: true, message: "已删除风格模板"), token);
    }

    private async Task HandleBackupExportAsync(string? requestId, CancellationToken token)
    {
        var targetPath = await Dispatcher.InvokeAsync(() =>
        {
            if (BackupSavePathPicker is not null) return BackupSavePathPicker();
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = "导出 PopGlot 数据备份包",
                Filter = "PopGlot 备份包 (*.popglot-backup.json)|*.popglot-backup.json|JSON 文件 (*.json)|*.json",
                FileName = $"popglot-backup-{DateTime.Now:yyyyMMdd-HHmm}.popglot-backup.json",
            };
            return dlg.ShowDialog() == true ? dlg.FileName : null;
        });

        if (string.IsNullOrWhiteSpace(targetPath))
        {
            PostLibraryEnginesMessage(new { type = "settings:backupCancelled", requestId, ok = true }, token);
            return;
        }

        await RunSerializedSettingsAsync(() =>
        {
            var history = SettingsHistoryStore ?? new HistoryStore();
            var vocab = SettingsVocabularyStore ?? new VocabularyStore();
            try
            {
                var package = UserDataBackupService.ExportPackage(
                    history,
                    vocab,
                    () => ShellSettingsStore.Load(),
                    ProfileManager.Load,
                    CoreBridge.ListPromptTemplates,
                    CustomTranslationApi.LoadStoreStrict);
                var json = UserDataBackupService.SerializeBackup(package);
                AtomicFileWriter.WriteText(targetPath, json);
                PostLibraryEnginesMessage(BuildSettingsStatePayload(
                    requestId,
                    ok: true,
                    message: $"已导出备份（{package.History?.Count ?? 0} 条历史，{package.Vocabulary?.Count ?? 0} 个生词）：{Path.GetFileName(targetPath)}"), token);
            }
            catch (Exception ex)
            {
                PostLibraryEnginesMessage(BuildSettingsStatePayload(
                    requestId,
                    ok: false,
                    message: SecretRedactor.Redact(ex.Message)), token);
            }
            return Task.CompletedTask;
        }, token);
    }

    internal void RefreshSettingsState()
    {
        if (_lifetime.IsCancellationRequested || !_webReady) return;
        if (!IsVisible && !_isBackgroundPrewarming)
        {
            _dirtySettingsWhileHidden = true;
            return;
        }
        PostLibraryEnginesMessage(BuildSettingsStatePayload("set-push", ok: true), _lifetime.Token);
    }

    private async Task HandleBackupPreviewAsync(string? requestId, CancellationToken token)
    {
        var sourcePath = await Dispatcher.InvokeAsync(() =>
        {
            if (BackupOpenPathPicker is not null) return BackupOpenPathPicker();
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "选择 PopGlot 数据备份包以恢复",
                Filter = "PopGlot 备份包 (*.popglot-backup.json;*.json)|*.popglot-backup.json;*.json|所有文件 (*.*)|*.*",
            };
            return dlg.ShowDialog() == true ? dlg.FileName : null;
        });

        if (string.IsNullOrWhiteSpace(sourcePath))
        {
            PostLibraryEnginesMessage(new { type = "settings:backupCancelled", requestId, ok = true }, token);
            return;
        }

        if (!File.Exists(sourcePath))
        {
            PostLibraryEnginesMessage(BuildSettingsStatePayload(requestId, ok: false, message: "所选备份文件不存在。"), token);
            return;
        }

        var fileInfo = new FileInfo(sourcePath);
        if (fileInfo.Length > UserDataBackupService.MaxBackupPackageBytes)
        {
            PostLibraryEnginesMessage(BuildSettingsStatePayload(
                requestId,
                ok: false,
                message: $"备份包体积超过 32MiB 上限（当前 {fileInfo.Length / (1024 * 1024.0):F1}MiB），拒绝处理以保护内存与存储安全。"), token);
            return;
        }

        var json = await File.ReadAllTextAsync(sourcePath, token);
        var validation = UserDataBackupService.ValidateBackup(json);
        if (validation.Status != BackupValidationStatus.Valid || validation.Package is null)
        {
            PostLibraryEnginesMessage(BuildSettingsStatePayload(requestId, ok: false, message: validation.Message), token);
            return;
        }

        var history = SettingsHistoryStore ?? new HistoryStore();
        var vocab = SettingsVocabularyStore ?? new VocabularyStore();
        var diff = UserDataBackupService.AnalyzeDifferences(validation.Package, history, vocab);
        var fileName = Path.GetFileName(sourcePath);
        var previewToken = Guid.NewGuid().ToString("N");
        lock (_backupPreviewGate)
        {
            _pendingBackupPreview = new BackupPreviewEntry(previewToken, sourcePath, fileName, validation.Package);
        }

        PostLibraryEnginesMessage(new
        {
            type = "settings:backupPreview",
            requestId,
            ok = true,
            previewToken,
            fileName,
            createdAtIso = validation.Package.CreatedAtUtc.ToString("O"),
            appVersion = validation.Package.AppVersion ?? string.Empty,
            schemaVersion = validation.Package.SchemaVersion,
            currentHistoryCount = diff.CurrentHistoryCount,
            backupHistoryCount = diff.BackupHistoryCount,
            currentVocabCount = diff.CurrentVocabularyCount,
            backupVocabCount = diff.BackupVocabularyCount,
            hasSettings = diff.HasSettings,
            profileCount = validation.Package.ProductConfig?.Profiles.Count ?? 0,
            promptCount = validation.Package.PromptTemplates?.Count ?? 0,
            customApiCount = validation.Package.CustomTranslationApis?.Items.Count ?? 0,
            summaryText = diff.SummaryText,
        }, token);
    }

    private async Task HandleBackupImportAsync(JsonElement request, string? requestId, CancellationToken token)
    {
        var previewToken = ReadOptionalString(request, "previewToken");
        if (string.IsNullOrWhiteSpace(previewToken))
        {
            await HandleBackupPreviewAsync(requestId, token);
            return;
        }

        await RunSerializedSettingsAsync(async () =>
        {
            BackupPreviewEntry? entry;
            lock (_backupPreviewGate)
            {
                entry = _pendingBackupPreview is { } pending &&
                        string.Equals(pending.Token, previewToken, StringComparison.Ordinal)
                    ? pending
                    : null;
                if (entry is not null)
                {
                    _pendingBackupPreview = null;
                }
            }

            if (entry is null)
            {
                PostLibraryEnginesMessage(BuildSettingsStatePayload(
                    requestId,
                    ok: false,
                    message: "备份预览已过期或不存在，请重新选择备份文件。"), token);
                return;
            }

            var history = SettingsHistoryStore ?? new HistoryStore();
            var vocab = SettingsVocabularyStore ?? new VocabularyStore();

            try
            {
                await Task.Run(() =>
                {
                    UserDataBackupService.RestoreBackup(
                        entry.Package,
                        history,
                        vocab,
                        applySettings: shell =>
                        {
                            var (ok, err) = ApplyUpdatedShellSyncOnDispatcher(shell);
                            if (!ok)
                            {
                                throw new InvalidOperationException(err ?? "应用恢复后的快捷键或界面配置失败。");
                            }
                        },
                        applyProductConfig: config =>
                        {
                            ProfileManager.Save(config);
                            ProfileManager.ApplyActiveToCore(config);
                        },
                        currentProductConfigProvider: ProfileManager.Load,
                        applyPromptTemplates: UserDataBackupService.ApplyPromptTemplatesAsync,
                        applyCustomTranslationApis: store => CustomTranslationApi.RestoreStore(store));
                }, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    PushStateSync(retranslate: false);
                    RouteChanged?.Invoke();
                });
                PostLibraryEnginesMessage(BuildSettingsStatePayload(
                    requestId,
                    ok: false,
                    message: SecretRedactor.Redact(ex.Message)), token);
                return;
            }

            Interlocked.Increment(ref _styleVersion);
            await Dispatcher.InvokeAsync(() =>
            {
                PushStateSync(retranslate: false);
                RouteChanged?.Invoke();
            });
            PostLibraryEnginesMessage(BuildSettingsStatePayload(
                requestId,
                ok: true,
                message: $"已从「{entry.FileName}」恢复备份数据"), token);
        }, token);
    }

    private static object[] BuildGlobalHotkeyLabels(ShellSettings shell) =>
    [
        new { slot = "selection", label = "划词翻译", value = shell.SelectionHotkey.DisplayName, isUnset = shell.SelectionHotkey.IsUnset },
        new { slot = "screenshot", label = "截图翻译", value = shell.ScreenshotHotkey.DisplayName, isUnset = shell.ScreenshotHotkey.IsUnset },
        new { slot = "fixedRegion", label = "固定区域", value = shell.FixedRegionHotkey.DisplayName, isUnset = shell.FixedRegionHotkey.IsUnset },
        new { slot = "quickSearch", label = "极速查词", value = shell.QuickSearchHotkey.DisplayName, isUnset = shell.QuickSearchHotkey.IsUnset },
        new { slot = "showWindow", label = "唤起工作台", value = shell.ShowWindowHotkey.DisplayName, isUnset = shell.ShowWindowHotkey.IsUnset },
        new { slot = "closePanel", label = "关闭浮窗", value = shell.CloseHotkey.DisplayName, isUnset = shell.CloseHotkey.IsUnset },
    ];

    private static object[] BuildInterfaceHotkeyLabels(ShellSettings shell) =>
    [
        new { slot = "ifTranslate", label = "执行翻译", value = shell.InterfaceTranslateHotkey.DisplayName, isUnset = shell.InterfaceTranslateHotkey.IsUnset },
        new { slot = "ifCopyResult", label = "复制译文", value = shell.InterfaceCopyResultHotkey.DisplayName, isUnset = shell.InterfaceCopyResultHotkey.IsUnset },
        new { slot = "ifRetry", label = "重新翻译 / 重试", value = shell.InterfaceRetryHotkey.DisplayName, isUnset = shell.InterfaceRetryHotkey.IsUnset },
        new { slot = "ifStar", label = "收藏 / 取消收藏生词", value = shell.InterfaceStarHotkey.DisplayName, isUnset = shell.InterfaceStarHotkey.IsUnset },
        new { slot = "ifSpeak", label = "朗读译文", value = shell.InterfaceSpeakHotkey.DisplayName, isUnset = shell.InterfaceSpeakHotkey.IsUnset },
        new { slot = "ifModel", label = "切换引擎 / 模型", value = shell.InterfaceModelHotkey.DisplayName, isUnset = shell.InterfaceModelHotkey.IsUnset },
        new { slot = "ifStyle", label = "切换译文风格", value = shell.InterfaceStyleHotkey.DisplayName, isUnset = shell.InterfaceStyleHotkey.IsUnset },
        new { slot = "ifSwap", label = "互换源/目标语言", value = shell.InterfaceSwapHotkey.DisplayName, isUnset = shell.InterfaceSwapHotkey.IsUnset },
        new { slot = "ifClear", label = "清空输入", value = shell.InterfaceClearHotkey.DisplayName, isUnset = shell.InterfaceClearHotkey.IsUnset },
        new { slot = "ifWorkbench", label = "切换到「翻译」", value = shell.InterfaceWorkbenchHotkey.DisplayName, isUnset = shell.InterfaceWorkbenchHotkey.IsUnset },
        new { slot = "ifLibrary", label = "切换到「词库」", value = shell.InterfaceLibraryHotkey.DisplayName, isUnset = shell.InterfaceLibraryHotkey.IsUnset },
        new { slot = "ifEngines", label = "切换到「引擎」", value = shell.InterfaceEnginesHotkey.DisplayName, isUnset = shell.InterfaceEnginesHotkey.IsUnset },
        new { slot = "ifSettings", label = "打开「设置」", value = shell.InterfaceSettingsHotkey.DisplayName, isUnset = shell.InterfaceSettingsHotkey.IsUnset },
        new { slot = "ifTheme", label = "切换浅色 / 深色主题", value = shell.InterfaceThemeHotkey.DisplayName, isUnset = shell.InterfaceThemeHotkey.IsUnset },
    ];

    private object BuildSettingsStatePayload(string? requestId, bool ok, string? message = null)
    {
        var shell = ShellSettingsStore.Load();
        var core = CoreBridge.GetSettings();
        var offlineMode = core.SafeDevMode || !core.NetworkEnabled;
        var version = typeof(App).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

        object[] prompts = [];
        var activePromptId = TranslationStyleMenu.FaithfulTemplateId;
        try
        {
            activePromptId = CoreBridge.GetActivePromptTemplate().Id;
            prompts = CoreBridge.ListPromptTemplates()
                .Select(t => (object)new
                {
                    id = t.Id,
                    name = TranslationStyleMenu.ShortLabel(t),
                    fullName = t.Name,
                    description = t.Description ?? string.Empty,
                    instruction = t.Instruction ?? string.Empty,
                    builtin = t.IsBuiltIn,
                    enabled = t.Enabled,
                    isActive = string.Equals(t.Id, activePromptId, StringComparison.Ordinal),
                })
                .ToArray();
        }
        catch
        {
        }

        var ocrSummary = "未检测";
        try
        {
            ocrSummary = Services.LocalPaddleOcrService.IsAvailable
                ? "内置中英双语 OCR 已就绪（免语言包）"
                : WindowsOcrService.IsSupported
                    ? $"Windows OCR 已就绪（{WindowsOcrService.AvailableLanguageDescriptions.Count} 个语言包）"
                    : "本机 OCR 未就绪";
        }
        catch
        {
        }

        var activeRegion = shell.ActiveFixedRegion;
        var fixedRegionText = activeRegion is not null
            ? $"{activeRegion.Name} · {activeRegion.Width}×{activeRegion.Height}"
            : "未框选";

        return new
        {
            type = "settings:state",
            requestId,
            ok,
            message,
            version,
            general = new
            {
                startWithWindows = shell.StartWithWindows,
                closeMainWindowToTray = shell.CloseMainWindowToTray,
                closePanelOnFocusLoss = shell.ClosePanelOnFocusLoss,
                copyTranslationAutomatically = shell.CopyTranslationAutomatically,
                floatingTriggerEnabled = shell.FloatingTriggerEnabled,
                doubleCopyTranslateEnabled = shell.DoubleCopyTranslateEnabled,
                liveTranslateEnabled = shell.LiveTranslateEnabled,
                checkUpdatesEnabled = shell.CheckUpdatesEnabled,
                theme = shell.Theme.ToString().ToLowerInvariant(),
                proxyMode = shell.NetworkProxyMode.ToString().ToLowerInvariant(),
                customProxyUrl = ShellSettings.DisplayProxyUrl(shell.CustomProxyUrl),
            },
            hotkeys = BuildGlobalHotkeyLabels(shell),
            interfaceHotkeys = BuildInterfaceHotkeyLabels(shell),
            fixedRegion = new
            {
                hasActive = activeRegion is not null,
                summary = fixedRegionText,
            },
            privacy = new
            {
                offlineMode,
                allowImageUpload = core.AllowImageUploadInAuto,
                historyEnabled = shell.HistoryEnabled,
                cloudSpeechEnabled = shell.CloudSpeechEnabled,
                freeEngineAllowed = shell.FreeEngineConsent != FreeEngineConsent.Denied,
                ocrSummary,
            },
            prompts,
            activePromptId,
            helpArticles = HelpArticles.Select(a => new
            {
                title = a.Title,
                file = a.File,
                available = ResolveHelpArticlePath(a.File) is not null,
            }).ToArray(),
        };
    }

    internal static readonly (string Title, string File)[] HelpArticles =
    [
        ("帮助首页", "index.md"),
        ("快速上手", "getting-started.md"),
        ("快捷键全景", "keyboard-shortcuts.md"),
        ("翻译引擎配置", "provider-setup/index.md"),
        ("隐私与数据安全", "privacy-and-security.md"),
        ("故障排查", "troubleshooting.md"),
    ];

    internal static string? ResolveHelpRoot()
    {
        var packaged = Path.Combine(AppContext.BaseDirectory, "help");
        if (Directory.Exists(packaged)) return packaged;
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var depth = 0; depth < 8 && dir is not null; depth++, dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "docs", "help");
            if (Directory.Exists(candidate)) return candidate;
        }
        return null;
    }

    internal static string? ResolveHelpArticlePath(string file)
    {
        var root = ResolveHelpRoot();
        if (root is null) return null;
        var full = Path.Combine(root, file.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(full) ? full : null;
    }

    private static object BuildHelpArticlePayload(string requestedFile, string? requestId)
    {
        var entry = HelpArticles.FirstOrDefault(a =>
            string.Equals(a.File, requestedFile, StringComparison.OrdinalIgnoreCase));
        if (string.IsNullOrEmpty(entry.File))
        {
            entry = HelpArticles[0];
        }
        var path = ResolveHelpArticlePath(entry.File);
        if (path is null)
        {
            return new
            {
                type = "settings:helpArticle",
                requestId,
                ok = false,
                file = entry.File,
                title = entry.Title,
                markdown = $"# {entry.Title}\n\n本机离线文档（{entry.File}）未找到，请确认已解压完整安装包。",
            };
        }
        try
        {
            var md = File.ReadAllText(path);
            return new
            {
                type = "settings:helpArticle",
                requestId,
                ok = true,
                file = entry.File,
                title = entry.Title,
                markdown = md,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new
            {
                type = "settings:helpArticle",
                requestId,
                ok = false,
                file = entry.File,
                title = entry.Title,
                markdown = $"# {entry.Title}\n\n无法读取本机文档：{ex.Message}",
            };
        }
    }
}
