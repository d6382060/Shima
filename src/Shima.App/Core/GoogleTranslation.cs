using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace Shima.Core;

internal static class GoogleTranslation
{
    private const string Endpoint = "https://translate.googleapis.com/translate_a/t";
    private const int MaxTextLength = 3000;
    private const int MaxSegmentLength = 1800;

    private static readonly HttpClient Client = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
    })
    {
        Timeout = TimeSpan.FromSeconds(15),
        MaxResponseContentBufferSize = 128 * 1024,
    };

    public static async Task<string> TranslateAsync(string text, bool toEnglish, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxTextLength)
            throw new InvalidOperationException("请输入 1 至 3000 个字符的翻译原文。");

        var segments = Split(text.Trim());
        var direction = toEnglish ? "sl=zh-CN&tl=en" : "sl=en&tl=zh-CN";
        using var body = new FormUrlEncodedContent(
            segments.Select(segment => new KeyValuePair<string, string>("q", segment.Text)));
        try
        {
            using var response = await Client.PostAsync($"{Endpoint}?client=gtx&dt=t&{direction}", body, token)
                .ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
                throw new InvalidOperationException("谷歌翻译请求过于频繁，请稍后重试。");
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"谷歌翻译暂不可用（HTTP {(int)response.StatusCode}）。");

            await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);
            var results = document.RootElement;
            if (results.ValueKind != JsonValueKind.Array || results.GetArrayLength() != segments.Count)
                throw new InvalidOperationException("谷歌翻译返回了无法识别的结果。");

            var translation = new StringBuilder();
            for (var i = 0; i < segments.Count; i++)
            {
                var element = results[i];
                if (element.ValueKind == JsonValueKind.Array && element.GetArrayLength() > 0)
                    element = element[0];
                if (element.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(element.GetString()))
                    throw new InvalidOperationException("谷歌翻译返回了空结果或无法识别的结果。");

                var decoded = WebUtility.HtmlDecode(element.GetString()!
                    .Replace("％3C", "&lt;", StringComparison.OrdinalIgnoreCase)
                    .Replace("％3E", "&gt;", StringComparison.OrdinalIgnoreCase));
                translation.Append(decoded).Append(segments[i].Separator);
            }

            return translation.ToString();
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new InvalidOperationException("谷歌翻译请求超时，请稍后重试。");
        }
        catch (HttpRequestException)
        {
            throw new InvalidOperationException("无法连接谷歌翻译，请检查网络后重试。");
        }
        catch (JsonException)
        {
            throw new InvalidOperationException("谷歌翻译返回了无法识别的结果。");
        }
    }

    private static List<(string Text, string Separator)> Split(string text)
    {
        var segments = new List<(string, string)>();
        var start = 0;
        while (text.Length - start > MaxSegmentLength)
        {
            var end = start + MaxSegmentLength;
            var split = end;
            while (split > start + MaxSegmentLength / 2 && !char.IsWhiteSpace(text[split]))
                split--;

            if (!char.IsWhiteSpace(text[split]))
                split = char.IsLowSurrogate(text[end]) && char.IsHighSurrogate(text[end - 1]) ? end - 1 : end;

            // Preserve whitespace at the split independently of the server's trimming.
            var separatorStart = split;
            while (separatorStart > start && char.IsWhiteSpace(text[separatorStart - 1]))
                separatorStart--;
            var next = split;
            while (next < text.Length && char.IsWhiteSpace(text[next]))
                next++;
            segments.Add((text[start..separatorStart], text[separatorStart..next]));
            start = next;
        }
        if (start < text.Length)
            segments.Add((text[start..], ""));
        return segments;
    }
}
