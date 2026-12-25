using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Jiyong.Spike.Services;

public sealed record VolcengineImageTranslationResult(
    BitmapSource? PastedImage,
    string SourceText,
    string TranslatedText,
    string SourceLanguage,
    string TargetLanguage);

public sealed class VolcengineImageTranslationService
{
    public const string AccessKeyIdEnvironmentVariable = "JIYONG_VOLCENGINE_TRANSLATE_ACCESS_KEY_ID";
    public const string SecretAccessKeyEnvironmentVariable = "JIYONG_VOLCENGINE_TRANSLATE_SECRET_ACCESS_KEY";

    private const int MaximumImageDimension = 4096;
    private const string CredentialFileName = "volcengine-image-translation.credentials";
    private static readonly byte[] CredentialEntropy = Encoding.UTF8.GetBytes("Jiyong.VolcengineImageTranslation.v1");
    private static readonly HttpClient HttpClient = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(35),
        MaxResponseContentBufferSize = 32 * 1024 * 1024
    };

    private static string CredentialPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "JiyongSpike",
        CredentialFileName);

    public bool HasCredentials => TryGetCredentials(out _, out _);

    public bool TryGetConfiguredAccessKeyId(out string accessKeyId)
    {
        return TryGetCredentials(out accessKeyId, out _);
    }

    public void SaveCredentials(string accessKeyId, string secretAccessKey)
    {
        accessKeyId = accessKeyId.Trim();
        secretAccessKey = secretAccessKey.Trim();
        if (string.IsNullOrWhiteSpace(accessKeyId) || string.IsNullOrWhiteSpace(secretAccessKey)
            || accessKeyId.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_'))
        {
            throw new ArgumentException("请填写有效的 AK 和 SK。");
        }

        var json = JsonSerializer.SerializeToUtf8Bytes(new StoredCredentials(accessKeyId, secretAccessKey));
        var encrypted = ProtectedData.Protect(json, CredentialEntropy, DataProtectionScope.CurrentUser);
        var directory = Path.GetDirectoryName(CredentialPath)
            ?? throw new InvalidOperationException("无法确定凭据保存目录。");
        Directory.CreateDirectory(directory);
        var temporaryPath = CredentialPath + ".tmp";
        File.WriteAllBytes(temporaryPath, encrypted);
        File.Move(temporaryPath, CredentialPath, overwrite: true);
    }

    public void ClearCredentials()
    {
        if (File.Exists(CredentialPath)) File.Delete(CredentialPath);
    }

    public async Task<VolcengineImageTranslationResult> TranslateAsync(
        BitmapSource image,
        string targetLanguage,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (!TryGetCredentials(out var accessKeyId, out var secretAccessKey))
        {
            throw new VolcengineImageTranslationException(
                "火山引擎图片翻译尚未配置 AK 和 SK。",
                "credentials_missing");
        }

        return await TranslateWithClientAsync(image, targetLanguage, accessKeyId, secretAccessKey,
            new VolcengineImageTranslationClient(HttpClient), cancellationToken);
    }

    // WPF image objects remain on the caller's dispatcher. Keep the network operation
    // asynchronous and stage diagnostics free of request bodies, keys or OCR text.
    internal static async Task<VolcengineImageTranslationResult> TranslateWithClientAsync(
        BitmapSource image, string targetLanguage, string accessKeyId, string secretAccessKey,
        VolcengineImageTranslationClient client, CancellationToken cancellationToken)
    {
        byte[] encodedImage;
        try
        {
            encodedImage = EncodeImage(image);
        }
        catch (Exception error) when (error is not VolcengineImageTranslationException and not OperationCanceledException)
        {
            LogStageFailure("encode", error);
            throw;
        }

        VolcengineTranslationPayload payload;
        try
        {
            payload = await client.TranslateAsync(encodedImage,
                VolcengineImageTranslationClient.NormalizeTarget(targetLanguage),
                accessKeyId, secretAccessKey, cancellationToken);
        }
        catch (Exception error) when (error is not VolcengineImageTranslationException and not OperationCanceledException)
        {
            LogStageFailure("request", error);
            throw;
        }

        BitmapSource? translatedImage = null;
        if (payload.ImageBytes is { Length: > 0 } imageBytes)
        {
            try
            {
                using var stream = new MemoryStream(imageBytes, writable: false);
                var bitmap = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                if (bitmap.PixelWidth > MaximumImageDimension || bitmap.PixelHeight > MaximumImageDimension)
                    throw new NotSupportedException("Invalid returned image dimensions.");
                bitmap.Freeze();
                translatedImage = bitmap;
            }
            catch (Exception error) when (error is ArgumentException or FormatException or NotSupportedException or IOException or InvalidOperationException)
            {
                LogStageFailure("decode", error);
            }
        }
        if (translatedImage is null && string.IsNullOrWhiteSpace(payload.TranslatedText))
            throw new VolcengineImageTranslationException("火山引擎未返回可展示的译文图或文本。", "invalid_image");

        return new VolcengineImageTranslationResult(translatedImage, payload.SourceText,
            payload.TranslatedText, payload.SourceLanguage, VolcengineImageTranslationClient.NormalizeTarget(targetLanguage));
    }

    internal static void LogStageFailure(string stage, Exception error)
    {
        // Only log method names (not exception messages, source paths, or user content).
        var frames = (new System.Diagnostics.StackTrace(error, false).GetFrames() ?? [])
            .Take(6).Select(frame =>
            {
                var method = frame.GetMethod();
                return $"{method?.DeclaringType?.FullName}.{method?.Name}";
            });
        DiagnosticLog.Write($"截图翻译失败：{stage} / {error.GetType().Name} / 0x{error.HResult:X8} / {string.Join(" > ", frames)}");
    }

    private static bool TryGetCredentials(out string accessKeyId, out string secretAccessKey)
    {
        accessKeyId = Environment.GetEnvironmentVariable(AccessKeyIdEnvironmentVariable)?.Trim() ?? string.Empty;
        secretAccessKey = Environment.GetEnvironmentVariable(SecretAccessKeyEnvironmentVariable)?.Trim() ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(accessKeyId) && !string.IsNullOrWhiteSpace(secretAccessKey))
        {
            return true;
        }

        try
        {
            if (!File.Exists(CredentialPath))
            {
                return false;
            }

            var encrypted = File.ReadAllBytes(CredentialPath);
            var json = ProtectedData.Unprotect(encrypted, CredentialEntropy, DataProtectionScope.CurrentUser);
            var credentials = JsonSerializer.Deserialize<StoredCredentials>(json);
            if (credentials is null
                || string.IsNullOrWhiteSpace(credentials.AccessKeyId)
                || string.IsNullOrWhiteSpace(credentials.SecretAccessKey))
            {
                return false;
            }

            accessKeyId = credentials.AccessKeyId.Trim();
            secretAccessKey = credentials.SecretAccessKey.Trim();
            return true;
        }
        catch (Exception error) when (error is CryptographicException or IOException or UnauthorizedAccessException or JsonException)
        {
            DiagnosticLog.Write($"读取火山引擎图片翻译凭据失败：{error.GetType().Name}。");
            return false;
        }
    }

    // No inherited Baidu 3:1 padding or minimum edge; only fit the documented
    // 4096 x 4096 and 4 MB limits. Prefer lossless PNG, then compress/resize.
    internal static byte[] EncodeImage(BitmapSource source)
    {
        if (source.PixelWidth < 1 || source.PixelHeight < 1)
            throw new VolcengineImageTranslationException("截图选区为空，请重新框选。", "empty_image");

        // Stay under the decimal 4 MB interpretation as well as a 4 MiB interpretation.
        const int safeMaximumBytes = 4_000_000;
        var scale = Math.Min(1d, MaximumImageDimension / (double)Math.Max(source.PixelWidth, source.PixelHeight));
        for (var attempt = 0; attempt < 10; attempt++)
        {
            BitmapSource image = source;
            if (scale < 1d)
            {
                var width = Math.Max(1, (int)Math.Floor(source.PixelWidth * scale));
                var height = Math.Max(1, (int)Math.Floor(source.PixelHeight * scale));
                // Use explicit final pixel dimensions, so very thin selections never round to zero.
                image = new TransformedBitmap(source,
                    new ScaleTransform(width / (double)source.PixelWidth, height / (double)source.PixelHeight));
                if (image.CanFreeze) image.Freeze();
            }
            var png = EncodeWith(new PngBitmapEncoder(), image);
            if (png.Length <= safeMaximumBytes) return png;
            foreach (var quality in new[] { 92, 80, 65 })
            {
                var jpeg = EncodeWith(new JpegBitmapEncoder { QualityLevel = quality }, image);
                if (jpeg.Length <= safeMaximumBytes) return jpeg;
            }
            scale *= 0.8d;
        }
        throw new VolcengineImageTranslationException("截图超过火山引擎图片限制，请缩小选区后重试。", "image_too_large");
    }

    private static byte[] EncodeWith(BitmapEncoder encoder, BitmapSource image)
    {
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private sealed record StoredCredentials(string AccessKeyId, string SecretAccessKey);
}
