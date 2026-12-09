using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace StardewAIBridge.Agents
{
    public sealed class ChatResult
    {
        public string Content { get; init; } = "";
        public int TotalTokens { get; init; }
    }

    /// <summary>OpenAI 兼容的 /chat/completions 客户端。只负责发请求，不碰游戏状态。</summary>
    public sealed class ChatClient
    {
        private readonly HttpClient http = new();

        public async Task<ChatResult> CompleteAsync(
            string baseUrl, string apiKey, string model,
            IList<(string role, string content)> messages,
            double temperature, int maxTokens, int timeoutSeconds)
        {
            string url = baseUrl.TrimEnd('/') + "/chat/completions";

            var msgArray = new JArray();
            int promptChars = 0;
            foreach (var (role, msgContent) in messages)
            {
                msgArray.Add(new JObject { ["role"] = role, ["content"] = msgContent });
                promptChars += msgContent.Length;
            }

            var body = new JObject
            {
                ["model"] = model,
                ["messages"] = msgArray,
                ["temperature"] = temperature,
                ["max_tokens"] = maxTokens
            };

            using var req = new HttpRequestMessage(HttpMethod.Post, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            req.Content = new StringContent(body.ToString(Formatting.None), Encoding.UTF8, "application/json");

            using var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(Math.Max(10, timeoutSeconds)));
            using HttpResponseMessage resp = await http.SendAsync(req, cts.Token).ConfigureAwait(false);
            string text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);

            if (!resp.IsSuccessStatusCode)
                throw new InvalidOperationException($"接口返回 {(int)resp.StatusCode}：{Truncate(text, 300)}");

            JObject json = JObject.Parse(text);
            string content = json["choices"]?[0]?["message"]?["content"]?.ToString() ?? "";
            int tokens = json["usage"]?["total_tokens"]?.Value<int>() ?? 0;
            if (tokens <= 0)
                tokens = (promptChars + content.Length) / 2 + 1; // 没返回用量时粗略估算

            return new ChatResult { Content = content, TotalTokens = tokens };
        }

        private static string Truncate(string s, int n) => s.Length <= n ? s : s.Substring(0, n) + "…";
    }

    /// <summary>从模型输出里尽量取出 JSON 对象；模型不听话时返回 null。</summary>
    public static class JsonExtract
    {
        public static JObject? TryParseObject(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return null;
            string s = raw.Trim();

            // 去掉 ```json ... ``` 包裹
            if (s.StartsWith("```"))
            {
                int firstNl = s.IndexOf('\n');
                int lastFence = s.LastIndexOf("```", StringComparison.Ordinal);
                if (firstNl >= 0 && lastFence > firstNl)
                    s = s.Substring(firstNl + 1, lastFence - firstNl - 1).Trim();
            }

            int start = s.IndexOf('{');
            int end = s.LastIndexOf('}');
            if (start < 0 || end <= start)
                return null;
            try
            {
                return JObject.Parse(s.Substring(start, end - start + 1));
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }
}
