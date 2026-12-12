using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using QuickAI;

internal static class OfflineTests
{
    const string Key = "synthetic-api-key";
    const string Usage = "\"usage\":{\"input_tokens\":11,\"output_tokens\":9}";
    const string End = "data: {\"type\":\"response.completed\",\"response\":{\"status\":\"completed\"," + Usage + "}}\n\n";
    static string Delta(string s) { return "data: {\"type\":\"response.output_text.delta\",\"delta\":\"" + s + "\"}\n\n"; }
    static string Final(string s, bool incomplete = false)
    {
        var state = incomplete ? "incomplete" : "completed";
        return "data: {\"type\":\"response." + state + "\",\"response\":{\"status\":\"" + state + "\"," + Usage +
            ",\"incomplete_details\":{\"reason\":\"max_output_tokens\"},\"output\":[{\"type\":\"message\",\"content\":[" +
            "{\"type\":\"output_text\",\"text\":\"" + s + "\"}]}]}}\n\n";
    }

    sealed class Fake : HttpMessageHandler
    {
        public HttpResponseMessage Reply;
        public int Sent;
        public int DispatchThread;
        public bool? WaitForContinue;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Sent++;
            DispatchThread = Thread.CurrentThread.ManagedThreadId;
            WaitForContinue = request.Headers.ExpectContinue;
            return Task.FromResult(Reply);
        }
    }

    sealed class Segments : MemoryStream
    {
        readonly int bytes;
        public Segments(byte[] body, int step) : base(body) { bytes = step; }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token)
        {
            return base.ReadAsync(buffer, offset, Math.Min(count, bytes), token);
        }
    }

    static HttpResponseMessage Stream(byte[] bytes, int chunk = 8192)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new Segments(bytes, chunk)) };
        response.Content.Headers.ContentType = new MediaTypeHeaderValue("text/event-stream");
        return response;
    }

    static HttpResponseMessage Stream(string s, int chunk = 8192) { return Stream(Encoding.UTF8.GetBytes(s), chunk); }
    static int failed;
    static void Check(bool ok, string test)
    {
        Console.WriteLine((ok ? "PASS " : "FAIL ") + test);
        if (!ok) failed++;
    }

    static void Case(string label, HttpResponseMessage response, string expected, string error = null, int reports = 0, bool cancel = false)
    {
        var handler = new Fake { Reply = response };
        using (var stop = new CancellationTokenSource())
        using (var client = new HttpClient(handler))
        {
            var result = new StringBuilder();
            int usage = 0;
            string problem = null;
            try
            {
                ApiClient.StreamAsync(client, TimeSpan.FromSeconds(15), Key, "offline", new List<ChatTurn> { new ChatTurn("user", "问") },
                    delta => { result.Append(delta); if (cancel) stop.Cancel(); }, stop.Token,
                    (i,o) => { usage += i == 11 && o == 9 ? 1 : -100; }).GetAwaiter().GetResult();
            }
            catch (OperationCanceledException) { problem = "cancelled"; }
            catch (Exception e) { problem = e.Message; }
            bool ok = result.ToString() == expected && usage == reports && handler.Sent == 1 &&
                (error == null ? problem == null : problem != null && problem.Contains(error) && !problem.Contains(Key));
            Check(ok, label);
            if (!ok) Console.WriteLine("   output length {0}, calls {1}, reports {2}, error {3}", result.Length, handler.Sent, usage, problem == null ? "(none)" : problem.Replace(Key, "[redacted]"));
        }
    }

    static void PayloadDispatch()
    {
        var turns = new List<ChatTurn> { new ChatTurn("user","图片","data:image/png;base64," + new string('A', 4*1024*1024)) };
        var handler = new Fake { Reply = Stream(Final("可以")) };
        using (var client = new HttpClient(handler))
        {
            int current = Thread.CurrentThread.ManagedThreadId;
            var timer = Stopwatch.StartNew();
            var dispatch = ApiClient.StreamAsync(client, TimeSpan.FromSeconds(15), Key, "test", turns, s => {}, CancellationToken.None);
            var immediate = timer.Elapsed.TotalMilliseconds;
            dispatch.GetAwaiter().GetResult();
            Console.WriteLine("Payload dispatch: caller {0:N2} ms, full request {1:N2} ms", immediate, timer.Elapsed.TotalMilliseconds);
            Check(handler.DispatchThread != current, "large attachment preparation runs off calling thread");
        }
    }

    static void EarlyCancel()
    {
        var handler = new Fake { Reply = Stream(Final("不得展示")) };
        using (var client = new HttpClient(handler))
        using (var stop = new CancellationTokenSource())
        {
            int chunks = 0;
            bool cancelled = false;
            Func<Task> request = () => ApiClient.StreamAsync(client, TimeSpan.FromSeconds(10), Key, "fake",
                new List<ChatTurn> { new ChatTurn("user","问") },
                value => chunks++, stop.Token, (input,output) => stop.Cancel());
            try { request().GetAwaiter().GetResult(); } catch (OperationCanceledException) { cancelled = true; }
            Check(cancelled && chunks == 0, "cancellation during terminal processing");
            Check(handler.WaitForContinue == false, "no Expect: 100-continue stall for text questions");
            cancelled = false;
            try { request().GetAwaiter().GetResult(); } catch (OperationCanceledException) { cancelled = true; }
            Check(cancelled && handler.Sent == 1, "pre-cancelled request never reaches transport");
        }
    }

    static int Main()
    {
        Case("one byte at a time across CRLF, UTF-8, BOM",
            Stream("\uFEFF: heartbeat\r\n\r\n" + (Delta("氧气 🚀") + End).Replace("\n","\r\n"),1), "氧气 🚀", null, 1);
        Case("CR-only boundaries with short segments", Stream((Delta("单回车") + End).Replace('\n','\r'), 3), "单回车", null, 1);
        Case("split across maximum chunk and 4-byte UTF-8",
            Stream(":" + new string('a',8188) + "🚀" + new string('b',8191) + "\n\n" + Delta("分段") + End), "分段", null, 1);
        Case("refusal and text terminal parts with reasoning skipped", Stream(Delta("问题") +
            "data: {\"type\":\"response.completed\",\"response\":{\"status\":\"completed\"," + Usage +
            ",\"output\":[{\"type\":\"reasoning\",\"content\":[{\"type\":\"output_text\",\"text\":\"隐藏\"}]}," +
            "{\"type\":\"message\",\"content\":[{\"type\":\"output_text\",\"text\":\"问题\"},{\"type\":\"refusal\",\"refusal\":\"拒绝\"}]}]}}\n\n"), "问题拒绝", null, 1);
        Case("valid completion without trailing blank line", Stream(Final("完整").TrimEnd()), "完整", null, 1);
        Case("valid last delta before early EOF", Stream(Delta("部分").TrimEnd()), "部分", "提前");
        Case("empty keepalives", Stream("data:\n\n: ping\n\ndata\n\n" + Delta("收到") + End), "收到", null, 1);
        Case("missing tail is recovered exactly once", Stream(Delta("开头") + Final("开头和结尾")), "开头和结尾", null, 1);
        Case("matched final output never repeats", Stream(Delta("无") + Delta("重复") + Final("无重复")), "无重复", null, 1);
        Case("mismatched completion not marked successful", Stream(Delta("10 吨") + Final("20 吨")), "10 吨", "不一致", 1);
        Case("incomplete shows fallback + reported usage", Stream(Final("未完",true)), "未完", "长度", 1);
        Case("cancel even with buffered completion", Stream(Delta("已停止") + End), "已停止", "cancelled", 0, true);
        Case("malformed event does not reflect raw data", Stream("data: " + Key + "\n\n"), "", "解析");
        Case("server errors are redacted", Stream("data: {\"type\":\"error\",\"message\":\"" + Key + "\"}\n\n"), "", "未能");
        var bytes = Encoding.UTF8.GetBytes(Delta("!") + End);
        bytes[Array.IndexOf(bytes, (byte)'!')] = 0xFF;
        Case("invalid UTF-8 rejected instead of replacing digits", Stream(bytes), "", "解析");
        var rate = new HttpResponseMessage((HttpStatusCode)429) { Content = new StringContent("{\"error\":{\"code\":\"rate_limit_exceeded\",\"message\":\"" + Key + "\"}}") };
        rate.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(23));
        Case("server-suggested retry delay without retrying", rate, "", "23");
        Case("quota is not misclassified as throttling", new HttpResponseMessage((HttpStatusCode)429) {
            Content = new StringContent("{\"error\":{\"type\":\"insufficient_quota\",\"code\":null,\"message\":\"" + Key + "\"}}")
        }, "", "额度");
        Case("HTTP timeout", new HttpResponseMessage(HttpStatusCode.RequestTimeout), "", "超时");
        Case("large text user guidance", new HttpResponseMessage(HttpStatusCode.RequestEntityTooLarge), "", "过大");
        Case("bounded unterminated line", Stream(":" + new string('x', 16*1024*1024 + 10)), "", "过长");
        var chunks = new StringBuilder();
        var complete = new StringBuilder();
        for (int i=0; i<10000; i++) { chunks.Append(Delta("长流123")); complete.Append("长流123"); }
        chunks.Append(Final(complete.ToString()));
        var clock = Stopwatch.StartNew();
        Case("long answer (10000 deltas)", Stream(chunks.ToString(), 257), complete.ToString(), null, 1);
        Console.WriteLine("Long answer {0:N1} ms", clock.Elapsed.TotalMilliseconds);
        EarlyCancel();
        PayloadDispatch();
        return failed == 0 ? 0 : 1;
    }
}
