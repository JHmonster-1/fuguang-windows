using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Jiyong.Spike.Services;

namespace Jiyong.Spike;

public partial class StickyNoteWindow : Window
{
    private readonly StickyNoteStore _store;
    private readonly Func<Task> _showHistory;
    private readonly DispatcherTimer _saveTimer;
    private StickyNote _saved;
    private bool _ready;
    private bool _evicted;
    private Task? _creation;
    private int _retryLimit;
    private Task? _pendingSave;

    internal StickyNoteWindow(StickyNoteStore store, StickyNote note, Func<Task> showHistory, int evictedCount = 0)
    {
        _store = store;
        _showHistory = showHistory;
        _saved = note;
        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _saveTimer.Tick += AutoSave;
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

    internal void TrackCreation(Task creation) => _creation = creation;

    internal void CreationFailed(int limit)
    {
        _retryLimit = limit;
        Status.Text = "保存失败，请复制草稿或关闭窗口重试。";
    }

    internal void FinishCreation(int count)
    {
        _creation = null;
        if (count > 0 && Editor.Text.Length == 0) Status.Text = $"已替换最早的 {count} 条便签。";
    }

    private async void AutoSave(object? sender, EventArgs e)
    {
        if (_pendingSave is not null) return;
        _saveTimer.Stop();
        var current = _saved with { Markdown = Editor.Text, Topmost = Topmost };
        var creation = _creation;
        var write = Task.Run(async () =>
        {
            if (creation is not null) await creation;
            _store.Update(current);
        });
        _pendingSave = write;
        try
        {
            await write;
            if (_pendingSave != write || _evicted) return;
            _saved = current;
            if (Editor.Text == current.Markdown) Status.Text = "已保存";
        }
        catch (Exception error)
        {
            DiagnosticLog.Write($"自动保存失败：{error.GetType().Name}。");
            Status.Text = "保存失败。请保留窗口，稍后重试。";
        }
        finally
        {
            if (_pendingSave == write) _pendingSave = null;
        }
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
        try
        {
            if (_creation?.IsFaulted == true && current.Markdown.Length == 0) return true;
            if (_creation?.IsFaulted == true && _retryLimit > 0)
            {
                if (_store.NewestFirst.Count() >= _retryLimit)
                    throw new IOException("请先复制草稿并清空当前便签。");
                _store.Create(_retryLimit, current);
                _creation = null;
            }
            _creation?.GetAwaiter().GetResult();
            if (_pendingSave is { } pending)
            {
                _pendingSave = null;
                try { pending.GetAwaiter().GetResult(); }
                catch (Exception) { /* Retry with the latest editor contents below. */ }
            }
            if (_store.Find(current.Id) == current) return true;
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
            _creation?.GetAwaiter().GetResult();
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

    internal bool FlushChanges() => Save(showStatus: false);

    internal void ApplySavedNote(StickyNote note)
    {
        _saved = note;
        _saveTimer.Stop();
        var caret = Editor.CaretIndex;
        _ready = false;
        try
        {
            Editor.Text = note.Markdown;
            Editor.CaretIndex = Math.Min(caret, Editor.Text.Length);
        }
        finally
        {
            _ready = true;
        }
        if (Preview.Visibility == Visibility.Visible) RenderPreview();
        Status.Text = "已保存";
    }

    private void RenderPreview()
    {
        Preview.Document = StickyNoteMarkdown.Render(Editor.Text, _saved.Id, _store, Preview, Foreground);
    }

    private void View_Click(object sender, RoutedEventArgs e)
    {
        var showPreview = Preview.Visibility != Visibility.Visible;
        if (showPreview) RenderPreview();
        Preview.Visibility = showPreview ? Visibility.Visible : Visibility.Collapsed;
        Editor.Visibility = showPreview ? Visibility.Collapsed : Visibility.Visible;
        ViewButton.Content = showPreview ? "编辑" : "预览";
    }

    private async void History_Click(object sender, RoutedEventArgs e) => await _showHistory();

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
