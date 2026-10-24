using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ArgumentMap.AI;
using ArgumentMap.Storage;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WpfArgumentMap;

namespace ArgumentMap.Tests;

[TestClass, TestCategory("LanguageModel"), TestCategory("Rendering")]
public sealed class LanguageModelWindowTests
{
    private sealed class FixtureModel : ILanguageModelClient
    {
        public Task<string> CompleteAsync(string instructions, string input, CancellationToken token) => Task.FromResult("""
            {"propositions":[{"sourceIds":["S1"],"text":"如果下雨，小明就带伞。","kind":"conditional","components":[{"role":"antecedent","text":"下雨。"},{"role":"consequent","text":"小明带伞。"}],"notes":"前件后件均未独立断言。"},{"sourceIds":["S999"],"kind":"assertion","components":[],"notes":""}],"issues":[]}
            """);
    }

    [STATestMethod]
    public void MenuAfterViewOpensSingleOwnedWindowAndClosesWithMain()
    {
        using var session = new LanguageModelSession(new FixtureModel());
        var main = new MainWindow { ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -16000 };
        try
        {
            main.AttachLanguageModel(session); main.Show();
            var menus = ((Menu)main.FindName("MainMenu")).Items.OfType<MenuItem>().ToArray();
            var index = Array.FindIndex(menus, m => m.Header.ToString()!.StartsWith("语言模型"));
            Assert.IsTrue(index > 0); StringAssert.StartsWith(menus[index - 1].Header.ToString()!, "视图");
            var entry = (MenuItem)menus[index].Items[0];
            entry.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var first = main.OwnedWindows.OfType<LanguageModelWindow>().Single();
            entry.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.AreSame(first, main.OwnedWindows.OfType<LanguageModelWindow>().Single());
            main.Close(); Assert.IsFalse(first.IsVisible);
        }
        finally { main.Close(); }
    }

    [STATestMethod]
    public void AnalyzeRendersCandidateAndEditingInvalidatesOldResult()
    {
        using var session = new LanguageModelSession(new FixtureModel());
        var window = new LanguageModelWindow(session) { ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -16000 };
        try
        {
            window.Show();
            var input = (TextBox)window.FindName("InputText");
            input.Text = "如果下雨，小明就带伞。";
            ((Button)window.FindName("AnalyzeButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.AreEqual(1, ((ItemsControl)window.FindName("Results")).Items.Count);
            var proposition = (Proposition)((ItemsControl)window.FindName("Results")).Items[0];
            Assert.AreEqual("如果下雨，小明就带伞。", proposition.Text);
            Assert.AreEqual(2, proposition.Components.Count);
            Assert.IsTrue(proposition.Components.All(c => c.Label.Contains("未单独断言")));
            Assert.AreEqual(1, ((ItemsControl)window.FindName("RejectedResults")).Items.Count);
            Assert.AreEqual(1, ((ItemsControl)window.FindName("SentenceResults")).Items.Count);
            StringAssert.Contains(((TextBlock)window.FindName("ResultNotice")).Text, "未通过 1 条");
            Assert.IsTrue(((Button)window.FindName("CopyButton")).IsEnabled);
            StringAssert.Contains(((TextBlock)window.FindName("ResultNotice")).Text, "真值及推理有效性仍需核对");
            Save(window, "language-model-candidate.png");
            ((ScrollViewer)window.FindName("ResultScroll")).ScrollToEnd();
            Save(window, "language-model-rejected.png");
            window.Width = 720; window.Height = 540;
            Save(window, "language-model-small.png");
            Assert.IsTrue(((Button)window.FindName("AnalyzeButton")).ActualWidth > 0);
            input.Text = "另一段话";
            Assert.AreEqual(0, ((ItemsControl)window.FindName("Results")).Items.Count);
            Assert.AreEqual(0, ((ItemsControl)window.FindName("RejectedResults")).Items.Count);
            Assert.AreEqual(0, ((ItemsControl)window.FindName("SentenceResults")).Items.Count);
            Assert.IsFalse(((Button)window.FindName("CopyButton")).IsEnabled);
        }
        finally { window.Close(); }
    }

    private static void Save(Window window, string name)
    {
        window.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth), (int)Math.Ceiling(window.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var path = Path.Combine(ProjectPaths.Root, ".artifacts", "renders", name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path); encoder.Save(stream);
    }

    private sealed class InvalidModel : ILanguageModelClient
    {
        public Task<string> CompleteAsync(string instructions, string input, CancellationToken token)
            => Task.FromResult("""{"propositions":[{"sourceIds":["S999"]}],"issues":[]}""");
    }

    [STATestMethod]
    public void AllRejectedStillShowsDiagnosticsAndCanCopyAnalysis()
    {
        using var session = new LanguageModelSession(new InvalidModel());
        var window = new LanguageModelWindow(session) { ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -16000 };
        try
        {
            window.Show();
            ((TextBox)window.FindName("InputText")).Text = "小明来了。";
            ((Button)window.FindName("AnalyzeButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.AreEqual(0, ((ItemsControl)window.FindName("Results")).Items.Count);
            Assert.AreEqual(1, ((ItemsControl)window.FindName("RejectedResults")).Items.Count);
            Assert.IsTrue(((Button)window.FindName("CopyButton")).IsEnabled);
            StringAssert.Contains(((TextBlock)window.FindName("ResultNotice")).Text, "结构通过 0 条，未通过 1 条");
            Save(window, "language-model-all-rejected.png");
        }
        finally { window.Close(); }
    }
}
