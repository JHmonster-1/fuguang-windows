using System.Globalization;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Jiyong.Spike.Services;

// Keep the HTTP/signing layer independent of WPF so it can be tested with a fake HTTP handler.
internal sealed record VolcengineTranslationPayload(
    byte[]? ImageBytes, string SourceText, string TranslatedText, string SourceLanguage);

internal sealed class VolcengineImageTranslationClient
{
    private const string Host = "translate.volcengineapi.com";
    private const string Query = "Action=TranslateImage&Version=2020-07-01";
    private const string SignedHeaders = "host;x-date";
    private static readonly Uri Endpoint = new($"https://{Host}/?{Query}");

    private readonly HttpClient _http;
    public VolcengineImageTranslationClient(HttpClient http) => _http = http;

    // The image endpoint's documented target list, not the broader text translation list.
    public static IReadOnlyList<(string Code, string Name)> TargetLanguages { get; } =
    [
        ("zh", "简体中文"), ("zh-Hant", "繁體中文"), ("en", "英语"),
        ("ja", "日语"), ("ko", "韩语"), ("fr", "法语"), ("de", "德语"),
        ("pt", "葡萄牙语"), ("ru", "俄语"), ("id", "印度尼西亚语"),
        ("th", "泰语"), ("ms", "马来语"), ("it", "意大利语"), ("tr", "土耳其语"),
        ("nl", "荷兰语"), ("pl", "波兰语"), ("fi", "芬兰语"), ("ro", "罗马尼亚语"),
        ("cs", "捷克语"), ("el", "现代希腊语"), ("uk", "乌克兰语"),
        ("sv", "瑞典语"), ("no", "挪威语"), ("sk", "斯洛伐克语"), ("mk", "马其顿语"),
        ("lv", "拉脱维亚语"), ("tl", "他加禄语"), ("mn", "蒙古语"),
        ("lt", "立陶宛语"), ("hr", "克罗地亚语"), ("et", "爱沙尼亚语"),
        ("bs", "波斯尼亚语"), ("da", "丹麦语"), ("bg", "保加利亚语"),
        ("af", "南非荷兰语"), ("hi", "印地语"), ("mr", "马拉地语"), ("te", "泰卢固语"),
        ("ta", "泰米尔语"), ("my", "缅甸语"), ("ml", "马拉雅拉姆语"),
        ("km", "高棉语"), ("kn", "卡纳达语"), ("he", "希伯来语"),
        ("bn", "孟加拉语"), ("ka", "格鲁吉亚语")
    ];

    public static string NormalizeTarget(string? code) =>
        TargetLanguages.Any(language => language.Code == code) ? code! : "zh";

    public async Task<VolcengineTranslationPayload> TranslateAsync(
        byte[] image, string targetLanguage, string accessKeyId, string secretAccessKey,
        CancellationToken cancellationToken)
    {
        if (!TargetLanguages.Any(language => language.Code == targetLanguage))
            throw new VolcengineImageTranslationException("目标语言不在火山引擎图片翻译支持列表中。", "unsupported_language");

        var body = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Image = Convert.ToBase64String(image),
            TargetLanguage = targetLanguage
        });
        var date = DateTimeOffset.UtcNow;
        var timestamp = date.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint)
        {
            Content = new ByteArrayContent(body)
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.Host = Host;
        request.Headers.Add("X-Date", timestamp);
        request.Headers.TryAddWithoutValidation("Authorization",
            BuildAuthorization(body, date, accessKeyId, secretAccessKey));

        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        var json = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        return ParseResponse(json, (int)response.StatusCode);
    }

    // https://docs.volcengine.com/docs/api-signature-call-guide/signature-method?lang=zh
    // Sign the exact UTF-8 bytes sent as the request body; the secret never leaves the client.
    internal static string BuildAuthorization(byte[] body, DateTimeOffset date, string ak, string sk)
    {
        date = date.ToUniversalTime();
        var day = date.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var timestamp = date.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var scope = $"{day}/cn-north-1/translate/request";
        var canonical = $"POST\n/\n{Query}\nhost:{Host}\nx-date:{timestamp}\n\n{SignedHeaders}\n{Hash(body)}";
        var stringToSign = $"HMAC-SHA256\n{timestamp}\n{scope}\n{Hash(Encoding.UTF8.GetBytes(canonical))}";
        var signingKey = Hmac(Hmac(Hmac(Hmac(Encoding.UTF8.GetBytes(sk), day), "cn-north-1"), "translate"), "request");
        var signature = Convert.ToHexString(Hmac(signingKey, stringToSign)).ToLowerInvariant();
        return $"HMAC-SHA256 Credential={ak}/{scope}, SignedHeaders={SignedHeaders}, Signature={signature}";
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    private static byte[] Hmac(byte[] key, string data) => HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(data));

    internal static VolcengineTranslationPayload ParseResponse(byte[] json, int status)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (TryProperty(root, "ResponseMetadata", out var metadata)
                && TryProperty(metadata, "Error", out var error) && error.ValueKind == JsonValueKind.Object)
            {
                var code = GetString(error, "Code");
                if (string.IsNullOrEmpty(code)) code = GetString(error, "CodeN");
                throw new VolcengineImageTranslationException(FriendlyError(code, status), SafeCode(code, status));
            }
            if (status is < 200 or >= 300)
                throw new VolcengineImageTranslationException(FriendlyError("", status), $"http_{status}");

            var result = TryProperty(root, "Result", out var nested) && nested.ValueKind == JsonValueKind.Object
                && (TryProperty(nested, "Image", out _) || TryProperty(nested, "TextBlocks", out _)) ? nested : root;
            var source = new List<string>();
            var translations = new List<string>();
            var languages = new List<string>();
            if (TryProperty(result, "TextBlocks", out var blocks) && blocks.ValueKind == JsonValueKind.Array)
            {
                foreach (var block in blocks.EnumerateArray())
                {
                    var original = GetString(block, "Text");
                    var translated = GetString(block, "Translation");
                    var language = GetString(block, "DetectedLanguage");
                    if (!string.IsNullOrWhiteSpace(original)) source.Add(original);
                    if (!string.IsNullOrWhiteSpace(translated)) translations.Add(translated);
                    if (!string.IsNullOrWhiteSpace(language) && !languages.Contains(language)) languages.Add(language);
                }
            }
            byte[]? imageBytes = null;
            var base64 = GetString(result, "Image");
            if (!string.IsNullOrWhiteSpace(base64))
            {
                try { imageBytes = Convert.FromBase64String(base64); }
                catch (FormatException) { /* Preserve any usable translated text. */ }
            }
            if ((imageBytes is null || imageBytes.Length == 0) && translations.Count == 0)
                throw new VolcengineImageTranslationException("火山引擎未返回可展示的译文，请调整选区后重试。", "empty_result");

            return new VolcengineTranslationPayload(imageBytes, string.Join("\n", source),
                string.Join("\n", translations), string.Join(",", languages));
        }
        catch (JsonException)
        {
            throw new VolcengineImageTranslationException(FriendlyError("", status), $"invalid_response_{status}");
        }
    }

    private static bool TryProperty(JsonElement element, string name, out JsonElement value)
    {
        value = default;
        return element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out value);
    }

    private static string GetString(JsonElement element, string name) =>
        TryProperty(element, name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? "" : "";

    // Never expose arbitrary vendor messages or request data in the UI / diagnostics.
    private static string SafeCode(string code, int status) =>
        code.Length is > 0 and <= 80 && code.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-')
            ? code : $"http_{status}";

    private static string FriendlyError(string code, int status)
    {
        if (status == 429 || code.Contains("Limit", StringComparison.OrdinalIgnoreCase)
            || code.Contains("Throttl", StringComparison.OrdinalIgnoreCase))
            return "火山引擎请求受限，请稍后重试。";
        if (status is 401 or 403 || code.Contains("Signature", StringComparison.OrdinalIgnoreCase)
            || code.Contains("Access", StringComparison.OrdinalIgnoreCase) || code.Contains("Auth", StringComparison.OrdinalIgnoreCase))
            return "火山引擎鉴权或服务权限校验失败，请检查 AK / SK 并确认已开通图片翻译。";
        return status is < 200 or >= 300
            ? $"火山引擎图片翻译请求失败（HTTP {status}）。"
            : "火山引擎图片翻译返回错误，请检查服务配置、目标语言和截图尺寸。";
    }
}

public sealed class VolcengineImageTranslationException : Exception
{
    public VolcengineImageTranslationException(string message, string errorCode) : base(message) => ErrorCode = errorCode;
    public string ErrorCode { get; }
}
