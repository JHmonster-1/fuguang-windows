using System.Threading.Channels;

namespace Jiyong.Spike.Services;

public static class DiagnosticLog
{
    private static readonly string LogDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "JiyongSpike");
    public static string LogPath { get; } = Path.Combine(LogDirectory, "spike.log");
    private static readonly Channel<string> Messages = Channel.CreateBounded<string>(
        new BoundedChannelOptions(1024) { SingleReader = true, FullMode = BoundedChannelFullMode.DropOldest });
    private static readonly Task Writer = Task.Run(WriteBatchesAsync);

    public static void Write(string message) =>
        Messages.Writer.TryWrite($"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {message}");

    private static async Task WriteBatchesAsync()
    {
        while (await Messages.Reader.WaitToReadAsync())
        {
            await Task.Delay(100);
            var batch = new List<string>();
            while (batch.Count < 256 && Messages.Reader.TryRead(out var line)) batch.Add(line);
            try
            {
                Directory.CreateDirectory(LogDirectory);
                if (File.Exists(LogPath) && new FileInfo(LogPath).Length >= 4 * 1024 * 1024)
                    File.Move(LogPath, LogPath + ".old", true);
                File.AppendAllLines(LogPath, batch);
            }
            catch (Exception) { /* Logging must not interrupt the app. */ }
        }
    }

    internal static void Flush()
    {
        Messages.Writer.TryComplete();
        Writer.Wait(TimeSpan.FromSeconds(1));
    }
}
