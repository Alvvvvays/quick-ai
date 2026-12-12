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
        private const string Endpoint = ApiEndpoint.OpenAI;
        private const string DeepSeekEndpoint = ApiEndpoint.DeepSeek;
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
                UseCookies = false,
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
            return StreamForEndpointAsync(Endpoint, apiKey, model, messages, onDelta, cancellationToken, onUsage);
        }

        internal static Task StreamForEndpointAsync(string endpoint, string apiKey, string model,
            IList<ChatTurn> messages, Action<string> onDelta, CancellationToken cancellationToken, Action<int, int> onUsage)
        {
            return StreamForEndpointAsync(Client, IdleTimeout, endpoint, apiKey, model, messages, onDelta,
                cancellationToken, onUsage);
        }

        // Injecting the transport lets the protocol and cancellation paths run completely offline.
        internal static Task StreamAsync(HttpClient client, TimeSpan idleTimeout,
            string apiKey, string model, IList<ChatTurn> messages, Action<string> onDelta,
            CancellationToken cancellationToken)
        {
            return StreamAsync(client, idleTimeout, apiKey, model, messages, onDelta, cancellationToken, null);
        }

        internal static Task StreamAsync(HttpClient client, TimeSpan idleTimeout,
            string apiKey, string model, IList<ChatTurn> messages, Action<string> onDelta,
            CancellationToken cancellationToken, Action<int, int> onUsage)
        {
            return StreamForEndpointAsync(client, idleTimeout, Endpoint, apiKey, model, messages,
                onDelta, cancellationToken, onUsage);
        }

        internal static Task StreamForEndpointAsync(HttpClient client, TimeSpan idleTimeout,
            string endpoint, string apiKey, string model, IList<ChatTurn> messages, Action<string> onDelta,
            CancellationToken cancellationToken, Action<int, int> onUsage)
        {
            // Validating and serializing a screenshot can take several UI frames. Snapshot the
            // immutable turns before handing the whole request to a worker, including the POST.
            var turns = messages == null ? null : new List<ChatTurn>(messages);
            return Task.Run(() => SendAsync(client, idleTimeout, endpoint, apiKey, model, turns, onDelta,
                cancellationToken, onUsage), cancellationToken);
        }

        private static async Task SendAsync(HttpClient client, TimeSpan idleTimeout, string endpoint,
            string apiKey, string model, IList<ChatTurn> messages, Action<string> onDelta,
            CancellationToken cancellationToken, Action<int, int> onUsage)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Uri address;
            if (!Uri.TryCreate(endpoint, UriKind.Absolute, out address) || !address.IsWellFormedOriginalString()
                || address.Scheme != Uri.UriSchemeHttps || String.IsNullOrEmpty(address.Host)
                || address.UserInfo.Length != 0 || address.Query.Length != 0 || address.Fragment.Length != 0)
                throw new InvalidOperationException("请在设置中检查 API 地址。仅支持不含账号、查询参数和片段的 HTTPS 地址。");
            bool responses = endpoint == Endpoint;
            bool deepSeek = endpoint == DeepSeekEndpoint;
            if (String.IsNullOrWhiteSpace(apiKey))
                throw new InvalidOperationException("请先在设置中填写当前服务的 API Key。");
            apiKey = apiKey.Trim();
            foreach (char character in apiKey)
                if (character <= 32 || character >= 127)
                    throw new InvalidOperationException("API Key 含有空格或无效字符，请重新粘贴。");
            if (String.IsNullOrWhiteSpace(model))
                throw new InvalidOperationException("请先在设置中填写模型名称。");
            model = model.Trim();
            if (messages == null || messages.Count == 0)
                throw new InvalidOperationException("请输入问题。");

            ChatTurn last = messages[messages.Count - 1];
            string image = last.Role == "user" ? last.ImageDataUrl : null;
            bool hasImage = !String.IsNullOrEmpty(image);
            if (hasImage && deepSeek && String.Equals(model, "deepseek-v4-pro", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("deepseek-v4-pro 不支持图片。请换用 deepseek-flash 或移除图片。");
            if (hasImage) ValidateImageDataUrl(image, cancellationToken);
            var serializer = new JavaScriptSerializer { MaxJsonLength = MaxEventLength };
            var input = new List<object>(messages.Count);
            for (int i = 0; i < messages.Count; i++)
            {
                ChatTurn turn = messages[i];
                // Retrying this question sends its image once; a later turn carries prior text only.
                object content = turn.Text;
                if (i == messages.Count - 1 && hasImage)
                    content = responses ? new object[] {
                        new { type = "input_text", text = turn.Text },
                        new { type = "input_image", image_url = image, detail = "high" }
                    } : new object[] {
                        new { type = "text", text = turn.Text },
                        new { type = "image_url", image_url = new { url = image } }
                    };
                input.Add(new { role = turn.Role, content = content });
            }

            // Only send provider-specific fields to the exact matching endpoint. Compatible
            // gateways can reject optional fields, so don't retry a failed POST with new settings.
            object body;
            if (responses) body = new { model, input, stream = true, store = false };
            else if (deepSeek) body = new { model, messages = input, stream = true, thinking = new { type = "disabled" } };
            else body = new { model, messages = input, stream = true };

            using (var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            using (var request = new HttpRequestMessage(HttpMethod.Post, address))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
                // Don't stall short text requests on proxies that ignore Expect: 100-continue.
                if (!hasImage) request.Headers.ExpectContinue = false;
                var requestSerializer = hasImage ? new JavaScriptSerializer { MaxJsonLength = MaxEventLength + image.Length } : serializer;
                try
                {
                    request.Content = new StringContent(requestSerializer.Serialize(body), Encoding.UTF8, "application/json");
                }
                catch (InvalidOperationException)
                {
                    throw new InvalidOperationException("本次请求过大，请新建对话或缩短问题。");
                }
                cancellationToken.ThrowIfCancellationRequested();
                idle.CancelAfter(idleTimeout);
                try
                {
                    using (var response = await client.SendAsync(request,
                        HttpCompletionOption.ResponseHeadersRead, idle.Token).ConfigureAwait(false))
                    // Some .NET Framework streams ignore cancellation during a pending read.
                    using (idle.Token.Register(response.Dispose))
                    {
                        idle.CancelAfter(idleTimeout);
                        int status = (int)response.StatusCode;
                        if (status >= 300 && status < 400)
                            throw new InvalidOperationException("API 地址发生重定向，已停止请求。请在设置中填写最终的 HTTPS 地址。");
                        if (!response.IsSuccessStatusCode)
                        {
                            string code = await ReadErrorCodeAsync(response, serializer).ConfigureAwait(false);
                            throw new InvalidOperationException(ErrorMessage(code, (int)response.StatusCode,
                                hasImage, RetrySeconds(response.Headers.RetryAfter)));
                        }
                        var media = response.Content == null ? null : response.Content.Headers.ContentType;
                        if (media == null || !String.Equals(media.MediaType, "text/event-stream",
                            StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException("API 返回了意外的响应格式，请检查网络或稍后重试。");

                        using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        {
                            if (responses)
                                await ReadEventsAsync(stream, serializer, onDelta, idle, idleTimeout, hasImage, onUsage).ConfigureAwait(false);
                            else
                                await ReadChatAsync(stream, serializer, onDelta, idle, idleTimeout, hasImage, onUsage).ConfigureAwait(false);
                        }
                        idle.Token.ThrowIfCancellationRequested();
                    }
                }
                catch (Exception error)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (idle.IsCancellationRequested || error is OperationCanceledException)
                        throw new TimeoutException("等待 API 响应超时，请检查网络后重试。");
                    if (error is DecoderFallbackException)
                        throw InvalidEvent();
                    if (error is HttpRequestException || error is IOException || error is WebException)
                        throw new InvalidOperationException("与 API 服务的连接中断，请检查网络或系统代理后重试。");
                    throw;
                }
            }
        }

        private static void ValidateImageDataUrl(string image, CancellationToken cancellationToken)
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
                if ((i & 65535) == 0) cancellationToken.ThrowIfCancellationRequested();
                char c = image[i];
                if (!((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') ||
                    (c >= '0' && c <= '9') || c == '+' || c == '/')) throw InvalidImage();
            }
        }

        private static InvalidOperationException InvalidImage()
        {
            return new InvalidOperationException("图片数据无效，请重新粘贴截图或选择有效图片。");
        }

        // Read bounded chunks so a missing line break cannot make ReadLineAsync buffer indefinitely.
        // Split CRLF and UTF-8 sequences may span reads. Only a complete terminal event means success.
        private sealed class EventReader
        {
            private readonly Stream stream;
            private readonly byte[] buffer = new byte[8192];
            private readonly char[] chars = new char[8193];
            private readonly Decoder decoder = new UTF8Encoding(false, true).GetDecoder();
            private readonly StringBuilder line = new StringBuilder();
            private readonly StringBuilder data = new StringBuilder();
            private int position, count;
            private bool first = true, afterCR, eof;

            internal EventReader(Stream stream) { this.stream = stream; }

            internal async Task<string> NextAsync(CancellationTokenSource idle, TimeSpan idleTimeout)
            {
                while (!eof)
                {
                    idle.Token.ThrowIfCancellationRequested();
                    if (position == count)
                    {
                        int read = await stream.ReadAsync(buffer, 0, buffer.Length, idle.Token).ConfigureAwait(false);
                        idle.Token.ThrowIfCancellationRequested();
                        eof = read == 0;
                        if (!eof) idle.CancelAfter(idleTimeout);
                        count = decoder.GetChars(buffer, 0, read, chars, 0, eof);
                        position = 0;
                        if (eof)
                        {
                            if (line.Length > 0) AddLine();
                            break;
                        }
                        if (count == 0) continue;
                        if (first && chars[0] == '\uFEFF') position++;
                        first = false;
                    }
                    if (position == count) continue;
                    if (afterCR && chars[position] == '\n') position++;
                    afterCR = false;
                    int start = position;
                    while (position < count && chars[position] != '\n' && chars[position] != '\r') position++;
                    if (line.Length + (long)(position - start) > MaxEventLength) throw TooLong();
                    line.Append(chars, start, position - start);
                    if (position == count) continue;
                    afterCR = chars[position++] == '\r';
                    if (line.Length > 0) AddLine();
                    else if (data.Length > 0) break;
                }
                if (data.Length == 0) return null;
                string payload = data.ToString();
                data.Clear();
                return payload;
            }

            private void AddLine()
            {
                string value = line.ToString();
                line.Clear();
                if (!value.StartsWith("data:", StringComparison.Ordinal)) return;
                int start = value.Length > 5 && value[5] == ' ' ? 6 : 5;
                if (start == value.Length) return;
                if (data.Length + (long)(value.Length - start) + 1 > MaxEventLength) throw TooLong();
                if (data.Length > 0) data.Append('\n');
                data.Append(value, start, value.Length - start);
            }
        }

        private static InvalidOperationException TooLong()
        {
            return new InvalidOperationException("本次 API 返回的数据过长，请缩小问题范围。");
        }

        private static async Task ReadChatAsync(Stream stream, JavaScriptSerializer serializer,
            Action<string> onDelta, CancellationTokenSource idle, TimeSpan idleTimeout, bool hasImage,
            Action<int, int> onUsage)
        {
            var reader = new EventReader(stream);
            int delivered = 0;
            string finish = null;
            bool done = false;
            IDictionary<string, object> usage = null;
            while (true)
            {
                string payload = await reader.NextAsync(idle, idleTimeout).ConfigureAwait(false);
                idle.Token.ThrowIfCancellationRequested();
                if (payload == null) break;
                if (payload.Trim() == "[DONE]") { done = true; break; }
                if (String.IsNullOrWhiteSpace(payload)) continue;
                var item = Decode(serializer, payload);
                idle.Token.ThrowIfCancellationRequested();
                if (Field(item, "error") != null || Object.Equals(Field(item, "type"), "error"))
                {
                    var error = Field(item, "error") as IDictionary<string, object> ?? item;
                    object code = Field(error, "code") ?? Field(error, "type");
                    throw new InvalidOperationException(ErrorMessage(code as string, code as int? ?? 0, hasImage));
                }
                // Usage may arrive on the terminal choice or separately just before [DONE].
                var counts = Field(item, "usage") as IDictionary<string, object>;
                if (counts != null) usage = counts;
                var choices = Field(item, "choices") as IList;
                if (choices == null && counts == null) throw InvalidEvent();
                if (choices == null || choices.Count == 0) continue;
                foreach (var value in choices)
                {
                    var choice = value as IDictionary<string, object>;
                    if (choice == null) throw InvalidEvent();
                    if ((Field(choice, "index") as int? ?? 0) != 0) continue;
                    var delta = Field(choice, "delta") as IDictionary<string, object>;
                    // Never expose reasoning_content, tool arguments or other metadata as answer text.
                    string text = (Field(delta, "content") as string) + (Field(delta, "refusal") as string);
                    if (text.Length > 0)
                    {
                        if (finish != null) throw InvalidEvent();
                        if (text.Length + (long)delivered > MaxEventLength) throw TooLong();
                        delivered += text.Length;
                        onDelta(text);
                    }
                    string reason = Field(choice, "finish_reason") as string;
                    if (!String.IsNullOrEmpty(reason)) finish = reason;
                    break;
                }
            }
            idle.Token.ThrowIfCancellationRequested();
            ReportUsage(usage, "prompt_tokens", "completion_tokens", onUsage);
            idle.Token.ThrowIfCancellationRequested();
            if (finish == null && !done) throw EarlyEnd(delivered);
            switch (finish)
            {
                case null:
                case "stop":
                    if (delivered == 0) throw new InvalidOperationException("模型已完成响应，但未返回可显示的文字。");
                    return;
                case "length":
                case "max_tokens":
                    throw new InvalidOperationException("回答达到输出长度限制，可缩短问题后重试。");
                case "content_filter":
                    throw new InvalidOperationException("服务商的内容过滤中止了回答，请调整问题。");
                case "insufficient_system_resource":
                    throw new InvalidOperationException("API 服务资源不足，回答已中断。请稍后重试。");
                case "function_call":
                case "tool_calls":
                    throw new InvalidOperationException("模型要求调用工具，当前窗口无法完成这次回答。");
                default:
                    throw new InvalidOperationException("模型未能完成本次回答，请稍后重试。");
            }
        }

        private static void ReportUsage(IDictionary<string, object> usage, string inputField, string outputField,
            Action<int, int> onUsage)
        {
            if (onUsage == null) return;
            int? input = Field(usage, inputField) as int?;
            int? output = Field(usage, outputField) as int?;
            if (input >= 0 && output >= 0) onUsage(input.Value, output.Value);
        }

        private static InvalidOperationException EarlyEnd(int delivered)
        {
            return new InvalidOperationException(delivered == 0
                ? "回答传输提前结束，请检查网络后重试。"
                : "回答传输提前结束，以上内容可能不完整。请检查网络后重试。");
        }

        private static async Task ReadEventsAsync(Stream stream, JavaScriptSerializer serializer,
            Action<string> onDelta, CancellationTokenSource idle, TimeSpan idleTimeout, bool hasImage,
            Action<int, int> onUsage)
        {
            var reader = new EventReader(stream);
            var delivered = new StringBuilder();
            while (true)
            {
                string payload = await reader.NextAsync(idle, idleTimeout).ConfigureAwait(false);
                idle.Token.ThrowIfCancellationRequested();
                if (payload == null || payload == "[DONE]") break;
                if (String.IsNullOrWhiteSpace(payload)) continue;
                var item = Decode(serializer, payload);
                idle.Token.ThrowIfCancellationRequested();
                string type = Field(item, "type") as string;
                if (String.IsNullOrEmpty(type)) throw InvalidEvent();
                var response = Field(item, "response") as IDictionary<string, object>;
                if (type == "response.output_text.delta" || type == "response.refusal.delta")
                {
                    string delta = Field(item, "delta") as string;
                    if (delta == null) throw InvalidEvent();
                    if (delta.Length > 0)
                    {
                        if (delivered.Length + (long)delta.Length > MaxEventLength) throw TooLong();
                        delivered.Append(delta);
                        onDelta(delta);
                    }
                }
                else if (type == "response.completed" || type == "response.incomplete")
                {
                    bool complete = type == "response.completed";
                    if (response == null || (complete && !Object.Equals(Field(response, "status"), "completed")))
                        throw InvalidEvent();
                    ReportUsage(Field(response, "usage") as IDictionary<string, object>,
                        "input_tokens", "output_tokens", onUsage);
                    // A terminal snapshot can contain text that did not arrive in the deltas.
                    // Append only a verified suffix. Never silently accept contradictory values.
                    string text = FinalText(response);
                    idle.Token.ThrowIfCancellationRequested();
                    if (text.Length > 0)
                    {
                        if (!text.StartsWith(delivered.ToString(), StringComparison.Ordinal))
                            throw new InvalidOperationException("回答片段与最终内容不一致，请勿直接采用。可点击「重新回答」。");
                        if (text.Length > delivered.Length) onDelta(text.Substring(delivered.Length));
                    }
                    if (complete)
                    {
                        if (delivered.Length == 0 && text.Length == 0)
                            throw new InvalidOperationException("模型已完成响应，但未返回可显示的文字。");
                        return;
                    }
                    var details = Field(response, "incomplete_details") as IDictionary<string, object>;
                    string reason = Field(details, "reason") as string;
                    throw new InvalidOperationException(reason == "max_output_tokens"
                        ? "回答达到输出长度限制，可缩短问题后重试。"
                        : "模型未能完成本次回答，请调整问题后重试。");
                }
                else if (type == "response.failed" || type == "error")
                {
                    var error = Field(response ?? item, "error") as IDictionary<string, object>;
                    string code = (Field(error, "code") ?? Field(item, "code") ?? Field(error, "type")) as string;
                    throw new InvalidOperationException(ErrorMessage(code, 0, hasImage));
                }
            }
            throw EarlyEnd(delivered.Length);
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
            catch (FormatException) { }
            catch (OverflowException) { }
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
            string first = null;
            StringBuilder text = null;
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
                    string valueText = type == "output_text" ? Field(node, "text") as string
                        : type == "refusal" ? Field(node, "refusal") as string : null;
                    if (String.IsNullOrEmpty(valueText)) continue;
                    if (first == null) { first = valueText; continue; }
                    if (text == null) text = new StringBuilder(first);
                    text.Append(valueText);
                }
            }
            return text == null ? first ?? "" : text.ToString();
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
                    return (Field(error, "code") ?? Field(error, "type")) as string;
                }
                catch (InvalidDataException) { return null; }
            }
        }

        private static int RetrySeconds(RetryConditionHeaderValue retry)
        {
            if (retry == null) return 0;
            var delay = retry.Delta ?? (retry.Date.GetValueOrDefault() - DateTimeOffset.UtcNow);
            return delay.TotalSeconds > 0 && delay.TotalSeconds <= 86400 ? (int)Math.Ceiling(delay.TotalSeconds) : 0;
        }

        // Never echo raw API error messages: an authentication error can contain part of the key.
        private static string ErrorMessage(string code, int status, bool hasImage, int retrySeconds = 0)
        {
            if (status == 402 || code == "insufficient_quota" || code == "billing_hard_limit_reached" || code == "insufficient_balance")
                return "API 项目可用额度不足，请检查该项目的余额和计费限额。";
            if (code == "model_not_found")
                return "未找到模型或当前项目无权使用，请在设置中核对模型名称。";
            if (status == 404) return "未找到模型或 API 接口，请在设置中核对服务地址和模型名称。";
            if (code == "context_length_exceeded")
                return "对话超出模型的上下文长度，请新建对话并缩短输入。";
            if (status == 401 || code == "invalid_api_key")
                return "API Key 验证失败，请在设置中检查或更换密钥。";
            if (status == 403) return "API 项目无访问权限，请检查密钥权限及模型可用性。";
            if (status == 408 || status == 504) return "API 请求超时，请稍后重试。";
            if (status == 429 || code == "rate_limit_exceeded")
                return retrySeconds > 0 ? "API 请求受到限流，请在 " + retrySeconds + " 秒后重试。"
                    : "API 请求受到限流，请稍后重试并检查项目的速率限制。";
            if (hasImage && (status == 413 || code == "image_too_large" || code == "image_file_too_large"))
                return "API 拒绝了过大的图片，请缩小图片或裁剪后再发送。";
            if (status == 413) return "本次请求过大，请新建对话或缩短问题。";
            if (hasImage && (code == "invalid_image" || code == "invalid_image_format" ||
                code == "invalid_base64_image" || code == "invalid_image_url" || code == "image_parse_error"))
                return "API 无法读取这张图片，请重新粘贴截图或选择有效图片。";
            if (hasImage && (status == 400 || status == 415 || status == 422 ||
                code == "unsupported_image" || code == "unsupported_image_media_type" ||
                code == "unsupported_value" || code == "invalid_value" || code == "invalid_request_error"))
                return "API 未接受这张图片。请确认当前模型支持图片输入，或换一张 PNG、JPEG 图片重试。";
            if (status == 400 || status == 422) return "API 拒绝了请求，请检查模型名称和问题长度。";
            if (status >= 500 || code == "server_error")
                return "API 服务暂时不可用，请稍后重试。";
            if (status > 0) return "API 请求失败（HTTP " + status + "），请检查项目配置后重试。";
            return "API 未能生成回答，请稍后重试。";
        }
    }
}
