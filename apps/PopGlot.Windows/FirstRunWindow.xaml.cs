using System.Windows;
using System.Windows.Input;
using PopGlot.Windows.Services;

namespace PopGlot.Windows;

/// <summary>
/// 首次欢迎与基础偏好卡（单页紧凑视图）。
///
/// 全新安装时弹出一次，提供快捷键预览与基础隐私/启动开关；
/// 「设置 → 通用 → 重新显示引导」可随时重新打开查看，按 Esc 或右上角关闭不会覆盖已有设置。
/// </summary>
public partial class FirstRunWindow : Window
{
    private bool _alreadyCompletedOnboarding;
    private readonly string? _hotkeyConflictDetail;

    /// <summary>True when the user asked to jump straight to 引擎配置.</summary>
    internal bool OpenServicesRequested { get; private set; }

    public FirstRunWindow() : this(null)
    {
    }

    internal FirstRunWindow(string? hotkeyConflictDetail = null)
    {
        _hotkeyConflictDetail = hotkeyConflictDetail;
        InitializeComponent();
        ThemeService.ApplyWindowChrome(this);
        MaxHeight = SystemParameters.WorkArea.Height;
        LoadCurrentState();
        Dispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Input,
            new Action(() => FinishButton.Focus()));
    }

    /// <summary>
    /// Esc 关闭、Enter 确认开始使用。按钮和开关自己处理 Enter/Space，
    /// 这里只接住未被控件消费的 Enter。
    /// </summary>
    private void Window_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Handled)
        {
            return;
        }

        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CloseButton_Click(this, new RoutedEventArgs());
            return;
        }

        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None
            && e.OriginalSource is not System.Windows.Controls.Primitives.ButtonBase)
        {
            e.Handled = true;
            Finish_Click(this, new RoutedEventArgs());
        }
    }

    private void LoadCurrentState()
    {
        try
        {
            var shell = ShellSettingsStore.Load();
            _alreadyCompletedOnboarding = shell.HasCompletedOnboarding;
            SelectionShortcutText.Text = shell.SelectionHotkey.DisplayName;
            ScreenshotShortcutText.Text = shell.ScreenshotHotkey.DisplayName;
            QuickSearchShortcutText.Text = shell.QuickSearchHotkey.DisplayName;
            if (shell.HasCompletedOnboarding)
            {
                // 从「设置 → 通用 → 重新显示引导」再次打开：展示已保存的真实选择。
                FreeEngineToggle.IsChecked = shell.FreeEngineConsent != FreeEngineConsent.Denied;
                HistoryToggle.IsChecked = shell.HistoryEnabled;
                StartupToggle.IsChecked = shell.StartWithWindows;
                DiagnosticsToggle.IsChecked = shell.IssueUploadConsent;
                CloseBtn.ToolTip = "关闭";
            }
        }
        catch
        {
            // Keep default onboarding preview if settings cannot be read yet.
        }

        if (!string.IsNullOrWhiteSpace(_hotkeyConflictDetail))
        {
            HotkeyWarningText.Text = $"快捷键冲突：{_hotkeyConflictDetail}，可在「设置 → 快捷键」调整。";
            HotkeyWarningBanner.Visibility = Visibility.Visible;
        }
        else
        {
            HotkeyWarningBanner.Visibility = Visibility.Collapsed;
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_alreadyCompletedOnboarding)
        {
            // 初次使用直接关闭：按当前展示的默认推荐值落盘，以后不再打扰。
            Persist();
        }
        TrySetDialogResult(false);
        Close();
    }

    private void OpenServices_Click(object sender, RoutedEventArgs e)
    {
        OpenServicesRequested = true;
        Persist();
        TrySetDialogResult(true);
        Close();
    }

    private void Finish_Click(object sender, RoutedEventArgs e)
    {
        Persist();
        TrySetDialogResult(true);
        Close();
    }

    private void TrySetDialogResult(bool result)
    {
        try
        {
            DialogResult = result;
        }
        catch (InvalidOperationException)
        {
            // Show()（非模态测试或独立预览）不允许设置 DialogResult。
        }
    }

    /// <summary>
    /// Writes the choices once. Nothing here may throw into a closing window:
    /// a failed write only means the welcome card may appear again.
    /// </summary>
    private void Persist()
    {
        var freeEngine = FreeEngineToggle.IsChecked == true;
        var history = HistoryToggle.IsChecked == true;
        var startup = StartupToggle.IsChecked == true;
        var diagnostics = DiagnosticsToggle.IsChecked == true;

        try
        {
            var hadPersistedFile = File.Exists(StoragePaths.ShellSettings);
            ShellSettingsStore.Update(current => current with
            {
                FreeEngineConsent = freeEngine ? FreeEngineConsent.Allowed : FreeEngineConsent.Denied,
                FreeEngineProvider = (!_alreadyCompletedOnboarding && !hadPersistedFile)
                    ? FreeEngineProvider.Auto
                    : current.FreeEngineProvider,
                HistoryEnabled = history,
                StartWithWindows = startup,
                IssueUploadConsent = diagnostics,
                HasCompletedOnboarding = true,
            });
        }
        catch (Exception)
        {
            // Best-effort: the welcome card simply reappears next launch.
        }

        try
        {
            if (startup)
            {
                StartupRegistration.EnsureRegistered();
            }
            else
            {
                StartupRegistration.RemoveRunEntry();
            }
        }
        catch (Exception)
        {
            // An OS-level startup change must never break closing.
        }
    }
}
