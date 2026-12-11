using System.Text;
using System.Windows.Media.Imaging;

namespace Jiyong.Spike.Services;

internal sealed class ClipboardHistoryStore
{
    internal const int DefaultCapacityMb = 50;
    internal const int MaximumCapacityMb = 500;
    private const int AllocationUnit = 4096;
    private readonly string _directory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "JiyongSpike", "ClipboardHistory");
    private readonly List<Entry> _entries = [];
    private readonly SemaphoreSlim _io = new(1);
    private Entry[] _snapshot = [];
    private long _bytes;
    private long _lastStamp;
    private bool _loaded;
    private long _revision;

    internal sealed record Entry(string FilePath, long Bytes, string? Text)
    {
        public string Title { get; } = Text is null ? "图片" : Text[..Math.Min(180, Text.Length)].Trim();
        public bool IsImage => Text is null;
    }

    internal IReadOnlyList<Entry> Entries => Volatile.Read(ref _snapshot);
    internal event Action? Changed;

    internal Task ApplyCapacityAsync(int capacity) => RunAsync(() => Trim(CapacityBytes(capacity)));

    internal Task AddAsync(string? text, BitmapSource? image, int capacity) => RunAsync(() =>
    {
        var limit = CapacityBytes(capacity);
        if (text is not null && (_entries.FirstOrDefault()?.Text == text || Encoding.UTF8.GetByteCount(text) > limit))
            return;
        if (text is null && image is null) return;

        Directory.CreateDirectory(_directory);
        _lastStamp = Math.Max(DateTime.UtcNow.Ticks, _lastStamp + 1);
        var path = Path.Combine(_directory, $"{_lastStamp:D19}" + (text is null ? ".png" : ".txt"));
        var temporary = path + ".tmp";
        try
        {
            using (var stream = File.Create(temporary))
            {
                if (text is not null)
                {
                    using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true);
                    writer.Write(text);
                }
                else
                {
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(image!));
                    encoder.Save(stream);
                }
            }

            var bytes = Charge(new FileInfo(temporary).Length);
            if (bytes > limit) return;
            Trim(limit - bytes);
            File.Move(temporary, path);
            _entries.Insert(0, new Entry(path, bytes, text));
            _bytes += bytes;
            _revision++;
        }
        finally
        {
            File.Delete(temporary);
        }
    });

    internal Task DeleteAsync(Entry entry) => RunAsync(() =>
    {
        var index = _entries.IndexOf(entry);
        if (index >= 0) RemoveAt(index);
    });

    internal Task ClearAsync() => RunAsync(() => Trim(0));

    internal Task<BitmapSource> ReadImageAsync(Entry entry, int decodeWidth = 0, CancellationToken cancellation = default) =>
        Task.Run(() => ReadImage(entry, decodeWidth), cancellation);

    private static BitmapSource ReadImage(Entry entry, int decodeWidth)
    {
        using var stream = new FileStream(entry.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.StreamSource = stream;
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        if (decodeWidth > 0)
        {
            // Read the PNG dimensions without decoding full-sized pixels.
            var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
            if (frame.PixelHeight > frame.PixelWidth)
                bitmap.DecodePixelHeight = Math.Min(frame.PixelHeight, decodeWidth);
            else
                bitmap.DecodePixelWidth = Math.Min(frame.PixelWidth, decodeWidth);
            stream.Position = 0;
        }
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    private async Task RunAsync(Action action)
    {
        await _io.WaitAsync();
        try
        {
            await Task.Run(() =>
            {
                var previous = _revision;
                try
                {
                    EnsureLoaded();
                    action();
                }
                finally
                {
                    if (_revision != previous)
                    {
                        Volatile.Write(ref _snapshot, _entries.ToArray());
                        Changed?.Invoke();
                    }
                }
            });
        }
        finally { _io.Release(); }
    }

    private void EnsureLoaded()
    {
        if (_loaded) return;
        _entries.Clear();
        _bytes = 0;
        if (Directory.Exists(_directory))
        {
            foreach (var path in Directory.EnumerateFiles(_directory).OrderByDescending(Path.GetFileName, StringComparer.Ordinal))
            {
                var extension = Path.GetExtension(path);
                if (!long.TryParse(Path.GetFileNameWithoutExtension(path), out var stamp))
                {
                    if (extension == ".tmp") File.Delete(path);
                    continue;
                }
                if (extension is not (".txt" or ".png")) continue;
                var bytes = Charge(new FileInfo(path).Length);
                var text = extension == ".txt" ? File.ReadAllText(path) : null;
                _entries.Add(new Entry(path, bytes, text));
                _bytes += bytes;
                _lastStamp = Math.Max(_lastStamp, stamp);
            }
        }
        _loaded = true;
        _revision++;
    }

    private void Trim(long limit)
    {
        while (_bytes > limit) RemoveAt(_entries.Count - 1);
    }

    private void RemoveAt(int index)
    {
        var entry = _entries[index];
        File.Delete(entry.FilePath);
        _entries.RemoveAt(index);
        _bytes -= entry.Bytes;
        _revision++;
    }

    private static long CapacityBytes(int capacity) => Math.Clamp(capacity, 1, MaximumCapacityMb) * 1024L * 1024;
    private static long Charge(long bytes) => Math.Max(AllocationUnit, (bytes + AllocationUnit - 1) / AllocationUnit * AllocationUnit);
}
