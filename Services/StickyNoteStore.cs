using System.Text.Json;
using System.Windows.Media.Imaging;

namespace Jiyong.Spike.Services;

internal sealed record StickyNote(Guid Id, DateTimeOffset CreatedAt, string Markdown = "", bool Topmost = true)
{
    internal string Title
    {
        get
        {
            var first = Markdown.Split('\n').FirstOrDefault(line => !string.IsNullOrWhiteSpace(line))?.Trim();
            if (string.IsNullOrEmpty(first)) return "空白便签";
            if (first.StartsWith("![", StringComparison.Ordinal)) return "图片便签";
            return first.Length <= 36 ? first : first[..36] + "…";
        }
    }
}

internal sealed class StickyNoteStore
{
    internal const int DesktopLimit = 20;
    internal const int DefaultLimit = 20;
    internal const int MaximumLimit = 100;
    private readonly string _directory;
    private readonly string _indexPath;
    private readonly object _writeGate = new();
    private volatile List<StickyNote> _notes;

    public StickyNoteStore()
    {
        _directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "JiyongSpike", "StickyNotes");
        _indexPath = Path.Combine(_directory, "notes.json");
        _notes = File.Exists(_indexPath)
            ? JsonSerializer.Deserialize<List<StickyNote>>(File.ReadAllText(_indexPath))
                ?? throw new InvalidDataException("无法读取已保存的便签。")
            : [];
        for (var i = 0; i < _notes.Count; i++)
        {
            var path = DraftPath(_notes[i].Id);
            if (!File.Exists(path)) continue;
            var saved = JsonSerializer.Deserialize<StickyNote>(File.ReadAllText(path));
            if (saved is null || saved.Id != _notes[i].Id)
                throw new InvalidDataException("便签增量文件无效。");
            _notes[i] = saved;
        }
    }

    internal IEnumerable<StickyNote> NewestFirst => _notes.AsEnumerable().Reverse();
    internal event Action? Changed;

    internal StickyNote? Find(Guid id) => _notes.FirstOrDefault(note => note.Id == id);

    internal Guid[] Create(int limit, StickyNote note)
    {
        lock (_writeGate)
        {
            limit = Math.Clamp(limit, 1, MaximumLimit);
            var evicted = _notes.Take(Math.Max(0, _notes.Count + 1 - limit)).Select(item => item.Id).ToArray();
            Commit([.. _notes.Skip(evicted.Length), note]);
            foreach (var id in evicted) DeleteImages(id);
            return evicted;
        }
    }

    internal void Delete(Guid id)
    {
        lock (_writeGate)
        {
            if (Find(id) is null) return;
            Commit(_notes.Where(note => note.Id != id).ToList());
            DeleteImages(id);
        }
    }

    private void DeleteImages(Guid id)
    {
        try
        {
            var images = ImageDirectory(id);
            if (Directory.Exists(images)) Directory.Delete(images, recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            DiagnosticLog.Write($"清理便签图片失败：{error.GetType().Name}。");
        }
    }

    internal void Update(StickyNote note)
    {
        lock (_writeGate)
        {
            var index = _notes.FindIndex(item => item.Id == note.Id);
            if (index < 0 || _notes[index] == note) return;
            var next = new List<StickyNote>(_notes) { [index] = note };
            Directory.CreateDirectory(ImageDirectory(note.Id));
            WriteAtomic(DraftPath(note.Id), note);
            _notes = next;
            Changed?.Invoke();
        }
    }

    internal string SaveImage(Guid noteId, BitmapSource bitmap)
    {
        lock (_writeGate)
        {
            if (!_notes.Any(item => item.Id == noteId))
            {
                throw new InvalidOperationException("这条便签已被新的便签替换。");
            }

            var name = $"{Guid.NewGuid():N}.png";
            var directory = ImageDirectory(noteId);
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, name);
            var temporary = path + ".tmp";
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
                {
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    encoder.Save(stream);
                    stream.Flush(flushToDisk: true);
                }
                File.Move(temporary, path);
                return "images/" + name;
            }
            finally
            {
                File.Delete(temporary);
            }
        }
    }

    internal string? GetImagePath(Guid noteId, string? url)
    {
        const string prefix = "images/";
        if (url is null || !url.StartsWith(prefix, StringComparison.Ordinal)
            || url.Length != prefix.Length + 36 || !url.EndsWith(".png", StringComparison.Ordinal)
            || !Guid.TryParseExact(url.AsSpan(prefix.Length, 32), "N", out var image))
        {
            return null;
        }
        return Path.Combine(ImageDirectory(noteId), $"{image:N}.png");
    }

    internal BitmapSource? LoadImage(Guid noteId, string? url, int decodeWidth)
    {
        var path = GetImagePath(noteId, url);
        if (path is null || !File.Exists(path)) return null;
        try
        {
            using var stream = File.OpenRead(path);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = stream;
            bitmap.DecodePixelWidth = decodeWidth;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception error)
        {
            DiagnosticLog.Write($"读取便签图片失败：{error.GetType().Name}。");
            return null;
        }
    }

    private string ImageDirectory(Guid id) => Path.Combine(_directory, id.ToString("N"));

    private void Commit(List<StickyNote> next)
    {
        Directory.CreateDirectory(_directory);
        WriteAtomic(_indexPath, next);
        _notes = next;
        Changed?.Invoke();
    }

    private string DraftPath(Guid id) => Path.Combine(ImageDirectory(id), "note.json");

    private static void WriteAtomic<T>(string path, T value)
    {
        var temporary = path + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, value);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
