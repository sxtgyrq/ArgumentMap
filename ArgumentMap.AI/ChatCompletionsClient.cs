using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace ArgumentMap.AI;

// The logic layer depends on this interface, not on Huihui, llama.cpp or model weights.
public interface ILanguageModelClient
{
    Task<string> CompleteAsync(string instructions, string input, CancellationToken cancellationToken);
}

public sealed class ChatCompletionsClient(HttpClient http, LanguageModelSettings settings) : ILanguageModelClient
{
    public async Task<string> CompleteAsync(string instructions, string input, CancellationToken cancellationToken)
    {
        var payload = new Dictionary<string, object>
        {
            ["model"] = settings.Model,
            ["messages"] = new[] { new { role = "system", content = instructions }, new { role = "user", content = input } },
            ["temperature"] = 0.1,
            ["max_tokens"] = settings.MaxOutputTokens,
            ["stream"] = false
        };
        if (settings.JsonResponseFormat) payload["response_format"] = new { type = "json_object" };
        if (settings.DisableThinking) payload["chat_template_kwargs"] = new { enable_thinking = false };
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(settings.Validate(), "chat/completions"))
        { Content = JsonContent.Create(payload) };
        if (settings.ReadApiKey() is { } key) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(settings.RequestTimeoutSeconds));
        using var response = await http.SendAsync(request, timeout.Token);
        if (!response.IsSuccessStatusCode) throw new HttpRequestException($"模型接口返回 HTTP {(int)response.StatusCode}，请检查模型配置和运行日志。");
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
        if (!json.RootElement.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0)
            throw new InvalidDataException("模型接口未返回候选结果。");
        var choice = choices[0];
        if (!choice.TryGetProperty("finish_reason", out var finish) || finish.GetString() != "stop")
            throw new InvalidDataException("模型输出未正常结束（可能超过长度），请缩短文字后重试。");
        if (!choice.TryGetProperty("message", out var message) || !message.TryGetProperty("content", out var content)
            || content.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(content.GetString()))
            throw new InvalidDataException("模型没有返回正文。推理草稿不能作为命题结果。");
        return content.GetString()!;
    }
}
