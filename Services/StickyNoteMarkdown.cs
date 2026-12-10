using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Documents = System.Windows.Documents;

namespace Jiyong.Spike.Services;

internal sealed class StickyNoteMarkdown(Guid noteId, StickyNoteStore store, FrameworkElement preview)
{
    private readonly Guid _noteId = noteId;
    private readonly StickyNoteStore _store = store;
    private readonly FrameworkElement _preview = preview;

    internal static Documents.FlowDocument Render(string markdown, Guid noteId, StickyNoteStore store,
        FrameworkElement preview, Brush foreground)
    {
        var document = new Documents.FlowDocument
        {
            PagePadding = new Thickness(4),
            FontSize = 14,
            Foreground = foreground
        };
        new StickyNoteMarkdown(noteId, store, preview).AddBlocks(Markdown.Parse(markdown), document.Blocks);
        return document;
    }

    private void AddBlocks(ContainerBlock source, Documents.BlockCollection destination)
    {
        foreach (var block in source)
        {
            switch (block)
            {
                case ListBlock list:
                    var renderedList = new Documents.List
                    {
                        MarkerStyle = list.IsOrdered ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc,
                        Margin = new Thickness(0, 2, 0, 8)
                    };
                    if (list.IsOrdered && int.TryParse(list.OrderedStart, out var start) && start > 0)
                        renderedList.StartIndex = start;
                    foreach (var child in list.OfType<ListItemBlock>())
                    {
                        var item = new Documents.ListItem();
                        AddBlocks(child, item.Blocks);
                        renderedList.ListItems.Add(item);
                    }
                    destination.Add(renderedList);
                    break;
                case QuoteBlock quote:
                    var section = new Documents.Section { Margin = new Thickness(12, 2, 0, 8), Foreground = Brushes.LightGray };
                    AddBlocks(quote, section.Blocks);
                    destination.Add(section);
                    break;
                case CodeBlock code:
                    destination.Add(new Documents.Paragraph(new Documents.Run(code.Lines.ToString()))
                    {
                        FontFamily = new FontFamily("Consolas, Microsoft YaHei UI"),
                        Background = new SolidColorBrush(Color.FromRgb(40, 38, 57)),
                        Margin = new Thickness(0, 3, 0, 8)
                    });
                    break;
                case ThematicBreakBlock:
                    destination.Add(new Documents.Paragraph(new Documents.Run("────────"))
                    {
                        Foreground = Brushes.Gray, Margin = new Thickness(0, 2, 0, 6)
                    });
                    break;
                case LeafBlock leaf when leaf.Inline is not null:
                    var paragraph = new Documents.Paragraph { Margin = new Thickness(0, 0, 0, 8) };
                    if (leaf is HeadingBlock heading)
                    {
                        paragraph.FontWeight = FontWeights.SemiBold;
                        paragraph.FontSize = Math.Max(15, 24 - heading.Level * 2);
                    }
                    AddInlines(leaf.Inline, paragraph.Inlines);
                    destination.Add(paragraph);
                    break;
            }
        }
    }

    private void AddInlines(ContainerInline source, Documents.InlineCollection destination)
    {
        for (var item = source.FirstChild; item is not null; item = item.NextSibling)
        {
            switch (item)
            {
                case LiteralInline literal:
                    destination.Add(new Documents.Run(literal.Content.ToString()));
                    break;
                case LineBreakInline line:
                    destination.Add(line.IsHard ? new Documents.LineBreak() : new Documents.Run(" "));
                    break;
                case CodeInline code:
                    destination.Add(new Documents.Run(code.Content) { FontFamily = new FontFamily("Consolas") });
                    break;
                case LinkInline { IsImage: true } image when TryCreateImage(image.Url, out var element):
                    destination.Add(new Documents.InlineUIContainer(element));
                    break;
                case AutolinkInline link:
                    destination.Add(new Documents.Run(link.Url));
                    break;
                case EmphasisInline emphasis:
                    Documents.Span formatted = emphasis.DelimiterCount >= 2 ? new Documents.Bold() : new Documents.Italic();
                    AddInlines(emphasis, formatted.Inlines);
                    destination.Add(formatted);
                    break;
                case ContainerInline container:
                    AddInlines(container, destination);
                    break;
            }
        }
    }

    private bool TryCreateImage(string? url, out Image? element)
    {
        element = null;
        var bitmap = _store.LoadImage(_noteId, url, 700);
        if (bitmap is null) return false;
        element = new Image { Source = bitmap, MaxHeight = 300, Stretch = Stretch.Uniform };
        element.SetBinding(FrameworkElement.MaxWidthProperty, new System.Windows.Data.Binding(nameof(FrameworkElement.ActualWidth))
        {
            Source = _preview,
            Converter = new PreviewImageWidthConverter()
        });
        return true;
    }

    private sealed class PreviewImageWidthConverter : System.Windows.Data.IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
            value is double width ? Math.Max(100, width - 40) : 300d;

        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
            throw new NotSupportedException();
    }

}
