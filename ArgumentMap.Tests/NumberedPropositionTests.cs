using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using ArgumentMap.AI;
using ArgumentMap.Storage;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ArgumentMap.Tests;

[TestClass, TestCategory("LanguageModel")]
public sealed class NumberedPropositionTests
{
    private const string Item = """
        {"sourceIds":["S1"],"text":"小明喜欢苹果。","kind":"assertion","components":[],"notes":""}
        """;
    // User's reported paragraph: regression for rewritten punctuation in a model-supplied quote.
    public const string ReportedParagraph = "滴蜡是字母圈当中经常会使用的一种传统、普遍的戏码。小时候停电，家里点起蜡烛来，电来了之后，水淋淋的蜡烛就成了让小孩充满好奇心的研究物。但是每一个忍不住伸手去触碰蜡烛的小孩，肯定都感受过被烛泪烫到的疼痛，暗暗责怪自己不该手贱，但是没过一会儿就消失的痛感，又能马上让人感觉“其实好像也没什么”，下一次看到蜡烛还是会再一次蠢蠢欲动。";
    private static string Response(params string[] items) => "{\"propositions\":[" + string.Join(",", items) + "],\"issues\":[]}";

    [TestMethod]
    public void NumberingRetainsExactOffsetsRepeatedSentencesAndConditions()
    {
        const string input = "  如果下雨，小明就带伞。\r\n小明说“好了！再见”，然后离开。\n温度是3.5度。温度是3.5度。没有句号";
        var sentences = SourceSentences.Split(input);
        Assert.AreEqual(5, sentences.Count);
        Assert.AreEqual("如果下雨，小明就带伞。", sentences[0].Text);
        Assert.AreEqual("小明说“好了！再见”，然后离开。", sentences[1].Text);
        for (var i = 0; i < sentences.Count; i++)
        { Assert.AreEqual($"S{i + 1}", sentences[i].Id); Assert.AreEqual(sentences[i].Text, input.Substring(sentences[i].Start, sentences[i].Length)); }
        Assert.AreEqual("S4", sentences[3].Id);
        Assert.IsTrue(sentences[3].Start > sentences[2].Start);
    }

    [TestMethod]
    public void ReportedParagraphHasThreeExactSourcesAndPreservesCommaInsideLongSentence()
    {
        var sources = SourceSentences.Split(ReportedParagraph);
        Assert.AreEqual(3, sources.Count);
        Assert.AreEqual(ReportedParagraph, string.Concat(sources.Select(s => s.Text)));
        var result = PropositionAnalyzer.Parse(Response(Item.Replace("S1", "S3"), Item.Replace("S1", "S3")), ReportedParagraph);
        Assert.AreEqual(2, result.Propositions.Count);
        Assert.AreEqual(sources[2].Text, result.Propositions[0].Source);
        StringAssert.Contains(result.Propositions[0].Source, "“其实好像也没什么”，下一次");
        Assert.AreEqual(result.Propositions[0].Source, result.Propositions[1].Source);
    }

    [TestMethod]
    public void MalformedEntriesDoNotDiscardGoodNeighbors()
    {
        var missingPredicate = JsonNode.Parse(Item)!; missingPredicate.AsObject().Remove("text");
        var result = PropositionAnalyzer.Parse(Response(Item, "null", missingPredicate.ToJsonString(), Item.Replace("S1", "S99"), Item), "小明喜欢苹果。");
        CollectionAssert.AreEqual(new[] { 1, 5 }, result.Propositions.Select(p => p.Index).ToArray());
        CollectionAssert.AreEqual(new[] { 2, 3, 4 }, result.Rejected.Select(p => p.Index).ToArray());
        StringAssert.Contains(result.Rejected[1].ErrorText, "text");
        StringAssert.Contains(result.Rejected[2].ErrorText, "S99 不存在");
        Assert.AreEqual(0, result.Rejected[2].Source.Length);
    }

    [TestMethod]
    [DataRow("text", "42")][DataRow("text", "false")][DataRow("text", "\"\"")]
    [DataRow("kind", "\"true\"")][DataRow("components", "null")][DataRow("notes", "[]")]
    [DataRow("sourceIds", "[]")][DataRow("sourceIds", "[1]")][DataRow("sourceIds", "[\"S1\",\"S1\"]")]
    public void BadFieldTypesAndReferencesRejectOnlyTheirOwnEntry(string field, string replacement)
    {
        var invalid = JsonNode.Parse(Item)!; invalid[field] = JsonNode.Parse(replacement);
        var result = PropositionAnalyzer.Parse(Response(invalid.ToJsonString(), Item), "小明喜欢苹果。");
        Assert.AreEqual(1, result.Propositions.Count); Assert.AreEqual(1, result.Rejected.Count);
        Assert.AreEqual(2, result.Propositions[0].Index);
    }

    [TestMethod]
    public void FabricatedSourceCannotOverrideProgramBoundSource()
    {
        var fake = JsonNode.Parse(Item)!; fake["source"] = "模型编造的原文。";
        var result = PropositionAnalyzer.Parse(Response(fake.ToJsonString(), Item), "小明喜欢苹果。");
        Assert.AreEqual(1, result.Rejected.Count);
        Assert.AreEqual("小明喜欢苹果。", result.Propositions.Single().Source);
        Assert.AreEqual("小明喜欢苹果。", result.Rejected.Single().Source);
    }

    [TestMethod]
    public void CrossSentenceReferencesBindAllOriginalTexts()
    {
        var item = Item.Replace("[\"S1\"]", "[\"S1\",\"S2\"]");
        var result = PropositionAnalyzer.Parse(Response(item), "小明来了。他喜欢苹果。");
        Assert.AreEqual("小明来了。\n他喜欢苹果。", result.Propositions.Single().Source);
    }

    [TestMethod]
    public void InvalidIssuesDoNotEraseCandidatesAndEmptyOrUncoveredOutputIsExplained()
    {
        var result = PropositionAnalyzer.Parse(Response(Item).Replace("\"issues\":[]", "\"issues\":42"), "小明喜欢苹果。小红来了。");
        Assert.AreEqual(1, result.Propositions.Count);
        Assert.IsTrue(result.Issues.Any(s => s.Contains("issues")));
        Assert.IsTrue(result.Issues.Any(s => s.Contains("S2")));
        Assert.IsTrue(PropositionAnalyzer.Parse(Response(), "小明来了。").Issues.Count > 0);
        Assert.ThrowsExactly<InvalidDataException>(() => PropositionAnalyzer.Parse("{broken", "小明来了。"));
    }

    [TestMethod, TestCategory("LiveModel")]
    public async Task ActualReportedParagraphThreeRunsAndFaultIsolation()
    {
        if (Environment.GetEnvironmentVariable("ARGUMENTMAP_TEST_LIVE_MODEL") != "1") Assert.Inconclusive("Explicit local model test only.");
        var settings = LanguageModelSettings.Load(Path.Combine(ProjectPaths.Root, "WpfArgumentMap", "modelsettings.json"));
        await new LanguageModelRuntime(settings).EnsureReadyAsync();
        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        var recording = new RecordingClient(new ChatCompletionsClient(http, settings));
        var analyzer = new PropositionAnalyzer(recording);
        var folder = Path.Combine(ProjectPaths.Root, ".artifacts", "model-diagnostics", "propositions-v2"); Directory.CreateDirectory(folder);
        for (var run = 1; run <= 3; run++)
        {
            var analysis = await analyzer.AnalyzeAsync(ReportedParagraph);
            await File.WriteAllTextAsync(Path.Combine(folder, $"paragraph-{run}-raw.json"), recording.LastResponse);
            await File.WriteAllTextAsync(Path.Combine(folder, $"paragraph-{run}-checked.json"), JsonSerializer.Serialize(analysis, new JsonSerializerOptions
            { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
            Console.WriteLine($"Paragraph run {run}: {analysis.Sentences.Count} sentences, {analysis.Propositions.Count} accepted, {analysis.Rejected.Count} rejected.");
            Assert.AreEqual(3, analysis.Sentences.Count);
            Assert.IsTrue(analysis.Propositions.Count >= 6, "The paragraph must be decomposed into claims, not copied as three original sentences.");
            Assert.IsTrue(analysis.Propositions.Count(p => p.SourceIds.Contains("S3")) >= 2, "The long third sentence contains multiple claims.");
            Assert.IsFalse(analysis.Propositions.Any(p => p.Text == analysis.Sentences[2].Text), "Do not present the whole long sentence as one extracted claim.");
            // Real output can contain malformed rows: verify complete accounting and isolation,
            // not the incorrect old assumption that every row must pass for any result to display.
            using var original = JsonDocument.Parse(recording.LastResponse);
            var originalCount = original.RootElement.GetProperty("propositions").GetArrayLength();
            Assert.AreEqual(originalCount, analysis.Propositions.Count + analysis.Rejected.Count);
            CollectionAssert.AreEquivalent(Enumerable.Range(1, originalCount).ToArray(),
                analysis.Propositions.Select(p => p.Index).Concat(analysis.Rejected.Select(p => p.Index)).ToArray());
            Assert.IsTrue(analysis.Rejected.All(r => r.Errors.Count > 0 && r.RawJson.Length > 0));
            CollectionAssert.AreEquivalent(new[] { "S1", "S2", "S3" }, analysis.Propositions.SelectMany(p => p.SourceIds).Distinct().ToArray());
            Assert.IsTrue(analysis.Propositions.All(p => !string.IsNullOrWhiteSpace(p.Text)), "Every candidate must contain a complete proposition, not SVO fields.");
            foreach (var p in analysis.Propositions)
                Assert.AreEqual(string.Join("\n", p.SourceIds.Select(id => analysis.Sentences.Single(s => s.Id == id).Text)), p.Source);

            // Reuse a real model response, corrupt one entry, and prove the rest survive unchanged.
            var corrupted = JsonNode.Parse(recording.LastResponse)!;
            var corruptedIndex = analysis.Propositions[0].Index;
            corrupted["propositions"]![corruptedIndex - 1]!["sourceIds"] = new JsonArray("S999");
            var partial = PropositionAnalyzer.Parse(corrupted.ToJsonString(), ReportedParagraph);
            Assert.AreEqual(analysis.Propositions.Count - 1, partial.Propositions.Count);
            Assert.AreEqual(analysis.Rejected.Count + 1, partial.Rejected.Count);
            StringAssert.Contains(partial.Rejected.Single(r => r.Index == corruptedIndex).ErrorText, "S999");
            CollectionAssert.AreEqual(analysis.Propositions.Skip(1).Select(p => p.Source).ToArray(), partial.Propositions.Select(p => p.Source).ToArray());
        }
    }

    private sealed class RecordingClient(ILanguageModelClient inner) : ILanguageModelClient
    {
        public string LastResponse { get; private set; } = "";
        public async Task<string> CompleteAsync(string instructions, string input, CancellationToken cancellationToken)
            => LastResponse = await inner.CompleteAsync(instructions, input, cancellationToken);
    }
}
