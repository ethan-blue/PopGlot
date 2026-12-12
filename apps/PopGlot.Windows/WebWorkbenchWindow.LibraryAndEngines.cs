using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using Microsoft.Win32;
using PopGlot.Windows.Services;

namespace PopGlot.Windows;

internal sealed partial class WebWorkbenchWindow : Window
{
    private const int MaxGlossaryCsvBytes = 2 * 1024 * 1024;
    private static readonly UTF8Encoding StrictUtf8NoBom = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly JsonSerializerOptions LibraryEnginesJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private static readonly HashSet<string> AllowedNativeDestinations = new(StringComparer.Ordinal)
    {
        "selection",
        "screenshot",
        "quicksearch",
        "settings",
    };

    private readonly CancellationTokenSource _libraryEnginesLifetime = new();
    private readonly SemaphoreSlim _libraryWriteGate = new(1, 1);
    private readonly SemaphoreSlim _enginesWriteGate = new(1, 1);
    private LibraryAndEnginesAdapter? _libraryEnginesAdapter;
    private int _libraryEnginesClosedHooked;

    partial void HandleLibraryAndEngines(JsonElement request, ref bool handled)
    {
        if (handled)
        {
            return;
        }
        if (!request.TryGetProperty("action", out var actionProp) || actionProp.ValueKind != JsonValueKind.String)
        {
            return;
        }

        var action = actionProp.GetString();
        if (string.IsNullOrEmpty(action) ||
            (!action.StartsWith("library:", StringComparison.Ordinal) &&
             !action.StartsWith("engines:", StringComparison.Ordinal) &&
             action is not ("settings:checkUpdate" or "settings:openReleaseUrl")))
        {
            return;
        }

        handled = true;
        EnsureLibraryEnginesHooked();
        var cloned = request.Clone();
        _ = HandleLibraryAndEnginesAsync(action, cloned);
    }

    private void EnsureLibraryEnginesHooked()
    {
        if (Interlocked.CompareExchange(ref _libraryEnginesClosedHooked, 1, 0) == 0)
        {
            Closed += (_, _) => _libraryEnginesLifetime.Cancel();
        }
    }

    private LibraryAndEnginesAdapter GetLibraryEnginesAdapter() =>
        _libraryEnginesAdapter ??= new LibraryAndEnginesAdapter(_coordinator);

    private async Task HandleLibraryAndEnginesAsync(string action, JsonElement request)
    {
        var requestId = ReadOptionalString(request, "requestId");
        var isLibrary = action.StartsWith("library:", StringComparison.Ordinal);
        var token = _libraryEnginesLifetime.Token;
        if (token.IsCancellationRequested)
        {
            return;
        }

        try
        {
            var adapter = GetLibraryEnginesAdapter();
            switch (action)
            {
                // ==================== LIBRARY ====================
                case "library:load":
                    await RunSerializedGateAsync(_libraryWriteGate, () =>
                    {
                        PostLibraryEnginesMessage(adapter.GetLibraryState(requestId, options: ReadLibraryQueryOptions(request, defaultTab: "all")), token);
                        return Task.CompletedTask;
                    }, token);
                    break;

                case "library:deleteHistory":
                    await RunSerializedGateAsync(_libraryWriteGate, () =>
                    {
                        PostLibraryEnginesMessage(adapter.DeleteHistory(
                            ReadOptionalString(request, "id"),
                            requestId,
                            ReadLibraryQueryOptions(request, defaultTab: "history")), token);
                        return Task.CompletedTask;
                    }, token);
                    break;

                case "library:clearHistory":
                    await RunSerializedGateAsync(_libraryWriteGate, () =>
                    {
                        PostLibraryEnginesMessage(adapter.ClearHistory(
                            requestId,
                            ReadLibraryQueryOptions(request, defaultTab: "history")), token);
                        return Task.CompletedTask;
                    }, token);
                    break;

                case "library:undo":
                    await RunSerializedGateAsync(_libraryWriteGate, () =>
                    {
                        PostLibraryEnginesMessage(adapter.UndoLibrary(
                            ReadOptionalString(request, "ticketId"),
                            requestId,
                            ReadLibraryQueryOptions(request, defaultTab: "all")), token);
                        return Task.CompletedTask;
                    }, token);
                    break;

                case "library:deleteVocab":
                    await RunSerializedGateAsync(_libraryWriteGate, () =>
                    {
                        PostLibraryEnginesMessage(adapter.DeleteVocab(
                            ReadOptionalString(request, "id"),
                            requestId,
                            ReadLibraryQueryOptions(request, defaultTab: "vocab")), token);
                        return Task.CompletedTask;
                    }, token);
                    break;

                case "library:retryVocab":
                    await RunSerializedGateAsync(_libraryWriteGate, () =>
                    {
                        PostLibraryEnginesMessage(adapter.RetryVocabLoad(
                            requestId,
                            ReadLibraryQueryOptions(request, defaultTab: "vocab")), token);
                        return Task.CompletedTask;
                    }, token);
                    break;

                case "library:addGlossary":
                    await RunSerializedGateAsync(_libraryWriteGate, () =>
                    {
                        PostLibraryEnginesMessage(adapter.AddGlossary(
                            ReadOptionalString(request, "sourceTerm"),
                            ReadOptionalString(request, "targetTerm"),
                            ReadOptionalBool(request, "keepOriginal") ?? false,
                            requestId,
                            ReadLibraryQueryOptions(request, defaultTab: "glossary")), token);
                        return Task.CompletedTask;
                    }, token);
                    break;

                case "library:updateGlossary":
                    await RunSerializedGateAsync(_libraryWriteGate, () =>
                    {
                        PostLibraryEnginesMessage(adapter.UpdateGlossary(
                            ReadOptionalString(request, "originalSourceTerm"),
                            ReadOptionalString(request, "sourceTerm"),
                            ReadOptionalString(request, "targetTerm"),
                            ReadOptionalBool(request, "keepOriginal") ?? false,
                            requestId,
                            ReadLibraryQueryOptions(request, defaultTab: "glossary")), token);
                        return Task.CompletedTask;
                    }, token);
                    break;

                case "library:toggleGlossary":
                    await RunSerializedGateAsync(_libraryWriteGate, () =>
                    {
                        PostLibraryEnginesMessage(adapter.ToggleGlossary(
                            ReadOptionalString(request, "sourceTerm"),
                            ReadOptionalBool(request, "enabled"),
                            requestId,
                            ReadLibraryQueryOptions(request, defaultTab: "glossary")), token);
                        return Task.CompletedTask;
                    }, token);
                    break;

                case "library:deleteGlossary":
                    await RunSerializedGateAsync(_libraryWriteGate, () =>
                    {
                        PostLibraryEnginesMessage(adapter.DeleteGlossary(
                            ReadOptionalString(request, "sourceTerm"),
                            requestId,
                            ReadLibraryQueryOptions(request, defaultTab: "glossary")), token);
                        return Task.CompletedTask;
                    }, token);
                    break;

                case "library:export":
                    PostLibraryEnginesMessage(adapter.ExportLibrary(
                        ReadOptionalString(request, "tab"),
                        ReadOptionalString(request, "format"),
                        requestId), token);
                    break;

                case "library:exportFile":
                {
                    var exported = adapter.ExportLibrary(
                        ReadOptionalString(request, "tab"),
                        ReadOptionalString(request, "format"),
                        requestId);
                    var saveOutcome = await Dispatcher.InvokeAsync(() => SaveExportedContentToFile(exported));
                    PostLibraryEnginesMessage(new
                    {
                        type = "library:fileResult",
                        requestId,
                        ok = saveOutcome.Ok,
                        cancelled = saveOutcome.Cancelled,
                        message = saveOutcome.Message,
                    }, token);
                    break;
                }

                case "library:importGlossaryCsv":
                {
                    var overwrite = ReadOptionalBool(request, "overwrite") ?? false;
                    var opts = ReadLibraryQueryOptions(request, defaultTab: "glossary");
                    var picked = await Dispatcher.InvokeAsync(PickGlossaryCsvFile);
                    if (picked.Cancelled)
                    {
                        break;
                    }
                    if (!picked.Ok || picked.Content is null)
                    {
                        PostLibraryEnginesMessage(adapter.GetLibraryState(requestId, ok: false, message: picked.Error ?? "无法读取 CSV 文件。", options: opts), token);
                        break;
                    }
                    await RunSerializedGateAsync(_libraryWriteGate, () =>
                    {
                        PostLibraryEnginesMessage(adapter.ImportGlossaryCsvText(picked.Content, overwrite, requestId, opts), token);
                        return Task.CompletedTask;
                    }, token);
                    break;
                }

                // ==================== ENGINES & TRAY ====================
                case "engines:load":
                    await RunSerializedGateAsync(_enginesWriteGate, () =>
                    {
                        PostLibraryEnginesMessage(adapter.GetEnginesState(requestId), token);
                        return Task.CompletedTask;
                    }, token);
                    break;

                case "engines:saveProfile":
                {
                    var saveCmd = new SaveEngineProfileCommand(
                        Id: ReadOptionalString(request, "id"),
                        Name: ReadOptionalString(request, "name") ?? string.Empty,
                        ProviderType: ReadOptionalString(request, "providerType") ?? nameof(ProviderType.OpenAiCompatible),
                        ApiBaseUrl: ReadOptionalString(request, "apiBaseUrl") ?? string.Empty,
                        TextEndpoint: ReadOptionalString(request, "textEndpoint") ?? "/chat/completions",
                        TextModel: ReadOptionalString(request, "textModel") ?? string.Empty,
                        ApiKey: ReadOptionalString(request, "apiKey"),
                        ClearKey: ReadOptionalBool(request, "clearKey") ?? false,
                        IsEnabled: ReadOptionalBool(request, "isEnabled") ?? true,
                        MakePrimary: ReadOptionalBool(request, "makePrimary") ?? false,
                        AllowLanEndpoints: ReadOptionalBool(request, "allowLanEndpoints"),
                        ComparisonStandby: ReadOptionalBool(request, "comparisonStandby"),
                        VisionEndpoint: ReadOptionalString(request, "visionEndpoint"),
                        VisionModel: ReadOptionalString(request, "visionModel"),
                        SupportsVision: ReadOptionalBool(request, "supportsVision"),
                        ReasoningLevel: ReadOptionalString(request, "reasoningLevel"),
                        ContextTokens: ReadOptionalUInt(request, "contextTokens"),
                        OutputTokens: ReadOptionalUInt(request, "outputTokens"),
                        CapabilityMode: ReadOptionalString(request, "capabilityMode"),
                        CompatibleModelId: ReadOptionalString(request, "compatibleModelId"));
                    await RunSerializedGateAsync(_enginesWriteGate, async () =>
                    {
                        PostEngineMutation(await adapter.SaveProfileAsync(saveCmd, requestId), token);
                    }, token);
                    break;
                }

                case "engines:setProfileEnabled":
                    await RunSerializedGateAsync(_enginesWriteGate, () =>
                    {
                        PostEngineMutation(adapter.SetProfileEnabled(
                            ReadOptionalString(request, "id"),
                            ReadOptionalBool(request, "enabled") ?? true,
                            requestId), token);
                        return Task.CompletedTask;
                    }, token);
                    break;

                case "engines:activate":
                    await RunSerializedGateAsync(_enginesWriteGate, () =>
                    {
                        PostEngineMutation(adapter.ActivateEngine(
                            ReadOptionalString(request, "kind"),
                            ReadOptionalString(request, "id"),
                            requestId), token);
                        return Task.CompletedTask;
                    }, token);
                    break;

                case "engines:deleteProfile":
                    await RunSerializedGateAsync(_enginesWriteGate, async () =>
                    {
                        PostEngineMutation(await adapter.DeleteProfileAsync(
                            ReadOptionalString(request, "id"),
                            requestId), token);
                    }, token);
                    break;

                case "engines:testProfile":
                {
                    var testCmd = new TestEngineProfileCommand(
                        Id: ReadOptionalString(request, "id"),
                        Name: ReadOptionalString(request, "name") ?? string.Empty,
                        ProviderType: ReadOptionalString(request, "providerType") ?? nameof(ProviderType.OpenAiCompatible),
                        ApiBaseUrl: ReadOptionalString(request, "apiBaseUrl") ?? string.Empty,
                        TextEndpoint: ReadOptionalString(request, "textEndpoint") ?? "/chat/completions",
                        TextModel: ReadOptionalString(request, "textModel") ?? string.Empty,
                        ApiKey: ReadOptionalString(request, "apiKey"),
                        AllowLanEndpoints: ReadOptionalBool(request, "allowLanEndpoints"),
                        ClearKey: ReadOptionalBool(request, "clearKey") ?? false,
                        ReasoningLevel: ReadOptionalString(request, "reasoningLevel"),
                        ContextTokens: ReadOptionalUInt(request, "contextTokens"),
                        OutputTokens: ReadOptionalUInt(request, "outputTokens"),
                        CapabilityMode: ReadOptionalString(request, "capabilityMode"),
                        CompatibleModelId: ReadOptionalString(request, "compatibleModelId"));
                    var (result, state) = await adapter.TestProfileAsync(testCmd, requestId, token);
                    PostLibraryEnginesMessage(result, token);
                    PostLibraryEnginesMessage(state, token);
                    break;
                }

                case "engines:fetchModels":
                {
                    var fetchCmd = new FetchModelsCommand(
                        ViewKey: ReadOptionalString(request, "viewKey"),
                        Id: ReadOptionalString(request, "id"),
                        ProviderType: ReadOptionalString(request, "providerType"),
                        ApiBaseUrl: ReadOptionalString(request, "apiBaseUrl"),
                        ApiKey: ReadOptionalString(request, "apiKey"),
                        ClearKey: ReadOptionalBool(request, "clearKey") ?? false,
                        AllowLanEndpoints: ReadOptionalBool(request, "allowLanEndpoints"));
                    PostLibraryEnginesMessage(await adapter.FetchModelsAsync(fetchCmd, requestId, token), token);
                    break;
                }

                case "engines:assessDraft":
                {
                    var assessCmd = new AssessEngineDraftCommand(
                        ViewKey: ReadOptionalString(request, "viewKey"),
                        Id: ReadOptionalString(request, "id"),
                        ProviderType: ReadOptionalString(request, "providerType"),
                        TextModel: ReadOptionalString(request, "textModel"),
                        ReasoningLevel: ReadOptionalString(request, "reasoningLevel"),
                        ContextTokens: ReadOptionalUInt(request, "contextTokens"),
                        OutputTokens: ReadOptionalUInt(request, "outputTokens"),
                        CapabilityMode: ReadOptionalString(request, "capabilityMode"),
                        CompatibleModelId: ReadOptionalString(request, "compatibleModelId"));
                    PostLibraryEnginesMessage(adapter.AssessDraft(assessCmd, requestId), token);
                    break;
                }

                case "engines:toggleFreeRoute":
                    await RunSerializedGateAsync(_enginesWriteGate, () =>
                    {
                        PostEngineMutation(adapter.ToggleFreeRoute(
                            ReadOptionalString(request, "id"),
                            ReadOptionalBool(request, "enabled") ?? true,
                            requestId), token);
                        return Task.CompletedTask;
                    }, token);
                    break;

                case "engines:probeFreeRoute":
                {
                    var (result, state) = await adapter.ProbeFreeRouteAsync(
                        ReadOptionalString(request, "id"),
                        requestId);
                    PostLibraryEnginesMessage(result, token);
                    PostLibraryEnginesMessage(state, token);
                    break;
                }

                case "engines:saveCustomApi":
                {
                    var customCmd = new SaveCustomApiCommand(
                        Id: ReadOptionalString(request, "id"),
                        Name: ReadOptionalString(request, "name") ?? string.Empty,
                        Endpoint: ReadOptionalString(request, "endpoint") ?? string.Empty,
                        RequestTemplate: ReadOptionalString(request, "requestTemplate") ?? string.Empty,
                        ResponsePointer: ReadOptionalString(request, "responsePointer") ?? string.Empty,
                        ApiKeyHeader: ReadOptionalString(request, "apiKeyHeader") ?? string.Empty,
                        ApiKeyPrefix: ReadOptionalString(request, "apiKeyPrefix") ?? string.Empty,
                        ApiKey: ReadOptionalString(request, "apiKey"),
                        ClearKey: ReadOptionalBool(request, "clearKey") ?? false,
                        IsEnabled: ReadOptionalBool(request, "isEnabled") ?? true,
                        MakePrimary: ReadOptionalBool(request, "makePrimary") ?? false);
                    await RunSerializedGateAsync(_enginesWriteGate, () =>
                    {
                        PostEngineMutation(adapter.SaveCustomApi(customCmd, requestId), token);
                        return Task.CompletedTask;
                    }, token);
                    break;
                }

                case "engines:testCustomApi":
                {
                    var testCustomCmd = new TestCustomApiCommand(
                        Id: ReadOptionalString(request, "id"),
                        Name: ReadOptionalString(request, "name") ?? string.Empty,
                        Endpoint: ReadOptionalString(request, "endpoint") ?? string.Empty,
                        RequestTemplate: ReadOptionalString(request, "requestTemplate") ?? string.Empty,
                        ResponsePointer: ReadOptionalString(request, "responsePointer") ?? string.Empty,
                        ApiKeyHeader: ReadOptionalString(request, "apiKeyHeader") ?? string.Empty,
                        ApiKeyPrefix: ReadOptionalString(request, "apiKeyPrefix") ?? string.Empty,
                        ApiKey: ReadOptionalString(request, "apiKey"),
                        ClearKey: ReadOptionalBool(request, "clearKey") ?? false);
                    var (result, state) = await adapter.TestCustomApiAsync(testCustomCmd, requestId, token);
                    PostLibraryEnginesMessage(result, token);
                    PostLibraryEnginesMessage(state, token);
                    break;
                }

                case "engines:toggleCustomApi":
                    await RunSerializedGateAsync(_enginesWriteGate, () =>
                    {
                        PostEngineMutation(adapter.ToggleCustomApi(
                            ReadOptionalString(request, "id"),
                            ReadOptionalBool(request, "enabled") ?? true,
                            requestId), token);
                        return Task.CompletedTask;
                    }, token);
                    break;

                case "engines:deleteCustomApi":
                    await RunSerializedGateAsync(_enginesWriteGate, () =>
                    {
                        PostEngineMutation(adapter.DeleteCustomApi(
                            ReadOptionalString(request, "id"),
                            requestId), token);
                        return Task.CompletedTask;
                    }, token);
                    break;

                case "engines:saveComparison":
                {
                    var enabled = ReadOptionalBool(request, "enabled") ?? false;
                    var items = new List<SaveComparisonItemCommand>();
                    if (request.TryGetProperty("engines", out var arr) && arr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var el in arr.EnumerateArray())
                        {
                            if (el.ValueKind != JsonValueKind.Object) continue;
                            var kind = ReadOptionalString(el, "kind");
                            var id = ReadOptionalString(el, "id");
                            if (string.IsNullOrWhiteSpace(kind) || string.IsNullOrWhiteSpace(id)) continue;
                            items.Add(new SaveComparisonItemCommand(kind, id, ReadOptionalBool(el, "autoExpand") ?? true));
                        }
                    }
                    await RunSerializedGateAsync(_enginesWriteGate, () =>
                    {
                        PostEngineMutation(adapter.SaveComparison(new SaveComparisonCommand(enabled, items), requestId), token);
                        return Task.CompletedTask;
                    }, token);
                    break;
                }

                case "engines:toggleOffline":
                    await RunSerializedGateAsync(_enginesWriteGate, async () =>
                    {
                        PostEngineMutation(await adapter.ToggleOfflineModeAsync(requestId), token);
                    }, token);
                    break;

                case "engines:trayAction":
                case "engines:openNative":
                {
                    var target = ReadOptionalString(request, "target") ?? "engines-native";
                    if (AllowedNativeDestinations.Contains(target))
                    {
                        InvokeSafeNavigate(target, token);
                    }
                    else
                    {
                        PostLibraryEnginesMessage(new
                        {
                            type = "engines:error",
                            requestId,
                            ok = false,
                            message = "不支持的导航目标。",
                        }, token);
                    }
                    break;
                }

                case "settings:checkUpdate":
                {
                    var checkToken = _lifetime.Token;
                    var res = await Task.Run(() => UpdateService.CheckAsync(checkToken), checkToken).ConfigureAwait(false);
                    if (checkToken.IsCancellationRequested)
                    {
                        break;
                    }
                    var message = !res.Ok
                        ? (!string.IsNullOrWhiteSpace(res.Error) ? SecretRedactor.Redact(res.Error) : "检查更新失败，请稍后重试。")
                        : res.UpToDate
                            ? $"当前已是最新版本 v{res.CurrentVersion}"
                            : $"发现新版本 v{res.LatestVersion}（当前 v{res.CurrentVersion}）";
                    PostLibraryEnginesMessage(new
                    {
                        type = "settings:updateResult",
                        requestId,
                        ok = res.Ok,
                        upToDate = res.UpToDate,
                        currentVersion = res.CurrentVersion,
                        latestVersion = res.LatestVersion,
                        releaseUrl = res.ReleaseUrl,
                        message,
                    }, checkToken);
                    break;
                }

                case "settings:openReleaseUrl":
                {
                    var url = ReadOptionalString(request, "url")?.Trim();
                    if (string.IsNullOrEmpty(url) ||
                        !url.StartsWith("https://github.com/ethan-blue/PopGlot/", StringComparison.OrdinalIgnoreCase) ||
                        !Uri.TryCreate(url, UriKind.Absolute, out var parsed) ||
                        !string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(parsed.Host, "github.com", StringComparison.OrdinalIgnoreCase))
                    {
                        PostLibraryEnginesMessage(new
                        {
                            type = "settings:updateResult",
                            requestId,
                            ok = false,
                            upToDate = true,
                            currentVersion = UpdateService.CurrentVersion,
                            latestVersion = (string?)null,
                            releaseUrl = (string?)null,
                            message = "无效的发布页链接。",
                        }, token);
                        break;
                    }
                    Process.Start(new ProcessStartInfo(parsed.AbsoluteUri) { UseShellExecute = true });
                    break;
                }

                default:
                    PostLibraryEnginesMessage(new
                    {
                        type = isLibrary ? "library:error" : "engines:error",
                        requestId,
                        ok = false,
                        message = "不支持的操作请求。",
                    }, token);
                    break;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (action is "settings:checkUpdate" or "settings:openReleaseUrl")
            {
                PostLibraryEnginesMessage(new
                {
                    type = "settings:updateResult",
                    requestId,
                    ok = false,
                    upToDate = true,
                    currentVersion = UpdateService.CurrentVersion,
                    latestVersion = (string?)null,
                    releaseUrl = (string?)null,
                    message = SecretRedactor.Redact(ex.Message),
                }, token);
                return;
            }
            PostLibraryEnginesMessage(new
            {
                type = isLibrary ? "library:error" : "engines:error",
                requestId,
                ok = false,
                message = SecretRedactor.Redact(ex.Message),
            }, token);
        }
    }

    private void InvokeSafeNavigate(string destination, CancellationToken token)
    {
        if (token.IsCancellationRequested)
        {
            return;
        }
        if (Dispatcher.CheckAccess())
        {
            _navigate(destination);
        }
        else
        {
            _ = Dispatcher.BeginInvoke(() =>
            {
                if (!token.IsCancellationRequested)
                {
                    _navigate(destination);
                }
            });
        }
    }

    private static async Task RunSerializedGateAsync(SemaphoreSlim gate, Func<Task> action, CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            await action();
        }
        finally
        {
            gate.Release();
        }
    }

    private LibraryQueryOptions ReadLibraryQueryOptions(JsonElement request, string defaultTab)
    {
        var tab = ReadOptionalString(request, "tab") ?? defaultTab;
        var query = ReadOptionalString(request, "query");
        var offset = ReadOptionalInt(request, "offset") ?? 0;
        var limit = ReadOptionalInt(request, "limit");
        var append = ReadOptionalBool(request, "append") ?? false;
        return new LibraryQueryOptions(tab, query, offset, limit, append);
    }

    private void PostEngineMutation(EnginesStatePayload payload, CancellationToken token)
    {
        PostLibraryEnginesMessage(payload, token);
        if (payload.Ok && !token.IsCancellationRequested)
        {
            if (Dispatcher.CheckAccess())
            {
                RouteChanged?.Invoke();
            }
            else
            {
                _ = Dispatcher.BeginInvoke(() =>
                {
                    if (!token.IsCancellationRequested)
                    {
                        RouteChanged?.Invoke();
                    }
                });
            }
        }
    }

    private void PostLibraryEnginesMessage<T>(T payload, CancellationToken token)
    {
        if (!token.IsCancellationRequested)
            PostWebMessage(JsonSerializer.Serialize(payload, LibraryEnginesJsonOptions), token);
    }

    private static (bool Ok, bool Cancelled, string Message) SaveExportedContentToFile(LibraryExportPayload exported)
    {
        if (!exported.Ok)
        {
            return (false, false, exported.Message ?? "导出失败。");
        }

        var ext = Path.GetExtension(exported.SuggestedFileName).TrimStart('.').ToLowerInvariant();
        var filter = ext switch
        {
            "csv" => "CSV 文件 (*.csv)|*.csv|所有文件 (*.*)|*.*",
            "tsv" => "TSV 文件 (*.tsv)|*.tsv|所有文件 (*.*)|*.*",
            "md" => "Markdown 文件 (*.md)|*.md|所有文件 (*.*)|*.*",
            _ => "JSON 文件 (*.json)|*.json|所有文件 (*.*)|*.*",
        };

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "导出资料库",
            FileName = exported.SuggestedFileName,
            Filter = filter,
            OverwritePrompt = true,
        };
        if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.FileName))
        {
            return (false, true, string.Empty);
        }

        try
        {
            AtomicFileWriter.WriteText(dialog.FileName, exported.Content);
            return (true, false, $"已导出 {exported.Count} 条到 {Path.GetFileName(dialog.FileName)}");
        }
        catch (Exception ex)
        {
            return (false, false, $"写入文件失败：{SecretRedactor.Redact(ex.Message)}");
        }
    }

    private static (bool Ok, bool Cancelled, string? Content, string? Error) PickGlossaryCsvFile()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择术语表 CSV 文件",
            Filter = "CSV 文件 (*.csv)|*.csv|所有文件 (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false,
        };
        if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.FileName))
        {
            return (false, true, null, null);
        }

        try
        {
            using var stream = File.OpenRead(dialog.FileName);
            if (stream.Length == 0)
            {
                return (false, false, null, "CSV 文件为空，未修改现有术语表。");
            }
            if (stream.Length > MaxGlossaryCsvBytes)
            {
                return (false, false, null, $"CSV 文件超过 {MaxGlossaryCsvBytes / (1024 * 1024)} MiB 上限，已拒绝读取。");
            }
            var bytes = new byte[(int)stream.Length];
            stream.ReadExactly(bytes);
            if (Array.IndexOf(bytes, (byte)0) >= 0)
            {
                return (false, false, null, "文件包含二进制空字节，不是有效的文本 CSV。");
            }
            var offset = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
            var text = StrictUtf8NoBom.GetString(bytes, offset, bytes.Length - offset);
            return (true, false, text, null);
        }
        catch (DecoderFallbackException)
        {
            return (false, false, null, "CSV 文件不是有效的 UTF-8 编码，请另存为 UTF-8 后重试。");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (false, false, null, $"无法读取 CSV 文件：{SecretRedactor.Redact(ex.Message)}");
        }
    }

    private static string? ReadOptionalString(JsonElement request, string propertyName) =>
        request.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    private static bool? ReadOptionalBool(JsonElement request, string propertyName) =>
        request.TryGetProperty(propertyName, out var prop) &&
        prop.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? prop.GetBoolean()
            : null;

    private static uint? ReadOptionalUInt(JsonElement request, string propertyName) =>
        request.TryGetProperty(propertyName, out var prop) &&
        prop.ValueKind == JsonValueKind.Number &&
        prop.TryGetUInt32(out var val)
            ? val
            : null;

    private static int? ReadOptionalInt(JsonElement request, string propertyName) =>
        request.TryGetProperty(propertyName, out var prop) &&
        prop.ValueKind == JsonValueKind.Number &&
        prop.TryGetInt32(out var val)
            ? val
            : null;
}
