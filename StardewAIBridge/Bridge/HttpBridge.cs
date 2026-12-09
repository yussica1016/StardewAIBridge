using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace StardewAIBridge.Bridge
{
    /// <summary>
    /// 极简 HTTP 服务（基于 TcpListener，Windows 上不需要管理员权限）。
    /// 所有请求都是 JSON，所有接口都要求 Authorization: Bearer &lt;令牌&gt;（/health 除外）。
    /// </summary>
    public sealed class HttpBridge : IDisposable
    {
        private const int MaxHeaderBytes = 16 * 1024;
        private const int MaxBodyBytes = 64 * 1024;

        public delegate Task<JObject> Handler(string method, string path, JObject body);

        private readonly byte[] token;
        private readonly Handler handler;
        private readonly Action<string> log;
        private TcpListener? listener;
        private readonly CancellationTokenSource cts = new();

        public HttpBridge(string token, Handler handler, Action<string> log)
        {
            this.token = Encoding.UTF8.GetBytes(token);
            this.handler = handler;
            this.log = log;
        }

        public void Start(bool allowRemote, int port)
        {
            listener = new TcpListener(allowRemote ? IPAddress.Any : IPAddress.Loopback, port);
            listener.Start();
            _ = Task.Run(AcceptLoop);
        }

        private async Task AcceptLoop()
        {
            while (!cts.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await listener!.AcceptTcpClientAsync(cts.Token).ConfigureAwait(false);
                }
                catch
                {
                    break;
                }
                _ = Task.Run(() => HandleClient(client));
            }
        }

        private async Task HandleClient(TcpClient client)
        {
            using (client)
            {
                try
                {
                    client.ReceiveTimeout = 10000;
                    client.SendTimeout = 10000;
                    NetworkStream stream = client.GetStream();

                    (string method, string path, string? auth, byte[] bodyBytes)? req = await ReadRequest(stream).ConfigureAwait(false);
                    if (req == null)
                    {
                        await Write(stream, 400, new JObject { ["ok"] = false, ["error"] = "bad request" }).ConfigureAwait(false);
                        return;
                    }
                    var (method, path, auth, bodyBytes) = req.Value;

                    if (method == "OPTIONS")
                    {
                        await Write(stream, 204, null).ConfigureAwait(false);
                        return;
                    }

                    if (path != "/health" && !Authorized(auth))
                    {
                        await Write(stream, 401, new JObject { ["ok"] = false, ["error"] = "令牌不对" }).ConfigureAwait(false);
                        return;
                    }

                    JObject body;
                    try
                    {
                        string text = Encoding.UTF8.GetString(bodyBytes);
                        body = string.IsNullOrWhiteSpace(text) ? new JObject() : JObject.Parse(text);
                    }
                    catch (JsonException)
                    {
                        await Write(stream, 400, new JObject { ["ok"] = false, ["error"] = "请求体不是 JSON 对象" }).ConfigureAwait(false);
                        return;
                    }

                    JObject result;
                    try
                    {
                        result = await handler(method, path, body).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        log($"处理 {path} 出错：{ex.Message}");
                        result = new JObject { ["ok"] = false, ["error"] = ex.Message };
                    }
                    int status = result["status"]?.Value<int>() ?? 200;
                    result.Remove("status");
                    await Write(stream, status, result).ConfigureAwait(false);
                }
                catch (IOException)
                {
                    // 对方断开，忽略
                }
                catch (Exception ex)
                {
                    log($"连接出错：{ex.Message}");
                }
            }
        }

        private bool Authorized(string? auth)
        {
            if (auth == null || !auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                return false;
            byte[] given = Encoding.UTF8.GetBytes(auth.Substring(7).Trim());
            return given.Length == token.Length && CryptographicOperations.FixedTimeEquals(given, token);
        }

        private static async Task<(string, string, string?, byte[])?> ReadRequest(NetworkStream stream)
        {
            var buffer = new MemoryStream();
            var chunk = new byte[4096];
            int headerEnd = -1;
            while (headerEnd < 0)
            {
                int n = await stream.ReadAsync(chunk.AsMemory(0, chunk.Length)).ConfigureAwait(false);
                if (n <= 0)
                    return null;
                buffer.Write(chunk, 0, n);
                if (buffer.Length > MaxHeaderBytes + MaxBodyBytes)
                    return null;
                headerEnd = IndexOf(buffer.GetBuffer(), (int)buffer.Length, new byte[] { 13, 10, 13, 10 });
                if (headerEnd < 0 && buffer.Length > MaxHeaderBytes)
                    return null;
            }

            byte[] all = buffer.ToArray();
            string head = Encoding.ASCII.GetString(all, 0, headerEnd);
            string[] lines = head.Split("\r\n");
            string[] first = lines[0].Split(' ');
            if (first.Length < 2)
                return null;
            string method = first[0].ToUpperInvariant();
            string path = first[1];
            int q = path.IndexOf('?');
            if (q >= 0)
                path = path.Substring(0, q);

            int contentLength = 0;
            string? auth = null;
            for (int i = 1; i < lines.Length; i++)
            {
                int colon = lines[i].IndexOf(':');
                if (colon <= 0) continue;
                string name = lines[i].Substring(0, colon).Trim();
                string value = lines[i].Substring(colon + 1).Trim();
                if (name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                    int.TryParse(value, out contentLength);
                else if (name.Equals("Authorization", StringComparison.OrdinalIgnoreCase))
                    auth = value;
            }
            if (contentLength < 0 || contentLength > MaxBodyBytes)
                return null;

            int bodyStart = headerEnd + 4;
            var body = new MemoryStream();
            body.Write(all, bodyStart, all.Length - bodyStart);
            while (body.Length < contentLength)
            {
                int n = await stream.ReadAsync(chunk.AsMemory(0, chunk.Length)).ConfigureAwait(false);
                if (n <= 0)
                    return null;
                body.Write(chunk, 0, n);
            }
            byte[] bodyBytes = body.ToArray();
            if (bodyBytes.Length > contentLength)
                Array.Resize(ref bodyBytes, contentLength);
            return (method, path, auth, bodyBytes);
        }

        private static int IndexOf(byte[] haystack, int length, byte[] needle)
        {
            for (int i = 0; i <= length - needle.Length; i++)
            {
                bool match = true;
                for (int j = 0; j < needle.Length; j++)
                    if (haystack[i + j] != needle[j]) { match = false; break; }
                if (match) return i;
            }
            return -1;
        }

        private static async Task Write(NetworkStream stream, int status, JObject? json)
        {
            byte[] body = json == null ? Array.Empty<byte>() : Encoding.UTF8.GetBytes(json.ToString(Formatting.None));
            string reason = status switch
            {
                200 => "OK",
                204 => "No Content",
                400 => "Bad Request",
                401 => "Unauthorized",
                404 => "Not Found",
                409 => "Conflict",
                _ => "Error"
            };
            string header =
                $"HTTP/1.1 {status} {reason}\r\n" +
                "Content-Type: application/json; charset=utf-8\r\n" +
                $"Content-Length: {body.Length}\r\n" +
                "Connection: close\r\n\r\n";
            byte[] h = Encoding.ASCII.GetBytes(header);
            await stream.WriteAsync(h.AsMemory()).ConfigureAwait(false);
            if (body.Length > 0)
                await stream.WriteAsync(body.AsMemory()).ConfigureAwait(false);
            await stream.FlushAsync().ConfigureAwait(false);
        }

        public void Dispose()
        {
            cts.Cancel();
            try { listener?.Stop(); } catch { /* 忽略 */ }
        }
    }
}
