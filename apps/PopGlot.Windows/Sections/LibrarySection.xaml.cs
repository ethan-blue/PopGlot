using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using PopGlot.Windows.Services;

namespace PopGlot.Windows.Sections;

/// <summary>One row of the library list (history record or vocabulary word).</summary>
internal sealed record LibraryRow(
    Guid Id,
    string Title,
    string Detail,
    string Timestamp,
    string FullTimestamp,
    string Kind,
    string LanguagePair,
    string Source,
    string Translation,
    string Explanation,
    IReadOnlyList<string> ProtectedTerms,
    TranslationHistoryEntry? History,
    VocabularyWord? Word)
{
    /// <summary>
    /// List summaries must stay one line. History sources often carry
    /// newlines (OCR output, pasted paragraphs) which a plain TextBlock
    /// happily renders as multiple lines — flatten and trim them here.
    /// </summary>
    // Computed once: the virtualized list binds each of these twice (Text +
    // ToolTip) and MarkdownPresenter.ToPlainText runs regexes per call, which
    // used to repeat on every measure pass while scrolling.
    private string? _titleOneLine;
    private string? _detailOneLine;

    public string TitleOneLine => _titleOneLine ??= OneLine(Title);

    public string EngineName => History?.EngineName ?? string.Empty;

    public Visibility EngineBadgeVisibility => string.IsNullOrWhiteSpace(EngineName)
        ? Visibility.Collapsed
        : Visibility.Visible;

    public string RowBadgeLabel => History is not null
        ? (string.IsNullOrWhiteSpace(History.EngineName) ? History.SourceKind : History.EngineName)
        : "生词";

    public System.Windows.Media.Geometry RowIcon
    {
        get
        {
            var key = History is not null ? ResolveEngineIconKey(History.EngineName) : "IconBookmark";
            return Application.Current?.TryFindResource(key) as System.Windows.Media.Geometry
                ?? Application.Current?.TryFindResource("IconTranslate") as System.Windows.Media.Geometry
                ?? System.Windows.Media.Geometry.Empty;
        }
    }

    public string CompactPairLabel
    {
        get
        {
            var src = History?.SourceLanguage ?? Word?.SourceLanguage ?? "auto";
            var tgt = History?.TargetLanguage ?? Word?.TargetLanguage ?? "zh-CN";
            return $"{ShortLang(src)} → {ShortLang(tgt)}";
        }
    }

    public string RowPrimaryActionLabel => "重开";

    public string RowPrimaryActionTip => "载入工作台 (Enter)";

    private static string ShortLang(string code) => code.ToLowerInvariant() switch
    {
        "auto" => "AUTO",
        "zh-cn" or "zh" => "ZH",
        "zh-tw" => "TW",
        "en" or "en-us" or "en-gb" => "EN",
        "ja" => "JA",
        "ko" => "KO",
        "fr" => "FR",
        "de" => "DE",
        "es" => "ES",
        "ru" => "RU",
        _ => code.Length > 4 ? code[..4].ToUpperInvariant() : code.ToUpperInvariant(),
    };

    private static string ResolveEngineIconKey(string? engineName)
    {
        if (string.IsNullOrWhiteSpace(engineName)) return "IconTranslate";
        if (engineName.Contains("deepseek", StringComparison.OrdinalIgnoreCase)) return "IconBrandDeepSeek";
        if (engineName.Contains("claude", StringComparison.OrdinalIgnoreCase)) return "IconBrandClaude";
        if (engineName.Contains("gemini", StringComparison.OrdinalIgnoreCase)) return "IconBrandGemini";
        if (engineName.Contains("openai", StringComparison.OrdinalIgnoreCase) || engineName.Contains("gpt", StringComparison.OrdinalIgnoreCase)) return "IconBrandOpenAi";
        if (engineName.Contains("ollama", StringComparison.OrdinalIgnoreCase)) return "IconBrandOllama";
        if (engineName.Contains("bing", StringComparison.OrdinalIgnoreCase)) return "IconRouteBing";
        if (engineName.Contains("google", StringComparison.OrdinalIgnoreCase)) return "IconRouteGoogle";
        if (engineName.Contains("youdao", StringComparison.OrdinalIgnoreCase) || engineName.Contains("有道", StringComparison.Ordinal)) return "IconRouteYoudao";
        return "IconProvider";
    }

    // Inline emphasis/code markers are display syntax, not content: a list
    // summary reads "bold detail", never "**bold** detail" or "`pkg`".
    public string DetailOneLine => _detailOneLine ??= OneLine(StripInlineMarkdown(MarkdownPresenter.ToPlainText(Detail)));

    private static string StripInlineMarkdown(string text) =>
        text.Replace("**", string.Empty, StringComparison.Ordinal)
            .Replace("__", string.Empty, StringComparison.Ordinal)
            .Replace("`", string.Empty, StringComparison.Ordinal);

    private static string OneLine(string text)
    {
        var flattened = text.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ');
        while (flattened.Contains("  ", StringComparison.Ordinal))
        {
            flattened = flattened.Replace("  ", " ", StringComparison.Ordinal);
        }
        return flattened.Trim();
    }
}

public partial class LibrarySection : System.Windows.Controls.UserControl
{
    public static readonly DependencyProperty TabCountTextProperty = DependencyProperty.RegisterAttached(
        "TabCountText",
        typeof(string),
        typeof(LibrarySection),
        new PropertyMetadata(string.Empty));

    public static string GetTabCountText(DependencyObject obj) => (string)obj.GetValue(TabCountTextProperty);
    public static void SetTabCountText(DependencyObject obj, string value) => obj.SetValue(TabCountTextProperty, value);

    private enum LibraryMode
    {
        History,
        Vocabulary,
        Glossary,
    }

    private HistoryStore _history = null!;
    private VocabularyStore? _vocabulary;
    private LibraryMode _mode = LibraryMode.History;
    private IReadOnlyList<TranslationHistoryEntry> _allHistory = [];
    private IReadOnlyList<VocabularyWord> _allVocabulary = [];
    private readonly ObservableCollection<LibraryRow> _allRows = [];
    private readonly ICollectionView _rowsView;

    private Guid? _undoTicketId;
    private IReadOnlyList<GlossaryEntry>? _glossaryUndoItems;
    private DateTime? _glossaryUndoExpiresUtc;
    private string? _exportPath;
    private bool _showLibraryDetail;
    private readonly System.Windows.Threading.DispatcherTimer _undoTimer;
    /// <summary>P03: the store revisions whose data the visible rows already
    /// reflect. A refresh whose revision matches rebuilds nothing — identical
    /// data (even identical counts with different content, which the store
    /// bumps on every real mutation) never triggers a redundant rebuild.</summary>
    private long _historyRevisionApplied = -1;
    private long _vocabularyRevisionApplied = -1;

    /// <summary>Raised when the user wants to load an entry into the workbench.</summary>
    internal event Action<string, string, string?, string?, string?, string?>? LoadToTranslate;

    /// <summary>Raised when the section needs to show a status message in the footer.</summary>
    internal event Action<string, StatusTone>? StatusChanged;

    public LibrarySection()
    {
        InitializeComponent();
        _rowsView = CollectionViewSource.GetDefaultView(_allRows);
        _rowsView.Filter = FilterRow;
        LibraryListBox.ItemsSource = _rowsView;
        _undoTimer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1),
        };
        _undoTimer.Tick += (_, _) => RefreshUndoBar();
        // Typing in the search box re-filters the whole ICollectionView; do it
        // after a short pause instead of on every keystroke (and never while an
        // IME is still composing the current candidate).
        _searchDebounce = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(150),
        };
        _searchDebounce.Tick += (_, _) =>
        {
            // An IME composition in progress keeps the filter waiting: the
            // committed text raises one more TextChanged when it lands.
            if (Ui.GetIsComposing(LibrarySearchBox))
            {
                return;
            }
            _searchDebounce.Stop();
            ApplyFilter();
        };
        _clearConfirm = ConfirmButton.Attach(ClearCurrentButton, "确认清空？", ClearCurrent);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        IsVisibleChanged += (_, _) => { if (IsVisible) RefreshHotkeyHints(); };
        RefreshHotkeyHints();
    }
    private readonly System.Windows.Threading.DispatcherTimer _searchDebounce;
    private ConfirmButton _clearConfirm = null!;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        TtsService.SpeakingStateChanged += OnTtsSpeakingStateChanged;
        RefreshHotkeyHints();
        PaintSpeakButtonState(TtsService.IsSpeaking);
        if (ModeGlossary?.IsChecked == true)
        {
            _mode = LibraryMode.Glossary;
            SyncModeChrome();
            ReloadGlossary();
            ApplyFilter();
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        TtsService.SpeakingStateChanged -= OnTtsSpeakingStateChanged;
        _searchDebounce.Stop();
    }

    private void OnTtsSpeakingStateChanged(object? sender, bool isSpeaking)
    {
        Dispatcher.BeginInvoke(() => PaintSpeakButtonState(isSpeaking));
    }

    internal void RefreshHotkeyHints()
    {
        if (DetailPlaceholderHints is not null)
        {
            var speakPart = InterfaceKeys.SpeakHotkey.IsValid
                ? $"{InterfaceKeys.SpeakHotkey.DisplayName} 朗读 · "
                : string.Empty;
            DetailPlaceholderHints.Text = $"方向键切换 · Enter 载入工作台 · {speakPart}Ctrl+Shift+C 复制译文 · Delete 删除";
        }
        PaintSpeakButtonState(TtsService.IsSpeaking);
    }

    private void PaintSpeakButtonState(bool isSpeaking)
    {
        CardSpeakIcon?.SetResourceReference(
            System.Windows.Shapes.Shape.FillProperty,
            isSpeaking ? "AccentBrush" : "TextSecondaryBrush");
        CardSpeakSourceIcon?.SetResourceReference(
            System.Windows.Shapes.Shape.FillProperty,
            isSpeaking ? "AccentBrush" : "TextSecondaryBrush");
        if (CardSpeakText is not null)
        {
            CardSpeakText.Text = isSpeaking ? "停止朗读" : "朗读译文";
        }
        if (CardSpeakButton is not null)
        {
            var action = isSpeaking ? "停止朗读" : "朗读译文";
            CardSpeakButton.ToolTip = InterfaceKeys.SpeakHotkey.IsValid
                ? $"{action} ({InterfaceKeys.SpeakHotkey.DisplayName})"
                : action;
            System.Windows.Automation.AutomationProperties.SetName(
                CardSpeakButton,
                isSpeaking ? "停止朗读" : "朗读译文");
        }
        if (CardSpeakSourceButton is not null)
        {
            CardSpeakSourceButton.ToolTip = isSpeaking ? "停止朗读" : "朗读原文";
            System.Windows.Automation.AutomationProperties.SetName(
                CardSpeakSourceButton,
                isSpeaking ? "停止朗读" : "朗读原文");
        }
    }

    private bool FilterRow(object item)
    {
        if (item is not LibraryRow row)
        {
            return false;
        }
        var query = LibrarySearchBox?.Text?.Trim();
        if (string.IsNullOrEmpty(query))
        {
            return true;
        }
        return row.Source.Contains(query, StringComparison.OrdinalIgnoreCase) ||
               row.Translation.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    internal void Initialize(HistoryStore history, VocabularyStore? vocabulary)
    {
        _history = history;
        _vocabulary = vocabulary;
        _allHistory = history.Load();
        if (vocabulary is not null)
        {
            _allVocabulary = vocabulary.GetAll();
        }
        ReloadGlossary();
        RefreshTabCounts();
    }

    internal void RefreshTabCounts()
    {
        if (ModeHistory is not null) SetTabCountText(ModeHistory, _allHistory.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (ModeVocabulary is not null) SetTabCountText(ModeVocabulary, _allVocabulary.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (ModeGlossary is not null) SetTabCountText(ModeGlossary, _allGlossary.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    // ================= Loading =================

    private bool _corruptHistoryReported;
    private bool _vocabularyLoadReported;

    /// <summary>V04: the real retry entry — visible whenever the vocabulary
    /// file is in a non-Ok load state; retrying commits only a healthy read.</summary>
    internal Button RetryVocabulary => RetryVocabularyButton;

    internal void UpdateVocabularyRetryAffordance()
    {
        if (_vocabulary is null)
        {
            return;
        }
        RetryVocabularyButton.Visibility = _vocabulary.LoadState == Services.VocabularyLoadState.Ok
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private void RetryVocabularyButton_Click(object sender, RoutedEventArgs e)
    {
        _clearConfirm?.Disarm();
        if (_vocabulary is null)
        {
            return;
        }
        var retried = _vocabulary.RetryLoad();
        ReloadVocabulary();
        ApplyFilter();
        UpdateVocabularyRetryAffordance();
        StatusChanged?.Invoke(
            retried
                ? "生词本已重新加载成功。"
                : "生词本重试仍未成功；现有列表内容保持不变。",
            retried ? StatusTone.Success : StatusTone.Warning);
    }

    internal void ReloadHistory()
    {
        try
        {
            // P03: converge on the store revision — an unchanged revision
            // (no add/remove/clear/rollback since the last applied refresh)
            // means the visible rows are already current.
            var revision = _history.Revision;
            if (revision != _historyRevisionApplied)
            {
                _allHistory = _history.Load();
                _historyRevisionApplied = revision;
                RefreshTabCounts();
                if (_mode == LibraryMode.History)
                {
                    SyncCurrentRows();
                    ApplyFilter();
                }
            }
            // A quarantined history file is user data we refuse to destroy:
            // say so once, with the backup name, instead of silently showing
            // an empty list.
            if (!_corruptHistoryReported && _history.LastQuarantinePath is { } backup)
            {
                _corruptHistoryReported = true;
                StatusChanged?.Invoke(
                    $"历史记录文件损坏，已备份为 {System.IO.Path.GetFileName(backup)}，原文件未被删除。",
                    StatusTone.Warning);
            }
        }
        catch (Exception exception)
        {
            StatusChanged?.Invoke($"加载历史记录失败：{exception.Message}", StatusTone.Error);
        }
    }

    internal void ReloadVocabulary()
    {
        if (_vocabulary is null) return;
        try
        {
            // P03: same revision convergence as history; a failed retry that
            // changed no data rebuilds nothing.
            var revision = _vocabulary.Revision;
            if (revision != _vocabularyRevisionApplied)
            {
                _allVocabulary = _vocabulary.GetAll();
                _vocabularyRevisionApplied = revision;
                RefreshTabCounts();
                if (_mode == LibraryMode.Vocabulary)
                {
                    SyncCurrentRows();
                    ApplyFilter();
                }
            }
            // C02: an unreadable wordbook is protected, not silently emptied —
            // say so once, with where the file lives, instead of a bare list.
            UpdateVocabularyRetryAffordance();
            if (!_vocabularyLoadReported && _vocabulary.LoadState is not Services.VocabularyLoadState.Ok)
            {
                _vocabularyLoadReported = true;
                StatusChanged?.Invoke(_vocabulary.LoadState switch
                {
                    Services.VocabularyLoadState.TooLarge =>
                        $"生词本文件超过 32MiB 上限，未加载，已进入只读保护；原文件保留在 {StoragePaths.CoreConfigDirectory}。",
                    Services.VocabularyLoadState.Locked =>
                        $"生词本文件被其他程序占用，未加载，已进入只读保护；原文件保留在 {StoragePaths.CoreConfigDirectory}。",
                    Services.VocabularyLoadState.NoAccess =>
                        $"生词本文件没有读取权限，未加载，已进入只读保护；原文件保留在 {StoragePaths.CoreConfigDirectory}。",
                    _ =>
                        $"生词本文件已损坏并隔离备份，当前从空白开始；原文件保留在 {StoragePaths.CoreConfigDirectory}。",
                }, StatusTone.Warning);
            }
        }
        catch (Exception exception)
        {
            StatusChanged?.Invoke($"加载生词本失败：{exception.Message}", StatusTone.Error);
        }
    }

    // ================= List / filter =================

    private void Mode_Checked(object sender, RoutedEventArgs e)
    {
        _clearConfirm?.Disarm();
        if (_rowsView is null || _clearConfirm is null || !IsInitialized)
        {
            return;
        }
        _mode = ModeGlossary?.IsChecked == true
            ? LibraryMode.Glossary
            : ModeVocabulary.IsChecked == true
                ? LibraryMode.Vocabulary
                : LibraryMode.History;
        SyncModeChrome();
        RefreshUndoBar();
        if (_mode == LibraryMode.Glossary)
        {
            ReloadGlossary();
            ApplyFilter();
            return;
        }
        if (_mode == LibraryMode.Vocabulary)
        {
            if (_vocabulary is not null)
            {
                ReloadVocabulary();
            }
        }
        else if (_history is not null)
        {
            ReloadHistory();
        }
        SyncCurrentRows();
        ApplyFilter();
        SelectLatestRowOrNothing();
    }

    private void SyncModeChrome()
    {
        var isGlossary = _mode == LibraryMode.Glossary;
        if (LibrarySplitGrid is not null)
        {
            LibrarySplitGrid.Visibility = isGlossary ? Visibility.Collapsed : Visibility.Visible;
        }
        if (GlossarySurface is not null)
        {
            GlossarySurface.Visibility = isGlossary ? Visibility.Visible : Visibility.Collapsed;
        }
        if (ImportGlossaryButton is not null)
        {
            ImportGlossaryButton.Visibility = isGlossary ? Visibility.Visible : Visibility.Collapsed;
        }
        if (GlossaryImportBar is not null && !isGlossary)
        {
            GlossaryImportBar.Visibility = Visibility.Collapsed;
        }
        if (RetryVocabularyButton is not null && isGlossary)
        {
            RetryVocabularyButton.Visibility = Visibility.Collapsed;
        }
        if (LibrarySearchBox is not null)
        {
            Ui.SetPlaceholder(LibrarySearchBox, isGlossary ? "搜索术语原文或译法…" : "筛选词条、释义或译文…");
        }
        if (ListHeaderCol1 is not null && ListHeaderCol2 is not null && ListHeaderCol3 is not null)
        {
            if (_mode == LibraryMode.Vocabulary)
            {
                ListHeaderCol1.Text = "来源";
                ListHeaderCol2.Text = "词条";
                ListHeaderCol3.Text = "核心释义";
            }
            else
            {
                ListHeaderCol1.Text = "引擎";
                ListHeaderCol2.Text = "原文";
                ListHeaderCol3.Text = "译文";
            }
        }
    }

    private void SyncCurrentRows()
    {
        var targetRows = _mode == LibraryMode.History
            ? _allHistory.Select(BuildHistoryRow).ToList()
            : _allVocabulary.Select(BuildVocabularyRow).ToList();

        if (_allRows.Count == targetRows.Count &&
            _allRows.Zip(targetRows).All(p => p.First.Id == p.Second.Id && p.First.Timestamp == p.Second.Timestamp))
        {
            return;
        }

        _allRows.Clear();
        foreach (var r in targetRows)
        {
            _allRows.Add(r);
        }
    }

    private static LibraryRow BuildHistoryRow(TranslationHistoryEntry entry) => new(
        entry.Id,
        entry.Source,
        entry.Translation,
        entry.CreatedAt.ToLocalTime().ToString("MM-dd HH:mm", System.Globalization.CultureInfo.CurrentCulture),
        entry.CreatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.CurrentCulture),
        entry.SourceKind,
        $"{LanguageCatalog.DisplayName(entry.SourceLanguage)} → {LanguageCatalog.DisplayName(entry.TargetLanguage)}",
        entry.Source,
        entry.Translation,
        entry.Explanation,
        entry.ProtectedTerms ?? [],
        entry,
        null);

    private static LibraryRow BuildVocabularyRow(VocabularyWord word) => new(
        word.Id,
        word.Word,
        word.Translation,
        word.CreatedAt.ToLocalTime().ToString("MM-dd HH:mm", System.Globalization.CultureInfo.CurrentCulture),
        word.CreatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.CurrentCulture),
        "生词",
        word.Phonetic is { Length: > 0 } phonetic
            ? $"{phonetic} · {LanguageCatalog.DisplayName(word.SourceLanguage)} → {LanguageCatalog.DisplayName(word.TargetLanguage)}"
            : $"{LanguageCatalog.DisplayName(word.SourceLanguage)} → {LanguageCatalog.DisplayName(word.TargetLanguage)}",
        word.Word,
        word.Translation,
        word.Explanation,
        [],
        null,
        word);

    private void ApplyFilter()
    {
        if (_mode == LibraryMode.Glossary)
        {
            ApplyGlossaryFilter();
            return;
        }
        _rowsView.Refresh();
        var query = LibrarySearchBox?.Text?.Trim() ?? string.Empty;
        var visibleCount = _rowsView.Cast<LibraryRow>().Count();
        var totalCount = _mode == LibraryMode.History ? _allHistory.Count : _allVocabulary.Count;

        // These commands act on the whole selected collection, not the filter.
        ClearCurrentButton.IsEnabled = totalCount > 0;
        ExportMenuButton.IsEnabled = totalCount > 0;

        LibraryEmptyText.Visibility = visibleCount == 0 ? Visibility.Visible : Visibility.Collapsed;
        LibraryCountText.Text = string.IsNullOrEmpty(query)
            ? (_mode == LibraryMode.History
                ? $"{_allHistory.Count} 条记录"
                : $"{_allVocabulary.Count} 个生词")
            : $"匹配 {visibleCount} / {totalCount}";

        if (!string.IsNullOrEmpty(query))
        {
            InlineRetryVocabularyButton.Visibility = Visibility.Collapsed;
            LibraryEmptyTitle.Text = "未找到匹配结果";
            LibraryEmptyTitle.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            LibraryEmptyHint.Text = "请尝试更换关键词";
        }
        else if (_mode == LibraryMode.History)
        {
            InlineRetryVocabularyButton.Visibility = Visibility.Collapsed;
            LibraryEmptyTitle.Text = "暂无历史记录";
            LibraryEmptyTitle.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            LibraryEmptyHint.Text = "划词、截图或工作台输入后自动保存";
        }
        else if (_vocabulary is not null && _vocabulary.LoadState != Services.VocabularyLoadState.Ok)
        {
            InlineRetryVocabularyButton.Visibility = Visibility.Visible;
            LibraryEmptyTitle.Text = "生词本加载受阻";
            LibraryEmptyTitle.SetResourceReference(TextBlock.ForegroundProperty, "WarningBrush");
            LibraryEmptyHint.Text = _vocabulary.LoadState switch
            {
                Services.VocabularyLoadState.TooLarge => "生词本文件超过 32MiB 上限，已进入只读保护模式。",
                Services.VocabularyLoadState.Locked => "生词本文件被其他程序占用，已进入只读保护模式。",
                Services.VocabularyLoadState.NoAccess => "生词本文件没有读取权限，已进入只读保护模式。",
                _ => "生词本文件损坏并已隔离备份，当前无法写入。",
            };
        }
        else
        {
            InlineRetryVocabularyButton.Visibility = Visibility.Collapsed;
            LibraryEmptyTitle.Text = "生词本还是空的";
            LibraryEmptyTitle.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            LibraryEmptyHint.Text = "在浮窗或查词栏点击「收藏」";
        }
    }

    private void LibrarySearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        _searchDebounce.Stop();
        _searchDebounce.Start();
    }

    // ================= Detail pane =================

    private LibraryRow? SelectedRow() => LibraryListBox.SelectedItem as LibraryRow;

    private void LibraryList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SelectedRow() is { } row)
        {
            ShowDetail(row);
            ApplyLibraryLayout();
        }
        else
        {
            _showLibraryDetail = false;
            DetailPlaceholder.Visibility = Visibility.Visible;
            DetailScroll.Visibility = Visibility.Collapsed;
            ApplyLibraryLayout();
        }
    }

    private void ShowDetail(LibraryRow row)
    {
        DetailPlaceholder.Visibility = Visibility.Collapsed;
        DetailScroll.Visibility = Visibility.Visible;
        DetailContent.ScrollToTop();

        DetailKind.Text = $"{row.Kind} · {row.FullTimestamp}";
        DetailLanguagePair.Text = row.LanguagePair;
        DetailEngineText.Text = row.EngineName;
        DetailEngineDivider.Visibility = row.EngineBadgeVisibility;
        DetailEngineRow.Visibility = row.EngineBadgeVisibility;
        DetailSource.Text = row.Source;
        try
        {
            MarkdownPresenter.RenderToFlowDocument(DetailTranslation.Document, row.Translation,
                Application.Current?.Resources ?? Resources);
        }
        catch
        {
            DetailTranslation.Document.Blocks.Clear();
            DetailTranslation.Document.Blocks.Add(new System.Windows.Documents.Paragraph(
                new System.Windows.Documents.Run(row.Translation)));
        }
        DetailExplanation.Text = row.Explanation;
        var explanationVisible = string.IsNullOrWhiteSpace(row.Explanation)
            ? Visibility.Collapsed
            : Visibility.Visible;
        DetailExplanation.Visibility = explanationVisible;
        DetailExplanationHeader.Visibility = explanationVisible;
        DetailTermsList.ItemsSource = row.ProtectedTerms.Distinct().ToArray();
        DetailTermsList.Visibility = row.ProtectedTerms.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void LibraryList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && Keyboard.Modifiers == ModifierKeys.None)
        {
            e.Handled = true;
            ShowLibraryDetails_Click(sender, e);
        }
        else if (e.Key == Key.Enter)
        {
            e.Handled = true;
            if (SelectedRow() is { } row)
            {
                LoadRow(row);
            }
        }
        else if (e.Key == Key.Delete)
        {
            e.Handled = true;
            if (SelectedRow() is { } row)
            {
                DeleteRowNow(row);
            }
        }
        else if (InterfaceKeys.Resolve(InterfaceKeys.Normalize(e), Keyboard.Modifiers) == InterfaceAction.Speak)
        {
            e.Handled = true;
            CardSpeak_Click(this, new RoutedEventArgs());
        }
        else if (e.Key == Key.C && (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            e.Handled = true;
            CardCopy_Click(this, new RoutedEventArgs());
        }
    }

    /// <summary>根级快捷键：焦点在详情或操作栏时 Ctrl+Shift+C / 朗读快捷键仍然生效。</summary>
    private void Section_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (HandleSectionShortcut(InterfaceKeys.Normalize(e), Keyboard.Modifiers)) e.Handled = true;
    }

    internal bool HandleSectionShortcut(System.Windows.Input.Key key, ModifierKeys modifiers)
    {
        if (_mode == LibraryMode.Glossary)
        {
            return false;
        }
        if (key == System.Windows.Input.Key.C && (modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            CardCopy_Click(this, new RoutedEventArgs());
            return true;
        }
        if (InterfaceKeys.Resolve(key, modifiers) == InterfaceAction.Speak)
        {
            CardSpeak_Click(this, new RoutedEventArgs());
            return true;
        }
        return false;
    }
    // ================= Detail actions =================

    private void CardSpeakSource_Click(object sender, RoutedEventArgs e)
    {
        if (TtsService.IsSpeaking)
        {
            TtsService.Stop();
            return;
        }
        if (SelectedRow() is { } row)
        {
            TtsService.Speak(
                row.Source,
                row.History?.SourceLanguage ?? row.Word?.SourceLanguage ?? "auto");
        }
    }

    private void CardSpeak_Click(object sender, RoutedEventArgs e)
    {
        if (TtsService.IsSpeaking)
        {
            TtsService.Stop();
            return;
        }
        if (SelectedRow() is { } row)
        {
            TtsService.Speak(
                MarkdownPresenter.ToPlainText(row.Translation),
                row.History?.TargetLanguage ?? row.Word?.TargetLanguage ?? "zh-CN");
        }
    }

    private async void CardCopy_Click(object sender, RoutedEventArgs e)
    {
        // Same shared formatter as the translate surfaces: the stored raw
        // text leaves as the agreed plain text, not damaged or raw markup.
        if (SelectedRow() is { } row &&
            await Helpers.CopyToClipboardAsync(MarkdownPresenter.ToPlainText(row.Translation, preserveListStructure: true)))
        {
            StatusChanged?.Invoke("已复制译文。", StatusTone.Info);
        }
        else if (SelectedRow() is not null)
        {
            StatusChanged?.Invoke("复制失败，剪贴板被占用", StatusTone.Error);
        }
    }

    private async void CardCopySource_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedRow() is { } row && await Helpers.CopyToClipboardAsync(row.Source))
        {
            StatusChanged?.Invoke("已复制原文。", StatusTone.Info);
        }
        else if (SelectedRow() is not null)
        {
            StatusChanged?.Invoke("复制失败，剪贴板被占用", StatusTone.Error);
        }
    }

    private async void CardCopyExplanation_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedRow() is not { Explanation: { Length: > 0 } explanation }) return;
        if (await Helpers.CopyToClipboardAsync(explanation))
        {
            StatusChanged?.Invoke("已复制解释。", StatusTone.Info);
        }
        else
        {
            StatusChanged?.Invoke("复制失败，剪贴板被占用", StatusTone.Error);
        }
    }

    private async void DetailTermChip_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as System.Windows.Controls.Button)?.Content is not string term ||
            string.IsNullOrWhiteSpace(term)) return;
        if (await Helpers.CopyToClipboardAsync(term))
        {
            StatusChanged?.Invoke("已复制术语。", StatusTone.Info);
        }
        else
        {
            StatusChanged?.Invoke("复制失败，剪贴板被占用", StatusTone.Error);
        }
    }

    private void CardLoad_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedRow() is { } row)
        {
            LoadRow(row);
        }
    }

    private void CardDelete_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedRow() is { } row)
        {
            DeleteRowNow(row);
        }
    }

    private void RowPrimaryAction_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is System.Windows.Controls.Button { Tag: LibraryRow row })
        {
            LibraryListBox.SelectedItem = row;
            LoadRow(row);
        }
    }

    private void RowDeleteAction_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is System.Windows.Controls.Button { Tag: LibraryRow row })
        {
            LibraryListBox.SelectedItem = row;
            DeleteRowNow(row);
        }
    }

    private void DeleteRowNow(LibraryRow row)
    {
        var currentIndex = LibraryListBox.SelectedIndex;
        if (_mode == LibraryMode.History)
        {
            if (!_history.TryRemove(row.Id, out var removed) || removed is null)
            {
                StatusChanged?.Invoke("没有删除。请确认历史文件可写后重试。", StatusTone.Error);
                return;
            }

            var ticket = LibraryUndoJournal.OfferHistory([removed], DateTime.UtcNow);
            ShowUndo(ticket, "已删除 1 条历史。");
            ReloadHistory();
            SelectAdjacentAfterDelete(currentIndex);
            StatusChanged?.Invoke("已删除该条记录。", StatusTone.Info);
        }
        else if (_vocabulary is not null)
        {
            if (!_vocabulary.TryTake(row.Id, out var removed) || removed is null)
            {
                StatusChanged?.Invoke("没有删除。请确认生词本文件可写后重试。", StatusTone.Error);
                return;
            }

            var ticket = LibraryUndoJournal.OfferVocabulary([removed], DateTime.UtcNow);
            ShowUndo(ticket, "已删除 1 条生词。");
            ReloadVocabulary();
            SelectAdjacentAfterDelete(currentIndex);
            StatusChanged?.Invoke("已从生词本移除该词条。", StatusTone.Info);
        }
    }

    private void SelectAdjacentAfterDelete(int previousIndex)
    {
        if (LibraryListBox.Items.Count == 0)
        {
            LibraryListBox.SelectedIndex = -1;
            return;
        }
        var nextIndex = Math.Clamp(previousIndex, 0, LibraryListBox.Items.Count - 1);
        LibraryListBox.SelectedIndex = nextIndex;
    }

    /// <summary>
    /// 进入资料库（或切换历史/生词）且有数据时自动选中最新一条 — 两个
    /// 数据源都按时间倒序，索引 0 即最新。空仓或已有选中时不动，占位
    /// 提示与用户当前的浏览位置都不会被打扰。
    /// </summary>
    internal void SelectLatestRowOrNothing()
    {
        if (LibraryListBox.Items.Count == 0 || LibraryListBox.SelectedIndex >= 0)
        {
            return;
        }
        LibraryListBox.SelectedIndex = 0;
        LibraryListBox.ScrollIntoView(LibraryListBox.SelectedItem);
    }

    private void LoadRow(LibraryRow row) =>
        LoadToTranslate?.Invoke(
            row.Source, row.Translation, row.Explanation,
            row.History?.SourceLanguage ?? row.Word?.SourceLanguage,
            row.History?.TargetLanguage ?? row.Word?.TargetLanguage,
            _mode == LibraryMode.History ? "历史记录" : "生词本");

    private void LibraryList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source &&
            System.Windows.Controls.ItemsControl.ContainerFromElement(LibraryListBox, source) is System.Windows.Controls.ListBoxItem &&
            SelectedRow() is { } row)
        {
            LoadRow(row);
        }
    }

    // ================= Export & clear =================

    // 清空走两步确认（构造函数里 ConfirmButton.Attach 接管点击）。

    private void ExportMenuButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = new System.Windows.Controls.ContextMenu();
        if (_mode == LibraryMode.Glossary)
        {
            menu.Items.Add(MakeMenuItem("导出为 CSV", (_, _) => ExportGlossary("csv")));
            menu.Items.Add(MakeMenuItem("导出为 JSON", (_, _) => ExportGlossary("json")));
        }
        else if (_mode == LibraryMode.History)
        {
            menu.Items.Add(MakeMenuItem("导出为 CSV", (_, _) => ExportHistory("csv")));
            menu.Items.Add(MakeMenuItem("导出为 Markdown", (_, _) => ExportHistory("md")));
        }
        else
        {
            menu.Items.Add(MakeMenuItem("导出 Anki 牌组 (.tsv)", (_, _) => ExportVocabulary("anki")));
            menu.Items.Add(MakeMenuItem("导出为 CSV", (_, _) => ExportVocabulary("csv")));
            menu.Items.Add(MakeMenuItem("导出为 Markdown", (_, _) => ExportVocabulary("md")));
        }
        menu.PlacementTarget = ExportMenuButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.HorizontalOffset = -10;
        menu.VerticalOffset = -2;
        menu.IsOpen = true;
    }

    private static System.Windows.Controls.MenuItem MakeMenuItem(string header, RoutedEventHandler onClick)
    {
        var item = new System.Windows.Controls.MenuItem { Header = header };
        item.Click += onClick;
        return item;
    }

    private void ExportHistory(string format)
    {
        try
        {
            var content = format == "csv" ? _history.ExportToCsv() : _history.ExportToMarkdown();
            var written = ExportFileWriter.WriteExclusive(
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                "PopGlot_History",
                format,
                content,
                DateTime.Now);
            ShowExport(written.FullPath);
            StatusChanged?.Invoke("已导出。", StatusTone.Success);
        }
        catch (Exception exception)
        {
            HideExport();
            StatusChanged?.Invoke(ExportFileWriter.DescribeWriteFailure(exception), StatusTone.Error);
        }
    }

    private void ExportVocabulary(string format)
    {
        if (_vocabulary is null)
        {
            return;
        }

        try
        {
            var (stem, extension, content) = format switch
            {
                "anki" => ("PopGlot_Anki_Export", "tsv", _vocabulary.ExportToAnkiTsv()),
                "md" => ("PopGlot_Vocabulary", "md", _vocabulary.ExportToMarkdown()),
                _ => ("PopGlot_Vocabulary", "csv", _vocabulary.ExportToCsv()),
            };
            var written = ExportFileWriter.WriteExclusive(
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                stem,
                extension,
                content,
                DateTime.Now);
            ShowExport(written.FullPath);
            StatusChanged?.Invoke("已导出。", StatusTone.Success);
        }
        catch (Exception exception)
        {
            HideExport();
            StatusChanged?.Invoke(ExportFileWriter.DescribeWriteFailure(exception), StatusTone.Error);
        }
    }

    private void ClearCurrent()
    {
        if (_mode == LibraryMode.Glossary)
        {
            ClearGlossaryEntries();
            return;
        }
        if (_mode == LibraryMode.History)
        {
            if (!_history.TryClear(out var removed))
            {
                StatusChanged?.Invoke("清空历史失败。请确认文件可写后重试。", StatusTone.Error);
                return;
            }

            if (removed.Count > 0)
            {
                var ticket = LibraryUndoJournal.OfferHistory(removed, DateTime.UtcNow);
                ShowUndo(ticket, $"已清空 {removed.Count} 条历史。");
            }

            StatusChanged?.Invoke("历史记录已清空。", StatusTone.Info);
            ReloadHistory();
        }
        else if (_vocabulary is not null)
        {
            if (!_vocabulary.TryClear(out var removed))
            {
                StatusChanged?.Invoke("清空生词本失败。请确认文件可写后重试。", StatusTone.Error);
                return;
            }

            if (removed.Count > 0)
            {
                var ticket = LibraryUndoJournal.OfferVocabulary(removed, DateTime.UtcNow);
                ShowUndo(ticket, $"已清空 {removed.Count} 条生词。");
            }

            StatusChanged?.Invoke("生词本已清空。", StatusTone.Info);
            ReloadVocabulary();
        }
    }

    private void ShowUndo(LibraryUndoTicket ticket, string text)
    {
        _undoTicketId = ticket.Id;
        LibraryUndoText.Text = text;
        LibraryUndoBar.Visibility = Visibility.Visible;
        _undoTimer.Start();
    }

    private void RefreshUndoBar()
    {
        if (LibraryUndoBar is null)
        {
            return;
        }

        if (_mode == LibraryMode.Glossary)
        {
            if (_glossaryUndoItems is { Count: > 0 } &&
                _glossaryUndoExpiresUtc is { } expires &&
                DateTime.UtcNow <= expires)
            {
                LibraryUndoText.Text = _glossaryUndoItems.Count == 1
                    ? "已删除 1 条术语。"
                    : $"已清空 {_glossaryUndoItems.Count} 条术语。";
                LibraryUndoBar.Visibility = Visibility.Visible;
            }
            else
            {
                _glossaryUndoItems = null;
                _glossaryUndoExpiresUtc = null;
                LibraryUndoBar.Visibility = Visibility.Collapsed;
                if (_undoTicketId is null)
                {
                    _undoTimer.Stop();
                }
            }
            return;
        }

        var current = _undoTicketId is { } id
            ? LibraryUndoJournal.Current(DateTime.UtcNow)
            : null;
        var stale = current is null || _undoTicketId != current.Id;
        var foreignMode = current is not null &&
            (current.Surface == LibrarySurface.History) != (_mode == LibraryMode.History);
        if (stale)
        {
            _undoTicketId = null;
            LibraryUndoBar.Visibility = Visibility.Collapsed;
            if (_glossaryUndoItems is null)
            {
                _undoTimer.Stop();
            }
        }
        else if (foreignMode)
        {
            LibraryUndoBar.Visibility = Visibility.Collapsed;
        }
        else
        {
            LibraryUndoBar.Visibility = Visibility.Visible;
        }
    }

    private void LibraryUndo_Click(object sender, RoutedEventArgs e)
    {
        if (_mode == LibraryMode.Glossary)
        {
            UndoGlossaryEntries();
            return;
        }
        if (_undoTicketId is not { } id)
        {
            RefreshUndoBar();
            return;
        }

        var ticket = LibraryUndoJournal.Take(id, DateTime.UtcNow);
        RefreshUndoBar();
        if (ticket is null)
        {
            StatusChanged?.Invoke("撤销已失效。", StatusTone.Warning);
            return;
        }

        if (ticket.Surface == LibrarySurface.History)
        {
            if (!_history.InsertMissing(ticket.HistoryItems, out var inserted, out var remaining))
            {
                var again = LibraryUndoJournal.OfferHistory(ticket.HistoryItems, DateTime.UtcNow);
                ShowUndo(again, "撤销没有写回。");
                StatusChanged?.Invoke("撤销没有写回。请确认历史文件可写后重试。", StatusTone.Error);
                return;
            }
            if (remaining.Count > 0)
            {
                ReloadHistory();
                var retry = LibraryUndoJournal.OfferHistory(remaining, DateTime.UtcNow);
                ShowUndo(retry, $"已恢复 {inserted} 条，{remaining.Count} 条因容量或内容限制未恢复。");
                StatusChanged?.Invoke($"已恢复 {inserted} 条，{remaining.Count} 条因容量或内容限制未恢复。", StatusTone.Warning);
                return;
            }
            if (inserted == 0)
            {
                StatusChanged?.Invoke("这些条目已在历史中。", StatusTone.Info);
                return;
            }

            ReloadHistory();
            StatusChanged?.Invoke("已恢复刚才删除的历史。", StatusTone.Success);
            return;
        }

        if (_vocabulary is null ||
            !_vocabulary.InsertMissing(ticket.VocabularyItems, out var restored, out var vocabRemaining))
        {
            var again = LibraryUndoJournal.OfferVocabulary(ticket.VocabularyItems, DateTime.UtcNow);
            ShowUndo(again, "撤销没有写回。");
            StatusChanged?.Invoke("撤销没有写回。请确认生词本文件可写后重试。", StatusTone.Error);
            return;
        }
        if (vocabRemaining.Count > 0)
        {
            ReloadVocabulary();
            var retry = LibraryUndoJournal.OfferVocabulary(vocabRemaining, DateTime.UtcNow);
            ShowUndo(retry, $"已恢复 {restored} 条，{vocabRemaining.Count} 条因容量或内容限制未恢复。");
            StatusChanged?.Invoke($"已恢复 {restored} 条，{vocabRemaining.Count} 条因容量或内容限制未恢复。", StatusTone.Warning);
            return;
        }
        if (restored == 0)
        {
            StatusChanged?.Invoke("这些条目已在生词本中。", StatusTone.Info);
            return;
        }
        ReloadVocabulary();
        StatusChanged?.Invoke("已恢复刚才删除的生词。", StatusTone.Success);
    }

    private void LibrarySplitGrid_SizeChanged(object sender, SizeChangedEventArgs e) => ApplyLibraryLayout();

    private void LibraryBack_Click(object sender, RoutedEventArgs e)
    {
        _showLibraryDetail = false;
        ApplyLibraryLayout();
        if (LibraryListBox.SelectedItem is not null)
        {
            LibraryListBox.ScrollIntoView(LibraryListBox.SelectedItem);
        }
        LibraryListBox.Focus();
    }

    private void ShowLibraryDetails_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedRow() is null) return;
        _showLibraryDetail = true;
        ApplyLibraryLayout();
        LibraryBackButton.Focus();
    }

    /// <summary>The table fills the workspace until its selected row is opened for reading.</summary>
    private void ApplyLibraryLayout()
    {
        if (LibrarySplitGrid is null || ListColumn is null || DetailColumn is null)
        {
            return;
        }

        var width = LibrarySplitGrid.ActualWidth;
        if (width <= 0)
        {
            return;
        }

        const double r = 5;

        LibrarySplitter.Visibility = Visibility.Collapsed;
        SplitterColumn.Width = new GridLength(0);
        ListColumn.MinWidth = 0;
        if (_showLibraryDetail && LibraryListBox.SelectedItem is not null)
        {
            ListPane.Visibility = Visibility.Collapsed;
            DetailPane.Visibility = Visibility.Visible;
            ListColumn.Width = new GridLength(0);
            DetailColumn.Width = new GridLength(1, GridUnitType.Star);
            LibraryBackButton.Visibility = Visibility.Visible;
            DetailPane.CornerRadius = new CornerRadius(r);
            DetailFooterBorder.CornerRadius = new CornerRadius(0, 0, r, r);
            return;
        }

        ListPane.Visibility = Visibility.Visible;
        DetailPane.Visibility = Visibility.Collapsed;
        ListColumn.Width = new GridLength(1, GridUnitType.Star);
        DetailColumn.Width = new GridLength(0);
        LibraryBackButton.Visibility = Visibility.Collapsed;
        MasterSummaryBorder.CornerRadius = new CornerRadius(0, 0, r, r);
    }

    private void ShowExport(string path)
    {
        _exportPath = path;
        LibraryExportBar.Visibility = Visibility.Visible;
    }

    private void HideExport()
    {
        _exportPath = null;
        if (LibraryExportBar is not null)
        {
            LibraryExportBar.Visibility = Visibility.Collapsed;
        }
    }

    private void DismissExport_Click(object sender, RoutedEventArgs e) => HideExport();

    private void OpenExportFile_Click(object sender, RoutedEventArgs e) => OpenExport(file: true);

    private void OpenExportFolder_Click(object sender, RoutedEventArgs e) => OpenExport(file: false);

    private void OpenExport(bool file)
    {
        if (string.IsNullOrWhiteSpace(_exportPath) || !System.IO.File.Exists(_exportPath))
        {
            HideExport();
            StatusChanged?.Invoke("找不到刚导出的文件。", StatusTone.Warning);
            return;
        }

        try
        {
            var target = file ? _exportPath : System.IO.Path.GetDirectoryName(_exportPath);
            Process.Start(new ProcessStartInfo
            {
                FileName = target ?? _exportPath,
                UseShellExecute = true,
            });
        }
        catch (Exception)
        {
            StatusChanged?.Invoke("无法打开导出的文件。", StatusTone.Error);
        }
    }
}
