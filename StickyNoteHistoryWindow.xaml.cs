using System.ComponentModel;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Jiyong.Spike.Services;

namespace Jiyong.Spike;

public partial class StickyNoteHistoryWindow : Window
{
    private sealed record Card(Guid Id, string Title, string Date, string Summary, string? ImageUrl)
    {
        internal Task<BitmapSource?>? Thumbnail { get; set; }
    }

    private static readonly Regex LocalImage = new(@"!\[[^\]\r\n]*\]\((images/[0-9a-fA-F]{32}\.png)\)",
        RegexOptions.CultureInvariant);

    private readonly StickyNoteStore _store;
    private readonly Func<Guid, bool> _flushDesktop;
    private readonly Action<StickyNote> _applyDesktop;
    private readonly Func<StickyNote, bool> _restoreDesktop;
    private readonly Action<Guid> _closeDesktop;
    private readonly Dictionary<Guid, (StickyNote Note, Card Card)> _cardCache = new();
    private readonly System.Threading.SemaphoreSlim _thumbnailSlots = new(2);
    private StickyNote? _editing;
    private bool _closed;

    internal StickyNoteHistoryWindow(StickyNoteStore store, Func<Guid, bool> flushDesktop,
        Action<StickyNote> applyDesktop, Func<StickyNote, bool> restoreDesktop, Action<Guid> closeDesktop)
    {
        _store = store;
        _flushDesktop = flushDesktop;
        _applyDesktop = applyDesktop;
        _restoreDesktop = restoreDesktop;
        _closeDesktop = closeDesktop;
        InitializeComponent();
        System.Windows.DataObject.AddPastingHandler(Editor, PasteImage);
        _store.Changed += StoreChanged;
        Closed += (_, _) =>
        {
            _closed = true;
            _store.Changed -= StoreChanged;
        };
        RefreshCards();
    }

    private void StoreChanged() => Dispatcher.BeginInvoke(RefreshCards);

    private void RefreshCards()
    {
        if (_closed) return;
        var notes = _store.NewestFirst.ToArray();
        foreach (var id in _cardCache.Keys.Except(notes.Select(note => note.Id)).ToArray())
        {
            _cardCache.Remove(id);
        }
        var cards = notes.Select(GetCard).ToArray();
        if (Cards.ItemsSource is not IEnumerable<Card> current || !current.SequenceEqual(cards))
        {
            var offset = CardsScroll.HorizontalOffset;
            Cards.ItemsSource = cards;
            CardsScroll.ScrollToHorizontalOffset(offset);
        }
        CountLabel.Text = notes.Length == 0 ? "没有已保存的便签" : $"已保存 {notes.Length} 条";
        if (_editing is { } draft && _store.Find(draft.Id) is null)
        {
            if (HasDraft)
            {
                Status.Text = "便签已被淘汰。可先复制当前草稿，再点取消。";
            }
            else
            {
                ClearEditor();
                Status.Text = "正在编辑的便签已被移除。";
            }
        }
    }

    private Card GetCard(StickyNote note)
    {
        if (_cardCache.TryGetValue(note.Id, out var cached) && note == cached.Note)
        {
            return cached.Card;
        }

        var match = LocalImage.Match(note.Markdown);
        var summary = LocalImage.Replace(note.Markdown, "").Trim();
        var card = new Card(note.Id, note.Title, note.CreatedAt.ToLocalTime().ToString("MM-dd HH:mm"),
            summary.Length <= 140 ? summary : summary[..140] + "…",
            match.Success ? match.Groups[1].Value : null);
        _cardCache[note.Id] = (note, card);
        return card;
    }

    private async void Thumbnail_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Image { DataContext: Card { ImageUrl: not null } card } image) return;

        // Wait for the first layout and render before queuing thumbnail I/O.
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
        if (_closed || !ReferenceEquals(image.DataContext, card)) return;

        var thumbnail = await (card.Thumbnail ??= LoadThumbnailAsync(card));
        if (!_closed && ReferenceEquals(image.DataContext, card))
        {
            image.Source = thumbnail;
            if (thumbnail is null) image.Visibility = Visibility.Collapsed;
        }
    }

    private async Task<BitmapSource?> LoadThumbnailAsync(Card card)
    {
        await _thumbnailSlots.WaitAsync();
        try
        {
            return _closed ? null : await Task.Run(() => _store.LoadImage(card.Id, card.ImageUrl, 180));
        }
        finally
        {
            _thumbnailSlots.Release();
        }
    }

    private bool HasDraft => _editing is { } note && Editor.Text != note.Markdown;

    private void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: Guid id }) return;
        if (_editing?.Id == id)
        {
            Editor.Focus();
            return;
        }
        if (HasDraft && !SaveDraft()) return;
        if (!_flushDesktop(id))
        {
            Status.Text = "桌面便签尚未保存，请先检查原窗口。";
            return;
        }
        if (_store.Find(id) is not { } note) return;
        _editing = note;
        EditTitle.Text = note.Title;
        Editor.Text = note.Markdown;
        EditPane.Visibility = Visibility.Visible;
        SetPreview(show: false);
        Editor.Focus();
        Status.Text = "支持 Markdown 和粘贴图片";
    }

    private bool SaveDraft()
    {
        if (_editing is not { } draft || !HasDraft) return true;
        if (!_flushDesktop(draft.Id))
        {
            Status.Text = "桌面便签尚未保存，请先检查原窗口。";
            return false;
        }
        var current = _store.Find(draft.Id);
        if (current is null)
        {
            Status.Text = "该便签已被删除或淘汰，请先复制草稿。";
            return false;
        }
        if (current.Markdown != draft.Markdown && current.Markdown != Editor.Text)
        {
            Status.Text = "桌面便签有新的修改。请先复制当前草稿，再取消并重新打开编辑。";
            return false;
        }

        try
        {
            var updated = current with { Markdown = Editor.Text };
            _store.Update(updated);
            _editing = updated;
            EditTitle.Text = updated.Title;
            _applyDesktop(updated);
            Status.Text = "已保存修改";
            return true;
        }
        catch (Exception error)
        {
            DiagnosticLog.Write($"保存历史便签失败：{error.GetType().Name}。");
            Status.Text = "保存失败，请保留草稿后重试。";
            return false;
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (SaveDraft()) Status.Text = "已保存修改";
    }

    private void Restore_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: Guid id }) return;
        if (_editing?.Id == id && !SaveDraft()) return;
        if (_store.Find(id) is not { } note) return;
        try
        {
            Status.Text = _restoreDesktop(note)
                ? "已恢复到桌面"
                : $"桌面已有 {StickyNoteStore.DesktopLimit} 张便签，请先关闭一张。";
        }
        catch (Exception error)
        {
            DiagnosticLog.Write($"恢复历史便签失败：{error.GetType().Name}。");
            Status.Text = "无法恢复便签，请重试。";
        }
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: Guid id }) return;
        try
        {
            _store.Delete(id);
            _closeDesktop(id);
            if (_editing?.Id == id) ClearEditor();
            RefreshCards();
            Status.Text = "已删除便签";
        }
        catch (Exception error)
        {
            DiagnosticLog.Write($"删除便签失败：{error.GetType().Name}。");
            Status.Text = "删除失败，请重试。";
        }
    }

    private void PasteImage(object sender, DataObjectPastingEventArgs e)
    {
        if (_editing is not { } note || !e.DataObject.GetDataPresent(DataFormats.Bitmap)) return;
        e.CancelCommand();
        try
        {
            var image = e.DataObject.GetData(DataFormats.Bitmap) as BitmapSource ?? Clipboard.GetImage();
            if (image is null) return;
            var url = _store.SaveImage(note.Id, image);
            Editor.SelectedText = $"\n![粘贴的图片]({url})\n";
            Editor.Select(Editor.SelectionStart + Editor.SelectionLength, 0);
            Status.Text = "已插入图片，请保存修改。";
        }
        catch (Exception error)
        {
            DiagnosticLog.Write($"粘贴历史便签图片失败：{error.GetType().Name}。");
            Status.Text = "无法插入图片，请重试。";
        }
    }

    private void Preview_Click(object sender, RoutedEventArgs e) =>
        SetPreview(Preview.Visibility != Visibility.Visible);

    private void SetPreview(bool show)
    {
        if (show && _editing is { } note)
            Preview.Document = StickyNoteMarkdown.Render(Editor.Text, note.Id, _store, Preview, Foreground);

        Preview.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        Editor.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        PreviewButton.Content = show ? "继续编辑" : "预览";
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        ClearEditor();
        Status.Text = "已取消编辑";
    }

    private void ClearEditor()
    {
        _editing = null;
        Editor.Clear();
        EditPane.Visibility = Visibility.Collapsed;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (HasDraft && !SaveDraft()) e.Cancel = true;
        base.OnClosing(e);
    }

    private void CardsScroll_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (CardsScroll.ScrollableWidth <= 0) return;
        CardsScroll.ScrollToHorizontalOffset(CardsScroll.HorizontalOffset - e.Delta);
        e.Handled = true;
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
