using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Microsoft.Win32;
using PopGlot.Windows.Services;

namespace PopGlot.Windows.Sections;

internal enum GlossaryDuplicatePolicy
{
    Skip,
    Overwrite,
}

internal sealed record GlossaryCsvParseResult(
    bool Ok,
    string Summary,
    string? ErrorDetail,
    IReadOnlyList<GlossaryEntry> ValidEntries,
    int InvalidRowCount,
    int InternalDuplicateCount);

internal sealed class GlossaryRowView : INotifyPropertyChanged
{
    private bool _isEditing;
    private string _editSourceText;
    private string _editTargetText;
    private bool _editKeepOriginal;
    private string _editErrorText = string.Empty;

    public GlossaryRowView(GlossaryEntry entry, bool isEditing)
    {
        Entry = entry;
        _isEditing = isEditing;
        _editSourceText = entry.SourceTerm;
        _editTargetText = entry.TargetTerm;
        _editKeepOriginal = entry.KeepOriginal;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public GlossaryEntry Entry { get; }

    public string SourceTerm => Entry.SourceTerm;
    public string TargetTerm => Entry.TargetTerm;
    public bool KeepOriginal => Entry.KeepOriginal;
    public bool Enabled => Entry.Enabled;
    public string DisplayTargetText => KeepOriginal ? "[保留原文]" : TargetTerm;
    public string ScopeLabel => KeepOriginal ? "保留原文" : "全引擎";

    public double RowOpacity => Enabled ? 1.0 : 0.58;
    public string StatusLabel => Enabled ? "已启用" : "已停用";
    public Visibility DisplayVisibility => _isEditing ? Visibility.Collapsed : Visibility.Visible;
    public Visibility EditVisibility => _isEditing ? Visibility.Visible : Visibility.Collapsed;
    public Visibility KeepOriginalBadgeVisibility => KeepOriginal ? Visibility.Visible : Visibility.Collapsed;
    public Visibility TargetTextVisibility => KeepOriginal ? Visibility.Collapsed : Visibility.Visible;
    public string ToggleAutomationName => $"启用术语 {SourceTerm}";
    public string EditAutomationName => $"编辑术语 {SourceTerm}";
    public string DeleteAutomationName => $"删除术语 {SourceTerm}";

    public string EditSourceText
    {
        get => _editSourceText;
        set
        {
            if (!string.Equals(_editSourceText, value, StringComparison.Ordinal))
            {
                _editSourceText = value;
                EditErrorText = string.Empty;
                OnPropertyChanged();
            }
        }
    }

    public string EditTargetText
    {
        get => _editTargetText;
        set
        {
            if (!string.Equals(_editTargetText, value, StringComparison.Ordinal))
            {
                _editTargetText = value;
                EditErrorText = string.Empty;
                OnPropertyChanged();
            }
        }
    }

    public bool EditKeepOriginal
    {
        get => _editKeepOriginal;
        set
        {
            if (_editKeepOriginal != value)
            {
                _editKeepOriginal = value;
                EditErrorText = string.Empty;
                OnPropertyChanged();
                OnPropertyChanged(nameof(EditTargetEnabled));
                OnPropertyChanged(nameof(EditTargetPlaceholder));
            }
        }
    }

    public bool EditTargetEnabled => !EditKeepOriginal;

    public string EditTargetPlaceholder => EditKeepOriginal ? "保留原文（无需译法）" : "指定译法";

    public string EditErrorText
    {
        get => _editErrorText;
        set
        {
            if (!string.Equals(_editErrorText, value, StringComparison.Ordinal))
            {
                _editErrorText = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(EditErrorVisibility));
            }
        }
    }

    public Visibility EditErrorVisibility =>
        string.IsNullOrWhiteSpace(_editErrorText) ? Visibility.Collapsed : Visibility.Visible;

    public void BeginEdit()
    {
        _editSourceText = Entry.SourceTerm;
        _editTargetText = Entry.TargetTerm;
        _editKeepOriginal = Entry.KeepOriginal;
        _editErrorText = string.Empty;
        _isEditing = true;
        NotifyAllEditState();
    }

    public void CancelEdit()
    {
        _isEditing = false;
        _editErrorText = string.Empty;
        NotifyAllEditState();
    }

    private void NotifyAllEditState()
    {
        OnPropertyChanged(nameof(DisplayVisibility));
        OnPropertyChanged(nameof(EditVisibility));
        OnPropertyChanged(nameof(EditSourceText));
        OnPropertyChanged(nameof(EditTargetText));
        OnPropertyChanged(nameof(EditKeepOriginal));
        OnPropertyChanged(nameof(EditTargetEnabled));
        OnPropertyChanged(nameof(EditTargetPlaceholder));
        OnPropertyChanged(nameof(EditErrorText));
        OnPropertyChanged(nameof(EditErrorVisibility));
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

public partial class LibrarySection
{
    private const int MaxGlossarySourceChars = 200;
    private const int MaxGlossaryTargetChars = 300;
    private const int MaxGlossaryEntries = 5_000;
    private const int MaxGlossaryCsvBytes = 2 * 1024 * 1024;
    private static readonly TimeSpan GlossaryUndoDuration = TimeSpan.FromSeconds(10);
    private static readonly UTF8Encoding StrictUtf8NoBom = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly JsonSerializerOptions GlossaryJsonOptions = new() { WriteIndented = true };

    private IReadOnlyList<GlossaryEntry> _allGlossary = [];
    private readonly ObservableCollection<GlossaryRowView> _glossaryRows = [];
    private string? _editingGlossarySource;
    private GlossaryCsvParseResult? _pendingCsvImport;

    internal void ReloadGlossary()
    {
        try
        {
            _allGlossary = GlossaryStore.Load();
            RebuildGlossaryRows();
            RefreshTabCounts();
            if (_mode == LibraryMode.Glossary)
            {
                ApplyGlossaryFilter();
            }
        }
        catch (Exception ex)
        {
            StatusChanged?.Invoke($"加载术语表失败：{ex.Message}", StatusTone.Error);
        }
    }

    private void RebuildGlossaryRows()
    {
        var query = LibrarySearchBox?.Text?.Trim() ?? string.Empty;
        var filtered = string.IsNullOrEmpty(query)
            ? _allGlossary
            : _allGlossary.Where(g =>
                g.SourceTerm.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                g.TargetTerm.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();

        // Preserve any active row edit object if its original SourceTerm still exists.
        GlossaryRowView? activeEditRow = null;
        if (!string.IsNullOrEmpty(_editingGlossarySource))
        {
            activeEditRow = _glossaryRows.FirstOrDefault(r =>
                string.Equals(r.SourceTerm, _editingGlossarySource, StringComparison.OrdinalIgnoreCase) &&
                r.EditVisibility == Visibility.Visible);
        }

        _glossaryRows.Clear();
        foreach (var entry in filtered)
        {
            if (activeEditRow is not null &&
                string.Equals(entry.SourceTerm, activeEditRow.SourceTerm, StringComparison.OrdinalIgnoreCase))
            {
                _glossaryRows.Add(activeEditRow);
            }
            else
            {
                var isEditing = !string.IsNullOrEmpty(_editingGlossarySource) &&
                                string.Equals(entry.SourceTerm, _editingGlossarySource, StringComparison.OrdinalIgnoreCase);
                _glossaryRows.Add(new GlossaryRowView(entry, isEditing));
            }
        }

        if (GlossaryListBox is not null && !ReferenceEquals(GlossaryListBox.ItemsSource, _glossaryRows))
        {
            GlossaryListBox.ItemsSource = _glossaryRows;
        }
    }

    private void ApplyGlossaryFilter()
    {
        RebuildGlossaryRows();
        RefreshTabCounts();
        var total = _allGlossary.Count;
        var enabledCount = _allGlossary.Count(g => g.Enabled);
        var visible = _glossaryRows.Count;
        var query = LibrarySearchBox?.Text?.Trim() ?? string.Empty;

        if (ClearCurrentButton is not null) ClearCurrentButton.IsEnabled = total > 0;
        if (ExportMenuButton is not null) ExportMenuButton.IsEnabled = total > 0;

        if (GlossaryCountText is not null)
        {
            GlossaryCountText.Text = string.IsNullOrEmpty(query)
                ? $"共 {total} 条 · 已启用 {enabledCount} 条"
                : $"匹配 {visible} / {total} 条";
        }

        if (GlossaryEmptyPanel is not null)
        {
            GlossaryEmptyPanel.Visibility = visible == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        if (GlossaryEmptyTitle is not null && GlossaryEmptyHint is not null)
        {
            if (!string.IsNullOrEmpty(query))
            {
                GlossaryEmptyTitle.Text = "未找到匹配术语";
                GlossaryEmptyHint.Text = "请尝试更换关键词，或清空搜索框查看全部术语";
            }
            else
            {
                GlossaryEmptyTitle.Text = "暂无术语表词条";
                GlossaryEmptyHint.Text = "在上方输入原文术语与指定译法，或点击「导入 CSV」批量导入";
            }
        }
    }

    private void GlossaryNewKeepOriginal_Changed(object sender, RoutedEventArgs e)
    {
        if (GlossaryNewTargetBox is null || GlossaryNewKeepOriginalCheckBox is null) return;
        var keep = GlossaryNewKeepOriginalCheckBox.IsChecked == true;
        GlossaryNewTargetBox.IsEnabled = !keep;
        Ui.SetPlaceholder(GlossaryNewTargetBox, keep ? "保留原文（无需译法）" : "指定译法，如 过期条目");
        HideGlossaryValidation();
    }

    private void GlossaryNewInput_TextChanged(object sender, TextChangedEventArgs e) => HideGlossaryValidation();

    private void GlossaryNewInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            GlossaryAdd_Click(this, new RoutedEventArgs());
        }
    }

    private void GlossaryAdd_Click(object sender, RoutedEventArgs e)
    {
        var source = GlossaryNewSourceBox?.Text ?? string.Empty;
        var target = GlossaryNewTargetBox?.Text ?? string.Empty;
        var keepOriginal = GlossaryNewKeepOriginalCheckBox?.IsChecked == true;

        var error = ValidateGlossaryDraft(
            source,
            target,
            keepOriginal,
            _allGlossary,
            editingOriginalSource: null);
        if (error is not null)
        {
            ShowGlossaryValidation(error);
            if (string.IsNullOrWhiteSpace(source))
            {
                GlossaryNewSourceBox?.Focus();
            }
            else if (!keepOriginal && string.IsNullOrWhiteSpace(target))
            {
                GlossaryNewTargetBox?.Focus();
            }
            return;
        }

        var cleanEntry = new GlossaryEntry(
            SourceTerm: source.Trim(),
            TargetTerm: keepOriginal ? string.Empty : target.Trim(),
            KeepOriginal: keepOriginal,
            Enabled: true);

        try
        {
            _allGlossary = GlossaryStore.Upsert(cleanEntry);
            if (GlossaryNewSourceBox is not null) GlossaryNewSourceBox.Text = string.Empty;
            if (GlossaryNewTargetBox is not null) GlossaryNewTargetBox.Text = string.Empty;
            if (GlossaryNewKeepOriginalCheckBox is not null) GlossaryNewKeepOriginalCheckBox.IsChecked = false;
            HideGlossaryValidation();
            ApplyGlossaryFilter();
            StatusChanged?.Invoke($"已添加术语「{cleanEntry.SourceTerm}」。", StatusTone.Success);
            GlossaryNewSourceBox?.Focus();
        }
        catch (Exception ex)
        {
            ShowGlossaryValidation($"保存术语失败：{ex.Message}");
            StatusChanged?.Invoke($"保存术语失败：{ex.Message}", StatusTone.Error);
        }
    }

    private void GlossaryRowToggle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton { Tag: string sourceTerm } toggle) return;
        var nextEnabled = toggle.IsChecked == true;
        var list = _allGlossary.ToList();
        var index = list.FindIndex(item => string.Equals(item.SourceTerm, sourceTerm, StringComparison.OrdinalIgnoreCase));
        if (index < 0) return;

        list[index] = list[index] with { Enabled = nextEnabled };
        try
        {
            _allGlossary = GlossaryStore.Save(list);
            ApplyGlossaryFilter();
            StatusChanged?.Invoke($"术语「{list[index].SourceTerm}」{(nextEnabled ? "已启用" : "已停用")}。", StatusTone.Info);
        }
        catch (Exception ex)
        {
            StatusChanged?.Invoke($"更新术语状态失败：{ex.Message}", StatusTone.Error);
            ApplyGlossaryFilter();
        }
    }

    private void GlossaryRowEdit_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string sourceTerm }) return;
        _editingGlossarySource = sourceTerm;
        ApplyGlossaryFilter();
        var row = _glossaryRows.FirstOrDefault(r => string.Equals(r.SourceTerm, sourceTerm, StringComparison.OrdinalIgnoreCase));
        row?.BeginEdit();
    }

    private void GlossaryRowCancel_Click(object sender, RoutedEventArgs e)
    {
        _editingGlossarySource = null;
        ApplyGlossaryFilter();
    }

    private void GlossaryEditBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && sender is TextBox { Tag: string sourceTerm })
        {
            e.Handled = true;
            CommitGlossaryRowEdit(sourceTerm);
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            _editingGlossarySource = null;
            ApplyGlossaryFilter();
        }
    }

    private void GlossaryRowSave_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string sourceTerm }) return;
        CommitGlossaryRowEdit(sourceTerm);
    }

    private void CommitGlossaryRowEdit(string originalSourceTerm)
    {
        var row = _glossaryRows.FirstOrDefault(r =>
            string.Equals(r.SourceTerm, originalSourceTerm, StringComparison.OrdinalIgnoreCase));
        if (row is null) return;

        var error = ValidateGlossaryDraft(
            row.EditSourceText,
            row.EditTargetText,
            row.EditKeepOriginal,
            _allGlossary,
            editingOriginalSource: originalSourceTerm);
        if (error is not null)
        {
            row.EditErrorText = error;
            StatusChanged?.Invoke(error, StatusTone.Warning);
            return;
        }

        var list = _allGlossary.ToList();
        var index = list.FindIndex(item =>
            string.Equals(item.SourceTerm, originalSourceTerm, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            _editingGlossarySource = null;
            ApplyGlossaryFilter();
            return;
        }

        var updated = list[index] with
        {
            SourceTerm = row.EditSourceText.Trim(),
            TargetTerm = row.EditKeepOriginal ? string.Empty : row.EditTargetText.Trim(),
            KeepOriginal = row.EditKeepOriginal,
        };
        list[index] = updated;

        try
        {
            _allGlossary = GlossaryStore.Save(list);
            _editingGlossarySource = null;
            ApplyGlossaryFilter();
            StatusChanged?.Invoke($"已更新术语「{updated.SourceTerm}」。", StatusTone.Success);
        }
        catch (Exception ex)
        {
            row.EditErrorText = $"保存失败：{ex.Message}";
            StatusChanged?.Invoke($"保存术语失败：{ex.Message}", StatusTone.Error);
        }
    }

    private void GlossaryRowDelete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string sourceTerm }) return;
        var existing = _allGlossary.FirstOrDefault(item =>
            string.Equals(item.SourceTerm, sourceTerm, StringComparison.OrdinalIgnoreCase));
        if (existing is null) return;

        try
        {
            if (!GlossaryStore.Remove(existing.SourceTerm))
            {
                StatusChanged?.Invoke("未能删除该术语，请重试。", StatusTone.Warning);
                return;
            }
            if (string.Equals(_editingGlossarySource, existing.SourceTerm, StringComparison.OrdinalIgnoreCase))
            {
                _editingGlossarySource = null;
            }
            OfferGlossaryUndo([existing]);
            ReloadGlossary();
            StatusChanged?.Invoke($"已删除术语「{existing.SourceTerm}」。", StatusTone.Info);
        }
        catch (Exception ex)
        {
            StatusChanged?.Invoke($"删除术语失败：{ex.Message}", StatusTone.Error);
        }
    }

    private void ClearGlossaryEntries()
    {
        if (_allGlossary.Count == 0) return;
        var snapshot = _allGlossary.ToList();
        try
        {
            _allGlossary = GlossaryStore.Save([]);
            _editingGlossarySource = null;
            OfferGlossaryUndo(snapshot);
            ApplyGlossaryFilter();
            StatusChanged?.Invoke("术语表已清空。", StatusTone.Info);
        }
        catch (Exception ex)
        {
            StatusChanged?.Invoke($"清空术语表失败：{ex.Message}", StatusTone.Error);
        }
    }

    private void OfferGlossaryUndo(IReadOnlyList<GlossaryEntry> items)
    {
        _glossaryUndoItems = items;
        _glossaryUndoExpiresUtc = DateTime.UtcNow + GlossaryUndoDuration;
        RefreshUndoBar();
        _undoTimer.Start();
    }

    private void UndoGlossaryEntries()
    {
        var items = _glossaryUndoItems;
        _glossaryUndoItems = null;
        _glossaryUndoExpiresUtc = null;
        RefreshUndoBar();
        if (items is null || items.Count == 0)
        {
            StatusChanged?.Invoke("撤销已失效。", StatusTone.Warning);
            return;
        }

        try
        {
            var current = GlossaryStore.Load().ToList();
            var existingKeys = new HashSet<string>(current.Select(x => x.SourceTerm), StringComparer.OrdinalIgnoreCase);
            var restored = 0;
            foreach (var item in items)
            {
                if (existingKeys.Add(item.SourceTerm))
                {
                    current.Add(item);
                    restored++;
                }
            }
            _allGlossary = GlossaryStore.Save(current);
            ApplyGlossaryFilter();
            StatusChanged?.Invoke(
                restored > 0 ? $"已恢复 {restored} 条术语。" : "这些术语已在术语表中。",
                restored > 0 ? StatusTone.Success : StatusTone.Info);
        }
        catch (Exception ex)
        {
            StatusChanged?.Invoke($"恢复术语失败：{ex.Message}", StatusTone.Error);
        }
    }

    internal static string? ValidateGlossaryDraft(
        string? rawSource,
        string? rawTarget,
        bool keepOriginal,
        IReadOnlyList<GlossaryEntry> existing,
        string? editingOriginalSource)
    {
        var source = (rawSource ?? string.Empty).Trim();
        var target = (rawTarget ?? string.Empty).Trim();

        if (string.IsNullOrEmpty(source))
        {
            return "请输入原文术语。";
        }
        if (source.Length > MaxGlossarySourceChars)
        {
            return $"原文术语不能超过 {MaxGlossarySourceChars} 个字符。";
        }
        if (ContainsDisallowedControlChars(source))
        {
            return "原文术语不能包含换行或控制字符。";
        }

        if (!keepOriginal)
        {
            if (string.IsNullOrEmpty(target))
            {
                return "请输入指定译法，或勾选「保留原文」。";
            }
            if (target.Length > MaxGlossaryTargetChars)
            {
                return $"指定译法不能超过 {MaxGlossaryTargetChars} 个字符。";
            }
            if (ContainsDisallowedControlChars(target))
            {
                return "指定译法不能包含换行或控制字符。";
            }
        }

        var collision = existing.Any(item =>
            string.Equals(item.SourceTerm, source, StringComparison.OrdinalIgnoreCase) &&
            (editingOriginalSource is null ||
             !string.Equals(item.SourceTerm, editingOriginalSource, StringComparison.OrdinalIgnoreCase)));

        if (collision)
        {
            return editingOriginalSource is null
                ? $"术语「{source}」已存在，请在下方列表中编辑。"
                : $"术语「{source}」已存在，无法重复命名。";
        }

        if (editingOriginalSource is null && existing.Count >= MaxGlossaryEntries)
        {
            return $"术语表已达 {MaxGlossaryEntries} 条上限，请先导出并清理后再添加。";
        }

        return null;
    }

    private static bool ContainsDisallowedControlChars(string value)
    {
        foreach (var ch in value)
        {
            if (ch is '\r' or '\n' or '\0' || (char.IsControl(ch) && ch != '\t'))
            {
                return true;
            }
        }
        return false;
    }

    private void ShowGlossaryValidation(string message)
    {
        if (GlossaryValidationText is null) return;
        GlossaryValidationText.Text = message;
        GlossaryValidationText.Visibility = Visibility.Visible;
    }

    private void HideGlossaryValidation()
    {
        if (GlossaryValidationText is null) return;
        GlossaryValidationText.Text = string.Empty;
        GlossaryValidationText.Visibility = Visibility.Collapsed;
    }

    private void GlossarySurface_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (GlossaryAddGrid is null || GlossaryNewSourceBox is null || GlossaryNewTargetBox is null ||
            GlossaryNewScopeHost is null || GlossaryAddButton is null)
        {
            return;
        }

        var compact = e.NewSize.Width > 0 && e.NewSize.Width < 560;
        if (compact)
        {
            GlossaryAddTargetCol.Width = new GridLength(0);
            GlossaryAddScopeCol.Width = GridLength.Auto;
            Grid.SetRow(GlossaryNewSourceBox, 0);
            Grid.SetColumn(GlossaryNewSourceBox, 0);
            Grid.SetColumnSpan(GlossaryNewSourceBox, 3);

            Grid.SetRow(GlossaryNewTargetBox, 1);
            Grid.SetColumn(GlossaryNewTargetBox, 0);
            Grid.SetColumnSpan(GlossaryNewTargetBox, 3);
            GlossaryNewTargetBox.Margin = new Thickness(0, 6, 0, 0);

            Grid.SetRow(GlossaryNewScopeHost, 0);
            Grid.SetColumn(GlossaryNewScopeHost, 4);
            Grid.SetRow(GlossaryAddButton, 1);
            Grid.SetColumn(GlossaryAddButton, 4);
            Grid.SetColumnSpan(GlossaryAddButton, 3);
            GlossaryAddButton.Margin = new Thickness(0, 6, 0, 0);
        }
        else
        {
            GlossaryAddTargetCol.Width = new GridLength(1.2, GridUnitType.Star);
            GlossaryAddScopeCol.Width = new GridLength(120);
            Grid.SetRow(GlossaryNewSourceBox, 0);
            Grid.SetColumn(GlossaryNewSourceBox, 0);
            Grid.SetColumnSpan(GlossaryNewSourceBox, 1);

            Grid.SetRow(GlossaryNewTargetBox, 0);
            Grid.SetColumn(GlossaryNewTargetBox, 2);
            Grid.SetColumnSpan(GlossaryNewTargetBox, 1);
            GlossaryNewTargetBox.Margin = new Thickness(0);

            Grid.SetRow(GlossaryNewScopeHost, 0);
            Grid.SetColumn(GlossaryNewScopeHost, 4);
            Grid.SetRow(GlossaryAddButton, 0);
            Grid.SetColumn(GlossaryAddButton, 6);
            Grid.SetColumnSpan(GlossaryAddButton, 1);
            GlossaryAddButton.Margin = new Thickness(0);
        }
    }

    // ================= Safe CSV Export & Import =================

    internal static string BuildGlossaryCsv(IEnumerable<GlossaryEntry> entries)
    {
        var sb = new StringBuilder();
        sb.AppendLine("SourceTerm,TargetTerm,KeepOriginal,Enabled,PopGlotCsvEscaped");
        foreach (var entry in entries)
        {
            sb.Append(GlossaryCsvEscape(entry.SourceTerm, out var sourceEscaped));
            sb.Append(',');
            sb.Append(GlossaryCsvEscape(entry.KeepOriginal ? string.Empty : entry.TargetTerm, out var targetEscaped));
            sb.Append(',');
            sb.Append(entry.KeepOriginal ? "true" : "false");
            sb.Append(',');
            sb.Append(entry.Enabled ? "true" : "false");
            sb.Append(',');
            sb.AppendLine((sourceEscaped, targetEscaped) switch
            {
                (true, true) => "both",
                (true, false) => "source",
                (false, true) => "target",
                _ => string.Empty,
            });
        }
        return sb.ToString();
    }

    private static string GlossaryCsvEscape(string? value, out bool escaped)
    {
        var text = value ?? string.Empty;
        escaped = IsCsvFormulaPrefixed(text);
        var safe = escaped ? "'" + text : text;
        return $"\"{safe.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
    }

    private static bool IsCsvFormulaPrefixed(string text)
    {
        foreach (var ch in text)
        {
            if (char.IsControl(ch) || ch == ' ')
            {
                continue;
            }
            return ch is '=' or '+' or '-' or '@';
        }
        return false;
    }

    private void ExportGlossary(string format)
    {
        try
        {
            var entries = GlossaryStore.Load();
            var (extension, content) = format == "json"
                ? ("json", JsonSerializer.Serialize(entries, GlossaryJsonOptions))
                : ("csv", BuildGlossaryCsv(entries));
            var written = ExportFileWriter.WriteExclusive(
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                "PopGlot_Glossary",
                extension,
                content,
                DateTime.Now);
            ShowExport(written.FullPath);
            StatusChanged?.Invoke("术语表已导出。", StatusTone.Success);
        }
        catch (Exception exception)
        {
            HideExport();
            StatusChanged?.Invoke(ExportFileWriter.DescribeWriteFailure(exception), StatusTone.Error);
        }
    }

    private void ImportGlossaryButton_Click(object sender, RoutedEventArgs e)
    {
        _clearConfirm?.Disarm();
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择术语表 CSV 文件",
            Filter = "CSV 文件 (*.csv)|*.csv|所有文件 (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false,
        };
        if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.FileName))
        {
            return;
        }

        StageGlossaryCsvImportFromFile(dialog.FileName);
    }

    internal GlossaryCsvParseResult StageGlossaryCsvImportFromFile(string filePath)
    {
        GlossaryCsvParseResult parsed;
        try
        {
            using var stream = File.OpenRead(filePath);
            var length = stream.Length;
            if (length == 0)
            {
                parsed = new GlossaryCsvParseResult(false, "CSV 文件为空。", "未修改现有术语表。", [], 0, 0);
            }
            else if (length > MaxGlossaryCsvBytes)
            {
                parsed = new GlossaryCsvParseResult(
                    false,
                    $"CSV 文件超过 {MaxGlossaryCsvBytes / (1024 * 1024)} MiB 上限，已拒绝读取。",
                    "现有术语表及正在编辑的词条均保持不变。",
                    [],
                    0,
                    0);
            }
            else
            {
                var bytes = new byte[(int)length];
                stream.ReadExactly(bytes);
                if (Array.IndexOf(bytes, (byte)0) >= 0)
                {
                    parsed = new GlossaryCsvParseResult(false, "文件包含二进制空字节，不是有效的文本 CSV。", "现有术语表及正在编辑的词条均保持不变。", [], 0, 0);
                }
                else
                {
                    var text = DecodeStrictUtf8WithOptionalBom(bytes);
                    parsed = ParseGlossaryCsv(text);
                }
            }
        }
        catch (DecoderFallbackException)
        {
            parsed = new GlossaryCsvParseResult(false, "CSV 文件不是有效的 UTF-8 编码。", "请将 CSV 另存为 UTF-8 编码后重试；现有术语表未修改。", [], 0, 0);
        }
        catch (FileNotFoundException)
        {
            parsed = new GlossaryCsvParseResult(false, "找不到所选 CSV 文件。", "请确认文件仍然存在。", [], 0, 0);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            parsed = new GlossaryCsvParseResult(false, $"无法读取 CSV 文件：{ex.Message}", "现有术语表及正在编辑的词条均保持不变。", [], 0, 0);
        }

        ShowGlossaryImportPreview(parsed);
        return parsed;
    }

    private static string DecodeStrictUtf8WithOptionalBom(byte[] bytes)
    {
        var offset = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        return StrictUtf8NoBom.GetString(bytes, offset, bytes.Length - offset);
    }

    internal static GlossaryCsvParseResult ParseGlossaryCsv(string csvText)
    {
        if (string.IsNullOrWhiteSpace(csvText))
        {
            return new GlossaryCsvParseResult(false, "CSV 内容为空。", "未修改现有术语表。", [], 0, 0);
        }

        if (!TryParseRfc4180Rows(csvText, out var rawRows, out var syntaxError))
        {
            return new GlossaryCsvParseResult(false, $"CSV 格式无效：{syntaxError}", "现有术语表及正在编辑的词条均保持不变。", [], 0, 0);
        }

        // Remove completely blank trailing/spacer lines
        var nonEmptyRows = rawRows
            .Select((cols, idx) => (LineNumber: idx + 1, Columns: cols))
            .Where(r => r.Columns.Any(c => !string.IsNullOrWhiteSpace(c)))
            .ToList();

        if (nonEmptyRows.Count == 0)
        {
            return new GlossaryCsvParseResult(false, "CSV 未包含任何术语行。", "未修改现有术语表。", [], 0, 0);
        }

        var startRow = 0;
        var srcCol = 0;
        var tgtCol = 1;
        var keepCol = 2;
        var enabledCol = 3;
        var escapedCol = -1;

        if (TryDetectHeaderColumns(nonEmptyRows[0].Columns, out var detected))
        {
            srcCol = detected.SourceCol;
            tgtCol = detected.TargetCol;
            keepCol = detected.KeepCol;
            enabledCol = detected.EnabledCol;
            escapedCol = detected.EscapedCol;
            startRow = 1;
        }

        var entries = new List<GlossaryEntry>();
        var seenInCsv = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var invalidCount = 0;
        var duplicateCount = 0;
        string? firstRowError = null;

        for (var i = startRow; i < nonEmptyRows.Count; i++)
        {
            var (lineNo, cols) = nonEmptyRows[i];
            if (cols.Count < 2 && (keepCol < 0 || keepCol >= cols.Count))
            {
                invalidCount++;
                firstRowError ??= $"第 {lineNo} 行列数不足（至少需要原文与译法两列）。";
                continue;
            }

            var rawSrc = srcCol >= 0 && srcCol < cols.Count ? cols[srcCol] : string.Empty;
            var rawTgt = tgtCol >= 0 && tgtCol < cols.Count ? cols[tgtCol] : string.Empty;
            if (escapedCol >= 0 && escapedCol < cols.Count)
            {
                var escaped = cols[escapedCol].Trim();
                if ((escaped is "source" or "both") && rawSrc.StartsWith('\'') && IsCsvFormulaPrefixed(rawSrc[1..]))
                    rawSrc = rawSrc[1..];
                if ((escaped is "target" or "both") && rawTgt.StartsWith('\'') && IsCsvFormulaPrefixed(rawTgt[1..]))
                    rawTgt = rawTgt[1..];
            }
            var keepOriginal = keepCol >= 0 && keepCol < cols.Count && TryParseBool(cols[keepCol], out var parsedKeep) && parsedKeep;
            var enabled = true;
            if (enabledCol >= 0 && enabledCol < cols.Count && !string.IsNullOrWhiteSpace(cols[enabledCol]))
            {
                if (!TryParseBool(cols[enabledCol], out enabled))
                {
                    invalidCount++;
                    firstRowError ??= $"第 {lineNo} 行启用状态「{cols[enabledCol]}」无法识别（请用 true/false）。";
                    continue;
                }
            }

            var rowError = ValidateGlossaryDraft(rawSrc, rawTgt, keepOriginal, [], editingOriginalSource: null);
            if (rowError is not null)
            {
                invalidCount++;
                firstRowError ??= $"第 {lineNo} 行：{rowError}";
                continue;
            }

            var clean = new GlossaryEntry(
                SourceTerm: rawSrc.Trim(),
                TargetTerm: keepOriginal ? string.Empty : rawTgt.Trim(),
                KeepOriginal: keepOriginal,
                Enabled: enabled);

            if (!seenInCsv.Add(clean.SourceTerm))
            {
                duplicateCount++;
                // Keep latest row in CSV when duplicates appear within the file itself
                var existingIdx = entries.FindIndex(e => string.Equals(e.SourceTerm, clean.SourceTerm, StringComparison.OrdinalIgnoreCase));
                if (existingIdx >= 0) entries[existingIdx] = clean;
                continue;
            }

            entries.Add(clean);
            if (entries.Count >= MaxGlossaryEntries)
            {
                break;
            }
        }

        if (entries.Count == 0)
        {
            return new GlossaryCsvParseResult(
                false,
                "未解析到可导入的有效术语。",
                firstRowError ?? "请检查 CSV 列格式（SourceTerm,TargetTerm,KeepOriginal,Enabled）。",
                [],
                invalidCount,
                duplicateCount);
        }

        var detailParts = new List<string>();
        if (duplicateCount > 0) detailParts.Add($"文件内去重 {duplicateCount} 条");
        if (invalidCount > 0) detailParts.Add($"跳过无效行 {invalidCount} 条（{firstRowError}）");
        return new GlossaryCsvParseResult(
            true,
            $"已解析 {entries.Count} 条有效术语，确认后写入术语表。",
            detailParts.Count > 0 ? string.Join(" · ", detailParts) : null,
            entries,
            invalidCount,
            duplicateCount);
    }

    private static bool TryParseRfc4180Rows(string input, out List<List<string>> rows, out string? error)
    {
        rows = [];
        error = null;
        var currentRow = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;
        var fieldStart = true;

        for (var i = 0; i < input.Length; i++)
        {
            var ch = input[i];
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < input.Length && input[i + 1] == '"')
                    {
                        field.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    field.Append(ch);
                }
            }
            else
            {
                if (ch == '"')
                {
                    if (!fieldStart)
                    {
                        error = $"第 {rows.Count + 1} 行存在未转义引号。";
                        return false;
                    }
                    inQuotes = true;
                    fieldStart = false;
                }
                else if (ch == ',')
                {
                    currentRow.Add(field.ToString());
                    field.Clear();
                    fieldStart = true;
                }
                else if (ch == '\r' || ch == '\n')
                {
                    if (ch == '\r' && i + 1 < input.Length && input[i + 1] == '\n')
                    {
                        i++;
                    }
                    currentRow.Add(field.ToString());
                    rows.Add(currentRow);
                    currentRow = [];
                    field.Clear();
                    fieldStart = true;
                    if (rows.Count > MaxGlossaryEntries + 500)
                    {
                        error = $"行数超过单次导入上限（{MaxGlossaryEntries} 条）。";
                        return false;
                    }
                }
                else
                {
                    field.Append(ch);
                    fieldStart = false;
                }
            }
        }

        if (inQuotes)
        {
            error = $"第 {rows.Count + 1} 行引号未闭合。";
            return false;
        }

        if (field.Length > 0 || currentRow.Count > 0)
        {
            currentRow.Add(field.ToString());
            rows.Add(currentRow);
        }

        return true;
    }

    private static bool TryDetectHeaderColumns(
        IReadOnlyList<string> headerRow,
        out (int SourceCol, int TargetCol, int KeepCol, int EnabledCol, int EscapedCol) map)
    {
        var src = -1;
        var tgt = -1;
        var keep = -1;
        var enabled = -1;
        var escaped = -1;

        for (var i = 0; i < headerRow.Count; i++)
        {
            var h = headerRow[i].Trim().ToLowerInvariant();
            if (h is "sourceterm" or "source" or "src" or "原文" or "原文术语") src = i;
            else if (h is "targetterm" or "target" or "tgt" or "译法" or "指定译法" or "译文") tgt = i;
            else if (h is "keeporiginal" or "keep" or "保留原文") keep = i;
            else if (h is "enabled" or "启用" or "状态") enabled = i;
            else if (h == "popglotcsvescaped") escaped = i;
        }

        if (src >= 0 && tgt >= 0)
        {
            map = (src, tgt, keep, enabled, escaped);
            return true;
        }

        map = (0, 1, 2, 3, -1);
        return false;
    }

    private static bool TryParseBool(string? raw, out bool value)
    {
        var s = (raw ?? string.Empty).Trim().ToLowerInvariant();
        if (s is "true" or "1" or "yes" or "y" or "是" or "启用" or "已启用")
        {
            value = true;
            return true;
        }
        if (s is "false" or "0" or "no" or "n" or "否" or "停用" or "已停用")
        {
            value = false;
            return true;
        }
        value = false;
        return false;
    }

    private void ShowGlossaryImportPreview(GlossaryCsvParseResult parsed)
    {
        _pendingCsvImport = parsed.Ok ? parsed : null;
        if (GlossaryImportBar is null || GlossaryImportSummaryText is null ||
            GlossaryImportDetailText is null || GlossaryImportConfirmButton is null ||
            GlossaryImportPolicyPanel is null || GlossaryImportCancelButton is null)
        {
            return;
        }

        GlossaryImportBar.Visibility = Visibility.Visible;
        if (!parsed.Ok)
        {
            GlossaryImportSummaryText.Text = parsed.Summary;
            GlossaryImportSummaryText.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
            GlossaryImportDetailText.Text = parsed.ErrorDetail ?? string.Empty;
            GlossaryImportDetailText.Visibility = string.IsNullOrWhiteSpace(parsed.ErrorDetail) ? Visibility.Collapsed : Visibility.Visible;
            GlossaryImportConfirmButton.Visibility = Visibility.Collapsed;
            GlossaryImportPolicyPanel.Visibility = Visibility.Collapsed;
            GlossaryImportCancelButton.Content = "关闭";
            StatusChanged?.Invoke(parsed.Summary, StatusTone.Error);
            return;
        }

        GlossaryImportSummaryText.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        GlossaryImportConfirmButton.Visibility = Visibility.Visible;
        GlossaryImportPolicyPanel.Visibility = Visibility.Visible;
        GlossaryImportCancelButton.Content = "取消";
        UpdateGlossaryImportPreviewCounts();
    }

    private void GlossaryImportPolicy_Changed(object sender, RoutedEventArgs e) => UpdateGlossaryImportPreviewCounts();

    private void UpdateGlossaryImportPreviewCounts()
    {
        if (_pendingCsvImport is not { Ok: true } parsed ||
            GlossaryImportSummaryText is null || GlossaryImportDetailText is null)
        {
            return;
        }

        var existingKeys = new HashSet<string>(_allGlossary.Select(g => g.SourceTerm), StringComparer.OrdinalIgnoreCase);
        var duplicatesWithStore = parsed.ValidEntries.Count(e => existingKeys.Contains(e.SourceTerm));
        var newCount = parsed.ValidEntries.Count - duplicatesWithStore;
        var overwrite = GlossaryImportOverwriteRadio?.IsChecked == true;

        GlossaryImportSummaryText.Text = overwrite
            ? $"准备导入 {parsed.ValidEntries.Count} 条术语（新增 {newCount} 条，覆盖 {duplicatesWithStore} 条）。"
            : $"准备导入 {parsed.ValidEntries.Count} 条术语（新增 {newCount} 条，跳过重复 {duplicatesWithStore} 条）。";

        GlossaryImportDetailText.Text = parsed.ErrorDetail ?? string.Empty;
        GlossaryImportDetailText.Visibility = string.IsNullOrWhiteSpace(parsed.ErrorDetail) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void GlossaryImportConfirm_Click(object sender, RoutedEventArgs e)
    {
        if (_pendingCsvImport is not { Ok: true } parsed) return;
        var policy = GlossaryImportOverwriteRadio?.IsChecked == true
            ? GlossaryDuplicatePolicy.Overwrite
            : GlossaryDuplicatePolicy.Skip;

        var (saved, added, updated, skipped) = ApplyGlossaryImport(parsed.ValidEntries, policy);
        if (!saved)
        {
            return;
        }

        _pendingCsvImport = null;
        if (GlossaryImportBar is not null) GlossaryImportBar.Visibility = Visibility.Collapsed;
        StatusChanged?.Invoke(
            $"CSV 导入完成：新增 {added} 条，更新 {updated} 条，跳过 {skipped} 条。",
            StatusTone.Success);
    }

    private void GlossaryImportCancel_Click(object sender, RoutedEventArgs e)
    {
        _pendingCsvImport = null;
        if (GlossaryImportBar is not null) GlossaryImportBar.Visibility = Visibility.Collapsed;
    }

    internal (bool Saved, int Added, int Updated, int Skipped) ApplyGlossaryImport(
        IReadOnlyList<GlossaryEntry> importedEntries,
        GlossaryDuplicatePolicy policy)
    {
        var current = GlossaryStore.Load().ToList();
        var indexBySource = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < current.Count; i++)
        {
            indexBySource[current[i].SourceTerm] = i;
        }

        var added = 0;
        var updated = 0;
        var skipped = 0;

        foreach (var item in importedEntries)
        {
            if (indexBySource.TryGetValue(item.SourceTerm, out var existingIdx))
            {
                if (policy == GlossaryDuplicatePolicy.Overwrite)
                {
                    current[existingIdx] = item;
                    updated++;
                }
                else
                {
                    skipped++;
                }
            }
            else
            {
                if (current.Count >= MaxGlossaryEntries)
                {
                    skipped++;
                    continue;
                }
                indexBySource[item.SourceTerm] = current.Count;
                current.Add(item);
                added++;
            }
        }

        try
        {
            _allGlossary = GlossaryStore.Save(current);
            _editingGlossarySource = null;
            ApplyGlossaryFilter();
            return (true, added, updated, skipped);
        }
        catch (Exception ex)
        {
            StatusChanged?.Invoke($"写入术语表失败：{ex.Message}", StatusTone.Error);
            return (false, 0, 0, 0);
        }
    }
}
