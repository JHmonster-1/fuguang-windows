using System.Net;
using System.Text;
using System.Text.Json;
using Jiyong.Spike.Services;

static void Require(bool condition, string name)
{
    if (!condition) throw new Exception(name);
}

static async Task ExpectError(Func<Task> action, string code)
{
    try { await action(); throw new Exception("Expected failure: " + code); }
    catch (VolcengineImageTranslationException error) { Require(error.ErrorCode == code, "Unexpected error code: " + error.ErrorCode); }
}

var body = Encoding.UTF8.GetBytes("""{"Image":"AQID","TargetLanguage":"en"}""");
var date = new DateTimeOffset(2026, 12, 25, 3, 4, 5, TimeSpan.Zero);
var expected = "HMAC-SHA256 Credential=synthetic-ak/20261225/cn-north-1/translate/request, SignedHeaders=host;x-date, Signature=81436b79c23c03737b9d171920cb946e176c144a06f1abd97ac3c11ccc880033";
Require(VolcengineImageTranslationClient.BuildAuthorization(body, date, "synthetic-ak", "synthetic-secret") == expected,
    "Signature differs from independent Python HMAC fixture");
Require(VolcengineImageTranslationClient.NormalizeTarget("zh-Hant") == "zh-Hant", "Traditional Chinese");
Require(VolcengineImageTranslationClient.NormalizeTarget("ar") == "zh", "Unsupported target fallback");
Require(VolcengineImageTranslationClient.TargetLanguages.Select(l => l.Code).Distinct().Count()
    == VolcengineImageTranslationClient.TargetLanguages.Count, "Duplicate language");

var handler = new StubHandler();
using var http = new HttpClient(handler);
var client = new VolcengineImageTranslationClient(http);
var payload = await client.TranslateAsync([1,2,3], "en", "synthetic-ak", "synthetic-secret", CancellationToken.None);
Require(payload.ImageBytes?.SequenceEqual(new byte[]{1,2,3}) == true, "Image result");
Require(payload.SourceText == "原文" && payload.TranslatedText == "Translation" && payload.SourceLanguage == "zh", "Text result");
Require(handler.Count == 1, "One request");
await ExpectError(() => client.TranslateAsync([1], "ar", "synthetic-ak", "synthetic-secret", CancellationToken.None), "unsupported_language");
Require(handler.Count == 1, "Unsupported language never uploaded");

var nested = VolcengineImageTranslationClient.ParseResponse(Encoding.UTF8.GetBytes(
    """{"Result":{"TextBlocks":[{"Text":"a","Translation":"b","DetectedLanguage":"en"}]}}"""), 200);
Require(nested.ImageBytes is null && nested.TranslatedText == "b", "Text-only fallback");
var malformed = VolcengineImageTranslationClient.ParseResponse(Encoding.UTF8.GetBytes(
    """{"Image":"invalid base64","TextBlocks":[{"Translation":"fallback"}]}"""), 200);
Require(malformed.ImageBytes is null && malformed.TranslatedText == "fallback", "Malformed image fallback");

await ExpectError(() => Task.Run(() => VolcengineImageTranslationClient.ParseResponse(Encoding.UTF8.GetBytes(
    """{"ResponseMetadata":{"Error":{"Code":"InvalidSignature","Message":"secret-server-detail"}}}"""), 200)), "InvalidSignature");
await ExpectError(() => Task.Run(() => VolcengineImageTranslationClient.ParseResponse(Encoding.UTF8.GetBytes("{}"), 200)), "empty_result");
await ExpectError(() => Task.Run(() => VolcengineImageTranslationClient.ParseResponse(Encoding.UTF8.GetBytes("<html>no</html>"), 502)), "invalid_response_502");
Console.WriteLine("Volcengine translation probe passed (signature, request, payload, error paths).");

sealed class StubHandler : HttpMessageHandler
{
    public int Count { get; private set; }
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        Count++;
        if (request.Method != HttpMethod.Post ||
            request.RequestUri!.AbsoluteUri != "https://translate.volcengineapi.com/?Action=TranslateImage&Version=2020-07-01" ||
            request.Content!.Headers.ContentType?.MediaType != "application/json" ||
            !request.Headers.Contains("X-Date") || !request.Headers.Contains("Authorization"))
            throw new Exception("Invalid signed request");
        using var json = JsonDocument.Parse(await request.Content.ReadAsByteArrayAsync(token));
        if (json.RootElement.GetProperty("TargetLanguage").GetString() != "en" ||
            json.RootElement.GetProperty("Image").GetString() != "AQID")
            throw new Exception("Incorrect request payload");
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"ResponseMetadata":{"RequestId":"test"},"Image":"AQID","TextBlocks":[{"Text":"原文","Translation":"Translation","DetectedLanguage":"zh"}]}""")
        };
    }
}
