using System.Buffers.Binary;
using System.Text;
using System.Windows.Media;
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
        public bool IsImage => FilePath.EndsWith(".png", StringComparison.OrdinalIgnoreCase);
        public string Title
        {
            get
            {
                if (IsImage) return "图片";
                if (Text is not null) return Text[..Math.Min(180, Text.Length)].Trim();
                using var reader = File.OpenText(FilePath);
                Span<char> preview = stackalloc char[180];
                return preview[..reader.ReadBlock(preview)].Trim().ToString();
            }
        }

        internal string ReadText() => Text ?? File.ReadAllText(FilePath);
    }

    internal IReadOnlyList<Entry> Entries => Volatile.Read(ref _snapshot);
    internal event Action? Changed;

    internal Task ApplyCapacityAsync(int capacity) => RunAsync(() => Trim(CapacityBytes(capacity)));

    internal Task AddAsync(string? text, BitmapSource? image, int capacity) => RunAsync(() =>
    {
        var limit = CapacityBytes(capacity);
        if (text is not null && ((_entries.FirstOrDefault() is { IsImage: false } last && last.ReadText() == text) || Encoding.UTF8.GetByteCount(text) > limit))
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
            _entries.Insert(0, new Entry(path, bytes, text is { Length: <= 1024 } ? text : null));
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
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.CreateOptions = BitmapCreateOptions.PreservePixelFormat;
        if (decodeWidth > 0)
        {
            // Stored pictures are PNGs. Read IHDR before giving the stream to WPF.
            Span<byte> header = stackalloc byte[24];
            stream.ReadExactly(header);
            if (BinaryPrimitives.ReadUInt64BigEndian(header) != 0x89504E470D0A1A0AUL
                || !header[12..16].SequenceEqual("IHDR"u8))
                throw new InvalidDataException("剪贴板图片不是有效的 PNG。");

            var width = BinaryPrimitives.ReadInt32BigEndian(header[16..20]);
            var height = BinaryPrimitives.ReadInt32BigEndian(header[20..24]);
            if (width <= 0 || height <= 0)
                throw new InvalidDataException("剪贴板图片尺寸无效。");

            if (height > width)
                bitmap.DecodePixelHeight = Math.Min(height, decodeWidth);
            else
                bitmap.DecodePixelWidth = Math.Min(width, decodeWidth);
            stream.Position = 0;
        }
        bitmap.StreamSource = stream;
        bitmap.EndInit();
        bitmap.Freeze();
        if (decodeWidth == 0) return RepairBitmap(bitmap);
        if (HasVisiblePixels(bitmap)) return bitmap;

        // Scaling may have discarded RGB from zero-alpha legacy clipboard bitmaps.
        var full = ReadImage(entry, 0);
        var scale = Math.Min(1d, (double)decodeWidth / Math.Max(full.PixelWidth, full.PixelHeight));
        var preview = new TransformedBitmap(full, new ScaleTransform(scale, scale));
        preview.Freeze();
        return preview;
    }

    private static bool HasVisiblePixels(BitmapSource source)
    {
        if (source.Format != PixelFormats.Bgra32 && source.Format != PixelFormats.Pbgra32) return true;
        int stride = checked(source.PixelWidth * 4);
        var buffer = new byte[checked(stride * Math.Min(16, source.PixelHeight))];
        for (int y = 0; y < source.PixelHeight; y += 16)
        {
            int rows = Math.Min(16, source.PixelHeight - y);
            source.CopyPixels(new Int32Rect(0, y, source.PixelWidth, rows), buffer, stride, 0);
            for (int i = 3; i < rows * stride; i += 4)
                if (buffer[i] != 0) return true;
        }
        return false;
    }

    internal static BitmapSource RepairBitmap(BitmapSource source)
    {
        if (HasVisiblePixels(source)) return source;
        var stride = checked(source.PixelWidth * 4);
        var pixels = new byte[checked(stride * source.PixelHeight)];
        source.CopyPixels(pixels, stride, 0);
        if (!pixels.AsSpan().ContainsAnyExcept((byte)0))
            throw new InvalidDataException("图片没有可恢复的像素。");
        for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
        var result = BitmapSource.Create(source.PixelWidth, source.PixelHeight, source.DpiX, source.DpiY,
            PixelFormats.Bgra32, null, pixels, stride);
        result.Freeze();
        return result;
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
                var text = extension == ".txt" && _entries.Count < 30 && bytes <= AllocationUnit ? File.ReadAllText(path) : null;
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
