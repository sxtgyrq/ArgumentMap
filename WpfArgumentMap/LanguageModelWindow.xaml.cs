using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using ArgumentMap.AI;

namespace WpfArgumentMap;

public partial class LanguageModelWindow : Window
{
    private readonly LanguageModelSession session;
    private CancellationTokenSource? request;
    private PropositionAnalysis? result;
    private string analyzedInput = "";
    private bool closed;

    public LanguageModelWindow(LanguageModelSession session)
    {
        InitializeComponent();
        this.session = session;
        ConfigurationPath.Text = "模型配置：" + session.SettingsPath;
        session.StatusChanged += UpdateConnectionStatus;
        UpdateConnectionStatus();
        Closed += (_, _) => { closed = true; request?.Cancel(); session.StatusChanged -= UpdateConnectionStatus; };
    }

    private void UpdateConnectionStatus()
    {
        if (Dispatcher.CheckAccess()) ConnectionStatus.Text = session.Status;
        else if (!Dispatcher.HasShutdownStarted) Dispatcher.InvokeAsync(() => ConnectionStatus.Text = session.Status);
    }

    private async void Analyze_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(InputText.Text)) { ResultNotice.Text = "请先输入需要分析的文字。"; InputText.Focus(); return; }
        request = new CancellationTokenSource();
        SetBusy(true);
        result = null; Results.ItemsSource = null; CopyButton.IsEnabled = false;
        RejectedResults.ItemsSource = null;
        SentenceResults.ItemsSource = SourceSentences.Split(InputText.Text);
        ResultNotice.Text = "正在分析；首次启动需要加载模型…";
        analyzedInput = InputText.Text;
        try
        {
            var analysis = await session.AnalyzeAsync(analyzedInput, request.Token);
            if (closed || request.IsCancellationRequested) return;
            result = analysis;
            Results.ItemsSource = result.Propositions;
            RejectedResults.ItemsSource = result.Rejected;
            SentenceResults.ItemsSource = result.Sentences;
            ResultNotice.Text = $"原文 {result.Sentences.Count} 句；候选 {result.Propositions.Count + result.Rejected.Count} 条：结构通过 {result.Propositions.Count} 条，未通过 {result.Rejected.Count} 条。语义、真值及推理有效性仍需核对。"
                + (result.Issues.Count == 0 ? "" : "\n" + string.Join("\n", result.Issues));
            CopyButton.IsEnabled = true;
        }
        catch (OperationCanceledException) { if (!closed) ResultNotice.Text = request.IsCancellationRequested ? "已取消分析。" : "模型响应超时，请缩短文字或检查模型服务后重试。"; }
        catch (Exception error) { if (!closed) ResultNotice.Text = "本次分析未接受：" + error.Message; }
        finally { request.Dispose(); request = null; if (!closed) SetBusy(false); }
    }

    private void SetBusy(bool busy)
    { AnalyzeButton.IsEnabled = !busy; InputText.IsEnabled = !busy; RetryButton.IsEnabled = !busy; CancelButton.IsEnabled = busy; }
    private void Cancel_Click(object sender, RoutedEventArgs e) => request?.Cancel();
    private async void Retry_Click(object sender, RoutedEventArgs e)
    { RetryButton.IsEnabled = false; try { await session.RetryAsync(); } finally { if (!closed) RetryButton.IsEnabled = true; } }
    private void Input_Changed(object sender, TextChangedEventArgs e)
    {
        result = null;
        if (Results is not null) Results.ItemsSource = null;
        if (RejectedResults is not null) RejectedResults.ItemsSource = null;
        if (SentenceResults is not null) SentenceResults.ItemsSource = null;
        if (CopyButton is not null) CopyButton.IsEnabled = false;
        if (ResultNotice is not null) ResultNotice.Text = "点击分析，程序将生成原句编号并逐条检查候选。";
    }
    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (result is null) return;
        try
        {
            Clipboard.SetText(JsonSerializer.Serialize(new { schemaVersion = 2, status = "candidate_unverified", input = analyzedInput, analysis = result },
                new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        }
        catch (System.Runtime.InteropServices.ExternalException) { ResultNotice.Text = "剪贴板正被占用，请重试。"; }
    }
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
