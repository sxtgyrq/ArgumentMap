using System.Text.Json.Nodes;
using System.Net.Http;
using System.Text.Json;
using ArgumentMap.AI;
using ArgumentMap.Storage;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ArgumentMap.Tests;

[TestClass, TestCategory("LanguageModel")]
public sealed class PropositionExtractionTests
{
    private const string Conditional = """
        {"sourceIds":["S1"],"text":"如果下雨，小明就带伞。","kind":"conditional","components":[{"role":"antecedent","text":"下雨。"},{"role":"consequent","text":"小明带伞。"}],"notes":"没有断言已经下雨或已经带伞"}
        """;
    private const string Plain = """
        {"sourceIds":["S1"],"text":"小明可能带伞。","kind":"possibility","components":[],"notes":"可能性未被提升为确定事实"}
        """;
    private static string Wrap(params string[] items) => "{\"propositions\":[" + string.Join(",", items) + "],\"issues\":[]}";

    [TestMethod]
    public void ConditionalIsOnePropositionAndComponentsAreNotIndependentAssertions()
    {
        var result = PropositionAnalyzer.Parse(Wrap(Conditional), "如果下雨，小明就带伞。");
        Assert.AreEqual(1, result.Propositions.Count);
        var p = result.Propositions.Single();
        Assert.AreEqual("conditional", p.Kind);
        Assert.AreEqual(2, p.Components.Count);
        StringAssert.Contains(p.Structure, "未被单独断言");
        Assert.IsTrue(p.Components.All(c => c.Label.Contains("未单独断言")));
        Assert.AreEqual("如果下雨，小明就带伞。", p.Text);
    }

    [TestMethod]
    [DataRow("missing")][DataRow("duplicate")][DataRow("unknown")][DataRow("empty")][DataRow("null")]
    public void InvalidConditionalCompositionDoesNotHideUnrelatedProposition(string fault)
    {
        var item = JsonNode.Parse(Conditional)!;
        var parts = item["components"]!.AsArray();
        switch (fault)
        {
            case "missing": parts.RemoveAt(1); break;
            case "duplicate": parts[1]!["role"] = "antecedent"; break;
            case "unknown": parts[1]!["role"] = "asserted_fact"; break;
            case "empty": parts[1]!["text"] = " "; break;
            case "null": parts[1] = null; break;
        }
        var result = PropositionAnalyzer.Parse(Wrap(item.ToJsonString(), Plain), "如果下雨，小明就带伞。");
        Assert.AreEqual(1, result.Rejected.Count);
        Assert.AreEqual(1, result.Propositions.Count);
        Assert.AreEqual("possibility", result.Propositions[0].Kind);
    }

    [TestMethod]
    public void NonConditionalCannotSmuggleConditionalComponents()
    {
        var result = PropositionAnalyzer.Parse(Wrap(Conditional.Replace("\"conditional\"", "\"assertion\"")), "如果下雨，小明就带伞。");
        Assert.AreEqual(0, result.Propositions.Count);
        StringAssert.Contains(result.Rejected.Single().ErrorText, "只有条件命题");
    }

    [TestMethod]
    public void LegacySvoOutputIsRejectedPerItemWithoutFabricatingNewProposition()
    {
        var result = PropositionAnalyzer.Parse(Wrap("""{"sourceIds":["S1"],"subject":"小明","predicate":"带","object":"伞"}""", Plain), "小明可能带伞。");
        Assert.AreEqual(1, result.Propositions.Count); Assert.AreEqual(1, result.Rejected.Count);
        Assert.AreEqual("小明可能带伞。", result.Propositions[0].Text);
    }

    [TestMethod, TestCategory("LiveModel")]
    public async Task LiveExtractsMeaningWithoutDroppingNegationPossibilityOrTurningQuestionIntoFact()
    {
        if (Environment.GetEnvironmentVariable("ARGUMENTMAP_TEST_LIVE_MODEL") != "1") Assert.Inconclusive("Explicit local model test only.");
        var settings = LanguageModelSettings.Load(System.IO.Path.Combine(ProjectPaths.Root, "WpfArgumentMap", "modelsettings.json"));
        await new LanguageModelRuntime(settings).EnsureReadyAsync();
        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        var analyzer = new PropositionAnalyzer(new ChatCompletionsClient(http, settings));
        var possibility = await analyzer.AnalyzeAsync("明天可能下雨。");
        Assert.IsTrue(possibility.Propositions.Any(p => p.Kind == "possibility" && p.Text.Contains("可能")), JsonSerializer.Serialize(possibility));
        var negation = await analyzer.AnalyzeAsync("并非所有人都同意这个方案。");
        Assert.IsTrue(negation.Propositions.Any(p => p.Kind == "negation" && p.Text.Contains("并非所有")), JsonSerializer.Serialize(negation));
        var question = await analyzer.AnalyzeAsync("小明已经带伞了吗？");
        Assert.AreEqual(0, question.Propositions.Count, JsonSerializer.Serialize(question));
        Assert.IsTrue(question.Issues.Count > 0);
    }

    [TestMethod]
    public void QuestionCannotBeLaunderedIntoAnAssertion()
    {
        var result = PropositionAnalyzer.Parse(Wrap(Plain.Replace("小明可能带伞。", "小明已经带伞。")), "小明已经带伞了吗？");
        Assert.AreEqual(0, result.Propositions.Count);
        StringAssert.Contains(result.Rejected.Single().ErrorText, "仅提出问题");
        var unchanged = PropositionAnalyzer.Parse(Wrap(Plain.Replace("小明可能带伞。", "小明已经带伞了吗？")), "小明已经带伞了吗？");
        Assert.AreEqual(0, unchanged.Propositions.Count);
    }
}
