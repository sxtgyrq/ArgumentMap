using System.Text.Json;

namespace ArgumentMap.AI;

public sealed class LanguageModelSettings
{
    public string BaseUrl { get; set; } = "http://127.0.0.1:8081/v1/";
    public string Model { get; set; } = "argumentmap-local";
    public bool AutoStart { get; set; } = true;
    public string ExecutablePath { get; set; } = "";
    public string ModelPath { get; set; } = "";
    public string[] Arguments { get; set; } = [];
    public string? ApiKeyEnvironmentVariable { get; set; }
    public bool JsonResponseFormat { get; set; } = true;
    public bool DisableThinking { get; set; } = true;
    public int StartupTimeoutSeconds { get; set; } = 180;
    public int RequestTimeoutSeconds { get; set; } = 180;
    public int MaxOutputTokens { get; set; } = 2048;

    public static LanguageModelSettings Load(string path)
    {
        var settings = JsonSerializer.Deserialize<LanguageModelSettings>(File.ReadAllText(path), new JsonSerializerOptions
        { PropertyNameCaseInsensitive = true, UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow })
            ?? throw new InvalidDataException("语言模型配置为空。");
        settings.Validate();
        return settings;
    }

    public Uri Validate()
    {
        if (!Uri.TryCreate(BaseUrl, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")
            || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 || !BaseUrl.EndsWith('/'))
            throw new InvalidDataException("BaseUrl 必须是以 / 结尾的 HTTP(S) 接口地址，例如 http://127.0.0.1:8081/v1/。");
        if (string.IsNullOrWhiteSpace(Model) || MaxOutputTokens is < 128 or > 32768
            || StartupTimeoutSeconds is < 1 or > 3600 || RequestTimeoutSeconds is < 1 or > 3600)
            throw new InvalidDataException("请检查模型名、超时和输出 token 上限。");
        if (AutoStart && (!uri.IsLoopback || string.IsNullOrWhiteSpace(ExecutablePath)
            || !Path.IsPathFullyQualified(ExecutablePath) || !Path.IsPathFullyQualified(ModelPath) || Arguments is null || Arguments.Length == 0))
            throw new InvalidDataException("自动启动仅支持本机地址，且需要运行程序、模型文件的绝对路径和启动参数。");
        return uri;
    }

    public string? ReadApiKey()
    {
        if (string.IsNullOrWhiteSpace(ApiKeyEnvironmentVariable)) return null;
        return Environment.GetEnvironmentVariable(ApiKeyEnvironmentVariable)
            ?? throw new InvalidDataException($"尚未设置模型密钥环境变量 {ApiKeyEnvironmentVariable}。");
    }
}
