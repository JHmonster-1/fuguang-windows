using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Jiyong.Spike.Services;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Documents = System.Windows.Documents;

namespace Jiyong.Spike;

public partial class StickyNoteWindow : Window
{
    private readonly StickyNoteStore _store;
    private readonly DispatcherTimer _saveTimer;
    private StickyNote _saved;
    private bool _ready;
    private bool _evicted;

    internal StickyNoteWindow(StickyNoteStore store, StickyNote note, int evictedCount = 0)
    {
        _store = store;
        _saved = note;
        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _saveTimer.Tick += (_, _) => Save();
        InitializeComponent();
        Editor.Text = note.Markdown;
        Topmost = note.Topmost;
        UpdateTopmostButton();
        System.Windows.DataObject.AddPastingHandler(Editor, PasteImage);
        Status.Text = evictedCount > 0 ? $"已替换最早的 {evictedCount} 条便签。" : "自动保存 · 支持粘贴图片";
        _ready = true;
    }

    internal void CloseEvicted()
    {
        _evicted = true;
        Close();
    }

    private void Editor_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_ready) return;
        Status.Text = "正在保存…";
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private bool Save(bool showStatus = true)
    {
        _saveTimer.Stop();
        var current = _saved with { Markdown = Editor.Text, Topmost = Topmost };
        if (current == _saved) return true;
        try
        {
            _store.Update(current);
            _saved = current;
            if (showStatus) Status.Text = "已保存";
            return true;
        }
        catch (Exception error)
        {
            DiagnosticLog.Write($"保存便签失败：{error.GetType().Name}。");
            Status.Text = "保存失败。请保留窗口，稍后重试。";
            return false;
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        _saveTimer.Stop();
        if (!_evicted && !Save(showStatus: false))
        {
            e.Cancel = true;
        }
        base.OnClosing(e);
    }

    private void PasteImage(object sender, DataObjectPastingEventArgs e)
    {
        if (!e.DataObject.GetDataPresent(DataFormats.Bitmap)) return;
        e.CancelCommand();
        try
        {
            var image = e.DataObject.GetData(DataFormats.Bitmap) as BitmapSource ?? Clipboard.GetImage();
            if (image is null) return;
            var url = _store.SaveImage(_saved.Id, image);
            Editor.SelectedText = $"\n![粘贴的图片]({url})\n";
            Editor.Select(Editor.SelectionStart + Editor.SelectionLength, 0);
            if (Save(showStatus: false)) Status.Text = "图片已保存，点击「预览」查看。";
        }
        catch (Exception error)
        {
            DiagnosticLog.Write($"粘贴便签图片失败：{error.GetType().Name}。");
            Status.Text = "图片无法保存。请重试。";
        }
    }

    private void View_Click(object sender, RoutedEventArgs e)
    {
        var showPreview = Preview.Visibility != Visibility.Visible;
        if (showPreview)
        {
            var document = new Documents.FlowDocument
            {
                PagePadding = new Thickness(4),
                FontSize = 14,
                Foreground = Foreground
            };
            AddBlocks(Markdown.Parse(Editor.Text), document.Blocks);
            Preview.Document = document;
        }
        Preview.Visibility = showPreview ? Visibility.Visible : Visibility.Collapsed;
        Editor.Visibility = showPreview ? Visibility.Collapsed : Visibility.Visible;
        ViewButton.Content = showPreview ? "编辑" : "预览";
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
        var path = _store.GetImagePath(_saved.Id, url);
        if (path is null || !File.Exists(path)) return false;
        try
        {
            using var stream = File.OpenRead(path);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = stream;
            bitmap.DecodePixelWidth = 700;
            bitmap.EndInit();
            bitmap.Freeze();
            element = new Image { Source = bitmap, MaxHeight = 300, Stretch = Stretch.Uniform };
            element.SetBinding(MaxWidthProperty, new System.Windows.Data.Binding(nameof(ActualWidth))
            {
                Source = Preview,
                Converter = new PreviewImageWidthConverter()
            });
            return true;
        }
        catch (Exception error)
        {
            DiagnosticLog.Write($"预览便签图片失败：{error.GetType().Name}。");
            return false;
        }
    }

    private sealed class PreviewImageWidthConverter : System.Windows.Data.IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
            value is double width ? Math.Max(100, width - 40) : 300d;

        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
            throw new NotSupportedException();
    }

    private void Topmost_Click(object sender, RoutedEventArgs e)
    {
        Topmost = !Topmost;
        UpdateTopmostButton();
        Save();
    }

    private void UpdateTopmostButton()
    {
        TopmostButton.Content = Topmost ? "取消置顶" : "置顶";
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
