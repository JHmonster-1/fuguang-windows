using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Jiyong.Spike.Services;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
        var test = RunAsync();
        var frame = new DispatcherFrame();
        _ = test.ContinueWith(_ => dispatcher.BeginInvoke(new Action(() => frame.Continue = false)),
            TaskScheduler.Default);
        Dispatcher.PushFrame(frame);
        test.GetAwaiter().GetResult();
        Console.WriteLine("WPF capture frame, async HTTP, decoded image and text fallback verified.");
    }

    private static async Task RunAsync()
    {
        var thread = Environment.CurrentManagedThreadId;
        foreach (var (width, height) in new[] { (320, 180), (5000, 96), (96, 5000) })
        {
            var stride = width * 4;
            var pixels = new byte[stride * height];
            Array.Fill(pixels, (byte)255);
            var raw = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(raw));
            using var output = new MemoryStream();
            encoder.Save(output);
            BitmapFrame captured;
            using (var stream = new MemoryStream(output.ToArray(), writable: false))
            {
                captured = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                captured.Freeze();
            }
            using var http = new HttpClient(new EchoHandler());
            var result = await VolcengineImageTranslationService.TranslateWithClientAsync(captured,
                "en", "fixture-ak", "fixture-sk", new VolcengineImageTranslationClient(http), CancellationToken.None);
            if (Environment.CurrentManagedThreadId != thread || result.PastedImage is not { IsFrozen: true }
                || Math.Max(result.PastedImage.PixelWidth, result.PastedImage.PixelHeight) != Math.Min(4096, Math.Max(width, height)))
                throw new InvalidOperationException("WPF result thread, frozen state or dimensions incorrect.");
        }

        using var textHttp = new HttpClient(new EchoHandler(textOnly: true));
        var textSource = BitmapSource.Create(20, 20, 96, 96, PixelFormats.Bgra32, null, new byte[1600], 80);
        var textResult = await VolcengineImageTranslationService.TranslateWithClientAsync(textSource,
            "en", "fixture-ak", "fixture-sk", new VolcengineImageTranslationClient(textHttp), CancellationToken.None);
        if (textResult.PastedImage != null || textResult.TranslatedText != "hello")
            throw new InvalidOperationException("Text-only response fallback failed.");
    }

    private sealed class EchoHandler(bool textOnly = false) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            // Force real asynchronous completion, not an already-completed mock task.
            await Task.Delay(30, token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            var image = doc.RootElement.GetProperty("Image").GetString()!;
            if (Convert.FromBase64String(image).Length > 4_000_000)
                throw new InvalidOperationException("Encoded capture exceeds byte limit.");
            var body = JsonSerializer.Serialize(new
            {
                Image = textOnly ? "" : image,
                TextBlocks = new[] { new { Text = "你好", Translation = "hello", DetectedLanguage = "zh" } }
            });
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }
}
