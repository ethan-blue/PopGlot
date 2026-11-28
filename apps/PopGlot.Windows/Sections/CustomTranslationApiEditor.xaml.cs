using System.Windows;
using System.Windows.Controls;
using PopGlot.Windows.Services;

namespace PopGlot.Windows.Sections;

public partial class CustomTranslationApiEditor : System.Windows.Controls.UserControl
{
    private CancellationTokenSource? _testCts;
    private ConfirmButton? _clearKey;
    private string _entryId = "default";
    private bool _isEnabled = true;
    private bool _isNewDraft;
    private bool _loading;
    private CustomTranslationApiOptions? _baseline;

    internal event Action? RouteChanged;
    internal event Action<CustomTranslationApiOptions, bool>? EntrySaved;
    internal event Action<CustomTranslationApiOptions>? DraftChanged;

    /// <summary>Raised when <see cref="IsDirty"/> flips, so the host can guard navigation.</summary>
    internal event Action? DirtyChanged;

    internal string CurrentEntryId => _entryId;
    internal bool IsNewDraft => _isNewDraft;
    internal CustomTranslationApiOptions CurrentDraftSnapshot => ReadDraft();

    /// <summary>
    /// True when the form differs from the loaded/saved entry, or a key was
    /// typed but not saved. The host section folds this into its draft guard
    /// so switching list entries, presets or pages never drops edits silently
    /// (the AI engine editor always had this; the custom API editor did not).
    /// </summary>
    internal bool IsDirty =>
        _baseline is not null &&
        (KeyInput.Password.Length > 0 || !ReadDraft().Equals(_baseline));

    public CustomTranslationApiEditor()
    {
        InitializeComponent();
        var wasDirty = false;
        void Notify()
        {
            if (_loading) return;
            DraftChanged?.Invoke(ReadDraft());
            var now = IsDirty;
            if (now != wasDirty) { wasDirty = now; DirtyChanged?.Invoke(); }
        }
        NameInput.TextChanged += (_, _) => Notify();
        EndpointInput.TextChanged += (_, _) => Notify();
        TemplateInput.TextChanged += (_, _) => Notify();
        ResponseInput.TextChanged += (_, _) => Notify();
        HeaderInput.TextChanged += (_, _) => Notify();
        PrefixInput.TextChanged += (_, _) => Notify();
        KeyInput.PasswordChanged += (_, _) => Notify();
        try
        {
            var initial = CustomTranslationApi.LoadActive();
            var hasSaved = CustomTranslationApi.LoadAll().Count > 0;
            LoadEntry(initial, isNew: !hasSaved && string.IsNullOrWhiteSpace(initial.Endpoint));
        }
        catch
        {
            StatusText.Text = "自定义接口配置无法读取，请重新填写后保存。";
        }
        _clearKey = ConfirmButton.Attach(ClearApiKeyButton, "确认清除？", () =>
        {
            try
            {
                CredentialStore.DeleteApiKey(ReadDraft().CredentialTarget);
                KeyInput.Clear(); StatusText.Text = "已清除当前地址的密钥。";
            }
            catch (Exception ex) { StatusText.Text = SecretRedactor.Redact(ex.Message); }
        });
        Unloaded += (_, _) => { _testCts?.Cancel(); _clearKey?.Disarm(); };
    }

    internal void LoadEntry(CustomTranslationApiOptions entry, bool isNew)
    {
        _isNewDraft = isNew;
        _entryId = isNew || string.IsNullOrWhiteSpace(entry.Id) ? "__new__" : entry.Id;
        _isEnabled = entry.IsEnabled;
        StatusText.Text = string.Empty;
        Fill(entry);
        _clearKey?.Disarm();
        _baseline = ReadDraft();
        DraftChanged?.Invoke(ReadDraft());
        DirtyChanged?.Invoke();
    }

    /// <summary>Re-reads the saved entry (or a fresh draft) and drops every unsaved change.</summary>
    internal void DiscardDraft()
    {
        var saved = _isNewDraft
            ? null
            : CustomTranslationApi.LoadAll().FirstOrDefault(x => string.Equals(x.Id, _entryId, StringComparison.Ordinal));
        LoadEntry(saved ?? new CustomTranslationApiOptions(), isNew: saved is null);
    }

    /// <summary>Saves the current draft without activating it (the draft guard's "save" path).</summary>
    internal void SaveDraft() => Save(false);

    private CustomTranslationApiOptions ReadDraft() => new(
        NameInput.Text.Trim(),
        EndpointInput.Text.Trim(),
        TemplateInput.Text,
        ResponseInput.Text.Trim(),
        HeaderInput.Text.Trim(),
        PrefixInput.Text,
        Id: _isNewDraft ? "__new__" : _entryId,
        IsEnabled: _isEnabled);

    private void Fill(CustomTranslationApiOptions value)
    {
        _loading = true;
        try
        {
            NameInput.Text = value.Name; EndpointInput.Text = value.Endpoint;
            TemplateInput.Text = value.RequestTemplate; ResponseInput.Text = value.ResponsePointer;
            HeaderInput.Text = value.ApiKeyHeader; PrefixInput.Text = value.ApiKeyPrefix;
            KeyInput.Clear();
        }
        finally
        {
            _loading = false;
        }
        DirtyChanged?.Invoke();
    }

    private void ApplyTemplate(CustomTranslationApiOptions template, string message)
    {
        Fill(template with { Id = _isNewDraft ? "__new__" : _entryId, IsEnabled = _isEnabled });
        StatusText.Text = message;
        DraftChanged?.Invoke(ReadDraft());
    }

    private void LibreTemplate_Click(object sender, RoutedEventArgs e)
    {
        var old = ReadDraft();
        ApplyTemplate(new CustomTranslationApiOptions(Endpoint: old.Endpoint),
            "已填 LibreTranslate 模板；请填写自己的服务地址。模板不修改已保存配置。");
    }

    private void DeepLxTemplate_Click(object sender, RoutedEventArgs e)
    {
        var old = ReadDraft();
        ApplyTemplate(CustomTranslationApiPresets.DeepLX(old.Endpoint),
            "已填 DeepLX 模板；语言自动转换为 EN / ZH 等大写代码。特殊地区代码可在模板中配置。");
    }

    private void DeepLApiTemplate_Click(object sender, RoutedEventArgs e)
    {
        ApplyTemplate(CustomTranslationApiPresets.DeepLApi(),
            "已填 DeepL 官方 API 模板，需自己的 API Key；默认自动识别原文。Pro 用户请改为官方 Pro 地址；本按钮不联网、不保存。");
    }

    private void CaiyunTemplate_Click(object sender, RoutedEventArgs e)
    {
        ApplyTemplate(CustomTranslationApiPresets.Caiyun(),
            "已填彩云小译官方 API 模板，需自己的 Token。仅支持服务开通的语言方向；本按钮不联网、不保存。");
    }

    private void Save(bool use)
    {
        try
        {
            var options = ReadDraft();
            var allowLan = OutboundPolicy.TryResolveLiveSettings()?.AllowLanEndpoints ?? false;
            CustomTranslationApi.Validate(options, allowLan);
            string? previousKey = null;
            var hadPreviousKey = false;
            var typedKey = KeyInput.Password;
            var keyWritten = false;
            // An endpoint change never copies another endpoint's stored credential.
            if (!string.IsNullOrWhiteSpace(typedKey))
            {
                previousKey = CredentialStore.LoadApiKey(options.CredentialTarget);
                hadPreviousKey = !string.IsNullOrEmpty(previousKey);
                CredentialStore.SaveApiKey(typedKey, options.CredentialTarget);
                keyWritten = true;
            }
            CustomTranslationApiOptions saved;
            try
            {
                saved = CustomTranslationApi.SaveEntry(options, setActive: use);
            }
            catch
            {
                if (keyWritten)
                {
                    try
                    {
                        if (hadPreviousKey && !string.IsNullOrEmpty(previousKey))
                            CredentialStore.SaveApiKey(previousKey, options.CredentialTarget);
                        else
                            CredentialStore.DeleteApiKey(options.CredentialTarget);
                    }
                    catch { }
                }
                throw;
            }
            _entryId = saved.Id;
            _isEnabled = saved.IsEnabled;
            _isNewDraft = false;
            KeyInput.Clear();
            _baseline = ReadDraft();
            DirtyChanged?.Invoke();
            if (use && !ProfileManager.TrySwitchToCustomTranslationApi(saved.Id, out var error))
            { StatusText.Text = "已保存，未启用：" + error; EntrySaved?.Invoke(saved, false); RouteChanged?.Invoke(); return; }
            if (use)
            {
                _isEnabled = true;
            }
            StatusText.Text = use ? "已保存并设为当前线路。" : "已保存；没有发送测试请求。";
            EntrySaved?.Invoke(saved, use);
            RouteChanged?.Invoke();
        }
        catch (Exception ex) { StatusText.Text = SecretRedactor.Redact(ex.Message); }
    }
    private void Save_Click(object sender, RoutedEventArgs e) => Save(false);
    private void SaveUse_Click(object sender, RoutedEventArgs e) => Save(true);
    private async void Test_Click(object sender, RoutedEventArgs e)
    {
        if (_testCts is not null) { _testCts.Cancel(); return; }
        var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        _testCts = cts;
        TestButton.Content = "取消测试";
        try
        {
            var options = ReadDraft();
            var allowLan = OutboundPolicy.TryResolveLiveSettings()?.AllowLanEndpoints ?? false;
            CustomTranslationApi.Validate(options, allowLan);
            if (!OutboundPolicy.AllowsFreeEngine(CoreBridge.GetSettings(), out var denial, out var authorization))
                throw new InvalidOperationException(denial?.Message);
            StatusText.Text = "正在发送固定测试句（不含你的待译文本）…";
            var key = string.IsNullOrWhiteSpace(KeyInput.Password) ? null : KeyInput.Password;
            var response = await CustomTranslationApi.TranslateAsync("Hello world", "en", "zh", authorization!, cts.Token, options, key);
            StatusText.Text = $"测试返回译文：{response.Result.TranslatedText} · {response.Diagnostics?.ElapsedMs} ms（未保存配置）";
        }
        catch (OperationCanceledException) { StatusText.Text = "测试已取消或超过 30 秒。"; }
        catch (Exception ex) { StatusText.Text = SecretRedactor.Redact(ex.Message); }
        finally { _testCts = null; cts.Dispose(); TestButton.Content = "测试翻译"; }
    }
}
