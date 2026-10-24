using System.IO;
using System.Net.Http;
using ArgumentMap.AI;

namespace WpfArgumentMap;

public sealed class LanguageModelSession : IDisposable
{
    public LanguageModelSession() { }
    internal LanguageModelSession(ILanguageModelClient client)
    { analyzer = new PropositionAnalyzer(client); Status = "语言模型：测试接口已就绪"; }
    private readonly HttpClient http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private readonly CancellationTokenSource lifetime = new();
    private Task? startup;
    private PropositionAnalyzer? analyzer;
    public string Status { get; private set; } = "语言模型：尚未启动";
    public event Action? StatusChanged;
    public string SettingsPath { get; } = Environment.GetEnvironmentVariable("ARGUMENTMAP_MODEL_CONFIG")
        ?? Path.Combine(AppContext.BaseDirectory, "modelsettings.json");

    public Task StartAsync()
    {
        if (startup is { IsCompleted: false }) return startup;
        if (analyzer is not null) return Task.CompletedTask;
        return startup = StartCoreAsync();
    }

    private async Task StartCoreAsync()
    {
        SetStatus("语言模型：正在连接／加载…");
        try
        {
            var settings = LanguageModelSettings.Load(SettingsPath);
            await new LanguageModelRuntime(settings).EnsureReadyAsync(lifetime.Token);
            analyzer = new PropositionAnalyzer(new ChatCompletionsClient(http, settings));
            SetStatus($"语言模型：{settings.Model} 已就绪");
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) { SetStatus($"语言模型：{error.Message}"); }
    }

    public Task RetryAsync()
    {
        if (startup is { IsCompleted: false }) return startup;
        analyzer = null;
        return StartAsync();
    }

    public async Task<PropositionAnalysis> AnalyzeAsync(string input, CancellationToken token)
    {
        await StartAsync().WaitAsync(token);
        if (analyzer is null) throw new InvalidOperationException(Status);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
        return await analyzer.AnalyzeAsync(input, linked.Token);
    }

    private void SetStatus(string status) { Status = status; StatusChanged?.Invoke(); }
    public void Dispose() { lifetime.Cancel(); http.Dispose(); lifetime.Dispose(); }
}
