using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PopGlot.Windows;
using PopGlot.Windows.Sections;
using PopGlot.Windows.Services;
using PopGlot.Windows.Services.AiConnections;

namespace PopGlot.Windows.CliTests;

internal static class UiScenario
{
    public static void Run(string root)
    {
        Environment.SetEnvironmentVariable("POPGLOT_FAKE_PROTOCOL", "codex");
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var document = System.Xml.Linq.XDocument.Load("apps/PopGlot.Windows/App.xaml");
        var resources = document.Root!.Elements().Single().Elements().Single();
        foreach (var element in resources.Descendants())
            if (element.Attribute("Source") is { } source && source.Value == "Themes/Controls.xaml")
                source.Value = "/PopGlot;component/Themes/Controls.xaml";
        resources.SetAttributeValue(System.Xml.Linq.XNamespace.Xmlns + "x", "http://schemas.microsoft.com/winfx/2006/xaml");
        app.Resources = (ResourceDictionary)System.Windows.Markup.XamlReader.Parse(resources.ToString());
        Console.WriteLine("UI resources ready");
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        var section = new ServicesSection();
        section.DiscoverCliTools = (_, _) => [];
        Console.WriteLine("UI section ready");
        var window = new Window { Content = section, Width = 800, Height = 600, Left = -12000, Top = -12000,
            ShowInTaskbar = false, WindowStyle = WindowStyle.None, Background = (Brush)app.Resources["CanvasBrush"] };
        try
        {
            window.Show(); Pump(); Console.WriteLine("UI window ready");
            Button Find(string name) => (Button)section.FindName(name);
            void Click(string name) { Find(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump(); }
            void ClickPreset(string tag)
            {
                var btn = section.PresetsPanel.Children.OfType<Button>().First(b => Equals(b.Tag, tag));
                btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump();
            }
            ClickPreset("codex");
            Click("DetectCliToolsButton");
            Until(() => Find("DetectCliToolsButton").IsEnabled, "explicit source discovery completes off the UI thread");
            var list = (ListBox)section.FindName("CliToolsListBox");
            list.ItemsSource = new[] { new ServicesSection.CliToolRow { ToolId = "codex", ToolName = "Codex CLI", EntryPath = Environment.ProcessPath! } };
            list.SelectedIndex = 0;
            Program.Assert(Find("CliConnectButton").IsEnabled && Find("CliCancelButton").Visibility == Visibility.Collapsed,
                "choosing a discovered tool must wait for explicit connection consent");
            Click("CliConnectButton");
            Console.WriteLine("UI connect submitted");
            Until(() => Find("CliTestButton").IsEnabled, "connection should populate models", () =>
                $"status={((TextBlock)section.FindName("CliConnectionStatus")).Text}; " +
                $"models={((ComboBox)section.FindName("CliModelCombo")).Items.Count}; " +
                $"selected={((ComboBox)section.FindName("CliModelCombo")).SelectedItem}; " +
                $"connectEnabled={Find("CliConnectButton").IsEnabled}; cancelVisible={Find("CliCancelButton").Visibility}");
            Program.Assert(((ComboBox)section.FindName("CliModelCombo")).SelectedItem is CliModel { Id: "fixture", Provider: null },
                "Codex restores its saved model by ID; an OMP-only provider field cannot invalidate a Codex catalog match");
            Click("CliTestButton");
            Console.WriteLine("UI test submitted");
            Until(() => ((TextBlock)section.FindName("CliConnectionStatus")).Text.StartsWith("测试通过"), "UI test translation should pass");
            ((TextBox)section.FindName("ConnectionNameTextBox")).Text = "UI 改名引擎";
            Click("CliSaveUseButton");
            Console.WriteLine("UI save submitted");
            Until(() => ((TextBlock)section.FindName("CliConnectionStatus")).Text.StartsWith("已保存并切换"), "save/use should persist");
            Program.Assert(ProfileManager.Load().TryGetActiveProfile()?.ExecutionFacts.TextCapable == true, "UI saved an executable CLI profile");
            var savedCli = ProfileManager.Load().TryGetActiveProfile()!;
            Program.Assert(savedCli.Name == "UI 改名引擎",
                $"the managed display-name field must rename the saved engine, got {savedCli.Name}");
            var profileCount = ProfileManager.Load().Profiles.Count;
            typeof(ServicesSection).GetMethod("OpenProfileInEditor", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .Invoke(section, new object[] { savedCli.Id });
            Program.Assert(((ComboBox)section.FindName("CliModelCombo")).SelectedItem is CliModel { Id: "fixture" } &&
                !Find("CliSaveUseButton").IsEnabled, "saved CLI model echoes without inventing a live connection");
            Program.Assert(((TextBox)section.FindName("ConnectionNameTextBox")).Text == savedCli.Name,
                "reopening a managed engine must echo its saved display name");
            Click("CliConnectButton");
            Until(() => Find("CliSaveUseButton").IsEnabled, "saved CLI reconnects");
            Click("CliSaveUseButton");
            Until(() => ((TextBlock)section.FindName("CliConnectionStatus")).Text.StartsWith("已保存并切换"), "reconnected CLI saves");
            var updatedCli = ProfileManager.Load().Profiles.Single(p => p.Id == savedCli.Id);
            Program.Assert(ProfileManager.Load().Profiles.Count == profileCount && updatedCli.LastTestFingerprint == savedCli.LastTestFingerprint,
                "reconnect/save edits the same profile and retains only unchanged verification evidence");
            var output = Path.GetFullPath("artifacts/cli-repair/connection-panel.png");
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            window.UpdateLayout();
            var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(window);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var stream = File.Create(output)) encoder.Save(stream);
            Console.WriteLine($"UI snapshot: {output}");
            Click("CliDisconnectButton");
            Until(() => ((TextBlock)section.FindName("CliConnectionStatus")).Text.StartsWith("已断开"), "disconnect revokes saved connection");
            Program.Assert(!Find("CliSaveUseButton").IsEnabled && ProfileManager.Load().TryGetActiveProfile()?.ExecutionFacts.TextCapable == false,
                "disconnected UI and saved profile must both be disabled");
            var directProfile = DirectTests.UiProfile();
            Click("ChatGptSourceButton");
            var accountCombo = (ComboBox)section.FindName("ChatGptAccountCombo");
            var fixtureAccount = accountCombo.Items.OfType<ChatGptAccount>()
                .First(account => account.Id == directProfile.DirectConnection!.AccountId);
            accountCombo.SelectedItem = fixtureAccount;
            Program.Assert(accountCombo.SelectedItem is ChatGptAccount selectedFixtureAccount && selectedFixtureAccount.Id == fixtureAccount.Id,
                "direct UI must select its fixture account before refreshing models");
            Click("ChatGptRefreshButton");
            Until(() => ((TextBlock)section.FindName("ChatGptStatus")).Text == "模型已刷新，可测试或保存。",
                "direct model list should refresh before testing");
            DirectTests.HoldUiRequest(); Click("ChatGptTestButton");
            Until(() => DirectTests.UiRequestEntered, "direct UI request must reach the pending boundary");
            Program.Assert(Find("ChatGptCancelButton").Visibility == Visibility.Visible, "cancel is visible beside direct login/model actions");
            Click("ChatGptCancelButton");
            Until(() => ((TextBlock)section.FindName("ChatGptStatus")).Text == "操作已取消。",
                "cancel must clear waiting state without saving a success");
            DirectTests.ReleaseUiScenario();
            Click("ChatGptTestButton");
            Until(() => ((TextBlock)section.FindName("ChatGptStatus")).Text.StartsWith("直连测试通过"), "direct UI translation must pass");
            Click("ChatGptSaveUseButton");
            Until(() => ((TextBlock)section.FindName("ChatGptStatus")).Text == "已保存并使用 ChatGPT。",
                "direct UI save/use must persist the selected executable profile");
            var savedDirect = ProfileManager.Load().TryGetActiveProfile()!;
            Program.Assert(savedDirect.ResolvedExecutionKind == EngineExecutionKind.ChatGptDirect &&
                savedDirect.ExecutionFacts.TextCapable, "direct UI must activate the HTTP route");
            typeof(ServicesSection).GetMethod("OpenDirectProfile", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .Invoke(section, new object[] { savedDirect });
            var actionPanel = (WrapPanel?)section.FindName("ChatGptActionRow");
            Program.Assert(actionPanel?.Visibility == Visibility.Collapsed && section.EditorActionBar.Visibility == Visibility.Visible,
                "editing a saved direct profile hides floating actions and restores the shared footer");
            Click("ChatGptRefreshButton");
            Until(() => ((TextBlock)section.FindName("ChatGptStatus")).Text == "模型已刷新，可测试或保存。",
                "direct editor refresh completes before saving");
            Click("SaveServiceButton");
            Until(() => ((TextBlock)section.FindName("ChatGptStatus")).Text == "已保存 ChatGPT 连接。" && Find("SaveServiceButton").IsEnabled,
                "shared footer saves the direct editor");
            window.UpdateLayout();
            var directBitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            directBitmap.Render(window); var directEncoder = new PngBitmapEncoder(); directEncoder.Frames.Add(BitmapFrame.Create(directBitmap));
            using (var stream = File.Create(Path.GetFullPath("artifacts/cli-repair/direct-panel.png"))) directEncoder.Save(stream);
            Click("ChatGptDisconnectButton");
            Until(() => ((TextBlock)section.FindName("ChatGptStatus")).Text.StartsWith("已断开"), "direct UI disconnect must complete");
            Program.Assert(ProfileManager.Load().TryGetActiveProfile()?.ExecutionFacts.TextCapable == false, "direct route disabled after disconnect");
            var loggedOutAccountId = directProfile.DirectConnection!.AccountId;
            DirectTests.FailNextUiRevoke();
            Click("ChatGptLogoutButton");
            Until(() => ((TextBlock)section.FindName("ChatGptStatus")).Text.Contains("官方会话撤销失败", StringComparison.Ordinal),
                "failed official revoke must still report local account removal");
            var accountSelector = (ComboBox)section.FindName("ChatGptAccountCombo");
            var remainingAccounts = ChatGptAccountStore.List();
            var selectedAccount = accountSelector.SelectedItem as ChatGptAccount;
            Program.Assert(!remainingAccounts.Any(account => account.Id == loggedOutAccountId) &&
                accountSelector.Items.Count == remainingAccounts.Count && selectedAccount?.Id != loggedOutAccountId,
                $"failed logout removes only the local registration and refreshes the account selector (removed={remainingAccounts.All(account => account.Id != loggedOutAccountId)}, items={accountSelector.Items.Count}, stored={remainingAccounts.Count}, selected={selectedAccount?.Id})");
            DirectTests.Restore();
            Environment.SetEnvironmentVariable("POPGLOT_FAKE_PROTOCOL", "omp");
            ClickPreset("omp");
            Environment.SetEnvironmentVariable("POPGLOT_FAKE_SCENARIO", "login_input");
            list.ItemsSource = new[] { new ServicesSection.CliToolRow { ToolId = "omp", ToolName = "oh-my-pi", EntryPath = Environment.ProcessPath! } };
            list.SelectedIndex = 0;
            Program.Assert(Find("CliConnectButton").IsEnabled, "OMP source selection does not start an implicit connection");
            Click("CliConnectButton");
            Until(() => Find("OmpLoginButton").IsEnabled, "OMP login provider list must be populated");
            var ompModels = (ComboBox)section.FindName("CliModelCombo");
            var ompProviders = (ComboBox)section.FindName("OmpLoginProviderCombo");
            Program.Assert(ompModels.Items.Count == 1 && ompModels.SelectedItem is CliModel { Provider: "google-antigravity" },
                "refresh exposes models only for authenticated OMP providers");
            Click("OmpAddProviderButton");
            Program.Assert(ompProviders.SelectedItem is OmpRpcBackend.LoginProvider { Id: "signed-out" },
                "an authenticated account does not hide the explicit second-provider login action");
            Click("OmpAddProviderButton");
            ompProviders.IsDropDownOpen = false;
            var browserOpened = false;
            section.OmpOpenBrowser = _ => browserOpened = true;
            Click("OmpLoginButton");
            Until(() => ((StackPanel)section.FindName("OmpCallbackPanel")).Visibility == Visibility.Visible, "OMP callback entry must appear");
            Program.Assert(browserOpened && Find("CliCancelButton").Visibility == Visibility.Visible, "browser authorization and visible cancel");
            ((TextBox)section.FindName("OmpCallbackInput")).Text = "fixture-oauth-code";
            Click("OmpSubmitCallbackButton");
            Until(() => ((TextBlock)section.FindName("CliConnectionStatus")).Text.StartsWith("OMP 已确认登录"), "OMP final login and model refresh must complete");
            Program.Assert(((TextBox)section.FindName("OmpCallbackInput")).Text.Length == 0, "callback input cleared after completion");
            Program.Assert(ompModels.Items.Count == 1 && ompModels.SelectedItem is CliModel { Provider: "google-antigravity" },
                "post-login model refresh applies the same authentication boundary");
            window.UpdateLayout();
            var selectedModel = (ContentPresenter)ompModels.Template.FindName("Selection", ompModels);
            selectedModel.ApplyTemplate();
            var modelText = (TextBlock)VisualTreeHelper.GetChild(selectedModel, 0);
            var textInset = modelText.TranslatePoint(new Point(), ompModels).X;
            Program.Assert(textInset >= 8 && textInset <= 24,
                $"selected model text stays aligned with the field edge, not centered by a width cap ({textInset:F1} DIP)");
            Console.WriteLine($"UI selected-model left inset: {textInset:F1} DIP");
            var ompBitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            ompBitmap.Render(window); var ompEncoder = new PngBitmapEncoder(); ompEncoder.Frames.Add(BitmapFrame.Create(ompBitmap));
            using (var stream = File.Create(Path.GetFullPath("artifacts/cli-repair/omp-login-panel.png"))) ompEncoder.Save(stream);
            Click("OmpLoginButton");
            Until(() => ((StackPanel)section.FindName("OmpCallbackPanel")).Visibility == Visibility.Visible, "second login awaits callback");
            Click("CliCancelButton");
            Program.Assert(((StackPanel)section.FindName("OmpCallbackPanel")).Visibility == Visibility.Collapsed && Find("OmpLoginButton").IsEnabled,
                "cancel hides callback and releases UI; old completion cannot overwrite it");
            Environment.SetEnvironmentVariable("POPGLOT_FAKE_SCENARIO", null);
            VerifyLanguageSync(window, root);
            VerifyApiEditor(section);
        }
        finally { DirectTests.Restore(); window.Close(); Pump(); }
    }
    private static void VerifyApiEditor(ServicesSection section)
    {
        // The previous OMP login draft is deliberately unresolved: adding a
        // new engine must route through the guard, and an explicit discard
        // is the user's way out before the API catalogue opens.
        section.BeginAddEngineFlow();
        var guard = (FrameworkElement)section.FindName("DraftGuardBar");
        if (guard!.Visibility == Visibility.Visible)
        {
            ((Button)section.FindName("DraftDiscardButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            section.BeginAddEngineFlow();
        }
        Program.Assert(section.PresetsPanel.Visibility == Visibility.Visible && section.CliConnectionsPanel.Visibility == Visibility.Collapsed,
            "resolving the guard must land on the unified custom editor, not the stale connection editor");
        ((Button)section.FindName("CustomPresetButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        ((TextBox)section.FindName("ServiceNameTextBox")).Text = "API edit regression";
        var address = (TextBox)section.FindName("BaseUrlTextBox");
        address.Text = "http://127.0.0.1:11434/v1";
        var model = (ComboBox)section.FindName("TextModelCombo"); model.Text = "saved-model";
        var pendingCatalog = new TaskCompletionSource<ModelCatalogResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        section.ModelCatalogExecutor = (_, _, _) => pendingCatalog.Task;
        ((Button)section.FindName("FetchModelsButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        address.Text = "http://127.0.0.1:1234/v1";
        pendingCatalog.SetResult(new(new[] { new ModelDescriptor("old-host-model", CapabilityState.Unknown, CapabilityState.Unknown, "fixture") },
            new Uri("http://127.0.0.1:11434/v1/models"), 1, "fixture"));
        Until(() => ((Button)section.FindName("FetchModelsButton")).IsEnabled, "stale model request releases its busy state");
        Program.Assert(model.Items.Count == 0 && model.Text == "saved-model", "old-address model results cannot populate the new draft");
        var count = ProfileManager.Load().Profiles.Count;
        var firstSave = section.TrySaveServiceAsync();
        var duplicateSave = section.TrySaveServiceAsync();
        Program.Assert(duplicateSave.IsCompletedSuccessfully && !duplicateSave.Result, "double-save is rejected while the first commit is pending");
        Until(() => firstSave.IsCompleted, "API draft commit completes");
        Program.Assert(firstSave.Result && ProfileManager.Load().Profiles.Count == count + 1, "API save commits once without a successful health test");
        var saved = ProfileManager.Load().Profiles.FirstOrDefault(p => p.Name == "API edit regression");
        Program.Assert(saved is not null, "API draft must save under its display name; profiles=" +
            string.Join(",", ProfileManager.Load().Profiles.Select(p => p.Name)) +
            "; status=" + ((TextBlock)section.FindName("ServiceStatusText"))?.Text);
        typeof(ServicesSection).GetMethod("OpenProfileInEditor", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(section, new object[] { saved!.Id });
        Program.Assert(address.Text == saved.ApiBaseUrl && model.Text == saved.TextModel &&
            ((StackPanel)section.FindName("BaseUrlPanel")).Visibility == Visibility.Visible, "saved API address and model remain editable");
    }

    private static void VerifyLanguageSync(Window host, string root)
    {
        var original = CoreBridge.GetSettings();
        var workbench = new TranslateSection();
        var panel = new TranslationPanelWindow(new Rect(0, 0, 1, 1),
            new HistoryStore(Path.Combine(root, "language-sync-history.json")), () => ShellSettings.Default)
        { Opacity = 0, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            host.Content = workbench;
            panel.Show(); Pump();
            var panelSource = (ComboBox)panel.FindName("SourceLangCombo");
            var panelTarget = (ComboBox)panel.FindName("TargetLangCombo");
            panelSource.SelectedItem = LanguageCatalog.ResolveSource("ja");
            panelTarget.SelectedItem = LanguageCatalog.ResolveTarget("en");
            Until(() => CoreBridge.GetSettings().TargetLanguage == "en" &&
                (workbench.SourceLangCombo.SelectedItem as LanguageOption)?.Tag == "ja" &&
                (workbench.TargetLangCombo.SelectedItem as LanguageOption)?.Tag == "en",
                "floating panel pair must reach the already loaded workbench");
            workbench.TargetLangCombo.SelectedItem = LanguageCatalog.ResolveTarget("zh-CN");
            Until(() => (panelTarget.SelectedItem as LanguageOption)?.Tag == "zh-CN" &&
                CoreBridge.GetSettings().TargetLanguage == "zh-CN",
                "workbench pair must reach the existing floating panel and global quick-search settings");

            // A language change must clear the stored reading as well as the
            // visible box; toggling back to translation cannot resurrect it.
            var reading = (ReadingModeState)typeof(TranslationPanelWindow).GetField("_reading",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(panel)!;
            reading.CaptureTranslation("old result", "old note");
            panelTarget.SelectedItem = LanguageCatalog.ResolveTarget("en");
            Until(() => CoreBridge.GetSettings().TargetLanguage == "en", "new pair persists");
            Program.Assert(reading.TranslationText.Length == 0 && reading.TranslationNote.Length == 0,
                "changing language must invalidate hidden translation and explanation too");
            Console.WriteLine("UI language synchronization and stale-reading regression passed");
        }
        finally
        {
            panel.Close();
            host.Content = null;
            Pump();
            CoreBridge.SaveSettings(original);
        }
    }

    private static void Until(Func<bool> test, string error, Func<string>? detail = null)
    {
        var watch = Stopwatch.StartNew();
        while (!test() && watch.Elapsed < TimeSpan.FromSeconds(15)) { Pump(); Thread.Sleep(10); }
        if (!test()) throw new InvalidOperationException(detail is null ? error : $"{error}: {detail()}");
    }
    private static void Pump()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }
}
