using System.Windows;
using System.Windows.Media;
using System.Windows.Controls;
using System.Windows.Documents;
using PopGlot.Windows.Services;

namespace PopGlot.Windows;

/// <summary>
/// Read-only explanation surface that renders the model's markdown (bold
/// labels, bullet lists, inline code) the same way the translation layer does.
/// Model output such as "**可能原因**\n- 依赖未锁定版本" used to appear with
/// literal asterisks and dashes in the panel, the workbench and the library
/// because those explanation areas were plain TextBox/TextBlock controls.
/// <see cref="Text"/> keeps the raw string so existing copy / restore / test
/// code that reads the source text keeps working unchanged.
/// </summary>
internal sealed class MarkdownText : RichTextBox
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text),
        typeof(string),
        typeof(MarkdownText),
        new FrameworkPropertyMetadata(
            string.Empty,
            (owner, args) => ((MarkdownText)owner).RenderText(args.NewValue as string ?? string.Empty)));

    /// <summary>The raw (unrendered) text; setting it re-renders the document.</summary>
    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    /// <summary>Plain-text projection of <see cref="Text"/> (markdown stripped), for clipboard and search.</summary>
    public string PlainText => MarkdownPresenter.ToPlainText(Text, preserveListStructure: true);

    public MarkdownText()
    {
        IsReadOnly = true;
        IsDocumentEnabled = false;
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
    }

    private void RenderText(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            Document.Blocks.Clear();
            return;
        }
        try
        {
            MarkdownPresenter.RenderToFlowDocument(
                Document,
                text,
                Application.Current?.Resources ?? Resources,
                resultActionsEnabled: false);
        }
        catch
        {
            // Never lose the text because of a rendering fault: fall back to a
            // plain paragraph with the raw content.
            Document.Blocks.Clear();
            Document.Blocks.Add(new Paragraph(new Run(text)));
        }
    }
}
