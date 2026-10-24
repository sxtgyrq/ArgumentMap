using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using ArgumentMap.AI;
using ArgumentMap.Storage;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ArgumentMap.Tests;

[TestClass, TestCategory("LanguageModel")]
public sealed class LanguageModelTests
{
    private const string Input = "小明不喜欢苹果。";
    private const string Valid = """
        {"propositions":[{"sourceIds":["S1"],"text":"小明不喜欢苹果。","kind":"negation","components":[],"notes":"否定喜欢这一关系"}],"issues":[]}
        """;

    [TestMethod]
    public void ParsePreservesNegationAndSource()
    {
        var p = PropositionAnalyzer.Parse(Valid, Input).Propositions.Single();
        Assert.AreEqual(Input, p.Text);
        Assert.AreEqual("negation", p.Kind); Assert.AreEqual(Input, p.Source);
        Assert.AreEqual(0, p.Components.Count);
    }

    [TestMethod]
    public void QuestionsAreNotInventedAsAssertions()
    {
        var question = PropositionAnalyzer.Parse("""{"propositions":[],"issues":["这是一个疑问句，未确定事实"]}""", "他来了吗？");
        Assert.AreEqual(0, question.Propositions.Count);
    }

    [TestMethod]
    public void NegativeQuantifierScopeSurvivesInCompleteText()
    {
        const string sentence = "并非所有人都喜欢苹果。";
        var p = PropositionAnalyzer.Parse(Valid.Replace(Input, sentence), sentence).Propositions.Single();
        Assert.AreEqual(sentence, p.Text); Assert.AreEqual("negation", p.Kind);
    }

    [TestMethod]
    [DataRow("sourceIds")][DataRow("text")][DataRow("kind")][DataRow("components")][DataRow("notes")]
    public void MissingFieldsAreRejected(string field)
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(Valid)!;
        node["propositions"]![0]!.AsObject().Remove(field);
        var result = PropositionAnalyzer.Parse(node.ToJsonString(), Input);
        Assert.AreEqual(0, result.Propositions.Count);
        Assert.AreEqual(1, result.Rejected.Count);
        StringAssert.Contains(result.Rejected[0].ErrorText, field);
    }

    [TestMethod]
    public void FabricatedSourceAndUnknownFieldsAreRejected()
    {
        Assert.AreEqual(1, PropositionAnalyzer.Parse(Valid.Replace("\"S1\"", "\"S999\""), Input).Rejected.Count);
        Assert.AreEqual(1, PropositionAnalyzer.Parse(Valid.Replace("\"notes\":", "\"proven\":true,\"notes\":"), Input).Rejected.Count);
        Assert.IsTrue(PropositionAnalyzer.Parse("""{"propositions":[],"issues":[]}""", Input).Issues.Count > 0);
    }

    [TestMethod]
    public async Task AdapterUsesConfiguredModelAndKeepsUserTextSeparate()
    {
        var handler = new Handler(async (request, token) =>
        {
            Assert.AreEqual("http://localhost:4567/v1/chat/completions", request.RequestUri!.AbsoluteUri);
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            Assert.AreEqual("replacement-model", json.RootElement.GetProperty("model").GetString());
            Assert.AreEqual(PropositionAnalyzer.Instructions, json.RootElement.GetProperty("messages")[0].GetProperty("content").GetString());
            using var numbered = JsonDocument.Parse(json.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!);
            Assert.AreEqual("S1", numbered.RootElement.GetProperty("sentences")[0].GetProperty("id").GetString());
            Assert.AreEqual(Input, numbered.RootElement.GetProperty("sentences")[0].GetProperty("text").GetString());
            Assert.IsFalse(json.RootElement.GetProperty("stream").GetBoolean());
            return Reply(Valid);
        });
        using var http = new HttpClient(handler);
        var settings = new LanguageModelSettings { AutoStart = false, BaseUrl = "http://localhost:4567/v1/", Model = "replacement-model" };
        var result = await new PropositionAnalyzer(new ChatCompletionsClient(http, settings)).AnalyzeAsync(Input);
        Assert.AreEqual(1, result.Propositions.Count);
    }

    [TestMethod]
    [DataRow("length", "{}")] [DataRow("stop", "")] [DataRow("tool_calls", "{}")]
    public async Task IncompleteOrReasoningOnlyResponseIsRejected(string finish, string content)
    {
        using var http = new HttpClient(new Handler((_, _) => Task.FromResult(Reply(content, finish))));
        await Assert.ThrowsExactlyAsync<System.IO.InvalidDataException>(() => new ChatCompletionsClient(http,
            new LanguageModelSettings { AutoStart = false }).CompleteAsync("instructions", Input, default));
    }

    [TestMethod]
    public async Task CancellationReachesHttpTransport()
    {
        using var http = new HttpClient(new Handler(async (_, token) => { await Task.Delay(10000, token); return Reply(Valid); }));
        using var cancellation = new CancellationTokenSource(50);
        await Assert.ThrowsAsync<OperationCanceledException>(() => new ChatCompletionsClient(http,
            new LanguageModelSettings { AutoStart = false }).CompleteAsync("instructions", Input, cancellation.Token));
    }

    [TestMethod]
    public void AutoStartCannotTargetRemoteMachine()
    {
        var settings = new LanguageModelSettings { BaseUrl = "https://example.com/v1/", AutoStart = true };
        Assert.ThrowsExactly<System.IO.InvalidDataException>(() => settings.Validate());
        settings.AutoStart = false;
        Assert.AreEqual("example.com", settings.Validate().Host);
    }

    [TestMethod]
    public async Task ReadyEndpointIsReusedWithoutNeedingExecutable()
    {
        using var endpoint = new ModelEndpoint("argumentmap-local");
        var settings = endpoint.Settings();
        settings.AutoStart = true;
        settings.ExecutablePath = @"Z:\nonexistent\model.exe"; settings.ModelPath = @"Z:\nonexistent\model.gguf"; settings.Arguments = ["--model", "{modelPath}"];
        await Task.WhenAll(new LanguageModelRuntime(settings).EnsureReadyAsync(), new LanguageModelRuntime(settings).EnsureReadyAsync());
        Assert.IsTrue(endpoint.Requests >= 2);
    }

    [TestMethod]
    public async Task WrongModelIsNotAcceptedAsReady()
    {
        using var endpoint = new ModelEndpoint("another-model");
        await Assert.ThrowsExactlyAsync<System.IO.IOException>(() => new LanguageModelRuntime(endpoint.Settings()).EnsureReadyAsync());
    }

    [TestMethod, TestCategory("LiveModel")]
    public async Task ActualHuihuiStartsAndAnalyzesText()
    {
        if (Environment.GetEnvironmentVariable("ARGUMENTMAP_TEST_LIVE_MODEL") != "1") Assert.Inconclusive("Explicit local model smoke test only.");
        var settings = LanguageModelSettings.Load(System.IO.Path.Combine(ProjectPaths.Root, "WpfArgumentMap", "modelsettings.json"));
        await new LanguageModelRuntime(settings).EnsureReadyAsync();
        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        var analyzer = new PropositionAnalyzer(new ChatCompletionsClient(http, settings));
        var result = await analyzer.AnalyzeAsync("小明喜欢苹果。");
        Assert.IsTrue(result.Propositions.Any(p => p.Text.Contains("小明喜欢苹果") && p.Kind == "assertion"));
        var negative = await analyzer.AnalyzeAsync(Input);
        Assert.IsTrue(negative.Propositions.Any(p => p.Text.Contains("不喜欢") && p.Kind == "negation"));
        var condition = await analyzer.AnalyzeAsync("如果下雨，小明就带伞。");
        Assert.AreEqual(1, condition.Propositions.Count, JsonSerializer.Serialize(condition));
        Assert.AreEqual("conditional", condition.Propositions[0].Kind);
        Assert.AreEqual(2, condition.Propositions[0].Components.Count);
        Assert.IsTrue(condition.Propositions[0].Text.Contains("如果") && condition.Propositions[0].Text.Contains("下雨"));
    }

    private static HttpResponseMessage Reply(string content, string finish = "stop") => new(HttpStatusCode.OK)
    { Content = new StringContent(JsonSerializer.Serialize(new { choices = new[] { new { finish_reason = finish, message = new { content, reasoning_content = "This is a draft, never an answer." } } } }), Encoding.UTF8, "application/json") };

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken); }

    private sealed class ModelEndpoint : IDisposable
    {
        private readonly HttpListener listener = new();
        private readonly Task loop;
        public int Requests;
        private readonly string address;
        public ModelEndpoint(string model)
        {
            var tcp = new TcpListener(IPAddress.Loopback, 0); tcp.Start(); var port = ((IPEndPoint)tcp.LocalEndpoint).Port; tcp.Stop();
            address = $"http://127.0.0.1:{port}/";
            listener.Prefixes.Add(address); listener.Start();
            loop = Task.Run(async () =>
            {
                try
                {
                    while (listener.IsListening)
                    {
                        var context = await listener.GetContextAsync(); Interlocked.Increment(ref Requests);
                        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { data = new[] { new { id = model } } }));
                        context.Response.ContentType = "application/json"; context.Response.ContentLength64 = bytes.Length;
                        await context.Response.OutputStream.WriteAsync(bytes); context.Response.Close();
                    }
                }
                catch (HttpListenerException) { } catch (ObjectDisposedException) { }
            });
        }
        public LanguageModelSettings Settings() => new() { AutoStart = false, BaseUrl = address + "v1/", StartupTimeoutSeconds = 5 };
        public void Dispose() { listener.Close(); loop.GetAwaiter().GetResult(); }
    }
}
