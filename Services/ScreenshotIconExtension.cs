using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using SharpVectors.Converters;
using SharpVectors.Renderers.Wpf;

namespace Jiyong.Spike.Services;

// Cache immutable vector drawings, not windows or desktop-sized screenshots.
public sealed class ScreenshotIconExtension : MarkupExtension
{
    private static readonly Dictionary<string, DrawingImage> Images = new(StringComparer.Ordinal);

    public ScreenshotIconExtension(string path) => Path = path;

    public string Path { get; }

    public override object ProvideValue(IServiceProvider serviceProvider) => GetImage(Path);

    private static DrawingImage GetImage(string path)
    {
        // All access runs on the application dispatcher, including idle warm-up.
        if (Images.TryGetValue(path, out var image))
        {
            return image;
        }

        var resource = Application.GetResourceStream(new Uri(path, UriKind.Relative))
            ?? throw new InvalidOperationException($"Missing screenshot icon: {path}");
        using var stream = resource.Stream;
        using var reader = new FileSvgReader(new WpfDrawingSettings
        {
            IncludeRuntime = false,
            TextAsGeometry = true
        });
        var drawing = reader.Read(stream)
            ?? throw new InvalidOperationException($"Invalid screenshot icon: {path}");
        image = new DrawingImage(drawing);
        image.Freeze();
        Images.Add(path, image);
        return image;
    }

    public static async Task WarmUpAsync()
    {
        try
        {
            // Icons are embedded resources; use their fixed toolbar asset list.
            string[] names = ["move", "selected-move", "note", "serial-frame",
                "rectangle", "selected-rectangle", "ellipse", "selected-ellipse",
                "arrow-icon", "selected-arrow-icon", "text", "selected-text",
                "highlight", "mosaic", "selected-mosaic", "brush", "selected-brush",
                "watermark", "selected-watermark", "settings", "undo", "redo", "ocr",
                "longshot", "record", "delay", "close", "pin", "copy", "download"];
            foreach (var name in names)
            {
                await Application.Current.Dispatcher.InvokeAsync(
                    () => GetImage($"/Assets/ScreenshotToolbar/{name}.svg"),
                    DispatcherPriority.ApplicationIdle);
            }
        }
        catch (Exception error)
        {
            DiagnosticLog.Write($"截图图标预加载失败，将在使用时加载：{error.Message}");
        }
    }
}
