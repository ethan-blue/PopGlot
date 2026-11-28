using System.Windows;
using System.Windows.Controls;
using PopGlot.Windows.Sections;

namespace PopGlot.Windows;

public partial class QuickSearchWindow
{
    private void ApplyCompactThemeTokens() => TranslationPanelWindow.ApplyCompactThemeTokensTo(Resources);

    private void RefreshHeaderEngineBadge()
    {
        if (_isClosed || HeaderEngineIcon is null || HeaderEngineButton is null)
        {
            return;
        }
        var key = TranslationPanelWindow.ResolveCurrentSingleBrandKey();
        var visual = ServicesSection.ResolveBrandVisual(key);
        HeaderEngineIcon.Data = TranslationPanelWindow.ResolveCompactBrandGeometry(key, visual.Icon);
        HeaderEngineButton.ToolTip = $"当前引擎：{RouteSelectorLabel?.Text ?? "模型"}（点击切换）";
    }

    private void RefreshRecentChips()
    {
        if (_isClosed || RecentChipsPanel is null)
        {
            return;
        }
        RecentChipsPanel.Children.Clear();
        try
        {
            var items = _history.Load()
                .Select(h => h.Source?.Trim())
                .Where(s => !string.IsNullOrWhiteSpace(s) && s.Length <= 28 && !s.Contains('\n'))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(6)
                .ToList();
            foreach (var word in items)
            {
                var chip = new Button
                {
                    Content = word,
                    Margin = new Thickness(0, 0, 6, 6),
                };
                chip.SetResourceReference(FrameworkElement.StyleProperty, "CpChipBtn");
                chip.Click += async (_, _) =>
                {
                    SearchBox.Text = word!;
                    _debounceTimer.Stop();
                    _state.OnQueryTextChanged(word!);
                    await PerformTranslateAsync();
                };
                RecentChipsPanel.Children.Add(chip);
            }
        }
        catch
        {
            // History unavailable in isolated/test contexts
        }
    }
}
