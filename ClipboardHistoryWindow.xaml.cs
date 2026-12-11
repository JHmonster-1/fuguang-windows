using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Jiyong.Spike.Services;

namespace Jiyong.Spike;

public partial class ClipboardHistoryWindow : Window
{
    private readonly ClipboardHistoryStore _store;
    private readonly Func<ClipboardHistoryStore.Entry, IntPtr, Task> _paste;
    private CancellationTokenSource? _search;
    private IntPtr _target;
    private bool _busy;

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
        _target = target;
        Query.Clear();
        Results.ItemsSource = _store.Entries;
        SelectFirst();
        Show();
        Activate();
        Query.Focus();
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
                var matches = await Task.Run(() =>
                {
                    var terms = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                        .Select(term => term.ToUpperInvariant()).ToArray();
                    var found = new List<ClipboardHistoryStore.Entry>();
                    foreach (var entry in snapshot)
                    {
                        search.Token.ThrowIfCancellationRequested();
                        var content = entry.Text ?? entry.Title;
                        if (terms.All(term => FuzzyMatch(content, term))) found.Add(entry);
                    }
                    return found;
                }, search.Token);
                if (search.IsCancellationRequested) return;
                Results.ItemsSource = matches;
            }
            SelectFirst();
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (ReferenceEquals(_search, search)) _search = null;
        }
    }

    private static bool FuzzyMatch(string text, string term)
    {
        if (text.Contains(term, StringComparison.OrdinalIgnoreCase)) return true;
        var matched = 0;
        foreach (var character in text)
        {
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
        if (_busy || _search is not null) return;
        _busy = true;
        try
        {
            await _paste(entry, _target);
            Hide();
        }
        catch (Exception error)
        {
            DiagnosticLog.Write($"粘贴历史内容失败：{error.GetType().Name}。");
            Status.Text = "无法自动粘贴，请检查目标窗口或手动按 Ctrl+V。";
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
                await PasteSelectedAsync();
                break;
            case Key.Up or Key.Down when Query.IsKeyboardFocusWithin && Results.Items.Count > 0:
                e.Handled = true;
                Results.SelectedIndex = Math.Clamp(Results.SelectedIndex + (e.Key == Key.Up ? -1 : 1), 0, Results.Items.Count - 1);
                Results.ScrollIntoView(Results.SelectedItem);
                break;
        }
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
        if (Results.SelectedItem is ClipboardHistoryStore.Entry entry)
            await ChangeHistoryAsync(() => _store.DeleteAsync(entry));
    }

    private async void Clear_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _store.Entries.Count == 0) return;
        _busy = true;
        try
        {
            if (MessageBox.Show(this, "清空即用保存的全部剪贴板历史？", Title, MessageBoxButton.OKCancel,
                    MessageBoxImage.Question, MessageBoxResult.Cancel) == MessageBoxResult.OK)
                await _store.ClearAsync();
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
