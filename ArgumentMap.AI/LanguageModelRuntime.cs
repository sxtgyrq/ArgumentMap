using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ArgumentMap.AI;

public sealed class LanguageModelRuntime(LanguageModelSettings settings)
{
    public string LogPath { get; private set; } = "";

    // File lock is shared by WPF instances and can safely span awaits (unlike a thread-owned Mutex).
    public async Task EnsureReadyAsync(CancellationToken cancellationToken = default)
    {
        var uri = settings.Validate();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(settings.StartupTimeoutSeconds));
        var token = timeout.Token;
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
        if (settings.ReadApiKey() is { } key) http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ArgumentMap", "Models");
        Directory.CreateDirectory(directory);
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(uri.GetLeftPart(UriPartial.Authority))))[..16];
        LogPath = Path.Combine(directory, $"model-{id}.log");
        FileStream? startupLock = null;
        Process? started = null;
        try
        {
            while (startupLock is null)
            {
                token.ThrowIfCancellationRequested();
                try { startupLock = new FileStream(Path.Combine(directory, id + ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
                catch (IOException) { await Task.Delay(250, token); }
            }
            while (!await ProbeAsync(http, uri, token))
            {
                if (started is null && settings.AutoStart)
                {
                    // A loading server owns this port already; wait rather than launch another instance.
                    if (!await IsListeningAsync(uri, token))
                    {
                        if (!File.Exists(settings.ExecutablePath) || !File.Exists(settings.ModelPath))
                            throw new FileNotFoundException("找不到配置中的模型运行程序或 GGUF 文件，请检查 modelsettings.json。");
                        var info = new ProcessStartInfo(settings.ExecutablePath)
                        { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(settings.ExecutablePath)! };
                        foreach (var argument in settings.Arguments)
                            info.ArgumentList.Add(argument.Replace("{modelPath}", settings.ModelPath)
                                .Replace("{port}", uri.Port.ToString(System.Globalization.CultureInfo.InvariantCulture))
                                .Replace("{alias}", settings.Model).Replace("{logFile}", LogPath));
                        started = Process.Start(info) ?? throw new IOException("无法启动模型进程。");
                    }
                }
                if (started is { HasExited: true })
                    throw new IOException($"模型进程提前退出（{started.ExitCode}）。日志：{LogPath}");
                await Task.Delay(500, token);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { throw new TimeoutException($"模型尚未就绪，请检查端口、模型名和日志后重试：{LogPath}"); }
        finally
        {
            started?.Dispose(); // Keep the shared service alive; reopening WPF reuses it.
            startupLock?.Dispose();
        }
    }

    private async Task<bool> ProbeAsync(HttpClient http, Uri uri, CancellationToken token)
    {
        try
        {
            using var response = await http.GetAsync(new Uri(uri, "models"), token);
            if (response.StatusCode == HttpStatusCode.ServiceUnavailable) return false;
            if (!response.IsSuccessStatusCode) throw new IOException($"模型服务检查失败：HTTP {(int)response.StatusCode}。请核对地址和密钥。");
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
            if (!json.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array
                || !data.EnumerateArray().Any(m => m.TryGetProperty("id", out var id) && id.GetString() == settings.Model))
                throw new IOException($"当前接口没有模型 {settings.Model}，请核对模型名；不会重复启动或替换占用端口的服务。");
            return true;
        }
        catch (HttpRequestException) { return false; }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return false; }
    }

    private static async Task<bool> IsListeningAsync(Uri uri, CancellationToken token)
    {
        using var socket = new System.Net.Sockets.TcpClient();
        try { await socket.ConnectAsync(uri.Host, uri.Port, token); return true; }
        catch (System.Net.Sockets.SocketException) { return false; }
    }
}
