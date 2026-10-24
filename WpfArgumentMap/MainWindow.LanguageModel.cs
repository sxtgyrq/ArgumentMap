using System.Windows;

namespace WpfArgumentMap;

public partial class MainWindow
{
    private LanguageModelSession? languageModel;
    private LanguageModelWindow? languageModelWindow;

    public void AttachLanguageModel(LanguageModelSession session)
    {
        languageModel = session;
        void UpdateModelStatus()
        {
            if (Dispatcher.CheckAccess()) ModelStatus.Text = session.Status;
            else if (!Dispatcher.HasShutdownStarted) Dispatcher.InvokeAsync(() => ModelStatus.Text = session.Status);
        }
        session.StatusChanged += UpdateModelStatus;
        Closed += (_, _) => { session.StatusChanged -= UpdateModelStatus; languageModelWindow?.Close(); };
        UpdateModelStatus();
    }

    private void LanguageModel_Click(object sender, RoutedEventArgs e)
    {
        if (languageModelWindow is not null) { languageModelWindow.Activate(); return; }
        if (languageModel is null) return;
        languageModelWindow = new LanguageModelWindow(languageModel) { Owner = this };
        languageModelWindow.Closed += (_, _) => languageModelWindow = null;
        languageModelWindow.Show();
    }
}
