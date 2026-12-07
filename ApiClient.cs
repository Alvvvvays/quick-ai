using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace QuickAI
{
    internal sealed class ChatTurn
    {
        public readonly string Role;
        public readonly string Text;
        public readonly string ImageDataUrl;

        public ChatTurn(string role, string text) : this(role, text, null) { }

        public ChatTurn(string role, string text, string imageDataUrl)
        {
            Role = role;
            Text = text;
            ImageDataUrl = imageDataUrl;
        }
    }

    internal static class ApiClient
    {
        private const string Endpoint = "https://api.openai.com/v1/responses";
        private const int MaxEventLength = 16 * 1024 * 1024;
        private static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(2);
        private static readonly HttpClient Client = CreateClient();

        private static HttpClient CreateClient()
        {
            // Older .NET Framework app defaults can omit the TLS version required by OpenAI.
            if ((int)ServicePointManager.SecurityProtocol != 0)
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;

            var handler = new HttpClientHandler {
                AllowAutoRedirect = false,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
            };
            return new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        }

        internal static Task StreamAsync(string apiKey, string model, IList<ChatTurn> messages,
            Action<string> onDelta, CancellationToken cancellationToken)
        {
            return StreamAsync(apiKey, model, messages, onDelta, cancellationToken, null);
        }

        internal static Task StreamAsync(string apiKey, string model, IList<ChatTurn> messages,
            Action<string> onDelta, CancellationToken cancellationToken, Action<int, int> onUsage)
        {
            return StreamAsync(Client, IdleTimeout, apiKey, model, messages, onDelta, cancellationToken, onUsage);
        }

        // Injecting the transport lets the protocol and cancellation paths run completely offline.
        internal static Task StreamAsync(HttpClient client, TimeSpan idleTimeout,
            string apiKey, string model, IList<ChatTurn> messages, Action<string> onDelta,
            CancellationToken cancellationToken)
        {
            return StreamAsync(client, idleTimeout, apiKey, model, messages, onDelta, cancellationToken, null);
        }

        internal static async Task StreamAsync(HttpClient client, TimeSpan idleTimeout,
            string apiKey, string model, IList<ChatTurn> messages, Action<string> onDelta,
            CancellationToken cancellationToken, Action<int, int> onUsage)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (String.IsNullOrWhiteSpace(apiKey))
                throw new InvalidOperationException("请先在设置中填写 OpenAI API Key。");
            apiKey = apiKey.Trim();
            foreach (char character in apiKey)
                if (character <= 32 || character >= 127)
                    throw new InvalidOperationException("API Key 含有空格或无效字符，请重新粘贴。");
            if (String.IsNullOrWhiteSpace(model))
                throw new InvalidOperationException("请先在设置中填写模型名称。");
            if (messages == null || messages.Count == 0)
                throw new InvalidOperationException("请输入问题。");

            ChatTurn last = messages[messages.Count - 1];
            string image = last.Role == "user" ? last.ImageDataUrl : null;
            bool hasImage = !String.IsNullOrEmpty(image);
            if (hasImage) ValidateImageDataUrl(image);
            var serializer = new JavaScriptSerializer { MaxJsonLength = MaxEventLength };
            var input = new List<object>(messages.Count);
            for (int i = 0; i < messages.Count; i++)
            {
                ChatTurn turn = messages[i];
                // Retrying this question sends its image once; a later turn carries prior text only.
                object content = turn.Text;
                if (i == messages.Count - 1 && hasImage)
                    content = new object[] {
                        new { type = "input_text", text = turn.Text },
                        new { type = "input_image", image_url = image, detail = "high" }
                    };
                input.Add(new { role = turn.Role, content = content });
            }

            using (var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            using (var request = new HttpRequestMessage(HttpMethod.Post, Endpoint))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
                var requestSerializer = hasImage ? new JavaScriptSerializer { MaxJsonLength = MaxEventLength + image.Length } : serializer;
                request.Content = new StringContent(requestSerializer.Serialize(new {
                    model = model.Trim(), input = input, stream = true, store = false
                }), Encoding.UTF8, "application/json");
                idle.CancelAfter(idleTimeout);
                try
                {
                    using (var response = await client.SendAsync(request,
                        HttpCompletionOption.ResponseHeadersRead, idle.Token).ConfigureAwait(false))
                    // Framework StreamReader.ReadLineAsync has no cancellation token. Closing the
                    // underlying HTTP stream interrupts a pending read, even between SSE events.
                    using (idle.Token.Register(response.Dispose))
                    {
                        idle.CancelAfter(idleTimeout);
                        if (!response.IsSuccessStatusCode)
                        {
                            string code = await ReadErrorCodeAsync(response, serializer).ConfigureAwait(false);
                            throw new InvalidOperationException(ErrorMessage(code, (int)response.StatusCode, hasImage));
                        }
                        var media = response.Content == null ? null : response.Content.Headers.ContentType;
                        if (media == null || !String.Equals(media.MediaType, "text/event-stream",
                            StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException("API 返回了意外的响应格式，请检查网络或稍后重试。");

                        using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (var reader = new StreamReader(stream, Encoding.UTF8, true, 8192))
                            await ReadEventsAsync(reader, serializer, onDelta, idle, idleTimeout, hasImage, onUsage).ConfigureAwait(false);
                        idle.Token.ThrowIfCancellationRequested();
                    }
                }
                catch (Exception error)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (idle.IsCancellationRequested || error is TaskCanceledException)
                        throw new TimeoutException("等待 API 响应超时，请检查网络后重试。");
                    if (error is HttpRequestException || error is IOException || error is WebException)
                        throw new InvalidOperationException("与 OpenAI 的连接中断，请检查网络或系统代理后重试。");
                    throw;
                }
            }
        }

        private static void ValidateImageDataUrl(string image)
        {
            // Bound the local data URL before validating its contents or serializing a request.
            if (image.Length > 20971520)
                throw new InvalidOperationException("图片数据过大，请缩小图片或裁剪后再发送。");
            int comma = image.IndexOf(',', 0, Math.Min(32, image.Length));
            if (comma < 0) throw InvalidImage();
            switch (image.Substring(0, comma).ToLowerInvariant())
            {
                case "data:image/png;base64":
                case "data:image/jpeg;base64":
                case "data:image/webp;base64":
                case "data:image/gif;base64": break;
                default: throw InvalidImage();
            }
            int start = comma + 1;
            int count = image.Length - start;
            if (count < 4 || count % 4 != 0) throw InvalidImage();
            int end = image.Length;
            if (image[end - 1] == '=') end--;
            if (image[end - 1] == '=') end--;
            for (int i = start; i < end; i++)
            {
                char c = image[i];
                if (!((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') ||
                    (c >= '0' && c <= '9') || c == '+' || c == '/')) throw InvalidImage();
            }
        }

        private static InvalidOperationException InvalidImage()
        {
            return new InvalidOperationException("图片数据无效，请重新粘贴截图或选择有效图片。");
        }

        private static async Task ReadEventsAsync(StreamReader reader, JavaScriptSerializer serializer,
            Action<string> onDelta, CancellationTokenSource idle, TimeSpan idleTimeout, bool hasImage,
            Action<int, int> onUsage)
        {
            var data = new StringBuilder();
            bool hasText = false;
            while (true)
            {
                idle.Token.ThrowIfCancellationRequested();
                string line = await reader.ReadLineAsync().ConfigureAwait(false);
                if (line == null) break;
                idle.CancelAfter(idleTimeout);
                if (line.Length != 0)
                {
                    if (line.StartsWith("data:", StringComparison.Ordinal) || line == "data")
                    {
                        int start = Math.Min(line.Length, 5);
                        if (start < line.Length && line[start] == ' ') start++;
                        if (data.Length + (long)(line.Length - start) + 1 > MaxEventLength)
                            throw new InvalidOperationException("本次 API 返回的数据过长，请缩小问题范围。");
                        data.Append(line, start, line.Length - start).Append('\n');
                    }
                    continue;
                }
                if (data.Length == 0) continue;
                string payload = data.ToString().TrimEnd('\n');
                data.Clear();
                if (payload == "[DONE]") break;
                var item = Decode(serializer, payload);
                string type = Field(item, "type") as string;
                if (String.IsNullOrEmpty(type)) throw InvalidEvent();
                var response = Field(item, "response") as IDictionary<string, object>;
                if (type == "response.output_text.delta" || type == "response.refusal.delta")
                {
                    string delta = Field(item, "delta") as string;
                    if (delta == null) throw InvalidEvent();
                    if (delta.Length > 0)
                    {
                        hasText = true;
                        onDelta(delta);
                    }
                }
                else if (type == "response.completed")
                {
                    if (response == null || !Object.Equals(Field(response, "status"), "completed"))
                        throw InvalidEvent();
                    if (onUsage != null)
                    {
                        var usage = Field(response, "usage") as IDictionary<string, object>;
                        int? input = Field(usage, "input_tokens") as int?;
                        int? output = Field(usage, "output_tokens") as int?;
                        if (input >= 0 && output >= 0) onUsage(input.Value, output.Value);
                    }
                    if (!hasText)
                    {
                        string text = FinalText(response);
                        if (text.Length == 0)
                            throw new InvalidOperationException("模型已完成响应，但未返回可显示的文字。");
                        onDelta(text);
                    }
                    return;
                }
                else if (type == "response.incomplete")
                {
                    var details = Field(response, "incomplete_details") as IDictionary<string, object>;
                    string reason = Field(details, "reason") as string;
                    throw new InvalidOperationException(reason == "max_output_tokens"
                        ? "回答达到输出长度限制，可缩短问题后重试。"
                        : "模型未能完成本次回答，请调整问题后重试。");
                }
                else if (type == "response.failed" || type == "error")
                {
                    var error = Field(response ?? item, "error") as IDictionary<string, object>;
                    string code = (Field(error, "code") ?? Field(item, "code")) as string;
                    throw new InvalidOperationException(ErrorMessage(code, 0, hasImage));
                }
            }
            throw new InvalidOperationException("回答传输提前结束，请检查网络后重试。");
        }

        private static IDictionary<string, object> Decode(JavaScriptSerializer serializer, string payload)
        {
            try
            {
                var result = serializer.DeserializeObject(payload) as IDictionary<string, object>;
                if (result != null) return result;
            }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            throw InvalidEvent();
        }

        private static InvalidDataException InvalidEvent()
        {
            return new InvalidDataException("无法解析 API 流式响应，请重试。");
        }

        private static object Field(IDictionary<string, object> map, string key)
        {
            object value;
            return map != null && map.TryGetValue(key, out value) ? value : null;
        }

        private static string FinalText(IDictionary<string, object> response)
        {
            var text = new StringBuilder();
            var output = Field(response, "output") as IList;
            if (output == null) return "";
            foreach (var value in output)
            {
                var message = value as IDictionary<string, object>;
                if (!Object.Equals(Field(message, "type"), "message")) continue;
                var content = Field(message, "content") as IList;
                if (content == null) continue;
                foreach (var part in content)
                {
                    var node = part as IDictionary<string, object>;
                    string type = Field(node, "type") as string;
                    if (type == "output_text") text.Append(Field(node, "text") as string);
                    if (type == "refusal") text.Append(Field(node, "refusal") as string);
                }
            }
            return text.ToString();
        }

        private static async Task<string> ReadErrorCodeAsync(HttpResponseMessage response,
            JavaScriptSerializer serializer)
        {
            if (response.Content == null) return null;
            const int limit = 16384;
            char[] buffer = new char[limit];
            using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
            using (var reader = new StreamReader(stream, Encoding.UTF8))
            {
                int length = await reader.ReadBlockAsync(buffer, 0, limit).ConfigureAwait(false);
                if (length == 0 || length == limit) return null;
                try
                {
                    var body = Decode(serializer, new string(buffer, 0, length));
                    var error = Field(body, "error") as IDictionary<string, object>;
                    return Field(error, "code") as string;
                }
                catch (InvalidDataException) { return null; }
            }
        }

        // Never echo raw API error messages: an authentication error can contain part of the key.
        private static string ErrorMessage(string code, int status, bool hasImage)
        {
            if (code == "insufficient_quota" || code == "billing_hard_limit_reached")
                return "API 项目可用额度不足，请检查该项目的余额和计费限额。";
            if (code == "model_not_found" || status == 404)
                return "未找到模型或当前项目无权使用，请在设置中核对模型名称。";
            if (code == "context_length_exceeded")
                return "对话超出模型的上下文长度，请新建对话并缩短输入。";
            if (status == 401 || code == "invalid_api_key")
                return "API Key 验证失败，请在设置中检查或更换密钥。";
            if (status == 403) return "API 项目无访问权限，请检查密钥权限及模型可用性。";
            if (status == 429 || code == "rate_limit_exceeded")
                return "API 请求受到限流，请稍后重试并检查项目的速率限制。";
            if (hasImage && (status == 413 || code == "image_too_large" || code == "image_file_too_large"))
                return "API 拒绝了过大的图片，请缩小图片或裁剪后再发送。";
            if (hasImage && (code == "invalid_image" || code == "invalid_image_format" ||
                code == "invalid_base64_image" || code == "invalid_image_url" || code == "image_parse_error"))
                return "API 无法读取这张图片，请重新粘贴截图或选择有效图片。";
            if (hasImage && (status == 400 || status == 415 || status == 422 ||
                code == "unsupported_image" || code == "unsupported_image_media_type" ||
                code == "unsupported_value" || code == "invalid_value" || code == "invalid_request_error"))
                return "API 未接受这张图片。请确认当前模型支持图片输入，或换一张 PNG、JPEG 图片重试。";
            if (status == 400) return "API 拒绝了请求，请检查模型名称和问题长度。";
            if (status >= 500 || code == "server_error")
                return "OpenAI 服务暂时不可用，请稍后重试。";
            if (status > 0) return "API 请求失败（HTTP " + status + "），请检查项目配置后重试。";
            return "API 未能生成回答，请稍后重试。";
        }
    }
}
