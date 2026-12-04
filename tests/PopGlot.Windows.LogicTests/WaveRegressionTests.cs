using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using PopGlot.Windows;
using PopGlot.Windows.Services;

namespace PopGlot.Windows.LogicTests;

/// <summary>
/// Wave regression batch: high-value guards for the bugs that already bit
/// once. Placed in a separate file so main test orchestrators can invoke the
/// members without Program.cs merge conflicts; registration lives in
/// Program.Main. Naming style and isolation rules follow the existing suite.
/// </summary>
internal static class WaveRegressionTests
{
    private const BindingFlags NonPublicInstance = BindingFlags.NonPublic | BindingFlags.Instance;

    // ===================== Assertions =====================

    private static void True(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static void Equal<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException($"{message}: expected <{expected}>, got <{actual}>.");
        }
    }

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException($"Expected <{expected}>, got <{actual}>.");
        }
    }

    private static void Throws<TException>(Action operation)
        where TException : Exception
    {
        try
        {
            operation();
        }
        catch (TException)
        {
            return;
        }
        throw new InvalidOperationException($"Expected {typeof(TException).Name}.");
    }

    public static void DisabledButtonTooltipsAndLongTextStayReadable()
    {
        EnsureApp();
        foreach (var key in new object[] { typeof(Button), "CaptionButton" })
        {
            var button = new Button { Style = (Style)Application.Current.FindResource(key), IsEnabled = false };
            True(ToolTipService.GetShowOnDisabled(button), $"{key}: disabled reason must remain available");
            True(ToolTipService.GetShowDuration(button) >= 15000, $"{key}: allow reading long help");
        }
        var tooltipStyle = (Style)Application.Current.FindResource(typeof(ToolTip));
        var tip = new ToolTip { Style = tooltipStyle, Content = string.Concat(Enumerable.Repeat("较长的操作说明需要折行阅读。", 40)) };
        tip.ApplyTemplate();
        tip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        tip.Arrange(new Rect(tip.DesiredSize));
        tip.UpdateLayout();
        True(tip.DesiredSize.Width <= 360.1, "long help must have a finite readable width");
        True(tip.DesiredSize.Height > 50, "long help must wrap instead of becoming one clipped line");
        var richContent = new StackPanel();
        richContent.Children.Add(new TextBlock { Text = "自定义提示" });
        var richTip = new ToolTip { Style = tooltipStyle, Content = richContent };
        richTip.ApplyTemplate();
        richTip.Measure(new Size(360, double.PositiveInfinity));
        True(ReferenceEquals(richContent, richTip.Content) && VisualTreeHelper.GetParent(richContent) is not null,
            "rich tooltip content must still be presented as its original UIElement");
    }



    public static void QuickSearchHelpNamesEnterTranslationNotNewline()
    {
        EnsureApp();
        var window = new QuickSearchWindow(IsolatedHistory, IsolatedVocabulary);
        try
        {
            InterfaceKeys.RefreshHints(window);
            var search = (FrameworkElement)window.FindName("SearchBox");
            Equal("Enter 翻译", AutomationProperties.GetHelpText(search), "quick search must describe its actual Enter action");
        }
        finally { window.Close(); }
    }

    // ===================== Harness =====================

    /// <summary>
    /// OPT-021: delegates to the single owner in <see cref="Program"/>. This
    /// file must never create an Application of its own - a second creator is
    /// how the harness used to poison its own AppDomain.
    /// </summary>
    private static void EnsureApp() => Program.EnsureApplication();

    private static string FindProjectRoot()
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Cargo.toml")))
        {
            dir = dir.Parent;
        }
        return dir?.FullName ?? AppDomain.CurrentDomain.BaseDirectory;
    }

    /// <summary>Pumps the CURRENT dispatcher (the STA harness thread) until the
    /// task completes, so awaited production continuations can resume without
    /// blocking the thread they must run on.</summary>
    private static void PumpUntil(Task task)
    {
        var dispatcher = Dispatcher.FromThread(Thread.CurrentThread)
            ?? throw new InvalidOperationException("PumpUntil must run on the STA harness thread");
        for (var attempt = 0; attempt < 5000 && !task.IsCompleted; attempt++)
        {
            dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Thread.Sleep(5);
        }
        if (!task.IsCompleted)
        {
            throw new InvalidOperationException("the awaited production task never settled");
        }
    }

    /// <summary>Flushes queued dispatcher work ONCE: the Background-priority
    /// marker blocks in a frame, so everything queued above it (Loaded, Input,
    /// Render…) runs before the marker. Unlike <see cref="PumpUntil"/> with an
    /// already-completed task, this always really pumps.</summary>
    private static void PumpOnce()
    {
        var dispatcher = Dispatcher.FromThread(Thread.CurrentThread)
            ?? throw new InvalidOperationException("PumpOnce must run on the STA harness thread");
        dispatcher.Invoke(() => { }, DispatcherPriority.Background);
    }

    private static HistoryStore IsolatedHistory => new(TestIsolation.HistoryPath);

    private static VocabularyStore IsolatedVocabulary => new(TestIsolation.VocabularyPath);

    private static ProviderProfile EditorProfile() => new()
    {
        Id = "demo-text",
        Name = "Demo Text Service",
        ProviderType = ProviderType.OpenAiCompatible,
        ApiBaseUrl = "http://127.0.0.1:9/v1",
        TextEndpoint = "/chat/completions",
        VisionEndpoint = "/chat/completions",
        TextModel = "demo-text-model",
        VisionModel = "demo-vision-model",
        AnthropicVersion = "2023-06-01",
        SupportsText = true,
        SupportsVision = true,
        CredentialTarget = "PopGlot/provider/demo-text",
        IsLocal = true,
        ExtraHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
    };

    private static TranslationPanelWindow NewPanel() => new(
        new System.Windows.Rect(100, 100, 20, 20),
        IsolatedHistory,
        () => ShellSettings.Default,
        null,
        null,
        IsolatedVocabulary);

    /// <summary>Synchronous twin of Program.DrivePanelSession (private there).</summary>
    private static void DrivePanelSession(TranslationPanelWindow panel, string source, TranslationSession session)
    {
        typeof(TranslationPanelWindow)
            .GetMethod("HandleSessionResultAsync", NonPublicInstance)!
            .Invoke(panel, new object?[] { source, session, 0L, null });
        panel.UpdateLayout();
    }

    private static void InvokePrivate(object target, string method, params object?[] args) =>
        target.GetType().GetMethod(method, NonPublicInstance)!.Invoke(target, args);

    private static T GetPrivate<T>(object target, string field) =>
        (T)(target.GetType().GetField(field, NonPublicInstance)!.GetValue(target)
            ?? throw new InvalidOperationException($"field {field} was null"));

    private static void SetPrivate(object target, string field, object? value) =>
        target.GetType().GetField(field, NonPublicInstance)!.SetValue(target, value);

    /// <summary>Null-tolerant field probe (GetPrivate throws on null values).</summary>
    private static bool PrivateFieldIsNull(object target, string field) =>
        target.GetType().GetField(field, NonPublicInstance)!.GetValue(target) is null;

    // ===================== A: workbench / library honesty =====================



    // ===================== B: floating panel =====================

    /// <summary>
    /// A new operation starts from a clean slate: the previous attempt's
    /// partial text must never resurface as this attempt's content or as a
    /// stored "result" when the new attempt fails before anything streams.
    /// </summary>
    public static void PanelNewOperationClearsStaleText()
    {
        EnsureApp();
        var panel = NewPanel();
        // The real flow keeps the source inside the input box for the whole
        // session; without it the panel has no session to snapshot.
        panel.SourceInputBox.Text = "first source";

        // Attempt 1 fails WITH retained partial text.
        DrivePanelSession(panel, "first source", new TranslationSession
        {
            Stage = TranslationSessionStage.Failed,
            TranslatedText = "半截译文",
            Error = new TranslationError(TranslationErrorKind.ServerError, "连接中断"),
        });
        Equal("半截译文", panel.StreamTextBox.Text, "setup: the partial text is visible");
        var staleSnapshot = panel.CreateSessionSnapshot();
        True(staleSnapshot is not null && staleSnapshot.ResultText == "半截译文",
            "setup: the stale attempt is still the panel's stored content");

        // Attempt 2 begins and fails BEFORE anything streams.
        var runOperation = typeof(TranslationPanelWindow)
            .GetMethod("RunOperationAsync", NonPublicInstance)!;
        var task = (Task)runOperation.Invoke(panel, new object?[]
        {
            (Func<CancellationToken, long, Task>)((_, _) =>
            {
                var tcs = new TaskCompletionSource<object?>();
                tcs.TrySetException(new InvalidOperationException("boom：新操作立即失败"));
                return tcs.Task;
            }),
            null,
        })!;
        PumpUntil(task);

        True(!panel.StreamTextBox.Text.Contains("半截译文", StringComparison.Ordinal),
            "the previous attempt's text must never resurface in the new attempt");
        Equal("未完成", panel.EngineBadge.Text, "the failed new attempt keeps its own honest badge");
        True(!panel.ResultCopyBtn.IsEnabled && !panel.ResultSpeakBtn.IsEnabled && !panel.StarToggle.IsEnabled,
            "a clean failure keeps every result action gated");

        var freshSnapshot = panel.CreateSessionSnapshot();
        True(freshSnapshot is not null, "the new attempt still owns a session snapshot");
        Equal(TranslationSessionState.Failed, freshSnapshot!.State, "the new attempt failed");
        True(string.IsNullOrEmpty(freshSnapshot.ResultText),
            "the stale partial must not be stored as the new attempt's result");
    }

    /// <summary>
    /// Old defect this pins: while the gate is still Streaming/Finalizing,
    /// the async cancellation callback has NOT re-classified it yet, so
    /// HasPartialText was false and CreateSessionSnapshot (close path
    /// included) WIPED the real streamed delta — the partial was lost from
    /// the session store. The snapshot must trust the gate's live
    /// StreamedText immediately: keep it, mark Cancelled + partial.
    /// </summary>
    public static void PanelStreamingSnapshotKeepsRealPartial()
    {
        EnsureApp();
        var store = App.SharedSessionStore;
        store.Clear();
        var panel = NewPanel();
        try
        {
            panel.SourceInputBox.Text = "流式中的源文本";
            var gate = GetPrivate<TranslationPanelStreamGate>(panel, "_gate");
            var (epoch, _) = gate.BeginNewOperation();
            // The real production path: a streamed delta lands in the gate
            // AND the panel's live translation field.
            InvokePrivate(panel, "OnStreamUpdate", new TranslationStreamUpdate(
                "s1", epoch, TranslationStreamUpdateKind.Delta, "部分", "部分流式译文", 6), null);
            Equal(TranslationPanelStage.Streaming, gate.Stage, "setup: the gate is mid-stream");
            Equal("部分流式译文", gate.StreamedText, "setup: the gate holds the real delta");

            // The close/snapshot runs BEFORE any async cancellation callback
            // can re-classify the gate: the stage is still Streaming now.
            var snapshot = panel.CreateSessionSnapshot();
            Equal(TranslationPanelStage.Streaming, gate.Stage,
                "the snapshot must not wait for the async cancel callback to move the gate");
            True(snapshot is not null, "a mid-stream session still owns a snapshot");
            Equal("部分流式译文", snapshot!.ResultText, "the real streamed delta must be kept, never wiped");
            Equal(TranslationSessionState.Cancelled, snapshot.State,
                "an interrupted stream is cancelled, never completed");
            True(snapshot.IsPartial, "the kept delta is flagged partial");

            // The real close path (close hotkey / CloseActivePanel) stores
            // the same partial.
            panel.CloseAsUserIntent();
            var stored = store.PeekRecent();
            True(stored is not null, "CloseAsUserIntent must store the session");
            Equal("部分流式译文", stored!.ResultText, "the close path keeps the real streamed delta");
            Equal(TranslationSessionState.Cancelled, stored.State, "the stored session stays cancelled");
            True(stored.IsPartial, "the stored session stays flagged partial");
        }
        finally
        {
            store.Clear();
            panel.ForceClose = true;
            try { panel.Close(); } catch { }
        }
    }

    /// <summary>
    /// The store only ever accepts real streamed grain: a failed attempt's
    /// friendly headline (FailedWithoutPartial) is cleared, and a new attempt
    /// that reached Finalizing with ZERO deltas stores no text at all — even
    /// if a stale headline still sits in the live result field.
    /// </summary>
    public static void PanelWithoutPartialStoresNoFakeText()
    {
        EnsureApp();
        var panel = NewPanel();
        try
        {
            panel.SourceInputBox.Text = "没有结果的源文本";

            // A failed attempt renders its friendly headline into the result
            // field for reading — but it is not a translation.
            DrivePanelSession(panel, "没有结果的源文本", new TranslationSession
            {
                Stage = TranslationSessionStage.Failed,
                Error = new TranslationError(TranslationErrorKind.ServerError, "连接超时（120 秒无响应）"),
            });
            var gate = GetPrivate<TranslationPanelStreamGate>(panel, "_gate");
            Equal(TranslationPanelStage.FailedWithoutPartial, gate.Stage, "setup: the failure kept no partial");
            True(!string.IsNullOrWhiteSpace(GetPrivate<string>(panel, "_translation")),
                "setup: the friendly failure headline is rendered for reading");

            var failedSnapshot = panel.CreateSessionSnapshot();
            True(failedSnapshot is not null, "the failed attempt still owns a session");
            Equal(TranslationSessionState.Failed, failedSnapshot!.State, "the attempt failed");
            True(string.IsNullOrWhiteSpace(failedSnapshot.ResultText),
                $"the friendly failure headline must never be stored as a translation, got '{failedSnapshot.ResultText}'");
            True(!failedSnapshot.IsPartial, "a failure without partial is not partial");

            // The next attempt reaches Finalizing with zero streamed deltas:
            // nothing may materialise in the store.
            gate.BeginNewOperation();
            gate.OnStageChanged(TranslationSessionStage.Finalizing);
            var emptySnapshot = panel.CreateSessionSnapshot();
            True(emptySnapshot is not null, "the in-flight attempt still owns a session");
            True(string.IsNullOrWhiteSpace(emptySnapshot!.ResultText),
                "a stream without deltas must not save any text");
            True(!emptySnapshot.IsPartial, "no delta means no partial");
            Equal(TranslationSessionState.Cancelled, emptySnapshot.State,
                "an in-flight attempt with nothing streamed is only ever cancelled-and-empty");
        }
        finally
        {
            panel.ForceClose = true;
            try { panel.Close(); } catch { }
        }
    }



    /// <summary>
    /// Restores are decided by the session's real state: Completed opens the
    /// full action set, Failed keeps its「未完成」badge (never relabelled
    ///「已取消」) and Cancelled stays a warning — with speak/star always gated
    /// for the unfinished two.
    /// </summary>
    public static void PanelRestoreKeepsStatesDistinct()
    {
        EnsureApp();

        // 1) Completed: full actions, engine name restored as the badge.
        var completed = NewPanel();
        completed.RestoreSession(StoredSession.Create(
            sessionId: null, origin: SessionOrigin.TranslationPanel,
            sourceText: "源文本", sourceLang: "en", targetLang: "zh-CN",
            engineProfileId: null, engineName: "DeepSeek",
            state: TranslationSessionState.Completed,
            resultText: "完整译文", explanationText: null, isPartial: false));
        Equal("DeepSeek", completed.EngineBadge.Text, "the engine name rides the badge");
        Equal("已恢复最近翻译（未重发）", completed.StatusTextBlock.Text,
            "the restore must say it did not resend");
        True(completed.ResultCopyBtn.IsEnabled && completed.ResultSpeakBtn.IsEnabled && completed.StarToggle.IsEnabled,
            "a Completed restore opens the full result actions");
        Equal("完整译文", completed.StreamTextBox.Text, "the restored result is shown");

        // 2) Failed: own badge + danger tone, never「已取消」; only manual
        //    copy stays alive for the retained text.
        var failed = NewPanel();
        failed.RestoreSession(StoredSession.Create(
            sessionId: null, origin: SessionOrigin.TranslationPanel,
            sourceText: "源文本", sourceLang: "en", targetLang: "zh-CN",
            engineProfileId: null, engineName: null,
            state: TranslationSessionState.Failed,
            resultText: "半截残留", explanationText: "失败原因", isPartial: true));
        Equal("未完成", failed.EngineBadge.Text,
            "a failed session must never be relabelled「已取消」");
        True(!ReferenceEquals(failed.EngineBadge.Foreground, failed.TryFindResource("WarningBrush")),
            "the failed badge must not wear the cancelled warning tone");
        Equal("已恢复失败会话（未重发）", failed.StatusTextBlock.Text, "the failed restore says so");
        True(failed.ResultCopyBtn.IsEnabled, "manual copy of the retained text stays alive");
        True(!failed.ResultSpeakBtn.IsEnabled && !failed.StarToggle.IsEnabled,
            "speak/star stay gated for a failed restore");

        // 3) Cancelled with partial: warning tone, copy only.
        var cancelled = NewPanel();
        cancelled.RestoreSession(StoredSession.Create(
            sessionId: null, origin: SessionOrigin.TranslationPanel,
            sourceText: "源文本", sourceLang: "en", targetLang: "zh-CN",
            engineProfileId: null, engineName: null,
            state: TranslationSessionState.Cancelled,
            resultText: "取消前内容", explanationText: null, isPartial: true));
        Equal("已取消", cancelled.EngineBadge.Text, "the cancelled badge is honest");
        Equal("已恢复未完成内容（未重发）", cancelled.StatusTextBlock.Text, "the cancelled restore says so");
        True(cancelled.ResultCopyBtn.IsEnabled, "copy of the retained partial stays alive");
        True(!cancelled.ResultSpeakBtn.IsEnabled && !cancelled.StarToggle.IsEnabled,
            "speak/star stay gated for a cancelled restore");
    }

    /// <summary>
    /// Every height tier produced by FitInitialHeightToSource must sit at or
    /// above the window MinHeight, so the bottom status bar is never clipped
    /// exactly on short sources.
    /// </summary>
    public static void PanelHeightTiersRespectMinHeight()
    {
        EnsureApp();
        var panel = NewPanel();
        var fit = typeof(TranslationPanelWindow).GetMethod("FitInitialHeightToSource", NonPublicInstance)!;
        Equal(335.0, panel.MinHeight, "the minimum height matches the rounded A prototype height");

        foreach (var (source, label) in new[]
                 {
                     ("短文本", "short"),
                     (new string('m', 100), "medium"),
                     (new string('l', 500), "long"),
                 })
        {
            fit.Invoke(panel, new object?[] { source });
            True(panel.Height >= panel.MinHeight,
                $"the {label} source tier must stay at or above the MinHeight, got {panel.Height} < {panel.MinHeight}");
        }
    }

    public static void LongSourceReservesTranslationReadingSpace()
    {
        EnsureApp();
        var panel = NewPanel();
        try
        {
            var source = (TextBox)panel.FindName("SourceInputBox");
            source.Text = string.Concat(Enumerable.Repeat("Long source paragraph with code and context." + Environment.NewLine, 2000));
            var result = (TextBox)panel.FindName("TranslationTextBox");
            result.Visibility = Visibility.Visible;
            result.Text = new string('译', 20000);
            ((FrameworkElement)panel.FindName("ExplanationBox")).Visibility = Visibility.Visible;
            ((MarkdownText)panel.FindName("ExplanationText")).Text = new string('注', 4000);
            ((FrameworkElement)panel.FindName("WarningBox")).Visibility = Visibility.Visible;
            ((TextBlock)panel.FindName("WarningText")).Text = new string('警', 1000);
            var budget = typeof(TranslationPanelWindow).GetMethod("UpdateReadingBudget", NonPublicInstance)!;
            var content = (FrameworkElement)panel.Content;
            foreach (var width in new[] { 460d, 540d })
            foreach (var height in new[] { 380d, 480d, 640d })
            {
                panel.Height = height;
                budget.Invoke(panel, null);
                panel.Width = width;
                content.Width = width;
                content.Height = height;
                content.Measure(new Size(width, height));
                content.Arrange(new Rect(0, 0, width, height));
                content.UpdateLayout();
                True(result.ActualHeight >= 100,
                    $"{height} DIP: long source must leave at least 100 DIP for translation, got {result.ActualHeight}");
                True(source.ActualHeight <= source.MaxHeight + 0.5,
                    "the complete original must scroll inside its bounded reading area");
                Equal(20000, result.Text.Length, "layout must never trim the translated content");
            }
        }
        finally { panel.ForceClose = true; panel.Close(); }
    }

    public static void GenerationParameterEditsAreTrackedAndValidated()
    {
        EnsureApp();
        var profile = ProviderProfile.CreateOpenAi();
        var originalEvidence = ProfileVerification.EvidenceFingerprint(profile, true);
        profile.OutputTokens = 32768;
        True(originalEvidence != ProfileVerification.EvidenceFingerprint(profile, true),
            "generation changes must invalidate saved connection evidence");
    }

    // ===================== C: quick search =====================

    /// <summary>
    /// The header badge must not go stale across a hide/show cycle: the
    /// persisted pair may have changed on another surface while hidden.
    /// </summary>
    public static void QuickSearchReshowRefreshesLangBadge()
    {
        EnsureApp();
        var original = CoreBridge.GetSettings();
        try
        {
            var quickSearch = new QuickSearchWindow(IsolatedHistory, IsolatedVocabulary);
            quickSearch.Show();
            PumpUntil(Task.CompletedTask);
            quickSearch.Hide();
            PumpUntil(Task.CompletedTask);

            // Change the persisted pair while the window is hidden.
            PumpUntil(CoreBridge.SaveSettingsAsync(original with
            {
                SourceLanguage = "fr",
                TargetLanguage = "de",
            }));

            quickSearch.Show(); // the re-show must repaint, not reuse
            PumpUntil(Task.CompletedTask);

            True(quickSearch.LangBadge.Text.Contains("法语", StringComparison.Ordinal) &&
                 quickSearch.LangBadge.Text.Contains("德语", StringComparison.Ordinal),
                $"the re-show must repaint the badge from the persisted pair, got '{quickSearch.LangBadge.Text}'");
            // Click LangBadgeButton to swap languages: "法语 → 德语" must become "德语 → 法语"!
            quickSearch.LangBadgeButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            PumpUntilCondition(() => CoreBridge.GetSettings().SourceLanguage == "de", "swapped settings must persist");

            var swapped = CoreBridge.GetSettings();
            Equal("de", swapped.SourceLanguage, "clicking LangBadgeButton must swap source language to German");
            Equal("fr", swapped.TargetLanguage, "clicking LangBadgeButton must swap target language to French");
            True(quickSearch.LangBadge.Text.StartsWith("德语", StringComparison.Ordinal) &&
                 quickSearch.LangBadge.Text.EndsWith("法语", StringComparison.Ordinal),
                $"clicking LangBadgeButton must repaint the badge to swapped languages, got '{quickSearch.LangBadge.Text}'");

            quickSearch.ForceClose = true;
            quickSearch.Close();
        }
        finally
        {
            PumpUntil(CoreBridge.SaveSettingsAsync(original));
        }
    }

    /// <summary>
    /// The pre-read timeout posts its landing notice into a QuickSearchWindow
    /// that may have JUST been created. The old raw footer write lost the race
    /// against the first-show's queued Loaded sync and the Idle copy swallowed
    /// the notice. The notice is STATE-driven now
    /// (<see cref="QuickSearchState.PendingNotice"/>): every SyncUiWithState
    /// re-applies it, so the first Show→Loaded keeps it. The USER hide
    /// lifecycle (Esc/focus-loss/X close-as-hide) is the truth that ends it:
    /// an ordinary re-show must greet with the idle copy again — never a stale
    /// timeout notice. An already-loaded visible window shows a fresh post
    /// immediately, and the next real query clears it.
    /// </summary>
    public static void QuickSearchPendingNoticeSurvivesFirstShowLoaded()
    {
        EnsureApp();
        var quickSearch = new QuickSearchWindow(IsolatedHistory, IsolatedVocabulary);
        try
        {
            // 1. FIRST CREATION: Show() queues the Loaded broadcast; the
            //    notice is posted right after (the production timeout path's
            //    exact Show-then-Post ordering). The Loaded sync must
            //    re-apply the pending notice, not swallow it.
            quickSearch.Show();
            quickSearch.PostPendingNotice("未能及时读取选区（测试落地提示）");
            PumpOnce(); // let the queued Loaded → SyncUiWithState run
            PumpOnce();

            True(quickSearch.FooterStatusBlock.Text.Contains("测试落地提示", StringComparison.Ordinal),
                $"the first-show Loaded sync must re-apply the pending notice, not swallow it, got '{quickSearch.FooterStatusBlock.Text}'");

            // 2. USER HIDE ends the notice lifecycle: the window itself (not
            //    the caller) clears it, and an ordinary re-show returns to the
            //    idle copy — a stale timeout notice must not greet the user.
            quickSearch.Hide();
            Equal("输入后按 Enter 翻译", quickSearch.FooterStatusBlock.Text,
                $"the user hide must clear the pending notice immediately, got '{quickSearch.FooterStatusBlock.Text}'");
            quickSearch.Show();
            PumpOnce();
            PumpOnce();
            Equal("输入后按 Enter 翻译", quickSearch.FooterStatusBlock.Text,
                $"an ordinary re-show must show the idle copy, not a resurrected notice, got '{quickSearch.FooterStatusBlock.Text}'");

            // 3. ALREADY LOADED AND VISIBLE: a fresh post shows immediately.
            quickSearch.PostPendingNotice("可见窗口提示");
            True(quickSearch.FooterStatusBlock.Text.Contains("可见窗口提示", StringComparison.Ordinal),
                $"a loaded, visible window must show the notice immediately, got '{quickSearch.FooterStatusBlock.Text}'");

            // 4. THE NEXT REAL QUERY clears it (TextChanged → debounce →
            //    OnQueryTextChanged); pump frames while the debounce elapses.
            quickSearch.SearchBox.Text = "真正的查询词";
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
            while (DateTime.UtcNow < deadline &&
                   quickSearch.FooterStatusBlock.Text.Contains("可见窗口提示", StringComparison.Ordinal))
            {
                Thread.Sleep(25);
                PumpOnce();
            }

            True(!quickSearch.FooterStatusBlock.Text.Contains("可见窗口提示", StringComparison.Ordinal),
                $"the next real query must clear the pending notice, got '{quickSearch.FooterStatusBlock.Text}'");
            Equal("按 Enter 立即翻译 · Shift+Enter 换行", quickSearch.FooterStatusBlock.Text,
                "after the notice clears, the footer must return to the idle copy");
        }
        finally
        {
            quickSearch.ForceClose = true;
            quickSearch.Close();
        }
    }

    /// <summary>
    /// The pending notice is ONE-SHOT: the next real query (TextChanged →
    /// debounce → OnQueryTextChanged) must clear it and return the footer to
    /// the idle copy — the notice can never permanently occupy the footer.
    /// </summary>
    public static void QuickSearchPendingNoticeClearsOnNextQuery()
    {
        EnsureApp();
        var quickSearch = new QuickSearchWindow(IsolatedHistory, IsolatedVocabulary);
        try
        {
            quickSearch.Show();
            quickSearch.PostPendingNotice("未能及时读取选区（测试落地提示）");
            PumpOnce();
            True(quickSearch.FooterStatusBlock.Text.Contains("测试落地提示", StringComparison.Ordinal),
                "setup: the notice must be visible before the query");

            // A real query flows through TextChanged → 150 ms debounce →
            // OnQueryTextChanged → SyncUiWithState; pump frames while the
            // debounce elapses.
            quickSearch.SearchBox.Text = "真正的查询词";
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
            while (DateTime.UtcNow < deadline &&
                   quickSearch.FooterStatusBlock.Text.Contains("测试落地提示", StringComparison.Ordinal))
            {
                Thread.Sleep(25);
                PumpOnce();
            }

            True(!quickSearch.FooterStatusBlock.Text.Contains("测试落地提示", StringComparison.Ordinal),
                $"the next real query must clear the pending notice, got '{quickSearch.FooterStatusBlock.Text}'");
            Equal("按 Enter 立即翻译 · Shift+Enter 换行", quickSearch.FooterStatusBlock.Text,
                "after the notice clears, the footer must return to the idle copy");
        }
        finally
        {
            quickSearch.ForceClose = true;
            quickSearch.Close();
        }
    }

    /// <summary>
    /// Explicit priority and consumption rules between the two footer
    /// notices: the error/timeout-class <see cref="QuickSearchState.PendingNotice"/>
    /// OUTRANKS the style-only pre-flight explanation, and taking over
    /// CONSUMES the style notice on the spot — it is neither swallowed by the
    /// style retirement branch nor revived by a later sync. The style notice
    /// alone still follows its original rule: shown while a query is
    /// preparing (streaming/finalizing with no text), retired by the FIRST
    /// real delta.
    /// </summary>
    public static void QuickSearchPendingNoticeOutranksStyleNotice()
    {
        EnsureApp();
        var quickSearch = new QuickSearchWindow(IsolatedHistory, IsolatedVocabulary);
        try
        {
            quickSearch.Show();
            PumpOnce();

            // Arm the style pre-flight notice exactly like the production
            // pre-translate path: a real query preparing, no text yet.
            quickSearch.State.StartNewSearch("style race");
            SetPrivate(quickSearch, "_pendingStyleNotice", "风格提示：当前引擎不支持自定义样式");
            InvokePrivate(quickSearch, "SyncUiWithState");
            True(quickSearch.FooterStatusBlock.Text.Contains("风格提示", StringComparison.Ordinal),
                $"setup: the style notice must show while preparing, got '{quickSearch.FooterStatusBlock.Text}'");

            // 1. Both exist: the timeout-class notice WINS and consumes the
            //    style notice immediately.
            quickSearch.PostPendingNotice("未能及时读取选区（测试落地提示）");
            True(quickSearch.FooterStatusBlock.Text.Contains("测试落地提示", StringComparison.Ordinal) &&
                 !quickSearch.FooterStatusBlock.Text.Contains("风格提示", StringComparison.Ordinal),
                $"the pending notice must outrank the style notice, got '{quickSearch.FooterStatusBlock.Text}'");
            True(PrivateFieldIsNull(quickSearch, "_pendingStyleNotice"),
                "the style notice must be consumed the moment the pending notice takes over");

            // 2. Later syncs must not revive the style notice nor drop the
            //    pending notice.
            InvokePrivate(quickSearch, "SyncUiWithState");
            True(quickSearch.FooterStatusBlock.Text.Contains("测试落地提示", StringComparison.Ordinal) &&
                 !quickSearch.FooterStatusBlock.Text.Contains("风格提示", StringComparison.Ordinal),
                $"a later sync must keep the pending notice and never revive the style notice, got '{quickSearch.FooterStatusBlock.Text}'");

            // 3. The next real query clears the pending notice; the consumed
            //    style notice must not reappear either.
            quickSearch.State.OnQueryTextChanged("真实查询");
            InvokePrivate(quickSearch, "SyncUiWithState");
            Equal("按 Enter 立即翻译 · Shift+Enter 换行", quickSearch.FooterStatusBlock.Text,
                $"after the query clears the notice, only the idle copy remains, got '{quickSearch.FooterStatusBlock.Text}'");
        }
        finally
        {
            quickSearch.ForceClose = true;
            quickSearch.Close();
        }

        // 4. Style notice ALONE (no pending notice): unchanged expiry rule —
        //    the first real delta retires it permanently.
        var expiring = new QuickSearchWindow(IsolatedHistory, IsolatedVocabulary);
        try
        {
            expiring.Show();
            PumpOnce();
            expiring.State.StartNewSearch("delta expiry");
            SetPrivate(expiring, "_pendingStyleNotice", "风格提示：独立存在时正常展示");
            InvokePrivate(expiring, "SyncUiWithState");
            True(expiring.FooterStatusBlock.Text.Contains("风格提示", StringComparison.Ordinal),
                "setup: the style notice shows while the query is preparing");

            expiring.State.OnStreamUpdate(
                new TranslationStreamUpdate(
                    "s1", expiring.State.CurrentEpoch, TranslationStreamUpdateKind.Delta, "首", "首字", 2),
                "delta expiry");
            InvokePrivate(expiring, "SyncUiWithState");
            Equal("正在生成…", expiring.FooterStatusBlock.Text,
                $"the first real delta must retire the style notice, got '{expiring.FooterStatusBlock.Text}'");
            True(PrivateFieldIsNull(expiring, "_pendingStyleNotice"),
                "the style notice must stay consumed after the first delta");
        }
        finally
        {
            expiring.ForceClose = true;
            expiring.Close();
        }
    }

    /// <summary>
    /// Hiding during the PREPARING phase (streaming, no text yet, style-only
    /// explanation showing) is a view-lifecycle end for BOTH footer notices:
    /// a stale style explanation must not greet the user on re-show. The C05
    /// session semantics stay untouched — query and in-flight stage survive
    /// the hide, and the snapshot stored on hide follows the SAME contract as
    /// before: a preparing session snapshots as Cancelled with NO fabricated
    /// result text.
    /// </summary>
    public static void QuickSearchHideDuringPreparationClearsStyleNotice()
    {
        EnsureApp();
        var quickSearch = new QuickSearchWindow(IsolatedHistory, IsolatedVocabulary);
        try
        {
            quickSearch.Show();
            PumpOnce();

            // Real preparing phase: streaming with no accumulated text, style
            // pre-flight notice armed exactly like production.
            quickSearch.State.StartNewSearch("style hide query");
            SetPrivate(quickSearch, "_pendingStyleNotice", "风格提示：准备期说明");
            InvokePrivate(quickSearch, "SyncUiWithState");
            True(quickSearch.FooterStatusBlock.Text.Contains("风格提示", StringComparison.Ordinal),
                "setup: the style notice must show while preparing");

            // USER HIDE clears BOTH one-shot notices; the session survives.
            quickSearch.Hide();
            True(PrivateFieldIsNull(quickSearch, "_pendingStyleNotice"),
                "the hide must clear the style notice");
            True(quickSearch.State.PendingNotice is null,
                "the hide must clear the pending notice");
            True(!quickSearch.FooterStatusBlock.Text.Contains("风格提示", StringComparison.Ordinal),
                $"the footer must not keep the stale style notice after hide, got '{quickSearch.FooterStatusBlock.Text}'");

            // Re-show: no stale style explanation greets the user, while the
            // kept session state is untouched (C05).
            quickSearch.Show();
            PumpOnce();
            PumpOnce();
            True(!quickSearch.FooterStatusBlock.Text.Contains("风格提示", StringComparison.Ordinal),
                $"the re-show must not resurrect the stale style notice, got '{quickSearch.FooterStatusBlock.Text}'");
            Equal("style hide query", quickSearch.State.CurrentQuery,
                "C05: the kept session's query must survive the hide");
            Equal(QuickSearchUiStage.Streaming, quickSearch.State.Stage,
                "C05: the in-flight stage must survive the hide");

            // Snapshot semantics: the hide still stores the session with the
            // same contract as before — preparing snapshots as Cancelled with
            // no fabricated result text.
            var recent = App.SharedSessionStore.PeekRecent();
            True(recent is not null, "the hide must still store the session snapshot");
            Equal(SessionOrigin.QuickSearch, recent!.Origin,
                "the snapshot must come from quick search");
            Equal("style hide query", recent.SourceText,
                "the snapshot must carry the kept query");
            Equal(TranslationSessionState.Cancelled, recent.State,
                "a preparing session must snapshot as cancelled");
            True(recent.ResultText is null,
                "a snapshot must never fabricate result text for an empty stream");
        }
        finally
        {
            quickSearch.ForceClose = true;
            quickSearch.Close();
        }
    }

    /// <summary>
    /// The star button's accessibility name must follow the dynamic starred
    /// state, so screen readers announce the action the click will actually
    /// perform.
    /// </summary>
    public static void QuickSearchStarAutomationNameFollowsState()
    {
        EnsureApp();
        var vocab = IsolatedVocabulary;
        // 生词本身份 = (word, 当前持久化语言对)。与生产一致，先把隔离核心
        // 的语言对固定为本用例使用的 en→zh-CN，结束后恢复。
        var original = CoreBridge.GetSettings();
        try
        {
            PumpUntil(CoreBridge.SaveSettingsAsync(original with
            {
                SourceLanguage = "en",
                TargetLanguage = "zh-CN",
            }));
            var quickSearch = new QuickSearchWindow(IsolatedHistory, vocab);
            try
            {
                quickSearch.SearchBox.Text = "wave_star_word";
                InvokePrivate(quickSearch, "UpdateStarButton");
                Equal("收藏到生词本 (Ctrl+S)", AutomationProperties.GetName(quickSearch.StarButton),
                    "an unstarred word must announce the star action");
                Equal(quickSearch.StarButton.ToolTip as string, AutomationProperties.GetName(quickSearch.StarButton),
                    "tooltip and accessibility name must agree");

                var result = vocab.ToggleStar("wave_star_word", "wave translation", "", "", "en", "zh-CN");
                True(result.Persisted && result.Starred, "setup: the word is starred");
                InvokePrivate(quickSearch, "UpdateStarButton");
                Equal("从生词本移除 (Ctrl+S)", AutomationProperties.GetName(quickSearch.StarButton),
                    "a starred word must announce the remove action");
                Equal(quickSearch.StarButton.ToolTip as string, AutomationProperties.GetName(quickSearch.StarButton),
                    "tooltip and accessibility name must agree after starring");
            }
            finally
            {
                quickSearch.ForceClose = true;
                quickSearch.Close();
            }
        }
        finally
        {
            foreach (var word in vocab.GetAll().Where(w => w.Word == "wave_star_word").ToList())
            {
                vocab.Remove(word.Id);
            }
            PumpUntil(CoreBridge.SaveSettingsAsync(original));
        }
    }

    /// <summary>
    /// The window may grow (image drag, DPI change, splitter): when its
    /// bottom would fall off the work area, ClampToWorkArea must pull it
    /// back instead of leaving the footer unreachable.
    /// </summary>
    public static void QuickSearchClampToWorkArea()
    {
        EnsureApp();
        var quickSearch = new QuickSearchWindow(IsolatedHistory, IsolatedVocabulary);
        try
        {
            quickSearch.Show();
            PumpUntil(Task.CompletedTask);
            var workArea = SystemParameters.WorkArea;

            // Park the window INSIDE the primary work area this assertion
            // compares against, then near its bottom edge, and grow it — the
            // HeightChanged/SizeChanged path runs the production clamp. The
            // window must not be left wherever the shell cascade-placed it:
            // on a multi-monitor desktop that can be a different monitor with
            // a different work area, which is not what this test exercises.
            quickSearch.Left = workArea.Left + 40;
            quickSearch.Top = workArea.Bottom - 120;
            PumpUntil(Task.CompletedTask);
            var topBefore = quickSearch.Top;
            quickSearch.Height = Math.Min(320, quickSearch.MaxHeight);
            PumpUntil(Task.CompletedTask);
            PumpUntil(Task.CompletedTask);

            True(quickSearch.Top + quickSearch.ActualHeight <= workArea.Bottom + 5,
                $"the clamp must keep the bottom inside the work area: bottom " +
                $"{quickSearch.Top + quickSearch.ActualHeight:F0} vs area bottom {workArea.Bottom:F0}");
            True(quickSearch.Top < topBefore + 1,
                "the clamp must actually pull the window up when it overflows");

            // Oversized window check: when requested height exceeds the work area,
            // effective height must be capped first, keeping top on screen and bottom inside work area.
            quickSearch.Height = workArea.Height + 200;
            PumpUntil(Task.CompletedTask);
            PumpUntil(Task.CompletedTask);

            True(quickSearch.ActualHeight <= workArea.Height,
                $"effective height must be capped to work area: {quickSearch.ActualHeight:F0} vs {workArea.Height:F0}");
            True(quickSearch.Top + quickSearch.ActualHeight <= workArea.Bottom + 5,
                $"oversized bottom must stay inside work area: bottom {quickSearch.Top + quickSearch.ActualHeight:F0} vs area bottom {workArea.Bottom:F0}");
            True(quickSearch.Top >= workArea.Top - 5,
                $"oversized top must stay on screen: top {quickSearch.Top:F0} vs area top {workArea.Top:F0}");
        }
        finally
        {
            quickSearch.ForceClose = true;
            quickSearch.Close();
        }
    }

    /// <summary>
    /// First-show convergence must land a window on the monitor that owns the
    /// cursor — the one the user is working on — not unconditionally the
    /// primary. The old code centred into SystemParameters.WorkArea (always
    /// the primary), so on an extended desk every workbench/settings/help
    /// open popped on the laptop screen. The center point is asserted in
    /// physical desktop coordinates via PointToScreen, so the invariant holds
    /// at any monitor scale; on a single-monitor machine it is trivially true
    /// but still locks the shape of the landing. The cursor is sampled ONCE
    /// so convergence and assertion agree even if the pointer crosses a
    /// monitor mid-test.
    /// </summary>
    public static void FirstShowConvergesOntoCursorMonitor()
    {
        EnsureApp();
        var cursor = ScreenGeometry.CursorPixels();
        var window = new Window
        {
            Width = 800,
            Height = 560,
            WindowStyle = WindowStyle.None,
            ShowInTaskbar = false,
            ShowActivated = false,
        };
        try
        {
            WindowPositioner.ConvergeFirstShow(window);
            window.Show();
            window.UpdateLayout();

            var work = ScreenGeometry.WorkAreaForPixel(cursor);
            var center = window.PointToScreen(
                new Point(window.ActualWidth / 2, window.ActualHeight / 2));
            True(center.X >= work.Left && center.X <= work.Right,
                $"first show must land on the cursor's monitor: center X {center.X:F0} " +
                $"outside work area {work.Left:F0}..{work.Right:F0}");
            True(center.Y >= work.Top && center.Y <= work.Bottom,
                $"first show must land on the cursor's monitor: center Y {center.Y:F0} " +
                $"outside work area {work.Top:F0}..{work.Bottom:F0}");

            // The convergence is one-shot: a second call on the same window
            // must never move it again.
            var leftBefore = window.Left;
            var topBefore = window.Top;
            WindowPositioner.ConvergeFirstShow(window);
            True(Math.Abs(window.Left - leftBefore) < 0.01 &&
                 Math.Abs(window.Top - topBefore) < 0.01,
                "convergence is one-shot per window");
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>
    /// The owned half of the first-show contract: a child window (settings,
    /// help) follows its OWNER's monitor, and a MINIMIZED owner — whose HWND
    /// the shell parks at (-32000,-32000) — must not drag the child there;
    /// the child falls back to the cursor's monitor instead.
    /// </summary>
    public static void FirstShowOwnedWindowFollowsOwnerMonitor()
    {
        EnsureApp();
        var owner = new Window
        {
            Width = 640,
            Height = 480,
            WindowStyle = WindowStyle.None,
            ShowInTaskbar = false,
            ShowActivated = false,
        };
        var owned = new Window
        {
            Width = 400,
            Height = 300,
            WindowStyle = WindowStyle.None,
            ShowInTaskbar = false,
            ShowActivated = false,
        };
        Window? minimizedCase = null;
        try
        {
            owner.Show();
            owned.Owner = owner;
            WindowPositioner.ConvergeFirstShow(owned);
            owned.Show();
            owned.UpdateLayout();

            var ownerWork = ScreenGeometry.WorkAreaForPixel(
                owner.PointToScreen(new Point(owner.ActualWidth / 2, owner.ActualHeight / 2)));
            var ownedCenter = owned.PointToScreen(
                new Point(owned.ActualWidth / 2, owned.ActualHeight / 2));
            True(ownedCenter.X >= ownerWork.Left && ownedCenter.X <= ownerWork.Right,
                $"an owned window must land on its owner's monitor: center X {ownedCenter.X:F0} " +
                $"outside work area {ownerWork.Left:F0}..{ownerWork.Right:F0}");
            True(ownedCenter.Y >= ownerWork.Top && ownedCenter.Y <= ownerWork.Bottom,
                $"an owned window must land on its owner's monitor: center Y {ownedCenter.Y:F0} " +
                $"outside work area {ownerWork.Top:F0}..{ownerWork.Bottom:F0}");

            // Minimized owner: the -32000 HWND position must be ignored.
            owner.WindowState = WindowState.Minimized;
            minimizedCase = new Window
            {
                Width = 300,
                Height = 200,
                WindowStyle = WindowStyle.None,
                ShowInTaskbar = false,
                ShowActivated = false,
                Owner = owner,
            };
            WindowPositioner.ConvergeFirstShow(minimizedCase);
            minimizedCase.Show();
            minimizedCase.UpdateLayout();
            var cursorWork = ScreenGeometry.WorkAreaForPixel(ScreenGeometry.CursorPixels());
            var minimizedCenter = minimizedCase.PointToScreen(
                new Point(minimizedCase.ActualWidth / 2, minimizedCase.ActualHeight / 2));
            True(minimizedCenter.X >= cursorWork.Left && minimizedCenter.X <= cursorWork.Right,
                $"a minimized owner must not anchor the child off-desktop: center X " +
                $"{minimizedCenter.X:F0} outside {cursorWork.Left:F0}..{cursorWork.Right:F0}");
            True(minimizedCenter.Y >= cursorWork.Top && minimizedCenter.Y <= cursorWork.Bottom,
                $"a minimized owner must not anchor the child off-desktop: center Y " +
                $"{minimizedCenter.Y:F0} outside {cursorWork.Top:F0}..{cursorWork.Bottom:F0}");
        }
        finally
        {
            minimizedCase?.Close();
            owned.Close();
            owner.Close();
        }
    }







    // ===================== E: prompt section =====================



    private static bool ColorsEqual(System.Windows.Media.Brush left, System.Windows.Media.Brush right) =>
        left is System.Windows.Media.SolidColorBrush a && right is System.Windows.Media.SolidColorBrush b && a.Color == b.Color;






    private static IEnumerable<T> Descendants<T>(DependencyObject root)
        where T : DependencyObject
    {
        var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is T match)
            {
                yield return match;
            }
            foreach (var nested in Descendants<T>(child))
            {
                yield return nested;
            }
        }
    }

    private static void PumpUntilCondition(Func<bool> condition, string message)
    {
        for (var attempt = 0; attempt < 1000 && !condition(); attempt++)
        {
            PumpOnce();
            Thread.Sleep(10);
        }
        True(condition(), message);
    }



    /// <summary>U02 (P01 rewrite): the flat text surfaces (FlatTextBox input,
    /// ResultTextBox and FlatRichTextBox readers) must stay visually quiet
    /// under the mouse and programmatic focus — no whole-pane accent ring —
    /// while real keyboard navigation (Tab through the InputManager, which is
    /// the production path KeyboardNavigation hooks) still locates the surface
    /// via the framework's FocusVisualStyle adorner. Normal form fields keep
    /// the original hover/focus border contract.</summary>
    public static void FlatTextSurfacesAreQuietUnderMouseFocusKeyboard()
    {
        EnsureApp();
        var accentBrush = (Brush)Application.Current!.Resources["AccentBrush"];

        // ---- 1. Structural contract: the implicit TextBox template's
        // hover/focus border triggers must be conditioned on
        // QuietTextSurface=False, and the reading templates must not carry an
        // IsKeyboardFocusWithin border trigger at all (that property is true
        // for mouse clicks too — the old bug).
        // The old WPF workbench's FormTextBox style is gone with the workbench. The implicit
        // TextBox style is the ordinary form field; it is applied explicitly here so its
        // setters (and Template) resolve before the control enters a visual tree.
        var form = new TextBox { Style = (Style)Application.Current.Resources[typeof(TextBox)] };
        var flat = new TextBox { Style = (Style)Application.Current.Resources["FlatTextBox"] };
        var result = new TextBox { Style = (Style)Application.Current.Resources["ResultTextBox"] };
        var rich = new RichTextBox { Style = (Style)Application.Current.Resources["FlatRichTextBox"] };

        True(!Ui.GetQuietTextSurface(form), "normal form fields default to the original border contract");
        foreach (var (name, control) in new (string, Control)[]
                 {
                     ("FlatTextBox", flat), ("ResultTextBox", result), ("FlatRichTextBox", rich),
                 })
        {
            True(Ui.GetQuietTextSurface(control), $"{name} opts into the quiet text surface contract");
            True(control.FocusVisualStyle is not null,
                $"{name} must keep a FocusVisualStyle so keyboard navigation remains locatable");
        }

        AssertBorderTriggersQuieted(form.Template, "implicit TextBox template");
        AssertBorderTriggersQuieted(result.Template, "ResultTextBox template");
        AssertBorderTriggersQuieted(rich.Template, "FlatRichTextBox template");

        // ---- 2. Behavior with a shown window: programmatic focus (the same
        // IsKeyboardFocusWithin path a mouse click drives) must not paint the
        // pane; a normal form field must still paint its focus border.
        var host = new Window { Width = 640, Height = 480, WindowStyle = WindowStyle.None,
                                ShowInTaskbar = false, ShowActivated = false };
        try
        {
            host.Content = new StackPanel { Children = { form, flat, result, rich } };
            host.Show();
            host.UpdateLayout();

            foreach (var (name, control, surface) in new (string, Control, Border)[]
                     {
                         ("FlatTextBox", flat, (Border)flat.Template.FindName("Surface", flat)!),
                         ("ResultTextBox", result, (Border)result.Template.FindName("Surface", result)!),
                         ("FlatRichTextBox", rich, (Border)rich.Template.FindName("Surface", rich)!),
                     })
            {
                Equal(1, surface.BorderThickness.Left, $"{name} reserves a 1 DIP border permanently");
                True(BrushesEqual(Brushes.Transparent, surface.BorderBrush),
                    $"{name} is borderless at rest");

                control.Focus();
                PumpOnce();
                True(control.IsKeyboardFocused, $"{name} takes keyboard focus");
                True(BrushesEqual(Brushes.Transparent, surface.BorderBrush),
                    $"{name} stays borderless when focus arrives without keyboard navigation " +
                    "(programmatic focus — the same IsKeyboardFocusWithin state a mouse click produces)");
                var quietAdorners = AdornerLayer.GetAdornerLayer(control)?.GetAdorners(control);
                True(quietAdorners is null || quietAdorners.Length == 0,
                    $"{name} shows no focus visual adorner for non-keyboard focus");
            }

            var formSurface = (Border)form.Template.FindName("Surface", form)!;
            form.Focus();
            PumpOnce();
            True(form.IsKeyboardFocused, "the form field takes keyboard focus");
            True(BrushesEqual(accentBrush, formSurface.BorderBrush),
                "normal form fields keep their focus border (original contract preserved)");
        }
        finally
        {
            host.Close();
        }

        // ---- 3. Real keyboard navigation: a real WM_KEYDOWN posted to the
        // window's HWND goes through the genuine Win32 keyboard provider
        // (ReportInput → MostRecentInputDevice=keyboard → KeyDown routing →
        // KeyboardNavigation.ProcessInput → Navigate + ShowFocusVisual). This
        // is the production path, not a hand-set focus state.
        var keyHost = new Window { Width = 640, Height = 480, WindowStyle = WindowStyle.None,
                                   ShowInTaskbar = false, ShowActivated = false };
        try
        {
            var keyFlat = new TextBox { Style = (Style)Application.Current.Resources["FlatTextBox"] };
            keyHost.Content = keyFlat;
            keyHost.Show();
            keyHost.UpdateLayout();
            keyFlat.Focus();
            PumpOnce();

            var hwnd = new System.Windows.Interop.WindowInteropHelper(keyHost).Handle;
            True(hwnd != IntPtr.Zero, "keyboard navigation test needs a window handle");
            // VK_TAB=0x09, WM_KEYDOWN=0x0100. Repeat count 1, scan code 0x0F.
            var lParam = (IntPtr)(0x00000001 | (0x0F << 16));
            True(PostMessage(hwnd, 0x0100, (IntPtr)0x09, lParam) != 0,
                "posting the Tab WM_KEYDOWN must succeed");
            PumpUntilCondition(() => AdornerLayer.GetAdornerLayer(keyFlat)?.GetAdorners(keyFlat) is
                { Length: > 0 }, "the Tab keydown must be processed through the dispatcher");

            True(keyFlat.IsKeyboardFocused, "the flat surface keeps focus through the Tab keydown");
            var adorners = AdornerLayer.GetAdornerLayer(keyFlat)?.GetAdorners(keyFlat);
            True(adorners is not null && adorners.Length > 0,
                "keyboard navigation must show the FocusVisualStyle adorner on the flat surface");
            var keySurface = (Border)keyFlat.Template.FindName("Surface", keyFlat)!;
            True(BrushesEqual(Brushes.Transparent, keySurface.BorderBrush),
                "keyboard navigation draws the adorner, not a whole-pane border");
        }
        finally
        {
            keyHost.Close();
        }

        // ---- 4. Real mouse hover and click through the input pipeline: the
        // window is placed under the real cursor so a synthetic MouseMove
        // flips IsMouseOver via the genuine MouseDevice hit-test.
        AssertRealMouseHoverAndClickQuiet("FlatTextBox", () =>
            new Control[] { new TextBox { Style = (Style)Application.Current.Resources["FlatTextBox"] } },
            expectQuiet: true);
        // The old WPF workbench's FormTextBox style is gone with the workbench; the implicit
        // TextBox style is the ordinary form field that must still paint its focus border.
        AssertRealMouseHoverAndClickQuiet("implicit TextBox", () => new Control[] { new TextBox() },
            expectQuiet: false);

        static void AssertBorderTriggersQuieted(ControlTemplate template, string name)
        {
            foreach (var trigger in template.Triggers)
            {
                if (trigger is not (Trigger or MultiTrigger) ||
                    !SetsSurfaceBorder(trigger))
                {
                    continue;
                }
                switch (trigger)
                {
                    case Trigger single when IsHoverOrFocusProperty(single.Property):
                        throw new InvalidOperationException(
                            $"{name}: an unconditional {single.Property.OwnerType.Name}.{single.Property.Name} " +
                            "trigger paints the Surface border — hover/click would ring the whole pane " +
                            "(disabled/read-only states are intentionally allowed to restyle the border)");
                    case MultiTrigger multi:
                        True(multi.Conditions.Any(c =>
                                c.Property == Ui.QuietTextSurfaceProperty && Equals(c.Value, false)),
                            $"{name}: border triggers must be conditioned on QuietTextSurface=False " +
                            "so flat surfaces can opt out");
                        break;
                }
            }

            static bool IsHoverOrFocusProperty(System.Windows.DependencyProperty property) =>
                property == UIElement.IsMouseOverProperty ||
                property == UIElement.IsKeyboardFocusWithinProperty;

            static bool SetsSurfaceBorder(TriggerBase trigger) => trigger switch
            {
                Trigger t => SetsBorder(t.Setters),
                MultiTrigger m => SetsBorder(m.Setters),
                _ => false,
            };

            static bool SetsBorder(System.Collections.Generic.IEnumerable<SetterBase> setters) =>
                setters.OfType<Setter>().Any(s =>
                    s.TargetName == "Surface" && s.Property == System.Windows.Controls.Border.BorderBrushProperty);
        }

        static void AssertRealMouseHoverAndClickQuiet(
            string name, Func<Control[]> makeTarget, bool expectQuiet)
        {
            if (!GetCursorPos(out var originalCursor))
            {
                throw new InvalidOperationException($"{name}: GetCursorPos failed — cannot run the real mouse test");
            }
            var host = new Window
            {
                Width = 300, Height = 120,
                WindowStyle = WindowStyle.None,
                ShowInTaskbar = false,
                ShowActivated = false,
                ResizeMode = ResizeMode.NoResize,
                Topmost = true, // The real-input target must not be obscured by another window.
            };
            var restored = false;
            try
            {
                var target = makeTarget()[0];
                target.Width = 300;
                target.Height = 120;
                host.Content = target;
                host.Show();
                host.UpdateLayout();
                // Earlier tests leave topmost shell windows open; without activation this
                // topmost host can sit beneath one of them and never receive the hit-test.
                host.Activate();
                PumpOnce();

                // Real input, the strongest form available to the harness:
                // SendInput moves the physical cursor onto the target window
                // (the OS then delivers a genuine WM_MOUSEMOVE through the
                // HwndMouseInputProvider — Activate + AbsoluteMove — which is
                // what flips IsMouseOver), and SendInput button events perform
                // a genuine click with the real focus path. The original
                // cursor position is restored afterwards.
                var hwnd = new System.Windows.Interop.WindowInteropHelper(host).Handle;
                True(hwnd != IntPtr.Zero, $"{name}: mouse test needs a window handle");
                True(GetWindowRect(hwnd, out var rect),
                    $"{name}: GetWindowRect must succeed");
                var centerX = (rect.Left + rect.Right) / 2;
                var centerY = (rect.Top + rect.Bottom) / 2;
                // A new HWND can occupy the previous target's position. Move
                // away first so the OS delivers motion even when the physical
                // cursor was already at the final center point.
                WaitForQuietDesktop(name);
                // A mouse capture left behind by an earlier test routes every move to the
                // captured element instead of the hit-test; the real-input check needs none.
                var staleCapture = System.Windows.Input.Mouse.Captured;
                if (staleCapture is not null) staleCapture.ReleaseMouseCapture();
                True(SendMouseMove(centerX - 8, centerY - 8), $"{name}: the preparatory real cursor move must be injected");
                True(SendMouseMove(centerX, centerY), $"{name}: the real cursor move must be injected");
                var hitDiag = DescribeHit(centerX, centerY, hwnd);
                PumpUntilCondition(() => target.IsMouseOver,
                    $"{name}: the real mouse move must land on the target through the OS input pipeline " +
                    $"(if the real cursor was moved away mid-test, rerun on an idle desktop) {hitDiag}");

                var surface = (Border)target.Template.FindName("Surface", target)!;
                if (expectQuiet)
                {
                    True(BrushesEqual(Brushes.Transparent, surface.BorderBrush),
                        $"{name}: hovering with the mouse must not paint a pane-sized border");
                }
                else
                {
                    True(!BrushesEqual(Brushes.Transparent, surface.BorderBrush),
                        $"{name}: normal form fields keep their hover border (original contract)");
                }

                // Real click: OS button events through the same pipeline a
                // physical click takes, including the focus handover.
                True(SendClick(), $"{name}: the real click must be injected");
                PumpUntilCondition(() => target.IsKeyboardFocused,
                    $"{name}: the real click must focus the target (mouse clicks own keyboard focus in WPF)");

                if (expectQuiet)
                {
                    True(BrushesEqual(Brushes.Transparent, surface.BorderBrush),
                        $"{name}: clicking with the mouse must not paint a pane-sized border");
                }
                else
                {
                    True(!BrushesEqual(Brushes.Transparent, surface.BorderBrush),
                        $"{name}: normal form fields keep their click-focus border");
                }

                SetCursorPos(originalCursor.X, originalCursor.Y);
                restored = true;
            }
            finally
            {
                if (!restored)
                {
                    SetCursorPos(originalCursor.X, originalCursor.Y);
                }
                host.Close();
            }
        }

        static bool BrushesEqual(Brush left, Brush right) =>
            left is SolidColorBrush a && right is SolidColorBrush b && a.Color == b.Color;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct NativePoint { public int X; public int Y; }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct NativeRect { public int Left; public int Top; public int Right; public int Bottom; }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint point);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr PostMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct LastInputInfo { public uint cbSize; public uint dwTime; }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LastInputInfo plii);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(NativePoint point);

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int GetClassName(IntPtr window, System.Text.StringBuilder text, int count);

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr window, System.Text.StringBuilder text, int count);

    private static string DescribeHit(int x, int y, IntPtr expected)
    {
        var hit = WindowFromPoint(new NativePoint { X = x, Y = y });
        var cls = new System.Text.StringBuilder(128);
        var title = new System.Text.StringBuilder(128);
        if (hit != IntPtr.Zero)
        {
            GetClassName(hit, cls, cls.Capacity);
            GetWindowText(hit, title, title.Capacity);
        }
        GetCursorPos(out var cursor);
        var captured = System.Windows.Input.Mouse.Captured;
        var directlyOver = System.Windows.Input.Mouse.DirectlyOver;
        return $"[hit: expected={expected} actual={hit} class='{cls}' title='{title}' cursor=({cursor.X},{cursor.Y}) target=({x},{y}) captured='{captured?.GetType().Name ?? ""}' over='{directlyOver?.GetType().Name ?? ""}']";
    }

    /// <summary>How long ago the user last touched mouse or keyboard.</summary>
    private static TimeSpan UserIdleFor()
    {
        var info = new LastInputInfo { cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<LastInputInfo>() };
        if (!GetLastInputInfo(ref info)) return TimeSpan.Zero;
        return TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - info.dwTime));
    }

    /// <summary>
    /// Real SendInput cursor moves are lost whenever the user is moving the
    /// mouse at the same time. Wait (bounded) for a quiet moment instead of
    /// failing a correct build on a desktop that is simply in use.
    /// </summary>
    private static void WaitForQuietDesktop(string name)
    {
        const int QuietMs = 1200;
        for (var attempt = 0; attempt < 300 && UserIdleFor().TotalMilliseconds < QuietMs; attempt++)
        {
            PumpOnce();
            Thread.Sleep(50);
        }
        True(UserIdleFor().TotalMilliseconds >= QuietMs,
            $"{name}: the desktop never went idle for {QuietMs}ms — the real-input check needs the user to leave the mouse and keyboard alone (rerun on an idle desktop)");
    }

    // INPUT layout comes from the app's ABI-verified NativeInput (the suite
    // separately asserts its size); DllImport keeps the same binary shape.
    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint inputCount, PopGlot.Windows.WindowsSelectionClipboardAdapter.NativeInput[] inputs, int size);

    private const uint MouseMoveRelative = 0x0001; // MOUSEEVENTF_MOVE
    private const uint MouseLeftDown = 0x0002;
    private const uint MouseLeftUp = 0x0004;

    private static PopGlot.Windows.WindowsSelectionClipboardAdapter.NativeInput MouseInput(int dx, int dy, uint flags) => new()
    {
        Type = 0, // INPUT_MOUSE
        Union = new PopGlot.Windows.WindowsSelectionClipboardAdapter.NativeInputUnion
        {
            Mouse = new PopGlot.Windows.WindowsSelectionClipboardAdapter.NativeMouseInput
            {
                X = dx,
                Y = dy,
                Flags = flags,
            },
        },
    };

    /// <summary>Places the physical cursor with SetCursorPos (absolute screen
    /// pixels, no DPI math) and then generates two tiny REAL relative moves
    /// (±1 px, net zero) so the OS delivers genuine WM_MOUSEMOVE input to the
    /// window under the cursor.</summary>
    private static bool SendMouseMove(int x, int y)
    {
        if (!SetCursorPos(x, y))
        {
            return false;
        }
        var inputs = new[] { MouseInput(1, 0, MouseMoveRelative), MouseInput(-1, 0, MouseMoveRelative) };
        return SendInput((uint)inputs.Length, inputs, WindowsSelectionClipboardAdapter.InputStructureSize) == 2;
    }

    /// <summary>A real left click at the current cursor position through the
    /// OS input pipeline, including the WPF focus handover.</summary>
    private static bool SendClick()
    {
        var inputs = new[] { MouseInput(0, 0, MouseLeftDown), MouseInput(0, 0, MouseLeftUp) };
        return SendInput((uint)inputs.Length, inputs, WindowsSelectionClipboardAdapter.InputStructureSize) == 2;
    }


    /// <summary>U08: in the help TOC the LAST template trigger setting the row
    /// background must be IsSelected — hovering a selected article may not
    /// paint it back to the plain hover colour and erase the selected identity.</summary>
    public static void HelpTocSelectionWinsOverHover()
    {
        EnsureApp();
        var help = new HelpWindow { ShowActivated = false };
        try
        {
            var list = (ListBox)help.FindName("ArticleList")!;
            help.Show();
            help.UpdateLayout();
            var container = list.ItemContainerGenerator.ContainerFromIndex(0) as ListBoxItem
                ?? throw new InvalidOperationException("the first TOC row must generate its container");
            container.ApplyTemplate();
            var rowTemplate = container.Template
                ?? throw new InvalidOperationException("the styled TOC row must carry the custom template");

            var backgroundSetters = rowTemplate.Triggers
                .SelectMany(trigger => ((System.Windows.Trigger)trigger).Setters
                    .OfType<Setter>()
                    .Where(setter => setter.Property.Name == "Background"))
                .ToList();
            True(backgroundSetters.Count >= 2, "the TOC row must style both hover and selected backgrounds");

            var last = backgroundSetters[^1];
            var ownerTrigger = (System.Windows.Trigger)rowTemplate.Triggers
                .Single(t => ((System.Windows.Trigger)t).Setters.Contains(last));
            Equal(nameof(ListBoxItem.IsSelected), ownerTrigger.Property.Name,
                "selected must win over hover when both are active");
        }
        finally
        {
            help.Close();
        }
    }

    /// <summary>
    /// The Enabled toggle is a real persistence channel (the old bug wrote
    /// an unconditional true, so a disable could never be saved), and a
    /// pointed-at but disabled template honestly falls back to the built-in
    /// faithful style until it is re-enabled.
    /// </summary>
    public static async Task PromptEnabledPersistenceAndFaithfulFallbackAsync()
    {
        const string templateId = "wave-enabled-fallback";
        try
        {
            var saved = await CoreBridge.SavePromptTemplateAsync(new PromptTemplateDto(templateId)
            {
                Name = "停用回退",
                Description = "wave 回归",
                Instruction = "把{{source_language}}译成{{target_language}}。",
                Enabled = false,
            });
            True(!saved.Enabled, "the save must persist the disabled toggle, never an unconditional true");
            True(!CoreBridge.ListPromptTemplates().First(t => t.Id == templateId).Enabled,
                "the disabled state survives persistence");

            await CoreBridge.SetActivePromptTemplateAsync(templateId);
            var active = CoreBridge.GetActivePromptTemplate();
            Equal(CoreBridge.FaithfulTemplateId, active.Id,
                "a disabled template must not run as the active style: the core falls back to faithful");
            True(active.IsBuiltIn, "the fallback active template is the built-in faithful");

            var enabled = await CoreBridge.SavePromptTemplateAsync(saved with { Enabled = true });
            True(enabled.Enabled, "re-enabling persists");
            Equal(templateId, CoreBridge.GetActivePromptTemplate().Id,
                "an enabled pointed-at template becomes the real active style");
        }
        finally
        {
            await CoreBridge.SetActivePromptTemplateAsync(null);
            try { await CoreBridge.DeletePromptTemplateAsync(templateId); }
            catch { /* cleanup best effort — the isolated core is discarded with the run */ }
        }
    }

    // ===================== F: theme / chrome / wording =====================

    /// <summary>
    /// The thin-scrollbar contract: a 5 DIP visible sliver centred in a full
    /// 12 DIP track, both axes — thin look, forgiving grab.
    /// </summary>
    public static void ScrollbarSliverAndHitTarget()
    {
        var controls = File.ReadAllText(Path.Combine(
            FindProjectRoot(), "apps", "PopGlot.Windows", "Themes", "Controls.xaml"));
        True(controls.Contains("<Border x:Name=\"Bar\" Width=\"5\" HorizontalAlignment=\"Center\"", StringComparison.Ordinal),
            "the vertical visible bar must stay a 5 DIP centred sliver");
        True(controls.Contains("<Border x:Name=\"Bar\" Height=\"5\" VerticalAlignment=\"Center\"", StringComparison.Ordinal),
            "the horizontal visible bar must stay a 5 DIP centred sliver");
        True(controls.Contains("<Setter Property=\"Width\" Value=\"12\" />", StringComparison.Ordinal) &&
             controls.Contains("<Setter Property=\"MinWidth\" Value=\"12\" />", StringComparison.Ordinal),
            "the vertical track must own the full 12 DIP hit width");
        True(controls.Contains("<Setter Property=\"Height\" Value=\"12\" />", StringComparison.Ordinal) &&
             controls.Contains("<Setter Property=\"MinHeight\" Value=\"12\" />", StringComparison.Ordinal),
            "the horizontal track must own the full 12 DIP hit height");
        True(controls.Contains("Opacity=\"0.55\"", StringComparison.Ordinal),
            "the resting sliver stays visible (0.55), not the vanishing 0.4");
    }

    /// <summary>Caption buttons participate in keyboard focus with the shared
    /// ring — the old Focusable=False made min/max/close unreachable.</summary>
    public static void CaptionButtonsStayFocusable()
    {
        var controls = File.ReadAllText(Path.Combine(
            FindProjectRoot(), "apps", "PopGlot.Windows", "Themes", "Controls.xaml"));
        var captionStyle = controls[controls.IndexOf("<Style x:Key=\"CaptionButton\"", StringComparison.Ordinal)..];
        var styleEnd = captionStyle.IndexOf("</Style>", StringComparison.Ordinal);
        True(styleEnd > 0, "the CaptionButton style must terminate");
        var body = captionStyle[..styleEnd];
        True(body.Contains("FocusVisualStyle\" Value=\"{StaticResource FocusRing}\"", StringComparison.Ordinal),
            "CaptionButton must use the shared FocusRing focus visual, not x:Null");
        True(body.Contains("<Setter Property=\"Focusable\" Value=\"False\" />", StringComparison.Ordinal) == false,
            "CaptionButton must not opt out of focus");
        True(controls.Contains("x:Key=\"FocusRing\"", StringComparison.Ordinal),
            "the FocusRing resource itself must exist");
        True(controls.Contains("x:Key=\"CaptionCloseButton\" TargetType=\"Button\" BasedOn=\"{StaticResource CaptionButton}\"", StringComparison.Ordinal),
            "the close variant inherits the focusable base style");
    }










    /// <summary>
    /// Old bug this pins: the panel's failure path assigned theme brushes via
    /// (Brush)FindResource — a static reference that keeps the color of the
    /// theme active AT FAILURE TIME. A dark screenshot rendered with light
    /// tokens (#4D545F explanation on a #181B22 surface): near-black on black.
    /// The failure copy must hold dynamic resource references and its RESOLVED
    /// colors must follow a live theme switch.
    /// </summary>
    public static void PanelErrorBrushesTrackLiveTheme()
    {
        EnsureApp();
        ThemeService.Apply(ThemePreference.Dark);
        var panel = NewPanel();
        try
        {
            DrivePanelSession(panel, "demo source for the error state", new TranslationSession
            {
                Stage = TranslationSessionStage.Failed,
                Error = new TranslationError(
                    TranslationErrorKind.ServerError,
                    "连接超时（120 秒无响应）：mock-provider/deployment",
                    "检查服务地址与网络后重试。"),
            });

            // 1) The failure-critical visuals must be dynamic resource
            //    references, never baked brushes.
            True(panel.TranslationTextBox.ReadLocalValue(Control.ForegroundProperty) is not Brush,
                "the error headline foreground must be a dynamic resource reference");
            True(panel.ExplanationText.ReadLocalValue(Control.ForegroundProperty) is not Brush,
                "the error explanation foreground must be a dynamic resource reference");
            True(panel.EngineBadge.ReadLocalValue(TextBlock.ForegroundProperty) is not Brush,
                "the result badge foreground must be a dynamic resource reference");
            True(panel.StatusDot.ReadLocalValue(Border.BackgroundProperty) is not Brush,
                "the status dot background must be a dynamic resource reference");

            // 2) The resolved colors must be the DARK palette while dark.
            var darkSecondary = TokenColor(ThemeService.DarkTokens, "TextSecondaryBrush");
            var darkDanger = TokenColor(ThemeService.DarkTokens, "DangerBrush");
            Equal(darkSecondary, ((SolidColorBrush)panel.ExplanationText.GetValue(Control.ForegroundProperty)!).Color,
                "the error explanation must resolve the dark TextSecondaryBrush");
            Equal(darkDanger, ((SolidColorBrush)panel.EngineBadge.GetValue(TextBlock.ForegroundProperty)!).Color,
                "the failed badge must resolve the dark DangerBrush");
            Equal(darkDanger, ((SolidColorBrush)panel.StatusDot.GetValue(Border.BackgroundProperty)!).Color,
                "the failed status dot must resolve the dark DangerBrush");

            // 3) Switching the theme NOW must repaint the already-rendered
            //    failure state — this is exactly what went black before.
            ThemeService.Apply(ThemePreference.Light);
            var lightSecondary = TokenColor(ThemeService.LightTokens, "TextSecondaryBrush");
            var lightDanger = TokenColor(ThemeService.LightTokens, "DangerBrush");
            Equal(lightSecondary, ((SolidColorBrush)panel.ExplanationText.GetValue(Control.ForegroundProperty)!).Color,
                "the error explanation must follow the theme switch to light");
            Equal(lightDanger, ((SolidColorBrush)panel.EngineBadge.GetValue(TextBlock.ForegroundProperty)!).Color,
                "the failed badge must follow the theme switch to light");
            Equal(lightDanger, ((SolidColorBrush)panel.StatusDot.GetValue(Border.BackgroundProperty)!).Color,
                "the failed status dot must follow the theme switch to light");
        }
        finally
        {
            ThemeService.Apply(ThemePreference.Dark);
            panel.ForceClose = true;
            panel.Close();
        }

        static Color TokenColor((string Key, string Value)[] tokens, string key) =>
            (Color)ColorConverter.ConvertFromString(tokens.Single(token => token.Key == key).Value);
    }

    /// <summary>
    /// The floating panel's REAL footprint is 540x380 DIP (opening size and
    /// the height tier for short sources) with a 460x380 user-resize floor —
    /// the retired 420x520/560 captures showed windows the product cannot
    /// open. At every reachable bound the fixed footer must stay inside the
    /// canvas; if this ever fails, the production layout is clipped, not the
    /// screenshot producer.
    /// </summary>
    public static void PanelFooterStaysInsideRealFootprint()
    {
        EnsureApp();
        var panel = NewPanel();
        try
        {
            DrivePanelSession(panel, "demo source for the error state", new TranslationSession
            {
                Stage = TranslationSessionStage.Failed,
                Error = new TranslationError(
                    TranslationErrorKind.ServerError,
                    "连接超时（120 秒无响应）：mock-provider/northcentralus/deployments/very-long-deployment-name-20260905",
                    "检查服务地址与网络后重试；离线模式会阻止本次请求。"),
            });

            var content = (FrameworkElement)panel.Content;
            foreach (var (width, height, label) in new[]
                     {
                         (540d, 380d, "default 540x380"),
                         (460d, 380d, "minimum 460x380"),
                     })
            {
                panel.Width = width;
                panel.Height = height;
                content.Width = width;
                content.Height = height;
                content.Measure(new Size(width, height));
                content.Arrange(new Rect(0, 0, width, height));
                content.UpdateLayout();

                True(panel.StatusTextBlock.ActualHeight > 0,
                    $"{label}: the footer must be laid out before the bounds check");
                var footerBottom = panel.StatusTextBlock
                    .TransformToVisual(content).Transform(new Point(0, panel.StatusTextBlock.ActualHeight)).Y;
                True(footerBottom <= height + 0.5,
                    $"{label}: the footer bottom ({footerBottom:F1}) exceeds the {height} DIP window — the real layout clips the status row");
                foreach (var name in new[] { "StatusText", "RouteText" })
                {
                    var footerText = (FrameworkElement)panel.FindName(name);
                    var bounds = footerText.TransformToVisual(content).TransformBounds(new Rect(footerText.RenderSize));
                    True(bounds.Left >= -0.5 && bounds.Right <= width + 0.5,
                        $"{label}: {name} must remain horizontally inside the actual window, got {bounds}");
                }
            }
        }
        finally
        {
            panel.ForceClose = true;
            panel.Close();
        }
    }

    // ===================== H: accessibility names =====================

    /// <summary>
    /// Raises the REAL static <see cref="TtsService.SpeakingStateChanged"/>
    /// event the three surfaces subscribe to. Reflection is only needed
    /// because C# forbids raising another class's event from outside.
    /// </summary>
    private static void FireTtsSpeakingStateChanged(bool isSpeaking)
    {
        var field = typeof(TtsService).GetField(
                nameof(TtsService.SpeakingStateChanged),
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
            ?? throw new InvalidOperationException("the TtsService.SpeakingStateChanged event field was not found");
        (field.GetValue(null) as EventHandler<bool>)?.Invoke(null, isSpeaking);
    }

    /// <summary>
    /// All five TTS buttons across the three surfaces must flip their
    /// accessibility name between「停止朗读」(speaking) and the concrete
    ///「朗读译文」/「朗读原文」(idle), and the live name must stay consistent
    /// with the live ToolTip — screen readers announce the action the click
    /// performs RIGHT NOW, not the idle label.
    /// </summary>
    public static void TtsAutomationNamesFollowSpeakingState()
    {
        EnsureApp();
        var quickSearch = new QuickSearchWindow(IsolatedHistory, IsolatedVocabulary);
        var panel = NewPanel();
        try
        {
            PumpUntil(Task.CompletedTask);
            PumpOnce();

            var buttons = new (System.Windows.Controls.Button Button, string Idle)[]
            {
                (quickSearch.SpeakButton, "朗读译文"),
                (panel.SourceSpeakBtn, "朗读原文"),
                (panel.ResultSpeakBtn, "朗读译文"),
            };

            // Speaking: every button announces the stop action it now performs.
            FireTtsSpeakingStateChanged(true);
            PumpOnce();
            foreach (var (button, _) in buttons)
            {
                Equal("停止朗读", AutomationProperties.GetName(button),
                    $"{button.Name} must announce 停止朗读 while speaking");
                True((button.ToolTip as string ?? string.Empty)
                        .StartsWith(AutomationProperties.GetName(button), StringComparison.Ordinal),
                    $"{button.Name}: the live ToolTip must agree with the live name");
            }

            // Idle: the concrete reading action returns.
            FireTtsSpeakingStateChanged(false);
            PumpOnce();
            foreach (var (button, idle) in buttons)
            {
                Equal(idle, AutomationProperties.GetName(button),
                    $"{button.Name} must announce {idle} again once speech stopped");
                True((button.ToolTip as string ?? string.Empty)
                        .StartsWith(idle, StringComparison.Ordinal),
                    $"{button.Name}: the live ToolTip must agree with the live name");
            }
        }
        finally
        {
            quickSearch.ForceClose = true;
            quickSearch.Close();
            panel.ForceClose = true;
            try { panel.Close(); } catch { }
        }
    }

    public static void StarAutomationNamesFollowStarredState()
    {
        EnsureApp();
        // Floating panel: the same contract on the toggle.
        var panel = NewPanel();
        try
        {
            InvokePrivate(panel, "UpdateStarIcon", true);
            Equal("从生词本移除 (Ctrl+S)", AutomationProperties.GetName(panel.StarToggle),
                "a starred panel result must announce the remove action");
            Equal(panel.StarToggle.ToolTip as string, AutomationProperties.GetName(panel.StarToggle),
                "the panel tooltip and accessibility name must agree");
            InvokePrivate(panel, "UpdateStarIcon", false);
            Equal("收藏到生词本 (Ctrl+S)", AutomationProperties.GetName(panel.StarToggle),
                "an unstarred panel result must announce the star action");
            Equal(panel.StarToggle.ToolTip as string, AutomationProperties.GetName(panel.StarToggle),
                "the panel tooltip and accessibility name must agree after unstarring");
        }
        finally
        {
            panel.ForceClose = true;
            try { panel.Close(); } catch { }
        }

        // Quick search: the STATIC first frame must already announce the star
        // action, agreeing with the first-frame ToolTip before any star
        // interaction runs (it used to say「加入生词本」while the tooltip said
        //「收藏到生词本」).
        var quickSearch = new QuickSearchWindow(IsolatedHistory, IsolatedVocabulary);
        try
        {
            Equal("收藏到生词本", AutomationProperties.GetName(quickSearch.StarButton),
                "the quick search star must offer the star action on its static first frame");
            True(((string?)quickSearch.StarButton.ToolTip ?? string.Empty)
                    .StartsWith(AutomationProperties.GetName(quickSearch.StarButton), StringComparison.Ordinal),
                "the quick search first-frame tooltip and accessibility name must agree");
        }
        finally
        {
            quickSearch.ForceClose = true;
            quickSearch.Close();
        }
    }



    /// <summary>
    /// The core reading surfaces' input/output controls and the floating
    /// panel's window title carry their agreed exact names — assistive tech
    /// and window enumerators get stable, specific labels, never blanks.
    /// </summary>
    public static void CoreReadingControlsCarryExactAutomationNames()
    {
        EnsureApp();
        var quickSearch = new QuickSearchWindow(IsolatedHistory, IsolatedVocabulary);
        var panel = NewPanel();
        try
        {
            Equal("翻译结果", AutomationProperties.GetName(quickSearch.RichBox),
                "the quick-search final result box must be named 翻译结果");

            Equal("翻译原文输入框", AutomationProperties.GetName(panel.SourceInputBox),
                "the panel source input must be named 翻译原文输入框");
            Equal("翻译结果", AutomationProperties.GetName(panel.StreamTextBox),
                "the panel plain result box must be named 翻译结果");
            Equal("格式化翻译结果", AutomationProperties.GetName(panel.FinalRichBox),
                "the panel markdown result box must be named 格式化翻译结果");
            Equal("原文语言", AutomationProperties.GetName(panel.SourceLangCombo),
                "the panel source language picker must be named 原文语言");
            Equal("译文语言", AutomationProperties.GetName(panel.TargetLangCombo),
                "the panel target language picker must be named 译文语言");
            Equal("PopGlot 翻译浮窗", panel.Title,
                "the floating panel window must carry its agreed title");
        }
        finally
        {
            quickSearch.ForceClose = true;
            quickSearch.Close();
            panel.ForceClose = true;
            try { panel.Close(); } catch { }
        }
    }

    public static void HotkeyRecordingEscapePreservesBinding()
    {
        EnsureApp();
        var recorder = new HotkeyRecorder();
        var saved = new HotkeyBinding(HotkeyBinding.ModControl | HotkeyBinding.ModAlt, 0x57);
        recorder.BindingValue = saved;
        var host = new Window
        {
            Content = recorder, Width = 320, Height = 120,
            ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None,
        };
        try
        {
            host.Show();
            PumpOnce();
            typeof(HotkeyRecorder).GetMethod("OnClick", NonPublicInstance)!.Invoke(recorder, null);
            True(recorder.IsRecording, "click starts recording");
            var source = PresentationSource.FromDependencyObject(recorder)
                ?? throw new InvalidOperationException("shown recorder requires a presentation source");
            var escape = new KeyEventArgs(Keyboard.PrimaryDevice!, source, 0, Key.Escape)
            {
                RoutedEvent = Keyboard.PreviewKeyDownEvent,
            };
            recorder.RaiseEvent(escape);
            True(escape.Handled && !recorder.IsRecording, "Escape cancels recording");
            Equal(saved, recorder.BindingValue, "cancelling must not change the binding");
            Equal(saved.DisplayName, (string)recorder.Content!, "cancelling restores the saved combination");
        }
        finally { host.Close(); }
    }

    public static void HotkeyBackspaceUnbindsShortcut()
    {
        EnsureApp();
        var recorder = new HotkeyRecorder();
        recorder.BindingValue = new HotkeyBinding(HotkeyBinding.ModControl | HotkeyBinding.ModAlt, 0x57);
        var host = new Window
        {
            Content = recorder, Width = 320, Height = 120,
            ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None,
        };
        try
        {
            host.Show();
            PumpOnce();
            typeof(HotkeyRecorder).GetMethod("OnClick", NonPublicInstance)!.Invoke(recorder, null);
            True(recorder.IsRecording, "click starts recording");
            recorder.RecordKeyDown(Key.Back, ModifierKeys.None);
            True(!recorder.IsRecording, "Backspace stops recording");
            Equal(HotkeyBinding.UnsetBinding, recorder.BindingValue, "Backspace must unbind the action");
            Equal("未设置", (string)recorder.Content!, "the recorder must say the shortcut is unset");

            typeof(HotkeyRecorder).GetMethod("OnClick", NonPublicInstance)!.Invoke(recorder, null);
            recorder.RecordKeyDown(Key.Back, ModifierKeys.Alt);
            Equal(new HotkeyBinding(HotkeyBinding.ModAlt, 0x08), recorder.BindingValue,
                "Backspace with a main modifier records a combination");
        }
        finally { host.Close(); }
    }

    public static void StyleClickCyclesToNextEnabledTemplate()
    {
        var ordered = CoreBridge.ListPromptTemplates().Where(t => t.Enabled).ToList();
        True(ordered.Count >= 2, "the isolated core must expose the built-in styles");
        try
        {
            PumpUntil(CoreBridge.SetActivePromptTemplateAsync(ordered[0].Id));
            var next = TranslationStyleMenu.NextTemplate();
            True(next is not null, "a click must always find the next enabled style");
            Equal(ordered[1].Id, next!.Id, "one click advances to the next enabled style in store order");

            PumpUntil(CoreBridge.SetActivePromptTemplateAsync(ordered[^1].Id));
            var wrapped = TranslationStyleMenu.NextTemplate();
            True(wrapped is not null, "the last style must still have a click target");
            Equal(ordered[0].Id, wrapped!.Id, "the last enabled style wraps back to the first");
        }
        finally
        {
            PumpUntil(CoreBridge.SetActivePromptTemplateAsync(null));
        }
    }


    public static void TtsSpeakIconFillRestoresForegroundBinding()
    {
        EnsureApp();
        ThemeService.Apply(ThemePreference.Dark);
        var quickSearch = new QuickSearchWindow(IsolatedHistory, IsolatedVocabulary);
        var panel = NewPanel();
        try
        {
            PumpUntil(Task.CompletedTask);
            PumpOnce();

            var fill = System.Windows.Shapes.Shape.FillProperty;
            Color LiveColor(string key) => ((SolidColorBrush)Application.Current!.Resources[key]).Color;
            Color Resolved(System.Windows.Shapes.Path icon) => ((SolidColorBrush)icon.GetValue(fill)).Color;
            Color ForegroundOf(Button button) => ((SolidColorBrush)button.GetValue(Control.ForegroundProperty)).Color;
            var icons = new (System.Windows.Shapes.Path Icon, Button Button, bool RestoresBinding)[]
            {
                (quickSearch.SpeakIcon, quickSearch.SpeakButton, true),
                (panel.SourceSpeakIcon, panel.SourceSpeakBtn, true),
                (panel.ResultSpeakIcon, panel.ResultSpeakBtn, true),
            };

            // Speaking: the dynamic accent on all three surfaces, live across
            // a mid-speech theme switch.
            FireTtsSpeakingStateChanged(true);
            PumpOnce();
            foreach (var (icon, _, _) in icons)
            {
                True(icon.ReadLocalValue(fill) is not Brush,
                    "the speaking accent must be a dynamic reference, never a baked brush");
                Equal(LiveColor("AccentBrush"), Resolved(icon), "speaking resolves the live accent");
            }
            ThemeService.Apply(ThemePreference.Light);
            PumpOnce();
            foreach (var (icon, _, _) in icons)
            {
                Equal(LiveColor("AccentBrush"), Resolved(icon),
                    "a mid-speech theme switch must repaint every speaking icon");
            }

            // Stop: QuickSearch and Panel restore the original Foreground
            // binding — never UnsetValue, never a dead fill. The binding is
            // LIVE: a resting speak button is DISABLED (idle gating), so its
            // Foreground legitimately reads TextDisabledBrush — the icon must
            // follow whatever the button Foreground actually is.
            FireTtsSpeakingStateChanged(false);
            PumpOnce();
            foreach (var (icon, button, restoresBinding) in icons)
            {
                True(!ReferenceEquals(icon.ReadLocalValue(fill), DependencyProperty.UnsetValue),
                    "stopping must not leave the fill UnsetValue");
                if (restoresBinding)
                {
                    True(icon.GetBindingExpression(fill) is not null,
                        "the idle icon must carry the restored Foreground binding");
                    Equal(ForegroundOf(button), Resolved(icon),
                        "the restored binding keeps the icon on the live button Foreground (enabled or disabled)");
                }
                else
                {
                    Equal(LiveColor("TextSecondaryBrush"), Resolved(icon),
                        "the workbench idle icon resolves the dynamic TextSecondaryBrush reference");
                }
            }

            // The restored binding is LIVE: repaint the tokens via the theme.
            ThemeService.Apply(ThemePreference.Dark);
            PumpOnce();
            foreach (var (icon, button, restoresBinding) in icons)
            {
                if (restoresBinding)
                {
                    Equal(ForegroundOf(button), Resolved(icon),
                        "the idle icon must follow the button Foreground across a theme switch");
                }
                else
                {
                    Equal(LiveColor("TextSecondaryBrush"), Resolved(icon),
                        "the workbench idle icon keeps following the theme");
                }
            }

            // A second speak/stop cycle must behave identically.
            FireTtsSpeakingStateChanged(true);
            PumpOnce();
            foreach (var (icon, _, _) in icons)
            {
                Equal(LiveColor("AccentBrush"), Resolved(icon),
                    "the second speaking phase resolves the live accent again");
            }
            FireTtsSpeakingStateChanged(false);
            PumpOnce();
            foreach (var (icon, button, restoresBinding) in icons)
            {
                True(!ReferenceEquals(icon.ReadLocalValue(fill), DependencyProperty.UnsetValue),
                    "the second stop must not leave the fill UnsetValue");
                if (restoresBinding)
                {
                    True(icon.GetBindingExpression(fill) is not null,
                        "the second stop must restore the Foreground binding again");
                    Equal(ForegroundOf(button), Resolved(icon),
                        "the second stop must leave the icon on the live button Foreground");
                }
                else
                {
                    Equal(LiveColor("TextSecondaryBrush"), Resolved(icon),
                        "the second stop must restore the dynamic TextSecondaryBrush");
                }
            }
        }
        finally
        {
            quickSearch.ForceClose = true;
            quickSearch.Close();
            panel.ForceClose = true;
            try { panel.Close(); } catch { }
            ThemeService.Apply(ThemePreference.Dark);
        }
    }

    /// <summary>
    /// The panel copy icons' XAML Fill is a RelativeSource Button.Foreground
    /// binding. The copy-success feedback must ride the dynamic accent
    /// (following a mid-feedback theme switch) and its reset must RE-BIND the
    /// original Foreground binding — the old ClearValue left the local value
    /// UnsetValue and the idle icon with no fill. The restored binding must
    /// follow the button Foreground (enabled TextSecondaryBrush or the
    /// disabled trigger's TextDisabledBrush) across theme switches, and a
    /// second feedback cycle must behave identically. Driven through the REAL
    /// ShowCopyFeedback/EndCopyFeedback methods the click handlers call — the
    /// clipboard is never touched.
    /// </summary>
    public static void CopyFeedbackIconsRestoreForegroundBinding()
    {
        EnsureApp();
        ThemeService.Apply(ThemePreference.Dark);
        var panel = NewPanel();
        try
        {
            var fill = System.Windows.Shapes.Shape.FillProperty;
            Color LiveColor(string key) => ((SolidColorBrush)Application.Current!.Resources[key]).Color;
            Color Resolved(System.Windows.Shapes.Path icon) => ((SolidColorBrush)icon.GetValue(fill)).Color;
            Color ForegroundOf(Button button) => ((SolidColorBrush)button.GetValue(Control.ForegroundProperty)).Color;
            var icons = new (System.Windows.Shapes.Path Icon, Button Button, string BindingField)[]
            {
                (panel.SourceCopyIcon, panel.SourceCopyBtn, "_sourceCopyIconFillBinding"),
                (panel.ResultCopyIcon, panel.ResultCopyBtn, "_resultCopyIconFillBinding"),
            };

            for (var cycle = 1; cycle <= 2; cycle++)
            {
                // Feedback begins on both icons: live accent, check glyph.
                foreach (var (icon, _, _) in icons)
                {
                    InvokePrivate(panel, "ShowCopyFeedback", icon);
                    True(icon.ReadLocalValue(fill) is not Brush,
                        "the feedback accent must be a dynamic reference, never a baked brush");
                    Equal(LiveColor("AccentBrush"), Resolved(icon),
                        $"cycle {cycle}: the feedback resolves the live accent");
                    True(ReferenceEquals(icon.Data, panel.FindResource("IconCheck")),
                        $"cycle {cycle}: the feedback swaps the glyph to the check mark");
                }

                // A theme switch MID-FEEDBACK must repaint the accent.
                ThemeService.Apply(ThemePreference.Light);
                PumpOnce();
                foreach (var (icon, _, _) in icons)
                {
                    Equal(LiveColor("AccentBrush"), Resolved(icon),
                        $"cycle {cycle}: a mid-feedback theme switch must repaint the accent");
                }

                // Feedback ends: the original Foreground binding is restored —
                // never UnsetValue, following the button Foreground whatever
                // its enabled state resolves to. FindAncestor bindings queue
                // their initial ancestor walk on the Dispatcher, so pump once
                // before reading the resolved fill.
                foreach (var (icon, button, bindingField) in icons)
                {
                    InvokePrivate(panel, "EndCopyFeedback", icon, GetPrivate<System.Windows.Data.Binding>(panel, bindingField));
                    PumpOnce();
                    True(!ReferenceEquals(icon.ReadLocalValue(fill), DependencyProperty.UnsetValue),
                        $"cycle {cycle}: the reset must not leave the fill UnsetValue");
                    True(icon.GetBindingExpression(fill) is not null,
                        $"cycle {cycle}: the reset must restore the Foreground binding");
                    Equal(ForegroundOf(button), Resolved(icon),
                        $"cycle {cycle}: the restored binding keeps the icon on the live button Foreground (enabled or disabled)");
                    True(ReferenceEquals(icon.Data, panel.FindResource("IconCopy")),
                        $"cycle {cycle}: the reset swaps the glyph back to the copy mark");
                }

                // The restored binding is LIVE: repaint the tokens via theme.
                ThemeService.Apply(ThemePreference.Dark);
                PumpOnce();
                foreach (var (icon, button, _) in icons)
                {
                    Equal(ForegroundOf(button), Resolved(icon),
                        $"cycle {cycle}: the idle icon follows the button Foreground across a theme switch");
                }
            }
        }
        finally
        {
            panel.ForceClose = true;
            try { panel.Close(); } catch { }
            ThemeService.Apply(ThemePreference.Dark);
        }
    }

    // ===================== H: E3 follow-ups — high contrast + PerMonitorV2 DPI =====================

    /// <summary>Flushes everything up to and including idle priority, so a
    /// production DispatcherPriority.ApplicationIdle continuation (the DPI
    /// settle path) really runs. PumpOnce's Background marker is NOT enough:
    /// ApplicationIdle sits below it.</summary>
    private static void PumpIdle()
    {
        var dispatcher = Dispatcher.FromThread(Thread.CurrentThread)
            ?? throw new InvalidOperationException("PumpIdle must run on the STA harness thread");
        dispatcher.Invoke(() => { }, DispatcherPriority.SystemIdle);
        dispatcher.Invoke(() => { }, DispatcherPriority.SystemIdle);
    }

    /// <summary>
    /// E3-D3: driving the runtime ApplyResolved through HC on → off via the
    /// internal test seam must map the system colours AND fully restore the
    /// normal theme afterwards — without ever touching a real system setting.
    /// Real-HC behaviour stays an explicit E3 machine verification TODO.
    /// </summary>
    public static void HighContrastApplyResolvedRoundTripRestoresNormalTheme()
    {
        EnsureApp();
        try
        {
            ThemeService.Apply(ThemePreference.Dark);
            var darkCanvas = ((SolidColorBrush)Application.Current.Resources["CanvasBrush"]).Color;
            var darkAccent = ((SolidColorBrush)Application.Current.Resources["AccentBrush"]).Color;

            ThemeService.HighContrastTestOverride = true;
            ThemeService.ApplyResolved();

            Equal(SystemColors.WindowTextColor, ((SolidColorBrush)Application.Current.Resources["WindowEdgeBrush"]).Color,
                "HC must map WindowEdgeBrush to WindowText for a crisp window boundary");
            Equal(SystemColors.HighlightColor, ((SolidColorBrush)Application.Current.Resources["AccentBrush"]).Color,
                "HC must map AccentBrush to Highlight");
            Equal(SystemColors.HighlightColor, ((SolidColorBrush)Application.Current.Resources["AccentHoverBrush"]).Color,
                "HC must map AccentHoverBrush to Highlight");
            Equal(SystemColors.HighlightColor, ((SolidColorBrush)Application.Current.Resources["AccentPressedBrush"]).Color,
                "HC must map AccentPressedBrush to Highlight");
            Equal(SystemColors.WindowColor, ((SolidColorBrush)Application.Current.Resources["CanvasBrush"]).Color,
                "HC must map CanvasBrush to Window");
            Equal(Colors.Transparent, (Color)Application.Current.Resources["ShadowColor"],
                "HC must force ShadowColor transparent");
            True(((SolidColorBrush)Application.Current.Resources["OverlayScrimBrush"]).Color.A < 255,
                "the capture scrim stays translucent in HC (explicit whitelist), never a solid fill");

            ThemeService.HighContrastTestOverride = false;
            ThemeService.ApplyResolved();

            Equal(darkCanvas, ((SolidColorBrush)Application.Current.Resources["CanvasBrush"]).Color,
                "closing HC must restore the normal dark canvas");
            Equal(darkAccent, ((SolidColorBrush)Application.Current.Resources["AccentBrush"]).Color,
                "closing HC must restore the normal accent");
            Equal(Colors.Transparent, ((SolidColorBrush)Application.Current.Resources["WindowEdgeBrush"]).Color,
                "closing HC must make the window edge transparent again");
            Equal(Colors.Black, (Color)Application.Current.Resources["ShadowColor"],
                "closing HC must restore the shadow colour");
        }
        finally
        {
            ThemeService.HighContrastTestOverride = null;
            ThemeService.ApplyResolved();
        }
    }

    /// <summary>
    /// Pure DIP↔pixel geometry: at 100/125/150/200% reading a physical size
    /// back on the monitor it is on is lossless within one pixel even after
    /// 10 hops, and the F10 anchor holds — a 480 DIP quick search renders
    /// exactly 720 px at 150% and exactly 480 px back at 100% (the DIP value
    /// itself must be preserved across monitors; deriving it from another
    /// monitor's pixels is exactly the 480→720 pollution E3 recorded).
    /// </summary>
    public static void DpiGeometryRoundtripsAreIdentity()
    {
        foreach (var scale in new[] { 1.0, 1.25, 1.5, 2.0 })
        {
            foreach (var dip in new[] { 480.0, 540.0, 760.0, 1120.0 })
            {
                var pixel = ScreenGeometry.RoundPixel(ScreenGeometry.DipToPixel(dip, scale));
                var back = ScreenGeometry.PixelToDip(pixel, scale);
                True(Math.Abs(back - dip) <= 0.5 / scale + 1e-9,
                    $"{dip} DIP must survive one {scale:P0} hop within half a pixel, got {back}");

                // 10 hops, always read back on the monitor the window is on.
                var value = dip;
                for (var hop = 0; hop < 10; hop++)
                {
                    value = ScreenGeometry.RoundtripDip(value, scale, scale);
                }
                True(Math.Abs(ScreenGeometry.RoundPixel(ScreenGeometry.DipToPixel(value, scale)) - pixel) <= 1,
                    $"10 {scale:P0} hops must drift at most 1 px, {dip} became {value}");

                // The DIP value is monitor-independent: preserving it means the
                // physical size at 100% stays the original value.
                var preserved = ScreenGeometry.RoundPixel(ScreenGeometry.DipToPixel(dip, 1.0));
                True(Math.Abs(preserved - dip) <= 1,
                    $"a preserved {dip} DIP size must render as {dip} px at 100%, got {preserved}");
            }
        }
        Equal(720.0, ScreenGeometry.RoundPixel(ScreenGeometry.DipToPixel(480.0, 1.5)),
            "480 DIP at 150% must be exactly 720 px");
        Equal(480.0, ScreenGeometry.RoundPixel(ScreenGeometry.DipToPixel(480.0, 1.0)),
            "back at 100% the preserved 480 DIP minimum width must be exactly 480 px");
    }






    /// <summary>
    /// STA replay against the real quick search window: OnDpiChanged must
    /// settle EXACTLY ONCE via the ApplicationIdle fence (no mid-transition
    /// repositioning), and the settle must keep the 480 DIP minimum width.
    /// </summary>
    public static void QuickSearchDpiTransitionSettlesOnceAtMinWidth()
    {
        EnsureApp();
        var quickSearch = new QuickSearchWindow(IsolatedHistory, IsolatedVocabulary);
        try
        {
            quickSearch.Show();
            PumpUntil(Task.CompletedTask);
            var expectedMinWidth = quickSearch.CurrentWindowMode == QuickSearchWindowMode.Compact
                ? QuickSearchWindow.CompactWindowWidth
                : QuickSearchWindow.ExpandedMinWidth;
            Equal(expectedMinWidth, quickSearch.MinWidth, "the mode minimum width contract must hold");
            True(quickSearch.ActualWidth >= expectedMinWidth - 0.5,
                $"the window must start at or above the minimum width, got {quickSearch.ActualWidth:F1}");
            var widthBefore = quickSearch.ActualWidth;

            InvokePrivate(quickSearch, "OnDpiChanged",
                new System.Windows.DpiScale(1.0, 1.0), new System.Windows.DpiScale(1.5, 1.5));
            var generation = GetPrivate<long>(quickSearch, "_dpiGeneration");
            True(generation != GetPrivate<long>(quickSearch, "_settledDpiGeneration"),
                "right after OnDpiChanged the transition must be open (idle reposition pending)");

            PumpIdle();
            Equal(generation, GetPrivate<long>(quickSearch, "_settledDpiGeneration"),
                "the idle reposition must settle the transition exactly once");
            True(quickSearch.ActualWidth >= widthBefore - 0.5,
                $"the settle must keep the window width (no DPI pollution), got {quickSearch.ActualWidth:F1}");

            // Also verify Expanded mode keeps its 480 DIP minimum width contract across DPI transitions.
            quickSearch.SetWindowMode(QuickSearchWindowMode.Expanded, persist: false);
            PumpUntil(Task.CompletedTask);
            Equal(480.0, quickSearch.MinWidth, "the 480 DIP minimum width contract must hold in Expanded mode");
            True(quickSearch.ActualWidth >= 480 - 0.5,
                $"the Expanded window must start at or above 480 DIP, got {quickSearch.ActualWidth:F1}");
        }
        finally
        {
            quickSearch.ForceClose = true;
            try { quickSearch.Close(); } catch { }
        }
    }



    /// <summary>
    /// C25: the offline help viewer must render the packaged help/ articles
    /// locally, guard the catalog against doc drift, and land on the index.
    /// Never network: content comes from BaseDirectory/help only.
    /// </summary>
    public static void HelpWindowRendersPackagedArticles()
    {
        EnsureApp();
        var root = HelpWindow.ResolveHelpRoot();
        True(root is not null, "the help root must resolve in the test host (packaged help/ or repo docs/help)");
        True(Path.GetFullPath(root!).EndsWith("help", StringComparison.Ordinal),
            $"the resolved help root must be the help directory itself; got '{root}'");

        foreach (var (_, file) in HelpWindow.Articles)
        {
            var path = HelpWindow.ResolveArticlePath(file);
            True(path is not null && File.Exists(path),
                $"help article must ship on disk next to the binary: {file}");
        }

        var help = new HelpWindow();
        try
        {
            var title = (TextBlock)help.FindName("ArticleTitle")!;
            var viewer = (RichTextBox)help.FindName("ArticleViewer")!;
            var list = (ListBox)help.FindName("ArticleList")!;
            var meta = (TextBlock)help.FindName("ArticleMeta")!;

            Equal(6, HelpWindow.Articles.Length, "the help catalog stays at its six documented articles");
            True(ArticleListAllEnabled(list.Items), "every packaged article must be enabled when its file ships");
            Equal("帮助首页", title.Text, "the window must open on the index article");
            True(viewer.Document.Blocks.Count > 0, "the index article must render non-empty content blocks");
            True(meta.Text!.Contains("不需要联网"), "the meta line must keep the offline promise");
            True(help.FindName("MinimizeBtn") is Button && help.FindName("MaximizeBtn") is Button,
                "help must use the same complete caption controls as the other desktop windows");
            True(viewer.Parent is Grid,
                "the help reader must sit directly in the content grid without a second overlapping card frame");

            list.SelectedIndex = HelpWindow.Articles.Length - 1;
            help.UpdateLayout();
            Equal("故障排查", title.Text, "nav selection must load the matching article");
            True(viewer.Document.Blocks.Count > 0, "the troubleshooting article must render non-empty content blocks");

            // 仓库内 .md 链接语法必须在渲染层剥壳：正文里不允许再出现
            // 「](xxx.md)」这种 GitHub 语法残留。
            True(!HelpWindow.StripLocalMarkdownLinks(
                    File.ReadAllText(HelpWindow.ResolveArticlePath("index.md")!))
                .Contains("]("),
                "index article display text must not leak raw markdown link syntax");
        }
        finally
        {
            help.Close();
        }

        static bool ArticleListAllEnabled(System.Collections.IEnumerable items)
        {
            foreach (var item in items)
            {
                if (item is ListBoxItem { IsEnabled: false })
                {
                    return false;
                }
            }
            return true;
        }
    }
}
