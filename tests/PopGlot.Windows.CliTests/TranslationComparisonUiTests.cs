using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using PopGlot.Windows.Sections;
using PopGlot.Windows.Services;

namespace PopGlot.Windows.CliTests;

internal static class TranslationComparisonUiTests
{
    private static void Assert(bool value, string message) => Program.Assert(value, message);

    private static void Pump(int ticks = 4)
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        for (var i = 0; i < ticks; i++)
        {
            dispatcher.Invoke(() => { }, DispatcherPriority.Background);
        }
    }

    private static void PumpUntil(Func<bool> predicate, string message, int maxMs = 4000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!predicate() && sw.ElapsedMilliseconds < maxMs)
        {
            Pump(1);
            Thread.Sleep(15);
        }
        Pump(2);
        Assert(predicate(), message);
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject parent) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(parent);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T typed)
            {
                yield return typed;
            }
            foreach (var nested in FindVisualChildren<T>(child))
            {
                yield return nested;
            }
        }
    }

    public static void Run(string root)
    {
        EnsureApp();
        TestSingleModeHidesCardsAndFourLongCardsFit460Dip();
        TestVerticalCardsStandbyFailureRetrySummarySettingsAndWorkbenchTransfer(root);
        TestV3CompactSourceCollapsedPreviewInlineSummaryAndFocus();
    }

    private static void EnsureApp()
    {
        if (Application.Current is null)
        {
            ServicesAndProxyUiTests.Run(Path.Combine(Path.GetTempPath(), "popglot-cmp-bootstrap"));
        }
    }

    private static ProviderProfile MakeProfile(string id, string name, string model)
    {
        var target = $"PopGlot/ui-cmp/{id}";
        CredentialStore.SaveApiKey("k-" + id, target);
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

    private static void TestSingleModeHidesCardsAndFourLongCardsFit460Dip()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"popglot-ui-cmp-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var history = new HistoryStore(Path.Combine(dir, "history.json"));
        var vocab = new VocabularyStore(Path.Combine(dir, "vocab.json"));

        var singleSettings = ShellSettings.Default with { TranslationComparison = ComparisonSettings.Empty };
        var singleExecutor = new UiComparisonExecutor();
        var panel = new TranslationPanelWindow(
            new Rect(0, 0, 100, 100),
            history,
            () => singleSettings,
            coordinator: new TranslationCoordinator(history, vocab, singleExecutor))
        {
            Left = -12000,
            Top = -12000,
            ShowInTaskbar = false,
            ShowActivated = false,
            Width = 460,
        };

        try
        {
            panel.Show();
            Pump();
            _ = panel.StartTextAsync("Single check");
            PumpUntil(() => singleExecutor.CallCount == 1 && !panel.IsComparisonActive, "single engine run must complete");

            var tabs = (TabControl)panel.FindName("ComparisonEngineTabs")!;
            var cardsScroll = (ScrollViewer)panel.FindName("ComparisonCardsScrollViewer")!;
            var cardsPanel = (StackPanel)panel.FindName("ComparisonCardsPanel")!;
            Assert(tabs.Visibility == Visibility.Collapsed, "single engine mode must collapse tab strip");
            Assert(tabs.ActualHeight == 0, "collapsed tab strip must reserve zero layout height");
            Assert(cardsScroll.Visibility == Visibility.Collapsed, "single engine mode must collapse vertical comparison cards");
            Assert(cardsPanel.Children.Count == 0, "single engine mode must leave comparison cards empty");

            // Now test 4 long-named vertical cards at 460 DIP across Dark and Light themes
            var p1 = MakeProfile("u1", "Very Long Enterprise OpenAI Endpoint", "gpt-4o-mini-2026");
            var p2 = MakeProfile("u2", "Very Long Enterprise Anthropic Endpoint", "claude-sonnet-long");
            var p3 = MakeProfile("u3", "Very Long Gemini Custom Deployment", "gemini-pro-long");
            var p4 = MakeProfile("u4", "Very Long DeepSeek Cluster Service", "deepseek-v3-long");
            ProfileManager.ResetForTests();
            ProfileManager.Save(new CoreProductConfig { ActiveProfileId = p1.Id, Profiles = [p1, p2, p3, p4] });

            singleSettings = ShellSettings.Default with
            {
                TranslationComparison = new ComparisonSettings(true,
                [
                    ComparisonEngineRef.ForProfile(p1.Id),
                    ComparisonEngineRef.ForProfile(p2.Id),
                    ComparisonEngineRef.ForProfile(p3.Id),
                    ComparisonEngineRef.ForProfile(p4.Id),
                ]),
            };

            _ = panel.StartTextAsync("Long name 460 check");
            PumpUntil(() => panel.IsComparisonActive && panel.ComparisonTabCount == 4 && singleExecutor.CallCount == 5,
                "4-engine batch should populate 4 vertical cards");
            Pump();

            Assert(cardsScroll.Visibility == Visibility.Visible, "4-engine batch must show vertical cards scroll viewer");
            Assert(cardsPanel.Children.Count == 4, "4 vertical cards must be rendered");
            Assert(tabs.Visibility == Visibility.Collapsed && tabs.Items.Count == 4,
                "legacy horizontal tabs remain collapsed while keeping 4 synced compatibility items");
            foreach (var item in tabs.Items.OfType<TabItem>())
            {
                Assert(!string.IsNullOrWhiteSpace(AutomationProperties.GetName(item)),
                    "each comparison tab shim must expose an AutomationProperties.Name");
            }

            ThemeService.Apply(ThemePreference.Dark);
            Pump();
            panel.UpdateLayout();
            Assert(cardsScroll.ActualWidth <= 460 && cardsScroll.ActualWidth > 0,
                $"vertical cards scroll must fit 460 DIP width: {cardsScroll.ActualWidth}");
            foreach (var card in cardsPanel.Children.OfType<Border>())
            {
                Assert(card.ActualWidth <= 460 && card.ActualWidth > 0,
                    $"each dark comparison card must fit 460 DIP width: {card.ActualWidth}");
            }

            ThemeService.Apply(ThemePreference.Light);
            Pump();
            panel.UpdateLayout();
            Assert(cardsScroll.ActualWidth <= 460 && cardsScroll.ActualWidth > 0,
                "light theme vertical cards scroll must fit 460 DIP");
        }
        finally
        {
            panel.Close();
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private static void TestVerticalCardsStandbyFailureRetrySummarySettingsAndWorkbenchTransfer(string root)
    {
        var dir = Path.Combine(root, $"cmp-ui-flow-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var history = new HistoryStore(Path.Combine(dir, "history.json"));
        var vocab = new VocabularyStore(Path.Combine(dir, "vocab.json"));

        var p1 = MakeProfile("f1", "OpenAI", "gpt-4o-mini");
        var p2 = MakeProfile("f2", "DeepSeek", "deepseek-chat");
        ProfileManager.ResetForTests();
        ProfileManager.Save(new CoreProductConfig { ActiveProfileId = p1.Id, Profiles = [p1, p2] });

        var shell = ShellSettings.Default with
        {
            TranslationComparison = new ComparisonSettings(true,
            [
                ComparisonEngineRef.ForProfile(p1.Id),
                ComparisonEngineRef.ForProfile(p2.Id, autoExpand: false),
                ComparisonEngineRef.ForFreeProvider(FreeEngineProvider.Bing),
            ]),
        };

        var failP1 = true;
        var executor = new UiComparisonExecutor
        {
            ShouldFailModel = m => m == "gpt-4o-mini" && failP1,
        };
        var coordinator = new TranslationCoordinator(history, vocab, executor);
        var panel = new TranslationPanelWindow(
            new Rect(0, 0, 100, 100),
            history,
            () => shell,
            coordinator: coordinator)
        {
            Left = -12000,
            Top = -12000,
            ShowInTaskbar = false,
            ShowActivated = false,
        };

        try
        {
            panel.Show();
            Pump();

            // Slot 1 (p2) has AutoExpand=false -> Standby sends zero requests during initial batch.
            _ = panel.StartTextAsync("Switch test");
            PumpUntil(() => executor.CompletedCount >= 2, "2 auto-expand engines should reach terminal");
            Pump();
            Assert(executor.CallCount == 2, $"Standby slot must not send a request initially, got calls={executor.CallCount}");

            var tabs = (TabControl)panel.FindName("ComparisonEngineTabs")!;
            var cardsPanel = (StackPanel)panel.FindName("ComparisonCardsPanel")!;
            var copyBtn = (Button)panel.FindName("ResultCopyBtn")!;
            var starBtn = (ToggleButton)panel.FindName("StarToggle")!;
            var summaryChoice = (RadioButton)panel.FindName("ShowSummaryChoice")!;

            Assert(cardsPanel.Children.Count == 3, "3 vertical cards must exist");
            var card0 = (Border)cardsPanel.Children[0];
            var card1 = (Border)cardsPanel.Children[1];

            // Slot 0 (p1) failed while slot 1 (p2) is Standby and slot 2 (Bing) succeeded.
            Assert(!copyBtn.IsEnabled && !starBtn.IsEnabled, "failed card 0 must disable copy and star");
            var retryCard0Btn = FindVisualChildren<Button>(card0)
                .FirstOrDefault(b => Equals(b.Content, "↻ 重试") && b.Visibility == Visibility.Visible);
            Assert(retryCard0Btn is not null, "failed card 0 must show inline retry pill");

            var standbyBtn = FindVisualChildren<Button>(card1)
                .FirstOrDefault(b => Equals(b.Content, "点击翻译") && b.Visibility == Visibility.Visible);
            Assert(standbyBtn is not null, "AutoExpand=false card 1 must render Standby '点击翻译' button");

            // Clicking '点击翻译' on standby card 1 triggers ONLY card 1.
            var callsBeforeStandby = executor.CallCount;
            standbyBtn!.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            PumpUntil(() => executor.CallCount == callsBeforeStandby + 1 &&
                              standbyBtn.Visibility == Visibility.Collapsed &&
                              copyBtn.IsEnabled,
                "clicking Standby '点击翻译' must translate only slot 1 and enable actions");

            var callsBeforeSwitch = executor.CallCount;
            tabs.SelectedIndex = 1; // Ensure p2 selected
            Pump();
            Assert(executor.CallCount == callsBeforeSwitch, "switching comparison selection must send ZERO translation requests");
            Assert(copyBtn.IsEnabled && starBtn.IsEnabled, "completed AI card 1 must enable copy and star");
            Assert(summaryChoice.Visibility == Visibility.Visible, "AI profile card 1 must show Summary button");

            tabs.SelectedIndex = 2; // Switch to Bing
            Pump();
            Assert(summaryChoice.Visibility == Visibility.Visible,
                "selecting free route card 2 must keep Summary button visible when batch has an AI profile");

            // Switch back to failed card 0 and retry ONLY card 0
            tabs.SelectedIndex = 0;
            Pump();
            failP1 = false;
            var callsBeforeRetry = executor.CallCount;
            var retryBtn = (Button)panel.FindName("RetryButton")!;
            retryBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            PumpUntil(() => executor.CallCount == callsBeforeRetry + 1 && copyBtn.IsEnabled,
                "single card retry must run exactly one request for card 0 and enable actions on completion");

            // All-free comparison batch must hide Summary button since no route supports AI summary
            var threeEngineShell = shell;
            try
            {
                shell = ShellSettings.Default with
                {
                    TranslationComparison = new ComparisonSettings(true,
                    [
                        ComparisonEngineRef.ForFreeProvider(FreeEngineProvider.Bing),
                        ComparisonEngineRef.ForFreeProvider(FreeEngineProvider.Google),
                    ]),
                };
                var callsBeforeFreeOnly = executor.CallCount;
                _ = panel.StartTextAsync("Free only summary hide test");
                PumpUntil(() => executor.CallCount >= callsBeforeFreeOnly + 2 && panel.ComparisonTabCount == 2,
                    "all-free 2-engine comparison batch must complete");
                Pump();
                Assert(summaryChoice.Visibility == Visibility.Collapsed,
                    "all-free comparison batch must hide Summary button");
            }
            finally
            {
                shell = threeEngineShell;
            }

            // Settings v2 ServicesSection two-zone Comparison Inspector (Selected + Available + AutoExpand toggle)
            var originalShell = ShellSettingsStore.Load();
            ShellSettingsStore.Save(shell);
            var services = new ServicesSection();
            var host = new Window
            {
                Content = services,
                Width = 960,
                Height = 680,
                Left = -12000,
                Top = -12000,
                ShowInTaskbar = false,
                ShowActivated = false,
            };
            try
            {
                host.Show();
                Pump();
                services.ShowComparisonInspector();
                Pump();

                var toggle = (ToggleButton)services.FindName("ComparisonEnabledToggle")!;
                var selectedList = (ItemsControl)services.FindName("ComparisonSelectedList")!;
                var engineList = (ItemsControl)services.FindName("ComparisonEngineList")!;
                var countBadge = (TextBlock)services.FindName("ComparisonCountBadgeText")!;
                Assert(toggle.IsChecked == true, "comparison toggle must reflect enabled 3-engine state");
                Assert(selectedList.Items.Count == 3, $"selected list must render 3 engines, got {selectedList.Items.Count}");
                Assert(engineList.Items.Count >= 2, "available candidate list must render remaining engines");
                Assert(countBadge.Text.Contains($"3/{ComparisonSettings.MaxEngines}", StringComparison.Ordinal),
                    $"count badge must say 3/{ComparisonSettings.MaxEngines}, got {countBadge.Text}");

                var autoExpandToggle = FindVisualChildren<ToggleButton>(selectedList)
                    .FirstOrDefault(t => AutomationProperties.GetName(t).Contains("OpenAI", StringComparison.Ordinal));
                Assert(autoExpandToggle is not null, "each selected comparison row must render ComparisonAutoExpandToggle");
                var beforeChecked = autoExpandToggle!.IsChecked == true;
                autoExpandToggle.IsChecked = !beforeChecked;
                autoExpandToggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Pump();
                var persisted = ComparisonSettings.NormalizeOrEmpty(ShellSettingsStore.Load().TranslationComparison);
                Assert(persisted.Engines is { Count: 3 } && persisted.Engines[0].AutoExpand == !beforeChecked,
                    "toggling ComparisonAutoExpandToggle must persist AutoExpand state");
            }
            finally
            {
                host.Close();
                ShellSettingsStore.Save(originalShell);
            }

            // Workbench TranslateSection.LoadComparisonResults dual-column handoff
            var workbench = new TranslateSection();
            workbench.Initialize(coordinator, vocab);
            var wbHost = new Window
            {
                Content = workbench,
                Width = 1120,
                Height = 760,
                Left = -12000,
                Top = -12000,
                ShowInTaskbar = false,
                ShowActivated = false,
            };
            try
            {
                wbHost.Show();
                Pump();
                workbench.LoadComparisonResults(
                    "Switch test",
                    "zh-CN",
                    LanguageCatalog.Auto,
                    [
                        new ComparisonSlotTransferItem(ComparisonEngineRef.ForProfile(p1.Id), "OpenAI", "gpt-4o-mini", "译-gpt-4o-mini", ComparisonSlotStage.Completed, 320),
                        new ComparisonSlotTransferItem(ComparisonEngineRef.ForProfile(p2.Id), "DeepSeek", "deepseek-chat", "译-deepseek-chat", ComparisonSlotStage.Completed, 410),
                        new ComparisonSlotTransferItem(ComparisonEngineRef.ForFreeProvider(FreeEngineProvider.Bing), "Bing（实验性）", "cn.bing.com", "Bing-译文", ComparisonSlotStage.Completed, 180),
                    ]);
                Pump();
                wbHost.UpdateLayout();

                var wbScroll = (ScrollViewer)workbench.FindName("ComparisonResultScroll")!;
                var wbCards = (ItemsControl)workbench.FindName("ComparisonCardsControl")!;
                var wbStatus = (TextBlock)workbench.FindName("TranslateStatus")!;
                var wbBanner = (Border)workbench.FindName("ComparisonSourceBanner")!;
                var wbSourceCell = (Border)workbench.FindName("SourceEditorCell")!;
                var wbTargetCell = (Border)workbench.FindName("TargetEditorCell")!;
                var wbToggleBtn = (Button)workbench.FindName("ComparisonSourceToggleButton")!;
                Assert(wbScroll.Visibility == Visibility.Visible, "LoadComparisonResults must reveal ComparisonResultScroll");
                Assert(wbCards.Items.Count == 3, $"LoadComparisonResults must populate 3 cards, got {wbCards.Items.Count}");
                Assert(workbench.ComparisonColumns == 3, $"wide 3-lane full-width workbench must use 3 comparison columns, got {workbench.ComparisonColumns}");
                Assert(wbBanner.Visibility == Visibility.Visible, "workbench comparison must show collapsed top source banner");
                Assert(wbSourceCell.Visibility == Visibility.Collapsed, "workbench comparison must collapse SourceEditorCell by default");
                Assert(wbTargetCell.ActualWidth > wbHost.Width * 0.85,
                    $"TargetEditorCell must span full workbench width in comparison mode, got {wbTargetCell.ActualWidth}/{wbHost.Width}");
                Assert(wbStatus.Text.Contains("3/3", StringComparison.Ordinal), $"workbench status must summarize 3/3 completed, got {wbStatus.Text}");

                wbToggleBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Pump();
                wbHost.UpdateLayout();
                Assert(wbSourceCell.Visibility == Visibility.Visible, "toggling ComparisonSourceToggleButton must expand top source editor");
                wbToggleBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Pump();
                wbHost.UpdateLayout();
                Assert(wbSourceCell.Visibility == Visibility.Collapsed, "untoggling ComparisonSourceToggleButton must collapse source editor again");

                // Card adopt & conditional summary gating (AI vs free)
                var wbCard0 = (Border)wbCards.Items[0]!;
                var wbCard1 = (Border)wbCards.Items[1]!;
                var wbCard2 = (Border)wbCards.Items[2]!;
                var card0Adopted = FindVisualChildren<Button>(wbCard0)
                    .FirstOrDefault(b => Equals(b.Content, "已采纳") && b.Visibility == Visibility.Visible);
                var card1Adopt = FindVisualChildren<Button>(wbCard1)
                    .FirstOrDefault(b => Equals(b.Content, "采纳") && b.Visibility == Visibility.Visible);
                var card0Summary = FindVisualChildren<Button>(wbCard0)
                    .FirstOrDefault(b => Equals(b.Content, "要点") && b.Visibility == Visibility.Visible);
                var card2Summary = FindVisualChildren<Button>(wbCard2)
                    .FirstOrDefault(b => Equals(b.Content, "要点") && b.Visibility == Visibility.Visible);
                Assert(card0Adopted is not null && card1Adopt is not null, "workbench completed cards must expose 采纳 / 已采纳 controls");
                Assert(card0Summary is not null, "AI workbench card must show inline 要点 button");
                Assert(card2Summary is null, "Free Bing workbench card must hide inline 要点 button");

                card1Adopt!.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Pump();
                Assert(FindVisualChildren<Button>(wbCard1).Any(b => Equals(b.Content, "已采纳")),
                    "clicking card1 采纳 must mark card1 as 已采纳");

                // Narrow stacked width adapts down to 1 column cleanly
                wbHost.Width = 520;
                workbench.SetStacked(true);
                Pump();
                wbHost.UpdateLayout();
                Assert(workbench.ComparisonColumns == 1, $"narrow stacked workbench must drop to 1 column, got {workbench.ComparisonColumns}");

                // Sentence alignment strict 1:1 safety check
                Assert(TranslateSection.TryBuildSafeSentencePairs(
                    "First sentence. Second sentence.",
                    "第一句。第二句。",
                    out var safePairs,
                    out _,
                    out _) && safePairs.Count == 2,
                    "1:1 matching sentence counts must enable safe alignment");
                Assert(!TranslateSection.TryBuildSafeSentencePairs(
                    "First sentence. Second sentence.",
                    "合并为一句译文。",
                    out _,
                    out var sCnt,
                    out var dCnt) && sCnt == 2 && dCnt == 1,
                    "mismatched sentence counts must refuse fake sentence alignment");
                Assert(!TranslateSection.TryBuildSafeSentencePairs(
                    "First sentence. Second sentence.\n\nThird sentence.",
                    "第一段仅一句。\n\n第二段第一句。第二段第二句。",
                    out _, out _, out _),
                    "matching total counts cannot pair sentences across different paragraph boundaries");
                Assert(!TranslateSection.TryBuildSafeSentencePairs(
                    "```cs\nvar x = 1;\n```\nSecond sentence.",
                    "```\nvar x = 1;\n```\n第二句。",
                    out _,
                    out _,
                    out _),
                    "code blocks must disable sentence alignment");
            }
            finally
            {
                wbHost.Close();
            }
        }
        finally
        {
            panel.Close();
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private static void TestV3CompactSourceCollapsedPreviewInlineSummaryAndFocus()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"popglot-ui-v3-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var history = new HistoryStore(Path.Combine(dir, "history.json"));
        var vocab = new VocabularyStore(Path.Combine(dir, "vocab.json"));

        var p1 = MakeProfile("v3-p1", "OpenAI", "gpt-4o-mini");
        var p2 = MakeProfile("v3-p2", "DeepSeek", "deepseek-chat");
        ProfileManager.ResetForTests();
        ProfileManager.Save(new CoreProductConfig { ActiveProfileId = p1.Id, Profiles = [p1, p2] });

        var shell = ShellSettings.Default with
        {
            TranslationComparison = new ComparisonSettings(true,
            [
                ComparisonEngineRef.ForProfile(p1.Id),
                ComparisonEngineRef.ForProfile(p2.Id, autoExpand: false),
                ComparisonEngineRef.ForFreeProvider(FreeEngineProvider.Bing),
            ]),
        };

        var executor = new UiComparisonExecutor();
        var coordinator = new TranslationCoordinator(history, vocab, executor);
        var panel = new TranslationPanelWindow(
            new Rect(0, 0, 100, 100),
            history,
            () => shell,
            coordinator: coordinator)
        {
            Left = -12000,
            Top = -12000,
            ShowInTaskbar = false,
            ShowActivated = false,
        };

        try
        {
            Assert(Math.Abs(panel.Width - 460) < 0.5 && Math.Abs(panel.MinWidth - 460) < 0.5,
                $"v3 floating panel default/min width must be 460 DIP, got {panel.Width}/{panel.MinWidth}");

            panel.Show();
            Pump();

            // 1. Non-empty text collapses source strip by default; toggle issues zero requests
            _ = panel.StartTextAsync("The cache invalidates stale entries.");
            PumpUntil(() => executor.CompletedCount >= 2 && panel.ComparisonTabCount == 3,
                "3-route v3 batch should initialize");
            Pump();

            var sourceEditor = (Border)panel.FindName("SourceEditorPanel")!;
            var sourceToggle = (ToggleButton)panel.FindName("SourceToggleButton")!;
            Assert(sourceEditor.Visibility == Visibility.Collapsed && !panel.IsSourceExpanded,
                "non-empty translation must default source strip to collapsed");

            var callsBeforeSourceToggle = executor.CallCount;
            sourceToggle.IsChecked = true;
            Pump();
            Assert(sourceEditor.Visibility == Visibility.Visible && panel.IsSourceExpanded,
                "toggling SourceToggleButton must expand source editor");
            Assert(executor.CallCount == callsBeforeSourceToggle,
                "expanding/collapsing source must issue zero requests");
            sourceToggle.IsChecked = false;
            Pump();
            Assert(sourceEditor.Visibility == Visibility.Collapsed,
                "untoggling SourceToggleButton must collapse source editor");

            var cardsPanel = (StackPanel)panel.FindName("ComparisonCardsPanel")!;
            var card0 = (Border)cardsPanel.Children[0];
            var card1 = (Border)cardsPanel.Children[1];
            var card2 = (Border)cardsPanel.Children[2];

            // 2. Standby card hides dead grey icons; only supported AI cards show inline 要点
            cardsPanel.UpdateLayout();
            var card1DeadIcons = FindVisualChildren<Button>(card1)
                .Where(b => b.IsVisible &&
                            (AutomationProperties.GetName(b).StartsWith("复制", StringComparison.Ordinal) ||
                             AutomationProperties.GetName(b).StartsWith("朗读", StringComparison.Ordinal) ||
                             AutomationProperties.GetName(b).StartsWith("将", StringComparison.Ordinal)))
                .ToList();
            Assert(card1DeadIcons.Count == 0,
                $"Standby card must hide disabled action icons, found {card1DeadIcons.Count}");

            var card0SummaryBtn = FindVisualChildren<Button>(card0)
                .FirstOrDefault(b => Equals(b.Content, "要点") && b.Visibility == Visibility.Visible);
            var card2SummaryBtn = FindVisualChildren<Button>(card2)
                .FirstOrDefault(b => Equals(b.Content, "要点") && b.Visibility == Visibility.Visible);
            Assert(card0SummaryBtn is not null, "AI route card 0 must show inline 要点 button");
            Assert(card2SummaryBtn is null, "Free route card 2 (Bing) must NOT show inline 要点 button");

            // 3. Card inline summary renders inside card0 without opening bottom SummaryDrawer, and caches
            var bottomDrawer = (Border)panel.FindName("SummaryDrawer")!;
            var callsBeforeSummary = executor.SummaryCallCount;
            card0SummaryBtn!.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            PumpUntil(() => executor.SummaryCallCount == callsBeforeSummary + 1 &&
                              FindVisualChildren<TextBlock>(card0).Any(t => t.Text == "要点"),
                "clicking card0 要点 must run summary once");
            Pump();
            Assert(bottomDrawer.Visibility == Visibility.Collapsed,
                "comparison mode must keep bottom SummaryDrawer collapsed when inline card summary is used");
            Assert(executor.LastSummaryModel == "gpt-4o-mini",
                $"inline card0 summary must route to card0 model, got {executor.LastSummaryModel}");

            // Toggle off and back on -> cached, zero requests
            card0SummaryBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            card0SummaryBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            Assert(executor.SummaryCallCount == callsBeforeSummary + 1,
                "re-opening cached card inline summary must send zero requests");

            // 4. Collapsing card0 shows 1-line preview with zero requests
            var callsBeforeCollapse = executor.CallCount;
            var card0HeaderBtn = FindVisualChildren<Button>(card0)
                .First(b => AutomationProperties.GetName(b).Contains("OpenAI", StringComparison.Ordinal));
            card0HeaderBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            var card0PreviewBtn = FindVisualChildren<Button>(card0)
                .FirstOrDefault(b => AutomationProperties.GetName(b).Contains("展开 OpenAI", StringComparison.Ordinal) &&
                                     b.Visibility == Visibility.Visible);
            Assert(card0PreviewBtn is not null, "collapsed result card must display 1-line preview");
            Assert(executor.CallCount == callsBeforeCollapse, "collapsing card must send zero requests");
            card0PreviewBtn!.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            Assert(card0PreviewBtn.Visibility == Visibility.Collapsed, "clicking preview must re-expand card");
            Assert(executor.CallCount == callsBeforeCollapse, "expanding card via preview must send zero requests");

            // 5. Keyboard-focused Standby trigger keeps focus on card1 instead of dropping to window
            var standbyBtn = FindVisualChildren<Button>(card1)
                .First(b => Equals(b.Content, "点击翻译") && b.Visibility == Visibility.Visible);
            standbyBtn.Focus();
            Pump();
            var callsBeforeTrigger = executor.CallCount;
            standbyBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            PumpUntil(() => executor.CallCount == callsBeforeTrigger + 1 &&
                              standbyBtn.Visibility == Visibility.Collapsed,
                "Standby card1 trigger must complete");
            Pump();
            Assert(card1.IsKeyboardFocusWithin || !standbyBtn.IsFocused,
                "after Standby button collapses, keyboard focus must not remain stranded on hidden button");

            // 6. OCR session restore defaults source strip to expanded
            panel.RestoreSession(StoredSession.Create(
                sessionId: null,
                origin: SessionOrigin.ScreenshotOcr,
                sourceText: "OCR recognized text",
                sourceLang: "en",
                targetLang: "zh-CN",
                engineProfileId: null,
                engineName: "离线 OCR 取字",
                state: TranslationSessionState.Completed,
                resultText: "OCR recognized text",
                explanationText: null));
            Pump();
            Assert(panel.IsSourceExpanded && sourceEditor.Visibility == Visibility.Visible,
                "OCR session must default source strip to expanded");
        }
        finally
        {
            panel.ForceClose = true;
            panel.Close();
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private sealed class UiComparisonExecutor : ITranslationExecutor
    {
        public int CallCount;
        public int CompletedCount;
        public int SummaryCallCount;
        public string? LastSummaryModel;
        public Func<string, bool>? ShouldFailModel;

        public ProviderSettings GetSettings() => new(
            1, ProviderType.OpenAiCompatible, "https://example.invalid/v1", "/chat/completions", "/chat/completions",
            "gpt-4o-mini", "", new Dictionary<string, string>(), "2023-06-01",
            true, false, true, TranslationMode.Auto, false, false, false, false, false,
            LanguageCatalog.Auto, "zh-CN", true, true);
        public (ProviderRoute? Text, ProviderRoute? Vision) ResolveRoutes() => ProfileManager.ResolveRoutes();
        public ResolvedRoute ResolveScreenshotRoute(ProviderSettings s, bool ocrAvailable) => ProfileManager.ResolveRoute(s, ocrAvailable);
        public string? LoadApiKey(string target) => CredentialStore.LoadApiKey(target);
        public bool IsOcrSupported => false;
        public Task<string> RecognizeOcrTextAsync(byte[] imageBytes, string sourceLang, CancellationToken cancellationToken = default) =>
            Task.FromResult(string.Empty);

        public TranslationStreamSession StreamText(string? apiKey, string source, string sourceLang, string targetLang, string sessionId, long epoch, CancellationToken cancellationToken) =>
            StreamTextDraft(GetSettings(), apiKey ?? "", source, sourceLang, targetLang, sessionId, epoch, cancellationToken);

        public TranslationStreamSession StreamTextDraft(ProviderSettings draftSettings, string apiKey, string source, string sourceLang, string targetLang, string sessionId, long epoch, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref CallCount);
            var buf = new TranslationStreamBuffer(sessionId, sessionId, epoch);
            if (ShouldFailModel?.Invoke(draftSettings.TextModel) == true)
            {
                Interlocked.Increment(ref CompletedCount);
                buf.Abort("boom");
                return new TranslationStreamSession(buf, Task.FromException<TranslationResponse>(new InvalidOperationException("boom")));
            }
            var text = $"译-{draftSettings.TextModel}";
            buf.TryAppend(text);
            buf.Complete();
            Interlocked.Increment(ref CompletedCount);
            return new TranslationStreamSession(buf, Task.FromResult(new TranslationResponse(
                new TranslationResult(text, "", "", [], []),
                new ProviderDiagnostics("req", ProviderType.OpenAiCompatible, "https://example.invalid", 1, 200, 12))));
        }

        public TranslationStreamSession StreamTextTask(
            string? apiKey,
            string source,
            string sourceLang,
            string targetLang,
            TextTaskKind task,
            string sessionId,
            long epoch,
            CancellationToken cancellationToken,
            ProviderSettings? routeSettings = null,
            PromptAnchorSnapshot? preferenceAnchor = null)
        {
            Interlocked.Increment(ref SummaryCallCount);
            var model = routeSettings?.TextModel ?? "unknown";
            LastSummaryModel = model;
            var buf = new TranslationStreamBuffer(sessionId, sessionId, epoch);
            var summary = $"- 要点来自 {model}";
            buf.TryAppend(summary);
            buf.Complete();
            return new TranslationStreamSession(buf, Task.FromResult(new TranslationResponse(
                new TranslationResult(summary, "", "", [], []),
                new ProviderDiagnostics("sum", ProviderType.OpenAiCompatible, "https://example.invalid", 1, 200, 10))));
        }

        public TranslationStreamSession StreamVisionDraft(ProviderSettings draftSettings, string textApiKey, string visionApiKey, byte[] image, string sourceLang, string targetLang, string sessionId, long epoch, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<TranslationResponse> TranslateFreeAsync(string source, string sourceLang, string targetLang, FreeEngineAuthorization authorization, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref CallCount);
            Interlocked.Increment(ref CompletedCount);
            return Task.FromResult(new TranslationResponse(
                new TranslationResult("Bing-译文", "", "", [], []),
                new ProviderDiagnostics("free", ProviderType.OpenAiCompatible, "https://cn.bing.com", 1, 200, 15)));
        }
    }
}
