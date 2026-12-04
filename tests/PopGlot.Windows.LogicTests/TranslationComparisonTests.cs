using System.IO;
using PopGlot.Windows.Services;

namespace PopGlot.Windows.LogicTests;

internal static class TranslationComparisonTests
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

    private static async Task RunIsolatedAsync(Func<Task> body)
    {
        try
        {
            await body();
        }
        finally
        {
            TestIsolation.RestoreFixtureState();
            CustomTranslationApi.RestoreStore(new CustomTranslationApiStore(null, []));
        }
    }

    public static Task ComparisonStartsRoutesConcurrentlyAndIsolatesFailuresAsync() => RunIsolatedAsync(async () =>
    {
        var p1 = TestProfile("cmp-p1", "OpenAI", "gpt-4o-mini");
        var p2 = TestProfile("cmp-p2", "DeepSeek", "deepseek-chat");
        SaveProfiles(p1, p2);

        var ca1 = new CustomTranslationApiOptions
        {
            Id = "ca-one",
            Name = "Custom-One",
            Endpoint = "https://example.invalid/one",
            RequestTemplate = "{\"q\":\"{text}\"}",
            ResponsePointer = "/t",
            IsEnabled = true,
        };
        var ca2 = new CustomTranslationApiOptions
        {
            Id = "ca-two",
            Name = "Custom-Two",
            Endpoint = "https://example.invalid/two",
            RequestTemplate = "{\"q\":\"{text}\"}",
            ResponsePointer = "/t",
            IsEnabled = true,
        };
        CustomTranslationApi.RestoreStore(new CustomTranslationApiStore(ca1.Id, [ca1, ca2]));

        var barrier = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = 0;
        var seenCustomIds = new System.Collections.Concurrent.ConcurrentBag<string>();
        var seenOutputs = new System.Collections.Concurrent.ConcurrentDictionary<int, ComparisonSlotStage>();

        var executor = new FakeComparisonExecutor(CoreBridge.GetSettings() with
        {
            NetworkEnabled = true,
            SafeDevMode = false,
            ProtectCodeTokens = false,
        })
        {
            OnStreamDraft = (draft, _, _, _, _, sid, epoch, ct) =>
            {
                if (Interlocked.Increment(ref entered) == 2)
                {
                    barrier.TrySetResult();
                }
                var buf = new TranslationStreamBuffer(sid, sid, epoch);
                if (draft.TextModel == "gpt-4o-mini")
                {
                    var task = Task.Run(async () =>
                    {
                        await barrier.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                        buf.TryAppend("你好-1");
                        buf.Complete();
                        return Response("你好-1", "p1");
                    }, ct);
                    return new TranslationStreamSession(buf, task);
                }
                else
                {
                    var task = Task.Run<TranslationResponse>(async () =>
                    {
                        await barrier.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                        throw new InvalidOperationException("HTTP 502 upstream down");
                    }, ct);
                    return new TranslationStreamSession(buf, task);
                }
            },
            OnTranslateFree = (src, _, _, auth, ct, customOverride) =>
            {
                if (customOverride is not null)
                {
                    seenCustomIds.Add(customOverride.Id);
                }
                return Task.FromResult(Response($"自定义译:{customOverride?.Id ?? auth.ResolvedProvider?.ToString()}", "custom"));
            },
        };

        var coordinator = new TranslationCoordinator(executor: executor);
        var routes = coordinator.ResolveComparisonRoutes(new ComparisonSettings(true,
        [
            ComparisonEngineRef.ForProfile(p1.Id),
            ComparisonEngineRef.ForProfile(p2.Id),
            ComparisonEngineRef.ForCustomApi(ca1.Id),
            ComparisonEngineRef.ForCustomApi(ca2.Id),
        ]));

        var progress = new SyncProgress<ComparisonSlotUpdate>(u =>
        {
            if (u.TerminalSession is not null)
            {
                seenOutputs[u.SlotIndex] = u.Stage;
            }
        });

        var result = await coordinator.TranslateComparisonTextAsync(
            "Hello concurrent world", "en", "zh-CN", TranslationInputSource.Selection,
            resolvedRoutes: routes, epoch: 1, attemptId: 1, progress: progress);

        True(barrier.Task.IsCompleted, "both AI routes must start concurrently");
        Equal(ComparisonSessionStageOrCompleted(ComparisonSlotStage.Completed), seenOutputs[0], "slot 0 must succeed");
        Equal(ComparisonSlotStage.Failed, seenOutputs[1], "slot 1 failure must stay isolated");
        Equal("你好-1", result.SlotSessions[0]!.TranslatedText);
        Equal(TranslationSessionStage.Failed, result.SlotSessions[1]!.Stage);
        Equal("自定义译:ca-one", result.SlotSessions[2]!.TranslatedText);
        Equal("自定义译:ca-two", result.SlotSessions[3]!.TranslatedText);
        True(seenCustomIds.Contains("ca-one") && seenCustomIds.Contains("ca-two"),
            "both custom APIs must receive their exact snapshot options");
    });

    public static Task ComparisonRetryReplacesOnlySelectedAttemptAsync() => RunIsolatedAsync(async () =>
    {
        var p1 = TestProfile("retry-p1", "OpenAI", "m1");
        var p2 = TestProfile("retry-p2", "DeepSeek", "m2");
        SaveProfiles(p1, p2);

        var callsByModel = new System.Collections.Concurrent.ConcurrentDictionary<string, int>();
        var failM2 = true;
        var executor = new FakeComparisonExecutor(CoreBridge.GetSettings() with
        {
            NetworkEnabled = true,
            SafeDevMode = false,
        })
        {
            OnStreamDraft = (draft, _, _, _, _, sid, epoch, _) =>
            {
                callsByModel.AddOrUpdate(draft.TextModel, 1, (_, c) => c + 1);
                var buf = new TranslationStreamBuffer(sid, sid, epoch);
                if (draft.TextModel == "m2" && failM2)
                {
                    buf.Abort("first failure");
                    return new TranslationStreamSession(buf, Task.FromException<TranslationResponse>(new InvalidOperationException("first failure")));
                }
                buf.Complete();
                return new TranslationStreamSession(buf, Task.FromResult(Response($"ok-{draft.TextModel}", draft.TextModel)));
            },
        };

        var coordinator = new TranslationCoordinator(executor: executor);
        var routes = coordinator.ResolveComparisonRoutes(new ComparisonSettings(true,
        [
            ComparisonEngineRef.ForProfile(p1.Id),
            ComparisonEngineRef.ForProfile(p2.Id),
        ]));

        var initial = await coordinator.TranslateComparisonTextAsync(
            "Retry target", "en", "zh-CN", TranslationInputSource.Manual, resolvedRoutes: routes, epoch: 5, attemptId: 1);
        Equal(TranslationSessionStage.Completed, initial.SlotSessions[0]!.Stage);
        Equal(TranslationSessionStage.Failed, initial.SlotSessions[1]!.Stage);

        failM2 = false;
        var retried = await coordinator.RetryComparisonRouteAsync(
            routes[1], "Retry target", "en", "zh-CN", TranslationInputSource.Manual, epoch: 5, attemptId: 2);
        Equal(TranslationSessionStage.Completed, retried.Stage);
        Equal("ok-m2", retried.TranslatedText);
        Equal(1, callsByModel["m1"], "sibling slot m1 must not be re-dispatched when retrying m2");
        Equal(2, callsByModel["m2"], "selected slot m2 must be dispatched exactly twice");
    });

    public static Task ComparisonRetainsSlotUntilTransportSettlesAsync() => RunIsolatedAsync(async () =>
    {
        var maxSlots = ComparisonSettings.MaxEngines;
        var profiles = Enumerable.Range(1, maxSlots)
            .Select(i => TestProfile($"sem-p{i}", $"Svc{i}", $"m{i}"))
            .ToArray();
        SaveProfiles(profiles);

        var stalledTransports = new List<TaskCompletionSource<TranslationResponse>>();
        var allEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var executor = new FakeComparisonExecutor(CoreBridge.GetSettings() with
        {
            NetworkEnabled = true,
            SafeDevMode = false,
        })
        {
            OnStreamDraft = (_, _, _, _, _, sid, epoch, _) =>
            {
                var buf = new TranslationStreamBuffer(sid, sid, epoch);
                // Ignore CancellationToken intentionally to simulate uncancelled native HTTP drain.
                if (epoch != 9)
                {
                    buf.TryAppend("fresh");
                    buf.Complete();
                    return new TranslationStreamSession(buf, Task.FromResult(Response("fresh", "fresh")));
                }
                var tcs = new TaskCompletionSource<TranslationResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
                lock (stalledTransports)
                {
                    stalledTransports.Add(tcs);
                    if (stalledTransports.Count == maxSlots)
                    {
                        allEntered.TrySetResult();
                    }
                }
                return new TranslationStreamSession(buf, tcs.Task);
            },
        };

        var coordinator = new TranslationCoordinator(executor: executor)
        {
            ComparisonQueueTimeout = TimeSpan.FromMilliseconds(250),
        };
        var routes = coordinator.ResolveComparisonRoutes(new ComparisonSettings(
            true, profiles.Select(p => ComparisonEngineRef.ForProfile(p.Id)).ToList()));

        using var cts = new CancellationTokenSource();
        var batchTask = coordinator.TranslateComparisonTextAsync(
            "Semaphore settle", "en", "zh-CN", TranslationInputSource.Manual,
            resolvedRoutes: routes, epoch: 9, attemptId: 1, cancellationToken: cts.Token);

        await allEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cts.Cancel();
        var batch = await batchTask.WaitAsync(TimeSpan.FromSeconds(5));
        True(batch.SlotSessions.All(s => s!.Stage == TranslationSessionStage.Cancelled),
            "UI batch should surface cancellation promptly without hanging on slow transport");
        Equal(0, TranslationCoordinator.AvailableComparisonSlotsForTest,
            "comparison semaphore slots must remain held while stalled transport tasks are incomplete");

        try
        {
            var updates = new System.Collections.Concurrent.ConcurrentQueue<ComparisonSlotUpdate>();
            var queued = await coordinator.TranslateComparisonTextAsync(
                "Immediate retry", "en", "zh-CN", TranslationInputSource.Manual,
                resolvedRoutes: routes, epoch: 10, attemptId: 1,
                progress: new SyncProgress<ComparisonSlotUpdate>(updates.Enqueue)).WaitAsync(TimeSpan.FromSeconds(5));
            True(queued.SlotSessions.All(s => s is { Stage: TranslationSessionStage.Failed, Error.Kind: TranslationErrorKind.Timeout }),
                "retry must report a queue timeout while old transports still hold every permit");
            Equal(maxSlots, updates.Count(u => u.Stage == ComparisonSlotStage.Failed),
                "each queued slot must emit one terminal update");
            Equal(maxSlots, updates.Where(u => u.Stage == ComparisonSlotStage.Failed).Select(u => u.SlotIndex).Distinct().Count(),
                "terminal updates must cover each distinct slot");
            True(updates.All(u => u.Epoch == 10 && u.Stage is ComparisonSlotStage.Waiting or ComparisonSlotStage.Failed),
                "only current waiting and terminal updates may be published during a saturated retry");
            Equal(0, TranslationCoordinator.AvailableComparisonSlotsForTest,
                "queue timeouts must not release old permits or start more transports");
        }
        finally
        {
            lock (stalledTransports)
            {
                foreach (var tcs in stalledTransports)
                {
                    tcs.TrySetResult(Response("late", "late"));
                }
            }
        }
        // Allow synchronous continuation to run
        for (var i = 0; i < 30 && TranslationCoordinator.AvailableComparisonSlotsForTest < maxSlots; i++)
        {
            await Task.Delay(10);
        }
        Equal(maxSlots, TranslationCoordinator.AvailableComparisonSlotsForTest,
            $"all {maxSlots} comparison semaphore slots must release once transports settle");
        var recovered = await coordinator.TranslateComparisonTextAsync(
            "After transport cleanup", "en", "zh-CN", TranslationInputSource.Manual,
            resolvedRoutes: routes, epoch: 11, attemptId: 1).WaitAsync(TimeSpan.FromSeconds(5));
        True(recovered.SlotSessions.All(s => s is { Stage: TranslationSessionStage.Completed, TranslatedText: "fresh" }),
            "new comparisons must recover after transport cleanup");
    });

    public static Task ComparisonWritesOneHistoryEntryAsync() => RunIsolatedAsync(async () =>
    {
        var dir = Path.Combine(TestIsolation.Root, $"cmp-hist-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var history = new HistoryStore(Path.Combine(dir, "history.json"));

        var p0 = TestProfile("hist-p0", "First", "m0");
        var p1 = TestProfile("hist-p1", "Second", "m1");
        var p2 = TestProfile("hist-p2", "Third", "m2");
        SaveProfiles(p0, p1, p2);

        var executor = new FakeComparisonExecutor(CoreBridge.GetSettings() with
        {
            NetworkEnabled = true,
            SafeDevMode = false,
        })
        {
            OnStreamDraft = (draft, _, _, _, _, sid, epoch, _) =>
            {
                var buf = new TranslationStreamBuffer(sid, sid, epoch);
                if (draft.TextModel == "m0")
                {
                    var task = Task.Run<TranslationResponse>(async () =>
                    {
                        await Task.Delay(40);
                        throw new InvalidOperationException("first failed");
                    });
                    return new TranslationStreamSession(buf, task);
                }
                if (draft.TextModel == "m1")
                {
                    var task = Task.Run(async () =>
                    {
                        await Task.Delay(50);
                        buf.Complete();
                        return Response("第二顺位完整译文", "Second");
                    });
                    return new TranslationStreamSession(buf, task);
                }
                buf.Complete();
                return new TranslationStreamSession(buf, Task.FromResult(Response("第三顺位快速译文", "Third")));
            },
        };

        var coordinator = new TranslationCoordinator(history: history, executor: executor);
        var routes = coordinator.ResolveComparisonRoutes(new ComparisonSettings(true,
        [
            ComparisonEngineRef.ForProfile(p0.Id),
            ComparisonEngineRef.ForProfile(p1.Id),
            ComparisonEngineRef.ForProfile(p2.Id),
        ]));

        var result = await coordinator.TranslateComparisonTextAsync(
            "Priority winner test", "en", "zh-CN", TranslationInputSource.Selection, resolvedRoutes: routes);
        True(result.HistoryCommitted, "batch must record exactly one history commit");
        var entries = history.Load();
        Equal(1, entries.Count, "at most one history entry may be written per batch");
        Equal("第二顺位完整译文", entries[0].Translation, "history winner must follow priority order (first clean completion)");
    });

    public static Task ComparisonSummaryUsesSelectedProfileAsync() => RunIsolatedAsync(async () =>
    {
        var p1 = TestProfile("sum-p1", "Alpha", "alpha-model");
        var p2 = TestProfile("sum-p2", "Beta", "beta-model");
        SaveProfiles(p1, p2); // ActiveProfileId is p1

        string? calledModel = null;
        var executor = new FakeComparisonExecutor(CoreBridge.GetSettings() with
        {
            NetworkEnabled = true,
            SafeDevMode = false,
        })
        {
            OnStreamTask = (_, _, _, _, _, _, _, _, routeSettings, _) =>
            {
                calledModel = routeSettings?.TextModel;
                var buf = new TranslationStreamBuffer("s", "s", 1);
                buf.TryAppend($"summary-from-{calledModel}");
                buf.Complete();
                return new TranslationStreamSession(buf, Task.FromResult(Response($"summary-from-{calledModel}", "Beta")));
            },
        };

        var coordinator = new TranslationCoordinator(executor: executor);
        var snapshot = coordinator.CreateSummarySnapshot(
            "Long technical excerpt", "en", "zh-CN", TextTaskKind.Summarize, generation: 1, explicitProfileId: p2.Id);
        Equal(p2.Id, snapshot.Identity.EngineProfileId, "summary identity must pin selected tab profile");
        Equal("beta-model", snapshot.Identity.ModelName);

        var resp = await coordinator.RunSummaryTaskAsync(snapshot, explicitProfileId: p2.Id);
        Equal("beta-model", calledModel, "explicit summary request must route to selected tab profile, not active global p1");
        Equal("summary-from-beta-model", resp.Result.TranslatedText);
    });

    private static ComparisonSlotStage ComparisonSessionStageOrCompleted(ComparisonSlotStage s) => s;

    private static ProviderProfile TestProfile(string id, string name, string model)
    {
        var target = $"PopGlot/test/{id}";
        CredentialStore.SaveApiKey("key-" + id, target);
        return new ProviderProfile
        {
            Id = id,
            Name = name,
            ProviderType = ProviderType.OpenAiCompatible,
            ApiBaseUrl = "https://example.invalid/v1",
            TextEndpoint = "/chat/completions",
            TextModel = model,
            CredentialTarget = target,
            SupportsText = true,
            IsEnabled = true,
        };
    }

    private static void SaveProfiles(params ProviderProfile[] profiles)
    {
        ProfileManager.ResetForTests();
        var config = new CoreProductConfig
        {
            ActiveProfileId = profiles[0].Id,
            PreferFreeEngine = false,
            Profiles = profiles.ToList(),
        };
        ProfileManager.Save(config);
        ProfileManager.ApplyActiveToCore(config);
    }

    private static TranslationResponse Response(string text, string label) =>
        new(
            new TranslationResult(text, string.Empty, string.Empty, [], []),
            new ProviderDiagnostics("req", ProviderType.OpenAiCompatible, "https://example.invalid", 1, 200, 10),
            OverrideEngineLabel: label);

    private sealed class SyncProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }

    private sealed class FakeComparisonExecutor(ProviderSettings settings) : ITranslationExecutor
    {
        public Func<ProviderSettings, string, string, string, string, string, long, CancellationToken, TranslationStreamSession>? OnStreamDraft { get; set; }
        public Func<string, string, string, FreeEngineAuthorization, CancellationToken, CustomTranslationApiOptions?, Task<TranslationResponse>>? OnTranslateFree { get; set; }
        public Func<string?, string, string, string, TextTaskKind, string, long, CancellationToken, ProviderSettings?, PromptAnchorSnapshot?, TranslationStreamSession>? OnStreamTask { get; set; }

        public ProviderSettings GetSettings() => settings;
        public (ProviderRoute? Text, ProviderRoute? Vision) ResolveRoutes() => ProfileManager.ResolveRoutes();
        public ResolvedRoute ResolveScreenshotRoute(ProviderSettings s, bool ocrAvailable) => ProfileManager.ResolveRoute(s, ocrAvailable);
        public string? LoadApiKey(string target) => CredentialStore.LoadApiKey(target);
        public bool IsOcrSupported => false;
        public Task<string> RecognizeOcrTextAsync(byte[] imageBytes, string sourceLang, CancellationToken cancellationToken = default) =>
            Task.FromResult(string.Empty);

        public TranslationStreamSession StreamText(string? apiKey, string source, string sourceLang, string targetLang, string sessionId, long epoch, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public TranslationStreamSession StreamTextDraft(ProviderSettings draftSettings, string apiKey, string source, string sourceLang, string targetLang, string sessionId, long epoch, CancellationToken cancellationToken) =>
            OnStreamDraft is not null
                ? OnStreamDraft(draftSettings, apiKey, source, sourceLang, targetLang, sessionId, epoch, cancellationToken)
                : throw new NotSupportedException();

        public TranslationStreamSession StreamVisionDraft(ProviderSettings draftSettings, string textApiKey, string visionApiKey, byte[] image, string sourceLang, string targetLang, string sessionId, long epoch, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<TranslationResponse> TranslateFreeAsync(string source, string sourceLang, string targetLang, FreeEngineAuthorization authorization, CancellationToken cancellationToken) =>
            TranslateFreeAsync(source, sourceLang, targetLang, authorization, cancellationToken, null);

        public Task<TranslationResponse> TranslateFreeAsync(
            string source, string sourceLang, string targetLang,
            FreeEngineAuthorization authorization, CancellationToken cancellationToken,
            CustomTranslationApiOptions? customApiOptionsOverride) =>
            OnTranslateFree is not null
                ? OnTranslateFree(source, sourceLang, targetLang, authorization, cancellationToken, customApiOptionsOverride)
                : throw new NotSupportedException();

        public TranslationStreamSession StreamTextTask(
            string? apiKey, string source, string sourceLang, string targetLang,
            TextTaskKind task, string sessionId, long epoch, CancellationToken cancellationToken,
            ProviderSettings? routeSettings = null, PromptAnchorSnapshot? preferenceAnchor = null) =>
            OnStreamTask is not null
                ? OnStreamTask(apiKey, source, sourceLang, targetLang, task, sessionId, epoch, cancellationToken, routeSettings, preferenceAnchor)
                : throw new NotSupportedException();
    }
}
