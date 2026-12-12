using System;
using System.Collections;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using QuickAI;

internal static class ChatTests
{
    const string ApiKey = "synthetic-api-key";
    const string DeepSeek = "https://api.deepseek.com/chat/completions";
    const string OpenAI = "https://api.openai.com/v1/responses";
    const string Compatible = "https://example.invalid/custom/v1/chat/completions";
    const string OldImage = "data:image/png;base64,b2xkLWltYWdl";
    const string Image = "data:image/png;base64,iVBORw0KGgo=";
    const string Jpeg = "data:image/jpeg;base64,/9j/4AAQSkZJRg==";
    const string Counts = "\"usage\":{\"prompt_tokens\":101,\"completion_tokens\":34}";
    const string Usage = "data: {\"choices\":[],"+Counts+"}\n\n";
    const string Done = "data: [DONE]\n\n";
    const string Hidden = "data: {\"choices\":[{\"index\":0,\"delta\":{\"reasoning_content\":\"hidden\"},\"finish_reason\":null}]}\n\n";
    const string Text = "data: {\"choices\":[{\"index\":0,\"delta\":{\"content\":\"答案🚀\",\"reasoning_content\":\"hidden\"}}]}\n\n";
    const string Refusal = "data: {\"choices\":[{\"index\":0,\"delta\":{\"content\":null,\"refusal\":\"拒绝\"}}]}\n\n";
    const string Stop = "data: {\"choices\":[{\"index\":0,\"delta\":{\"content\":\"\"},\"finish_reason\":\"stop\"}]}\n\n";
    const string Finish = "data: {\"choices\":[{\"index\":0,\"delta\":{\"content\":\"\"},\"finish_reason\":\"stop\"}],"+Counts+"}\n\n";
    static int failed, passed;

    sealed class Mock : HttpMessageHandler
    {
        internal string Endpoint, Authorization, Body;
        internal HttpResponseMessage Reply;
        internal int Calls;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            Endpoint = request.RequestUri.AbsoluteUri;
            Authorization = request.Headers.Authorization.ToString();
            Body = await request.Content.ReadAsStringAsync();
            return Reply;
        }
    }

    static void Verify(bool value, string label)
    {
        if (value) passed++; else failed++;
        Console.WriteLine((value ? "PASS " : "FAIL ") + label);
    }

    static void Run(string label, string stream, string expected = "答案🚀", string error = null,
        int usage = 0, string endpoint = Compatible, string model = "test-model", string image = null,
        int status = 200, int calls = 1, bool cancel = false)
    {
        var turns = new List<ChatTurn> {
            new ChatTurn("user", "以前", OldImage), new ChatTurn("assistant", "之前回答"),
            new ChatTurn("user", "问题", image)
        };
        var handler = new Mock { Reply = new HttpResponseMessage((HttpStatusCode)status) {
            Content = new StringContent(stream, Encoding.UTF8, status == 200 ? "text/event-stream" : "application/json")
        } };
        if (status == 307) handler.Reply.Headers.Location = new Uri("https://redirect.example.invalid/" + ApiKey);
        using (var stop = new CancellationTokenSource())
        using (var client = new HttpClient(handler))
        using (handler.Reply)
        {
            string problem = null;
            var result = new StringBuilder();
            int reported = 0;
            try
            {
                ApiClient.StreamForEndpointAsync(client, TimeSpan.FromSeconds(5), endpoint, ApiKey, model, turns,
                    d => { result.Append(d); if (cancel) stop.Cancel(); }, stop.Token,
                    (i,o) => { reported += i == 101 && o == 34 ? 1 : -1; }).GetAwaiter().GetResult();
            }
            catch (OperationCanceledException) { problem = "cancel"; }
            catch (Exception ex) { problem = ex.Message; }
            bool ok = handler.Calls == calls && result.ToString() == expected && reported == usage &&
                (error == null ? problem == null : problem != null && problem.Contains(error) &&
                    !problem.Contains(ApiKey) && !problem.Contains("hidden") && !problem.Contains("OpenAI"));
            if (calls == 1 && handler.Body != null)
            {
                var body = (IDictionary)new JavaScriptSerializer().DeserializeObject(handler.Body);
                ok &= handler.Endpoint == endpoint && handler.Authorization == "Bearer " + ApiKey &&
                    !handler.Body.Contains(ApiKey) && !handler.Body.Contains(OldImage) &&
                    (string)body["model"] == model && (bool)body["stream"] && !body.Contains("stream_options");
                if (endpoint == OpenAI)
                    ok &= body.Count == 4 && body.Contains("input") && !(bool)body["store"] && !body.Contains("thinking");
                else
                {
                    ok &= !body.Contains("input") && !body.Contains("store");
                    if (endpoint == DeepSeek) ok &= body.Count == 4 && (string)((IDictionary)body["thinking"])["type"] == "disabled";
                    else ok &= body.Count == 3 && !body.Contains("thinking");
                    var messages = (IList)body["messages"];
                    ok &= messages.Count == 3 && (string)((IDictionary)messages[0])["content"] == "以前" &&
                          (string)((IDictionary)messages[1])["role"] == "assistant";
                    var content = ((IDictionary)messages[2])["content"];
                    if (image == null) ok &= (string)content == "问题" && !handler.Body.Contains("base64");
                    else
                    {
                        var parts = (IList)content;
                        var textPart = (IDictionary)parts[0];
                        var imagePart = (IDictionary)parts[1];
                        ok &= parts.Count == 2 && (string)textPart["type"] == "text" && (string)textPart["text"] == "问题" &&
                            (string)imagePart["type"] == "image_url" && (string)((IDictionary)imagePart["image_url"])["url"] == image;
                    }
                }
            }
            Verify(ok,label);
            if (!ok) Console.WriteLine("  calls {0}, output {1}, reports {2}, error {3}", handler.Calls, result.Length, reported,
                problem == null ? "(none)" : problem.Replace(ApiKey, "[redacted]"));
        }
    }

    static int Main()
    {
        const string responses = "data: {\"type\":\"response.output_text.delta\",\"delta\":\"答案🚀\"}\n\n" +
            "data: {\"type\":\"response.completed\",\"response\":{\"status\":\"completed\",\"usage\":{\"input_tokens\":101,\"output_tokens\":34}}}\n\n";
        Run("OpenAI Responses with original fields", responses, usage:1, endpoint:OpenAI);
        Run("DeepSeek terminal usage and hidden reasoning", Hidden+Text+Finish+Done, usage:1, endpoint:DeepSeek,model:"deepseek-flash");
        Run("DeepSeek PNG", Text+Finish+Done, usage:1, endpoint:DeepSeek,model:"deepseek-flash", image:Image);
        Run("DeepSeek Pro text", Text+Finish+Done, usage:1,endpoint:DeepSeek,model:"deepseek-v4-pro");
        Run("DeepSeek Pro image refused before POST", Text+Finish+Done,"","不支持图片",0,DeepSeek,"deepseek-v4-pro",Image, calls:0);
        Run("Compatibility JPEG", Text+Stop+Usage+Done, usage:1, image:Jpeg);
        Run("Compatibility PNG", Text+Stop+Usage+Done, usage:1, image:Image);
        Run("Compatibility custom endpoint does not inherit DeepSeek fields",Text+Stop+Done,endpoint:"https://api.deepseek.com/v1/chat/completions",model:"deepseek-flash");
        Run("DeepSeek-like host does not inherit settings", Text+Stop+Done,endpoint:"https://api.deepseek.com.example.invalid/chat/completions",model:"deepseek-flash");
        Run("OpenAI chat endpoint does not use Responses API", Text+Stop+Done,endpoint:"https://api.openai.com/v1/chat/completions");
        Run("Usage on separate chunk", Text+Stop+Usage+Done,usage:1);
        Run("Usage without choices", Text+Stop+"data: {"+Counts+"}\n\n"+Done,usage:1);
        Run("Multiple usage chunks reported once", Text+Finish+Usage+Done,usage:1);
        Run("Invalid usage ignored", Text+Stop+Usage.Replace("101","-11")+Done);
        Run("Stop with EOF",Text+Stop.TrimEnd());
        Run("Done without stop reason",Text+Done);
        Run("Partial answer is not marked complete",Text,error:"提前结束");
        Run("Reasoning only not treated as answer",Hidden+Finish+Done,"","未返回可显示的文字",1);
        Run("Refusal and separate usage", Refusal+Stop+Usage+Done,"拒绝",usage:1);
        Run("Reasoning and comment keep-alives", (": keepalive\n\n"+Hidden+Text+Finish+Done).Replace("\n","\r\n"), usage:1);
        Run("Skip other choices", Text.Replace("\"index\":0", "\"index\":1").Replace("答案🚀","hidden")+Text+Stop+Done);
        Run("Length cap with usage",Text+Finish.Replace("stop","length")+Done,error:"长度",usage:1);
        Run("Content filter",Text+Stop.Replace("stop","content_filter")+Done,error:"过滤");
        Run("Resource shortage",Text+Stop.Replace("stop","insufficient_system_resource")+Done,error:"资源不足");
        Run("Tool requested",Text+Stop.Replace("stop","tool_calls")+Done,error:"工具");
        Run("Aborted",Text+Stop.Replace("stop","aborted")+Done,error:"未能完成");
        Run("Cancel with buffered endpoint",Text+Finish+Done,error:"cancel",cancel:true);
        Run("Nested stream error redaction",Text+"data: {\"error\":{\"code\":\"invalid_api_key\",\"message\":\""+ApiKey+"\"}}\n\n"+Done,error:"验证失败");
        Run("Numeric stream error code",Text+"data: {\"error\":{\"code\":429,\"message\":\""+ApiKey+"\"}}\n\n"+Done,error:"限流");
        Run("Refuse redirect without replay",ApiKey,"","重定向",status:307);
        Run("HTTP 402",ApiKey,"","额度",status:402);
        Run("HTTP 422",ApiKey,"","检查",status:422);
        Run("HTTP 503",ApiKey,"","暂时不可用",status:503);
        Run("Malformed content", "data: not-valid-"+ApiKey+"\n\n", "", "解析");
        Run("Remote image refused",Text,"","图片",image:"https://image.example.invalid/",calls:0);
        foreach (var address in new [] {null,"","http://example.invalid/v1/chat/completions","/v1/chat/completions",
            "https://example.invalid/v1?token=" + ApiKey, "https://example.invalid/#" + ApiKey, "https://user:"+ApiKey+"@example.invalid/v1",
            "https://example.invalid/v1\r\n" + ApiKey})
            Run("Reject invalid or unsafe endpoint",Text,"","HTTPS",endpoint:address,calls:0);
        Console.WriteLine("Chat tests passed {0}, failed {1}",passed,failed);
        return failed > 0 ? 1 : 0;
    }
}
