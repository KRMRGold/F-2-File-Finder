using F2.Core;
using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Extensions.TaskLists;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace F2.App;

public sealed partial class MainWindow
{
    private const int MarkdownPreviewLimit = 96_000;
    private static readonly MarkdownPipeline PreviewPipeline = new MarkdownPipelineBuilder()
        .DisableHtml().UsePipeTables().UseTaskLists().UseAutoLinks().Build();
    private readonly FontFamily markdownCodeFont = new("Cascadia Mono, Consolas");

    private readonly DispatcherQueueTimer markdownTimer;
    private double markdownEditorWidth = 660;
    private MarkdownSnapshot? requestedMarkdown;
    private TextDocument? previewedDocument;
    private bool markdownClosed;

    private static bool IsMarkdownDocument(TextDocument? document)
    {
        string? extension = Path.GetExtension(document?.Path);
        return string.Equals(extension, ".md", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(extension, ".markdown", StringComparison.OrdinalIgnoreCase);
    }

    private void ScheduleMarkdownPreview()
    {
        if (markdownTimer is null || markdownClosed) return;
        if (MarkdownPane.Visibility != Visibility.Visible || workspace.Active is not { } document)
        {
            markdownTimer.Stop();
            requestedMarkdown = null;
            return;
        }

        var snapshot = new MarkdownSnapshot(document, document.Text);
        if (snapshot == requestedMarkdown) return;
        if (previewedDocument != document)
        {
            MarkdownContent.Children.Clear();
            MarkdownNotice.Text = "Rendering preview…";
        }

        requestedMarkdown = snapshot;
        markdownTimer.Stop();
        markdownTimer.Start();
    }

    private async void RenderMarkdownPreview(DispatcherQueueTimer sender, object args)
    {
        if (requestedMarkdown is not { } snapshot) return;
        bool limited = snapshot.Text.Length > MarkdownPreviewLimit;
        string text = limited ? snapshot.Text[..MarkdownPreviewLimit] : snapshot.Text;
        try
        {
            MarkdownDocument parsed = await Task.Run(() => Markdown.Parse(text, PreviewPipeline));
            if (snapshot != requestedMarkdown || markdownClosed) return;

            if (previewedDocument != snapshot.Document)
            {
                MarkdownScroll.ChangeView(null, 0, null, disableAnimation: true);
            }
            previewedDocument = snapshot.Document;
            MarkdownContent.Children.Clear();
            MarkdownNotice.Text = "";
            RenderMarkdownBlocks(parsed, MarkdownContent);
            if (limited) MarkdownContent.Children.Add(MarkdownText("Preview limited to the first 96,000 characters."));
        }
        catch (Exception error)
        {
            if (snapshot != requestedMarkdown || markdownClosed) return;
            MarkdownContent.Children.Clear();
            MarkdownNotice.Text = $"Preview unavailable. {error.Message}";
        }
    }

    private void StopMarkdownPreview()
    {
        markdownClosed = true;
        markdownTimer.Stop();
    }

    private void RenderMarkdownBlocks(ContainerBlock blocks, Panel target)
    {
        foreach (Markdig.Syntax.Block block in blocks)
        {
            switch (block)
            {
                case HeadingBlock heading:
                    var title = MarkdownText();
                    title.FontSize = Math.Max(15, 26 - 3 * heading.Level);
                    title.FontWeight = FontWeights.SemiBold;
                    if (heading.Inline is { } headingText) AppendMarkdownInlines(headingText, title.Inlines);
                    target.Children.Add(title);
                    break;
                case ListBlock list:
                    int start = int.TryParse(list.OrderedStart, out int ordinal) ? ordinal : 1;
                    foreach (ListItemBlock item in list.OfType<ListItemBlock>())
                    {
                        var row = new Grid { ColumnSpacing = 7 };
                        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                        row.ColumnDefinitions.Add(new ColumnDefinition());
                        row.Children.Add(MarkdownText(list.IsOrdered ? $"{start++}." : "•"));
                        var contents = new StackPanel { Spacing = 4 };
                        Grid.SetColumn(contents, 1);
                        row.Children.Add(contents);
                        RenderMarkdownBlocks(item, contents);
                        target.Children.Add(row);
                    }
                    break;
                case Table table:
                    RenderMarkdownTable(table, target);
                    break;
                case QuoteBlock quote:
                    var quotation = new StackPanel { Spacing = 5, Margin = new Thickness(8, 0, 0, 0) };
                    RenderMarkdownBlocks(quote, quotation);
                    target.Children.Add(MarkdownCallout(quotation, railOnly: true));
                    break;
                case CodeBlock code:
                    var codeText = MarkdownText(code.Lines.ToString());
                    codeText.FontFamily = markdownCodeFont;
                    target.Children.Add(MarkdownCallout(codeText));
                    break;
                case ThematicBreakBlock:
                    var line = MarkdownCallout(new Grid());
                    line.Height = 1;
                    line.Padding = new Thickness(0);
                    target.Children.Add(line);
                    break;
                case ParagraphBlock { Inline: { } inlines }:
                    var paragraph = MarkdownText();
                    AppendMarkdownInlines(inlines, paragraph.Inlines);
                    target.Children.Add(paragraph);
                    break;
            }
        }
    }

    private void RenderMarkdownTable(Table table, Panel target)
    {
        var grid = new Grid();
        for (int column = 0; column < table.ColumnDefinitions.Count; column++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition());
        }

        foreach (TableRow row in table.OfType<TableRow>())
        {
            int rowIndex = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            int column = 0;
            foreach (TableCell cell in row.OfType<TableCell>())
            {
                if (column >= grid.ColumnDefinitions.Count) break;
                var blocks = new StackPanel { Spacing = 4 };
                RenderMarkdownBlocks(cell, blocks);
                if (row.IsHeader)
                {
                    foreach (var label in blocks.Children.OfType<TextBlock>()) label.FontWeight = FontWeights.SemiBold;
                }
                Border frame = MarkdownCallout(blocks);
                Grid.SetRow(frame, rowIndex);
                Grid.SetColumn(frame, column++);
                grid.Children.Add(frame);
            }
        }
        target.Children.Add(grid);
    }

    private Border MarkdownCallout(UIElement content, bool railOnly = false) => new()
    {
        Child = content,
        Padding = new Thickness(5),
        BorderThickness = railOnly ? new Thickness(2, 0, 0, 0) : new Thickness(1),
        BorderBrush = MarkdownPane.BorderBrush,
    };

    private static TextBlock MarkdownText(string text = "") => new()
    {
        Text = text, FontSize = 14, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true,
    };

    private void AppendMarkdownInlines(ContainerInline parent, InlineCollection output)
    {
        foreach (Markdig.Syntax.Inlines.Inline node in parent)
        {
            switch (node)
            {
                case LiteralInline literal:
                    output.Add(new Run { Text = literal.Content.ToString() });
                    break;
                case HtmlEntityInline entity:
                    output.Add(new Run { Text = entity.Transcoded.ToString() });
                    break;
                case CodeInline code:
                    output.Add(new Run { Text = code.Content, FontFamily = markdownCodeFont });
                    break;
                case LineBreakInline { IsHard: true }:
                    output.Add(new LineBreak());
                    break;
                case LineBreakInline:
                    output.Add(new Run { Text = " " });
                    break;
                case EmphasisInline emphasis:
                    Span styled = emphasis.DelimiterCount == 2 ? new Bold() : new Italic();
                    AppendMarkdownInlines(emphasis, styled.Inlines);
                    output.Add(styled);
                    break;
                case LinkInline link:
                    Span label = link.IsImage ? new Italic() : new Underline();
                    AppendMarkdownInlines(link, label.Inlines);
                    output.Add(label);
                    break;
                case TaskList task:
                    output.Add(new Run { Text = task.Checked ? "☑ " : "☐ " });
                    break;
                case AutolinkInline url:
                    var underlined = new Underline();
                    underlined.Inlines.Add(new Run { Text = url.Url });
                    output.Add(underlined);
                    break;
                case ContainerInline children:
                    AppendMarkdownInlines(children, output);
                    break;
            }
        }
    }

    private sealed record MarkdownSnapshot(TextDocument Document, string Text);
}
