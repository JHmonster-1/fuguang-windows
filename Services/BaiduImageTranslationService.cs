using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Jiyong.Spike.Services;

public sealed record BaiduImageTranslationResult(
    BitmapSource? PastedImage,
    string SourceText,
    string TranslatedText,
    string SourceLanguage,
    string TargetLanguage);

public sealed class BaiduImageTranslationService
{
    public const string AppIdEnvironmentVariable = "JIYONG_BAIDU_TRANSLATE_APP_ID";
    public const string AppSecretEnvironmentVariable = "JIYONG_BAIDU_TRANSLATE_APP_SECRET";

    private const int MaximumImageBytes = 4 * 1024 * 1024;
    private const int MaximumImageDimension = 4096;
    private const int MinimumImageDimension = 30;
    private const double MaximumAspectRatio = 3;
    private const string CredentialFileName = "baidu-image-translation.credentials";
    private static readonly byte[] CredentialEntropy = Encoding.UTF8.GetBytes("Jiyong.BaiduImageTranslation.v1");
    private static readonly Uri TranslationEndpoint = new("https://fanyi-api.baidu.com/api/trans/sdk/picture");
    private static readonly HttpClient HttpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(35)
    };

    private static string CredentialPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "JiyongSpike",
        CredentialFileName);

    public bool HasCredentials => TryGetCredentials(out _, out _);

    public bool TryGetConfiguredAppId(out string appId)
    {
        return TryGetCredentials(out appId, out _);
    }

    public void SaveCredentials(string appId, string appSecret)
    {
        appId = appId.Trim();
        appSecret = appSecret.Trim();
        if (string.IsNullOrWhiteSpace(appId) || string.IsNullOrWhiteSpace(appSecret))
        {
            throw new ArgumentException("APP ID 和密钥均不能为空。");
        }

        var json = JsonSerializer.SerializeToUtf8Bytes(new StoredCredentials(appId, appSecret));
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
        try
        {
            if (File.Exists(CredentialPath))
            {
                File.Delete(CredentialPath);
            }
        }
        catch (IOException error)
        {
            DiagnosticLog.Write($"清除百度图片翻译凭据失败：{error.GetType().Name}。");
        }
        catch (UnauthorizedAccessException error)
        {
            DiagnosticLog.Write($"清除百度图片翻译凭据失败：{error.GetType().Name}。");
        }
    }

    public async Task<BaiduImageTranslationResult> TranslateAsync(
        BitmapSource image,
        string targetLanguage,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (!TryGetCredentials(out var appId, out var appSecret))
        {
            throw new BaiduImageTranslationException(
                "百度图片翻译尚未配置 APP ID 和密钥。",
                "credentials_missing");
        }

        var encodedImage = EncodeImage(image);
        return await TranslateImageAsync(
            encodedImage,
            targetLanguage,
            appId,
            appSecret,
            cancellationToken);
    }

    private static bool TryGetCredentials(out string appId, out string appSecret)
    {
        appId = Environment.GetEnvironmentVariable(AppIdEnvironmentVariable)?.Trim() ?? string.Empty;
        appSecret = Environment.GetEnvironmentVariable(AppSecretEnvironmentVariable)?.Trim() ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(appId) && !string.IsNullOrWhiteSpace(appSecret))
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
                || string.IsNullOrWhiteSpace(credentials.AppId)
                || string.IsNullOrWhiteSpace(credentials.AppSecret))
            {
                return false;
            }

            appId = credentials.AppId.Trim();
            appSecret = credentials.AppSecret.Trim();
            return true;
        }
        catch (Exception error) when (error is CryptographicException or IOException or JsonException)
        {
            DiagnosticLog.Write($"读取百度图片翻译凭据失败：{error.GetType().Name}。");
            return false;
        }
    }

    private static async Task<BaiduImageTranslationResult> TranslateImageAsync(
        EncodedImage encodedImage,
        string targetLanguage,
        string appId,
        string appSecret,
        CancellationToken cancellationToken)
    {
        var salt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString();
        const string cuid = "JiyongWindows";
        const string mac = "Jiyong";
        var imageMd5 = ComputeMd5(encodedImage.Bytes);
        var sign = ComputeMd5(appId + imageMd5 + salt + cuid + mac + appSecret);
        var query = new Dictionary<string, string>
        {
            ["from"] = "auto",
            ["to"] = targetLanguage,
            ["appid"] = appId,
            ["salt"] = salt,
            ["cuid"] = cuid,
            ["mac"] = mac,
            ["version"] = "3",
            ["paste"] = "1",
            ["sign"] = sign
        };
        var requestUri = new UriBuilder(TranslationEndpoint)
        {
            Query = string.Join("&", query.Select(item =>
                Uri.EscapeDataString(item.Key) + "=" + Uri.EscapeDataString(item.Value)))
        }.Uri;

        using var request = new HttpRequestMessage(HttpMethod.Post, requestUri);
        using var form = new MultipartFormDataContent();
        var imageContent = new ByteArrayContent(encodedImage.Bytes);
        imageContent.Headers.ContentType = new MediaTypeHeaderValue(encodedImage.ContentType);
        form.Add(imageContent, "image", encodedImage.FileName);
        request.Content = form;

        using var response = await HttpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        var json = await response.Content.ReadAsStringAsync(cancellationToken);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        if (!response.IsSuccessStatusCode)
        {
            throw new BaiduImageTranslationException(
                $"百度图片翻译请求失败（HTTP {(int)response.StatusCode}）。",
                "http_" + (int)response.StatusCode);
        }

        if (TryGetString(root, "error_code", out var errorCode) && errorCode != "0")
        {
            var errorMessage = TryGetString(root, "error_msg", out var message)
                ? message
                : "百度图片翻译返回错误。";
            throw new BaiduImageTranslationException(
                GetFriendlyErrorMessage(errorCode, errorMessage),
                errorCode);
        }

        var data = root;
        if (root.TryGetProperty("data", out var dataElement) && dataElement.ValueKind == JsonValueKind.Object)
        {
            data = dataElement;
        }

        TryGetString(data, "sumSrc", out var sourceText);
        TryGetString(data, "sumDst", out var translatedText);
        TryGetString(data, "from", out var sourceLanguage);
        TryGetString(data, "to", out var returnedTargetLanguage);

        BitmapSource? pastedImage = null;
        if (TryGetString(data, "pasteImg", out var pastedImageBase64)
            && !string.IsNullOrWhiteSpace(pastedImageBase64))
        {
            pastedImage = CropToOriginalSelection(
                DecodeImage(pastedImageBase64),
                encodedImage.ContentBounds);
        }

        if (pastedImage is null && string.IsNullOrWhiteSpace(translatedText))
        {
            throw new BaiduImageTranslationException(
                "百度图片翻译未返回可展示的译文，请调整选区后重试。",
                "empty_result");
        }

        return new BaiduImageTranslationResult(
            pastedImage,
            sourceText,
            translatedText,
            sourceLanguage,
            string.IsNullOrWhiteSpace(returnedTargetLanguage) ? targetLanguage : returnedTargetLanguage);
    }

    private static EncodedImage EncodeImage(BitmapSource source)
    {
        var shortestSide = Math.Min(source.PixelWidth, source.PixelHeight);
        var longestSide = Math.Max(source.PixelWidth, source.PixelHeight);
        if (shortestSide < MinimumImageDimension)
        {
            throw new BaiduImageTranslationException(
                $"截图选区过小，宽高均需至少为 {MinimumImageDimension} 像素。",
                "image_too_small");
        }

        BitmapSource image = source;
        if (longestSide > MaximumImageDimension)
        {
            var scale = MaximumImageDimension / (double)longestSide;
            image = new TransformedBitmap(source, new ScaleTransform(scale, scale));
            if (image.CanFreeze)
            {
                image.Freeze();
            }
        }

        var originalWidth = image.PixelWidth;
        var originalHeight = image.PixelHeight;
        var contentBounds = NormalizedBounds.Full;
        if (Math.Max(originalWidth, originalHeight)
            / (double)Math.Min(originalWidth, originalHeight) > MaximumAspectRatio)
        {
            image = PadToSupportedAspectRatio(image, out contentBounds);
            DiagnosticLog.Write(
                $"截图翻译自动补边：{originalWidth}×{originalHeight} -> {image.PixelWidth}×{image.PixelHeight}。");
        }

        var png = EncodeWith(new PngBitmapEncoder(), image);
        if (png.Length <= MaximumImageBytes)
        {
            return new EncodedImage(png, "image/png", "selection.png", contentBounds);
        }

        var jpeg = EncodeWith(new JpegBitmapEncoder { QualityLevel = 92 }, image);
        if (jpeg.Length > MaximumImageBytes)
        {
            throw new BaiduImageTranslationException(
                "截图图片超过百度接口 4 MB 限制，请缩小选区后重试。",
                "image_too_large");
        }

        return new EncodedImage(jpeg, "image/jpeg", "selection.jpg", contentBounds);
    }

    private static BitmapSource PadToSupportedAspectRatio(
        BitmapSource source,
        out NormalizedBounds contentBounds)
    {
        var targetWidth = source.PixelWidth;
        var targetHeight = source.PixelHeight;
        if (targetWidth > targetHeight * MaximumAspectRatio)
        {
            targetHeight = (int)Math.Ceiling(targetWidth / MaximumAspectRatio);
        }
        else
        {
            targetWidth = (int)Math.Ceiling(targetHeight / MaximumAspectRatio);
        }

        var offsetX = (targetWidth - source.PixelWidth) / 2;
        var offsetY = (targetHeight - source.PixelHeight) / 2;
        var dpiX = source.DpiX > 0 ? source.DpiX : 96;
        var dpiY = source.DpiY > 0 ? source.DpiY : 96;
        var scaleX = 96 / dpiX;
        var scaleY = 96 / dpiY;
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
        {
            var background = new SolidColorBrush(EstimateEdgeColor(source));
            if (background.CanFreeze)
            {
                background.Freeze();
            }

            drawing.DrawRectangle(
                background,
                null,
                new System.Windows.Rect(0, 0, targetWidth * scaleX, targetHeight * scaleY));
            drawing.DrawImage(
                source,
                new System.Windows.Rect(
                    offsetX * scaleX,
                    offsetY * scaleY,
                    source.PixelWidth * scaleX,
                    source.PixelHeight * scaleY));
        }

        var padded = new RenderTargetBitmap(
            targetWidth,
            targetHeight,
            dpiX,
            dpiY,
            PixelFormats.Pbgra32);
        padded.Render(visual);
        padded.Freeze();
        contentBounds = new NormalizedBounds(
            offsetX / (double)targetWidth,
            offsetY / (double)targetHeight,
            source.PixelWidth / (double)targetWidth,
            source.PixelHeight / (double)targetHeight);
        return padded;
    }

    private static Color EstimateEdgeColor(BitmapSource source)
    {
        BitmapSource pixels = source;
        if (source.Format != PixelFormats.Bgra32 && source.Format != PixelFormats.Pbgra32)
        {
            pixels = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        }

        var sampleWidth = Math.Min(8, pixels.PixelWidth);
        var sampleHeight = Math.Min(8, pixels.PixelHeight);
        var rectangles = new[]
        {
            new System.Windows.Int32Rect(0, 0, sampleWidth, sampleHeight),
            new System.Windows.Int32Rect(pixels.PixelWidth - sampleWidth, 0, sampleWidth, sampleHeight),
            new System.Windows.Int32Rect(0, pixels.PixelHeight - sampleHeight, sampleWidth, sampleHeight),
            new System.Windows.Int32Rect(
                pixels.PixelWidth - sampleWidth,
                pixels.PixelHeight - sampleHeight,
                sampleWidth,
                sampleHeight)
        };
        long red = 0;
        long green = 0;
        long blue = 0;
        long count = 0;
        foreach (var rectangle in rectangles)
        {
            var stride = rectangle.Width * 4;
            var buffer = new byte[stride * rectangle.Height];
            pixels.CopyPixels(rectangle, buffer, stride, 0);
            for (var index = 0; index < buffer.Length; index += 4)
            {
                var alpha = buffer[index + 3];
                if (alpha < 128)
                {
                    continue;
                }

                blue += buffer[index];
                green += buffer[index + 1];
                red += buffer[index + 2];
                count++;
            }
        }

        return count == 0
            ? Colors.White
            : Color.FromRgb(
                (byte)(red / count),
                (byte)(green / count),
                (byte)(blue / count));
    }

    private static BitmapSource CropToOriginalSelection(
        BitmapSource source,
        NormalizedBounds contentBounds)
    {
        if (contentBounds == NormalizedBounds.Full)
        {
            return source;
        }

        var left = Math.Clamp(
            (int)Math.Round(contentBounds.X * source.PixelWidth),
            0,
            source.PixelWidth - 1);
        var top = Math.Clamp(
            (int)Math.Round(contentBounds.Y * source.PixelHeight),
            0,
            source.PixelHeight - 1);
        var right = Math.Clamp(
            (int)Math.Round((contentBounds.X + contentBounds.Width) * source.PixelWidth),
            left + 1,
            source.PixelWidth);
        var bottom = Math.Clamp(
            (int)Math.Round((contentBounds.Y + contentBounds.Height) * source.PixelHeight),
            top + 1,
            source.PixelHeight);
        var cropped = new CroppedBitmap(
            source,
            new System.Windows.Int32Rect(left, top, right - left, bottom - top));
        if (cropped.CanFreeze)
        {
            cropped.Freeze();
        }

        return cropped;
    }

    private static byte[] EncodeWith(BitmapEncoder encoder, BitmapSource image)
    {
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private static BitmapSource DecodeImage(string base64)
    {
        var separatorIndex = base64.IndexOf(',');
        if (separatorIndex >= 0 && base64[..separatorIndex].Contains("base64", StringComparison.OrdinalIgnoreCase))
        {
            base64 = base64[(separatorIndex + 1)..];
        }

        var bytes = Convert.FromBase64String(base64);
        using var stream = new MemoryStream(bytes, writable: false);
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.StreamSource = stream;
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    private static string ComputeMd5(byte[] value)
    {
        return Convert.ToHexString(MD5.HashData(value)).ToLowerInvariant();
    }

    private static string ComputeMd5(string value)
    {
        return ComputeMd5(Encoding.UTF8.GetBytes(value));
    }

    private static string GetFriendlyErrorMessage(string errorCode, string fallback)
    {
        return errorCode switch
        {
            "52003" or "54001" => "百度图片翻译凭据或签名无效，请重新配置 APP ID 和密钥。",
            "54003" => "图片翻译请求过于频繁，请稍后重试。",
            "54004" => "百度图片翻译账户余额不足。",
            "54005" => "长图片请求过于频繁，请稍后重试。",
            "58000" => "当前百度应用尚未开通图片翻译服务。",
            "58001" => "目标翻译语言不受支持。",
            "69001" => "上传的截图数据无效，请重新框选。",
            "69002" => "图片识别超时，请稍后重试。",
            "69003" => "百度未能识别该图片，请调整选区后重试。",
            "69004" => "截图中未识别到可翻译文字。",
            "69005" => "截图图片超过百度接口 4 MB 限制。",
            "69006" => "截图尺寸不符合百度接口要求。",
            "69007" => "截图图片格式不受支持。",
            _ => string.IsNullOrWhiteSpace(fallback)
                ? "百度图片翻译失败，请稍后重试。"
                : fallback
        };
    }

    private static bool TryGetString(JsonElement element, string propertyName, out string value)
    {
        value = string.Empty;
        if (!element.TryGetProperty(propertyName, out var property))
        {
            return false;
        }

        var candidate = property.ValueKind switch
        {
            JsonValueKind.String => property.GetString(),
            JsonValueKind.Number => property.GetRawText(),
            _ => null
        };
        if (candidate is null)
        {
            return false;
        }

        value = candidate;
        return true;
    }

    private sealed record StoredCredentials(string AppId, string AppSecret);

    private sealed record EncodedImage(
        byte[] Bytes,
        string ContentType,
        string FileName,
        NormalizedBounds ContentBounds);

    private readonly record struct NormalizedBounds(double X, double Y, double Width, double Height)
    {
        public static NormalizedBounds Full { get; } = new(0, 0, 1, 1);
    }
}

public sealed class BaiduImageTranslationException : Exception
{
    public BaiduImageTranslationException(string message, string errorCode)
        : base(message)
    {
        ErrorCode = errorCode;
    }

    public string ErrorCode { get; }
}
