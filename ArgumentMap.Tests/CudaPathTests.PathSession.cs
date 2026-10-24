using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WpfArgumentMap;

namespace ArgumentMap.Tests;

public sealed partial class CudaPathTests
{
    private static PathDisplayWindow ReopenPathDialog(MainWindow main)
    {
        ((Button)main.FindName("ShowPathButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        return main.OwnedWindows.OfType<PathDisplayWindow>().Single();
    }

    [STATestMethod, TestCategory("Integration"), DataRow(false), DataRow(true)]
    public void PathSession_CloseOrShowThenReopenRestoresSelectionsWithoutReadingFilesOrServer(bool show)
    {
        var (main, view, dialog, client) = OpenProjectionPicker();
        try
        {
            var mapDirectory = ((TextBox)dialog.FindName("MapDirectory")).Text;
            var resultDirectory = ((TextBox)dialog.FindName("ResultDirectory")).Text;
            ((ComboBox)dialog.FindName("Source")).SelectedIndex = 1;
            ((ComboBox)dialog.FindName("Target")).SelectedIndex = 0;
            if (show) ((Button)dialog.FindName("ShowButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            else dialog.Close();
            view.ClearCalculatedRoute();
            // Temporarily unavailable input proves reopening uses memory, not a hidden reload.
            File.Move(Path.Combine(resultDirectory, "path-manifest.json"), Path.Combine(resultDirectory, "path-manifest.held"));
            var reads = client.Reads;
            var reopened = ReopenPathDialog(main);
            Assert.AreNotSame(dialog, reopened);
            Assert.AreEqual(mapDirectory, ((TextBox)reopened.FindName("MapDirectory")).Text);
            Assert.AreEqual(resultDirectory, ((TextBox)reopened.FindName("ResultDirectory")).Text);
            Assert.AreEqual(1, ((ComboBox)reopened.FindName("Source")).SelectedIndex);
            Assert.AreEqual(0, ((ComboBox)reopened.FindName("Target")).SelectedIndex);
            Assert.IsTrue(((Button)reopened.FindName("PickSourceButton")).IsEnabled);
            Assert.AreEqual("重新加载", ((Button)reopened.FindName("LoadButton")).Content);
            ((Button)reopened.FindName("ShowButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.IsNotNull(view.DisplayedRoute);
            Assert.AreEqual(1, view.DisplayedRoute.SourceRow); Assert.AreEqual(0, view.DisplayedRoute.TargetRow);
            Assert.AreEqual(reads, client.Reads);
            Assert.AreEqual(0, client.Writes);
        }
        finally { main.Close(); }
    }

    [STATestMethod, TestCategory("Integration")]
    public void PathSession_ExplicitReloadRefreshesAndFailedReloadDoesNotResurrectOldCache()
    {
        var (main, view, dialog, client) = OpenProjectionPicker();
        try
        {
            var folder = ((TextBox)dialog.FindName("ResultDirectory")).Text;
            dialog.Close();
            var reopened = ReopenPathDialog(main);
            var reads = client.Reads;
            Assert.IsTrue(LoadPathDialog(reopened));
            Assert.IsTrue(client.Reads > reads, "Explicit reload must refresh the current map from the server.");
            File.Move(Path.Combine(folder, "path-manifest.json"), Path.Combine(folder, "path-manifest.held"));
            Assert.IsFalse(LoadPathDialog(reopened));
            reopened.Close();
            var empty = ReopenPathDialog(main);
            Assert.IsFalse(((Button)empty.FindName("ShowButton")).IsEnabled);
            Assert.AreEqual(0, ((ComboBox)empty.FindName("Source")).Items.Count);
            Assert.AreEqual(folder, ((TextBox)empty.FindName("ResultDirectory")).Text);
            Assert.AreEqual(0, client.Writes);
        }
        finally { main.Close(); }
    }

    [STATestMethod, TestCategory("Integration"), DataRow("map"), DataRow("directory")]
    public void PathSession_MapOrDirectoryChangeDoesNotReuseUnrelatedResults(string change)
    {
        var (main, view, dialog, client) = OpenProjectionPicker();
        try
        {
            if (change == "directory") ((TextBox)dialog.FindName("ResultDirectory")).Text = TemporaryPath("different-results");
            dialog.Close();
            if (change == "map")
            {
                var editor = (LogicalNodeEditor)typeof(CoordinateMapView).GetField("logicalNodes", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(view)!;
                editor.ReplaceNodes([client.Nodes[0] with { X = 11.5m }]);
            }
            var reopened = ReopenPathDialog(main);
            Assert.IsFalse(((Button)reopened.FindName("ShowButton")).IsEnabled);
            Assert.IsFalse(((Button)reopened.FindName("PickSourceButton")).IsEnabled);
            Assert.AreEqual(0, ((ComboBox)reopened.FindName("Source")).Items.Count);
            if (change == "map") StringAssert.Contains(((TextBlock)reopened.FindName("Status")).Text, "快照不一致");
            Assert.AreEqual(0, client.Writes);
        }
        finally { main.Close(); }
    }
}
