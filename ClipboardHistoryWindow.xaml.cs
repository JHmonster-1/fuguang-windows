using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Jiyong.Spike.Services;

namespace Jiyong.Spike;

public partial class ClipboardHistoryWindow : Window
{
    private readonly ClipboardHistoryStore _store;
    private readonly Func<ClipboardHistoryStore.Entry, IntPtr, Task> _paste;
    private const int ThumbnailLimit = 32; // 256 × 256 BGRA, at most 8 MiB of cached pixels.
    private IReadOnlyList<ClipboardHistoryStore.Entry>? _lastSnapshot;
    private IReadOnlyList<ClipboardHistoryStore.Entry>? _lastMatches;
    private string _lastQuery = "";
    private readonly SemaphoreSlim _thumbnailSlots = new(2);
    private readonly Dictionary<string, BitmapSource> _thumbnails = new();
    private readonly Queue<string> _thumbnailOrder = new();
    private CancellationTokenSource? _search;
    private IntPtr _target;
    private bool _busy;
    private bool _pasteClaimed;

    internal ClipboardHistoryWindow(ClipboardHistoryStore store, Func<ClipboardHistoryStore.Entry, IntPtr, Task> paste)
    {
        _store = store;
        _paste = paste;
        InitializeComponent();
        _store.Changed += StoreChanged;
        Deactivated += (_, _) => { if (!_busy) Hide(); };
        IsVisibleChanged += (_, _) => { if (!IsVisible) _search?.Cancel(); };
        Closed += (_, _) => _store.Changed -= StoreChanged;
    }

    internal void Open(IntPtr target)
    {
        if (_busy) return;
        if (IsVisible)
        {
            Hide();
            return;
        }
        _pasteClaimed = false;
        _target = target;
        Query.Clear();
        Results.ItemsSource = _store.Entries;
        SelectFirst();
        Show();
        Activate();
        Query.Focus();
    }

    private void Thumbnail_Loaded(object sender, RoutedEventArgs e) => UpdateThumbnail((Image)sender);
    private void Thumbnail_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e) => UpdateThumbnail((Image)sender);
    private void Thumbnail_VisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => UpdateThumbnail((Image)sender);
    private void Thumbnail_Unloaded(object sender, RoutedEventArgs e)
    {
        var image = (Image)sender;
        CancelThumbnail(image);
        image.Source = null;
    }

    private static void CancelThumbnail(Image image)
    {
        if (image.Tag is CancellationTokenSource previous) previous.Cancel();
        image.Tag = null;
    }

    private async void UpdateThumbnail(Image image)
    {
        CancelThumbnail(image);
        image.Source = null;
        if (image.Parent is not Grid panel || panel.Children.OfType<TextBlock>().FirstOrDefault() is not { } placeholder)
            return;

        placeholder.Text = "加载预览…";
        placeholder.Visibility = Visibility.Visible;
        if (image.DataContext is not ClipboardHistoryStore.Entry { IsImage: true } entry)
            return;

        using var request = new CancellationTokenSource();
        image.Tag = request;
        try
        {
            // A recycled container may have its new item before WPF marks it loaded.
            await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.Background);
            if (request.IsCancellationRequested || !image.IsLoaded || !image.IsVisible)
                return;

            if (!_thumbnails.TryGetValue(entry.FilePath, out var thumbnail))
            {
                await _thumbnailSlots.WaitAsync(request.Token);
                try
                {
                    if (!_thumbnails.TryGetValue(entry.FilePath, out thumbnail))
                    {
                        thumbnail = await _store.ReadImageAsync(entry, 256, request.Token);
                        request.Token.ThrowIfCancellationRequested();
                        _thumbnails[entry.FilePath] = thumbnail;
                        _thumbnailOrder.Enqueue(entry.FilePath);
                        if (_thumbnailOrder.Count > ThumbnailLimit)
                            _thumbnails.Remove(_thumbnailOrder.Dequeue());
                    }
                }
                finally { _thumbnailSlots.Release(); }
            }

            if (!request.IsCancellationRequested && ReferenceEquals(image.DataContext, entry))
            {
                image.Source = thumbnail;
                placeholder.Visibility = Visibility.Collapsed;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!request.IsCancellationRequested)
            {
                placeholder.Text = "无法预览";
                DiagnosticLog.Write($"读取剪贴板缩略图失败：{error.GetType().Name}。");
            }
        }
        finally
        {
            if (ReferenceEquals(image.Tag, request)) image.Tag = null;
        }
    }

    private void StoreChanged() => Dispatcher.BeginInvoke(() =>
    {
        if (IsVisible) Search();
    }, DispatcherPriority.Background);

    private void Query_Changed(object sender, TextChangedEventArgs e)
    {
        if (IsVisible) Search();
    }

    private async void Search()
    {
        _search?.Cancel();
        using var search = new CancellationTokenSource();
        _search = search;
        try
        {
            var snapshot = _store.Entries;
            var query = Query.Text.Trim();
            if (query.Length == 0)
                Results.ItemsSource = snapshot;
            else
            {
                var timer = System.Diagnostics.Stopwatch.StartNew();
                var candidates = ReferenceEquals(snapshot, _lastSnapshot) && _lastMatches is not null
                    && query.StartsWith(_lastQuery, StringComparison.Ordinal) ? _lastMatches : snapshot;
                var matches = await Task.Run(() =>
                {
                    var terms = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                        .Select(term => term.ToUpperInvariant()).ToArray();
                    var found = new List<ClipboardHistoryStore.Entry>();
                    foreach (var entry in candidates)
                    {
                        search.Token.ThrowIfCancellationRequested();
                        try
                        {
                            var content = entry.IsImage ? "图片" : entry.ReadText();
                            if (terms.All(term => FuzzyMatch(content, term, search.Token))) found.Add(entry);
                        }
                        catch (IOException) { /* Removed while searching. */ }
                        catch (UnauthorizedAccessException) { }
                    }
                    return found;
                }, search.Token);
                if (search.IsCancellationRequested) return;
                _lastSnapshot = snapshot;
                _lastQuery = query;
                _lastMatches = matches;
                Results.ItemsSource = matches;
                DiagnosticLog.Write($"剪贴板搜索 {timer.ElapsedMilliseconds} ms，扫描 {candidates.Count} 条。");
            }
            SelectFirst();
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (ReferenceEquals(_search, search)) _search = null;
        }
    }

    private static bool FuzzyMatch(string text, string term, CancellationToken token)
    {
        if (text.Length < term.Length) return false;
        var matched = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
            var character = text[i];
            if (char.ToUpperInvariant(character) == term[matched] && ++matched == term.Length)
                return true;
        }
        return false;
    }

    private void SelectFirst()
    {
        Results.SelectedIndex = Results.Items.Count > 0 ? 0 : -1;
        Status.Text = Results.Items.Count == 0
            ? (Query.Text.Length == 0 ? "暂无历史记录" : "没有匹配的内容")
            : $"{Results.Items.Count} 条 · 单击或 Enter 粘贴";
    }

    private async Task PasteSelectedAsync()
    {
        if (Results.SelectedItem is ClipboardHistoryStore.Entry entry)
            await PasteEntryAsync(entry);
    }

    private async Task PasteEntryAsync(ClipboardHistoryStore.Entry entry)
    {
        if (!IsVisible || _pasteClaimed || _busy || _search is not null) return;
        _pasteClaimed = true;
        _busy = true;
        Status.Text = "正在粘贴…";
        try
        {
            await _paste(entry, _target);
            Hide();
        }
        catch (Exception error)
        {
            DiagnosticLog.Write($"粘贴准备失败：{error.GetType().Name}，0x{error.HResult:X8}。");
            // Drain clicks already queued while the clipboard was locked.
            await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.ContextIdle);
            if (IsVisible) _pasteClaimed = false;
            Status.Text = error is InvalidDataException ? "图片数据无效，请重新复制原图。" : "读取或写入剪贴板失败，请重试。";
        }
        finally { _busy = false; }
    }

    private async void OnKeys(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                if (!_busy) Hide();
                break;
            case Key.Enter:
                e.Handled = true;
                if (!e.IsRepeat) await PasteSelectedAsync();
                break;
            case Key.Up or Key.Down when Query.IsKeyboardFocusWithin && Results.Items.Count > 0:
                e.Handled = true;
                Results.SelectedIndex = Math.Clamp(Results.SelectedIndex + (e.Key == Key.Up ? -1 : 1), 0, Results.Items.Count - 1);
                Results.ScrollIntoView(Results.SelectedItem);
                break;
        }
    }

    private ScrollViewer? _resultsScroll;

    private void Results_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.OriginalSource is not ScrollViewer viewer || viewer.TemplatedParent != Results) return;
        _resultsScroll = viewer;
        BackToTop.Visibility = e.VerticalOffset > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void BackToTop_Click(object sender, RoutedEventArgs e)
    {
        _resultsScroll?.ScrollToTop();
        Query.Focus();
    }

    private async void Results_Click(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject element
            || ItemsControl.ContainerFromElement(Results, element) is not ListBoxItem { Content: ClipboardHistoryStore.Entry entry })
            return;

        e.Handled = true;
        await PasteEntryAsync(entry);
    }
    private async void Paste_Click(object sender, RoutedEventArgs e) => await PasteSelectedAsync();
    private void Dismiss_Click(object sender, RoutedEventArgs e) { if (!_busy) Hide(); }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (Results.SelectedItem is ClipboardHistoryStore.Entry entry)
        {
            await ChangeHistoryAsync(async () =>
            {
                await _store.DeleteAsync(entry);
                _thumbnails.Remove(entry.FilePath);
            });
        }
    }

    private async void Clear_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _store.Entries.Count == 0) return;
        _busy = true;
        try
        {
            if (MessageBox.Show(this, "清空即用保存的全部剪贴板历史？", Title, MessageBoxButton.OKCancel,
                    MessageBoxImage.Question, MessageBoxResult.Cancel) == MessageBoxResult.OK)
            {
                await _store.ClearAsync();
                _thumbnails.Clear();
                _thumbnailOrder.Clear();
            }
        }
        catch (Exception error)
        {
            DiagnosticLog.Write($"清空剪贴板历史失败：{error.GetType().Name}。");
            Status.Text = "清空失败";
        }
        finally { _busy = false; }
    }

    private async Task ChangeHistoryAsync(Func<Task> action)
    {
        try { await action(); }
        catch (Exception error)
        {
            DiagnosticLog.Write($"删除剪贴板历史失败：{error.GetType().Name}。");
            Status.Text = "删除失败";
        }
    }
}
