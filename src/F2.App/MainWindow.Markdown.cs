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
using MarkdownBlock = Markdig.Syntax.Block;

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
    private MarkdownSnapshot? renderedMarkdown;
    private bool markdownClosed;
    private bool markdownPreviewEnabled = true;

    private void ToggleMarkdownPreview(object sender, RoutedEventArgs args)
    {
        markdownPreviewEnabled = MarkdownPreviewButton.IsChecked == true;
        UpdateEditorLayout();
    }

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
            StopMarkdownMedia();
            CancelMarkdownPreview();
            return;
        }

        var snapshot = new MarkdownSnapshot(document, document.Text);
        if (snapshot == requestedMarkdown) return;
        if (snapshot == renderedMarkdown)
        {
            CancelMarkdownPreview();
            return;
        }
        if (renderedMarkdown?.Document != document)
        {
            StopMarkdownMedia();
            renderedMarkdown = null;
            MarkdownRows.ItemsSource = null;
            MarkdownNotice.Text = "Rendering preview…";
        }

        requestedMarkdown = snapshot;
        markdownTimer.Stop();
        markdownTimer.Start();
    }

    private void CancelMarkdownPreview()
    {
        if (requestedMarkdown is null) return;
        requestedMarkdown = null;
        markdownTimer.Stop();
    }

    private void ReleaseMarkdownPreview(TextDocument document)
    {
        if (requestedMarkdown?.Document == document) CancelMarkdownPreview();
        if (renderedMarkdown?.Document != document) return;
        renderedMarkdown = null;
        MarkdownRows.ItemsSource = null;
    }

    private async void RenderMarkdownPreview(DispatcherQueueTimer sender, object args)
    {
        if (requestedMarkdown is not { } snapshot) return;
        bool limited = snapshot.Text.Length > MarkdownPreviewLimit;
        string text = limited ? snapshot.Text[..MarkdownPreviewLimit] : snapshot.Text;
        try
        {
            MarkdownPreviewRow[] rows = await Task.Run(() =>
            {
                var items = GetMarkdownRows(Markdown.Parse(text, PreviewPipeline));
                return (limited ? items.Append(new MarkdownPreviewRow(null)) : items).ToArray();
            });
            if (!ReferenceEquals(requestedMarkdown, snapshot)) return;

            if (renderedMarkdown?.Document != snapshot.Document)
            {
                MarkdownScroll.ChangeView(null, 0, null, disableAnimation: true);
            }
            StopMarkdownMedia();
            MarkdownRows.ItemsSource = rows;
            MarkdownNotice.Text = "";
            renderedMarkdown = snapshot;
            requestedMarkdown = null;
        }
        catch (Exception error)
        {
            if (!ReferenceEquals(requestedMarkdown, snapshot)) return;
            requestedMarkdown = renderedMarkdown = null;
            MarkdownRows.ItemsSource = null;
            MarkdownNotice.Text = $"Preview unavailable. {error.Message}";
        }
    }

    private void StopMarkdownPreview()
    {
        markdownClosed = true;
        StopMarkdownMedia();
        CancelMarkdownPreview();
    }

    private static IEnumerable<MarkdownPreviewRow> GetMarkdownRows(ContainerBlock blocks)
    {
        foreach (MarkdownBlock block in blocks)
        {
            switch (block)
            {
                case ListBlock list:
                    int start = int.TryParse(list.OrderedStart, out int ordinal) ? ordinal : 1;
                    foreach (ListItemBlock item in list.OfType<ListItemBlock>())
                    {
                        yield return new(item, ListLabel: list.IsOrdered ? $"{start++}." : "•");
                    }
                    break;
                case Table table:
                    bool first = true;
                    foreach (TableRow row in table.OfType<TableRow>())
                    {
                        yield return new(row, TableColumns: table.ColumnDefinitions.Count, ContinuesTable: !first);
                        first = false;
                    }
                    break;
                case HeadingBlock or QuoteBlock or CodeBlock or ThematicBreakBlock or ParagraphBlock { Inline: not null }:
                    yield return new(block);
                    break;
            }
        }
    }

    private void PrepareMarkdownRow(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        if (args.Element is Border container && sender.ItemsSourceView.GetAt(args.Index) is MarkdownPreviewRow row)
        {
            container.Margin = new Thickness(0, args.Index == 0 || row.ContinuesTable ? 0 : 7, 0, 0);
            container.Child = CreateMarkdownRow(row);
        }
    }

    private void ClearMarkdownRow(ItemsRepeater sender, ItemsRepeaterElementClearingEventArgs args)
    {
        if (args.Element is Border container) container.Child = null;
    }

    private StackPanel CreateMarkdownGroup(ContainerBlock blocks, double spacing)
    {
        var group = new StackPanel();
        foreach (MarkdownPreviewRow row in GetMarkdownRows(blocks))
        {
            FrameworkElement element = CreateMarkdownRow(row);
            if (group.Children.Count > 0 && !row.ContinuesTable)
            {
                element.Margin = new Thickness(0, spacing, 0, 0);
            }
            group.Children.Add(element);
        }
        return group;
    }

    private FrameworkElement CreateMarkdownRow(MarkdownPreviewRow row)
    {
        switch (row.Block)
        {
            case HeadingBlock heading:
                var title = MarkdownText();
                title.FontSize = Math.Max(15, 26 - 3 * heading.Level);
                title.FontWeight = FontWeights.SemiBold;
                if (heading.Inline is { } headingText) AppendMarkdownInlines(headingText, title.Inlines);
                return title;
            case ListItemBlock item:
                var listItem = new Grid { ColumnSpacing = 7 };
                listItem.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                listItem.ColumnDefinitions.Add(new ColumnDefinition());
                listItem.Children.Add(MarkdownText(row.ListLabel!));
                var contents = CreateMarkdownGroup(item, 4);
                Grid.SetColumn(contents, 1);
                listItem.Children.Add(contents);
                return listItem;
            case TableRow tableRow:
                return CreateMarkdownTableRow(tableRow, row.TableColumns);
            case QuoteBlock quote:
                var quotation = CreateMarkdownGroup(quote, 5);
                quotation.Margin = new Thickness(8, 0, 0, 0);
                return MarkdownCallout(quotation, railOnly: true);
            case CodeBlock code:
                var codeText = MarkdownText(code.Lines.ToString());
                codeText.FontFamily = markdownCodeFont;
                return MarkdownCallout(codeText);
            case ThematicBreakBlock:
                var line = MarkdownCallout(new Grid());
                line.Height = 1;
                line.Padding = new Thickness(0);
                return line;
            case ParagraphBlock { Inline: { } inlines }:
                return MarkdownParagraph(inlines);
            default:
                return MarkdownText("Preview limited to the first 96,000 characters.");
        }
    }

    private Grid CreateMarkdownTableRow(TableRow row, int columns)
    {
        var grid = new Grid();
        for (int column = 0; column < columns; column++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition());
        }

        int index = 0;
        foreach (TableCell cell in row.OfType<TableCell>())
        {
            if (index >= columns) break;
            var blocks = CreateMarkdownGroup(cell, 4);
            if (row.IsHeader)
            {
                foreach (var label in blocks.Children.OfType<TextBlock>()) label.FontWeight = FontWeights.SemiBold;
            }
            Border frame = MarkdownCallout(blocks);
            Grid.SetColumn(frame, index++);
            grid.Children.Add(frame);
        }
        return grid;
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

    private FrameworkElement MarkdownParagraph(ContainerInline inlines)
    {
        var paragraph = MarkdownText();
        bool hasText = false;
        StackPanel? group = null;
        foreach (var node in inlines)
        {
            string? target = node switch
            {
                LinkInline { FirstChild: LinkInline { IsImage: true } nested } => nested.Url,
                LinkInline link => link.Url,
                AutolinkInline auto => auto.Url,
                LiteralInline text when inlines.FirstChild == inlines.LastChild && text.Content.ToString().StartsWith("https://", StringComparison.OrdinalIgnoreCase) => text.Content.ToString().Trim(),
                _ => null,
            };
            if (workspace.Active is { } document && MarkdownMedia.Resolve(document.Path, target) is { } media)
            {
                group ??= new StackPanel { Spacing = 5 };
                if (hasText) group.Children.Add(paragraph);
                string label = node is LinkInline { FirstChild: LiteralInline title } ? title.Content.ToString() : "";
                if (string.IsNullOrWhiteSpace(label) || label == target)
                    label = media.Remote is null ? Path.GetFileName(media.Location) :
                        media.Remote.IdnHost == "github.com" ? "GitHub attachment" : media.Kind.ToString();
                group.Children.Add(new MarkdownPlayer(this, media, label).View);
                paragraph = MarkdownText();
                hasText = false;
                continue;
            }
            if (node is LineBreakInline && group != null && !hasText) continue;
            AppendMarkdownInline(node, paragraph.Inlines);
            hasText = true;
        }
        if (group is null) return paragraph;
        if (hasText) group.Children.Add(paragraph);
        return group;
    }

    private void AppendMarkdownInlines(ContainerInline parent, InlineCollection output)
    {
        foreach (var node in parent) AppendMarkdownInline(node, output);
    }

    private void AppendMarkdownInline(Markdig.Syntax.Inlines.Inline node, InlineCollection output)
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

    private sealed record MarkdownPreviewRow(MarkdownBlock? Block, string? ListLabel = null, int TableColumns = 0,
        bool ContinuesTable = false);
    private sealed record MarkdownSnapshot(TextDocument Document, string Text);
}
