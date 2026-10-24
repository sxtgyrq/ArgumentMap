using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ArgumentMap.Contracts;
using ArgumentMap.CudaObj;
using ArgumentMap.Export;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WpfArgumentMap;

namespace ArgumentMap.Tests;

public sealed partial class CudaPathTests
{
    private static ExportSnapshot ProjectionPickMap() => Snapshot(
        [Road(RoadA, true, 0, 10, 40, 10), Road(RoadB, true, 0, 12, 40, 12), Road(RoadC, true, 30, 0, 30, 20)],
        [Node(NodeA, 10.5m, 10.5m)],
        [Position(NodeA, RoadA, .2625m, 10.5m, 10), Position(NodeA, RoadB, .2625m, 10.5m, 12)],
        [new(RoadC, RoadA, 30, 10, 0, 0, .5m, .75m, 1, 1, CrossState.Connected, 1, 0),
         new(RoadC, RoadB, 30, 12, 0, 0, .6m, .75m, 1, 1, CrossState.Connected, 1, 0)]);

    private (MainWindow Main, CoordinateMapView View, PathDisplayWindow Dialog, PathReadClient Client) OpenProjectionPicker()
    {
        var snapshot = ProjectionPickMap(); var input = PublishFixture(snapshot); var output = TemporaryPath("pick-path");
        PathCalculation.Run(input, output, () => new CpuPathSolver());
        var client = new PathReadClient(snapshot);
        var main = new MainWindow(client) { Width = 1600, Height = 900, Left = -10000, Top = -10000,
            WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            main.Show(); main.UpdateLayout();
            var view = (CoordinateMapView)main.FindName("MapView");
            ((Button)main.FindName("ShowPathButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var dialog = main.OwnedWindows.OfType<PathDisplayWindow>().Single();
            Assert.IsFalse(((Button)dialog.FindName("PickSourceButton")).IsEnabled);
            ((TextBox)dialog.FindName("MapDirectory")).Text = input;
            ((TextBox)dialog.FindName("ResultDirectory")).Text = output;
            Assert.IsTrue(LoadPathDialog(dialog));
            Assert.IsNull(view.ShowCalculatedRoute(CalculatedPaths.Read(input, output), 0, 1));
            view.ClearCalculatedRoute(); view.ZoomAtCenter(2);
            return (main, view, dialog, client);
        }
        catch { main.Close(); throw; }
    }

    private static Point ProjectionScreen(CoordinateMapView view, double x, double y) =>
        (Point)typeof(CoordinateMapView).GetMethod("ToScreen", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(view, [new Point(x, y)])!;

    private static void ClickPick(PathDisplayWindow dialog, bool source) =>
        ((Button)dialog.FindName(source ? "PickSourceButton" : "PickTargetButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    [STATestMethod, TestCategory("Integration"), TestCategory("Rendering")]
    public void PathPicking_ActualButtonsChooseDifferentProjectionsOfSameLnAndDisplayCorrectRoute()
    {
        var (main, view, dialog, client) = OpenProjectionPicker();
        try
        {
            SavePathImage(dialog, "path-picking-dialog.png");
            ClickPick(dialog, true);
            Assert.IsFalse(dialog.IsVisible); Assert.IsTrue(view.IsPickingPathProjection);
            CollectionAssert.AreEqual(new[] { 1 }, view.PathProjectionHits(ProjectionScreen(view, 10.5, 12)));
            SavePathImage(main, "path-picking-map.png");
            view.PickPathProjectionAt(ProjectionScreen(view, 10.5, 12));
            Assert.IsTrue(dialog.IsVisible); Assert.IsFalse(view.IsPickingPathProjection);
            Assert.AreEqual(1, ((ComboBox)dialog.FindName("Source")).SelectedIndex);
            ClickPick(dialog, false);
            view.PickPathProjectionAt(ProjectionScreen(view, 10.5, 10));
            Assert.AreEqual(0, ((ComboBox)dialog.FindName("Target")).SelectedIndex);
            ((Button)dialog.FindName("ShowButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.IsNotNull(view.DisplayedRoute);
            Assert.AreEqual(1, view.DisplayedRoute.SourceRow); Assert.AreEqual(0, view.DisplayedRoute.TargetRow);
            CollectionAssert.AreEqual(new RoutePoint[] { new(10.5m, 12), new(30, 12), new(30, 10), new(10.5m, 10) }, view.DisplayedRoute.Points);
            Assert.AreEqual(0, client.Writes);
        }
        finally { main.Close(); }
    }

    [STATestMethod, TestCategory("Integration")]
    public void PathPicking_DragAndEmptyClicksDoNotSelect_EscapeAndReopenPreserveSelection()
    {
        var (main, view, dialog, client) = OpenProjectionPicker();
        try
        {
            ClickPick(dialog, true);
            var foot = ProjectionScreen(view, 10.5, 10);
            view.BeginPathProjectionGesture(foot);
            view.MovePathProjectionGesture(foot + new Vector(20, 0));
            Assert.IsTrue(view.EndPathProjectionGesture(foot));
            Assert.IsTrue(view.IsPickingPathProjection, "Dragging back to the original point must not select it.");
            view.PickPathProjectionAt(ProjectionScreen(view, 10.5, 10.5));
            Assert.IsTrue(view.IsPickingPathProjection, "Clicking the LN center is not clicking its road projection.");
            StringAssert.Contains(view.RouteStatus, "没有 LN 投影点");
            Assert.IsTrue(PumpPathTask(view.HandleEditorKeyAsync(Key.A)));
            Assert.IsTrue(view.IsPickingPathProjection);
            Assert.IsTrue(PumpPathTask(view.HandleEditorKeyAsync(Key.Escape)));
            Assert.IsTrue(dialog.IsVisible); Assert.AreEqual(0, ((ComboBox)dialog.FindName("Source")).SelectedIndex);
            ClickPick(dialog, false);
            ((Button)main.FindName("ShowPathButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.IsTrue(dialog.IsVisible); Assert.IsFalse(view.IsPickingPathProjection);
            Assert.AreEqual(1, ((ComboBox)dialog.FindName("Target")).SelectedIndex);
            ClickPick(dialog, true);
            foot = ProjectionScreen(view, 10.5, 12);
            view.BeginPathProjectionGesture(foot);
            Assert.IsTrue(view.EndPathProjectionGesture(foot));
            Assert.AreEqual(1, ((ComboBox)dialog.FindName("Source")).SelectedIndex);
            Assert.AreEqual(0, client.Writes);
        }
        finally { main.Close(); }
    }

    [STATestMethod, TestCategory("Integration")]
    public void PathPicking_NearOverlappingProjectionsRequireExplicitChoice_ClosingCleansMode()
    {
        var (main, view, dialog, client) = OpenProjectionPicker();
        try
        {
            view.ZoomAtCenter(.1);
            ClickPick(dialog, false);
            var point = ProjectionScreen(view, 10.5, 11);
            CollectionAssert.AreEquivalent(new[] { 0, 1 }, view.PathProjectionHits(point));
            view.PickPathProjectionAt(point);
            Assert.IsFalse(dialog.IsVisible); Assert.IsTrue(view.IsPickingPathProjection);
            var menu = (ContextMenu)typeof(CoordinateMapView).GetField("projectionMenu", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(view)!;
            Assert.AreEqual(2, menu.Items.Count);
            var item = menu.Items.Cast<MenuItem>().Single(item => item.Header.ToString()!.Contains(RoadA));
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.IsFalse(menu.IsOpen); Assert.IsTrue(dialog.IsVisible);
            Assert.AreEqual(0, ((ComboBox)dialog.FindName("Target")).SelectedIndex);
            ClickPick(dialog, true); dialog.Close();
            Assert.IsFalse(view.IsPickingPathProjection);
            Assert.AreEqual(0, client.Writes);
        }
        finally { main.Close(); }
    }

    [STATestMethod, TestCategory("Integration")]
    public void PathPicking_MapChangeCancelsSelectionAndReturnsWindowWithoutChangingEndpoint()
    {
        var (main, view, dialog, client) = OpenProjectionPicker();
        try
        {
            ClickPick(dialog, true);
            var editor = (LogicalNodeEditor)typeof(CoordinateMapView).GetField("logicalNodes", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(view)!;
            editor.ReplaceNodes([client.Nodes[0] with { X = 11.5m }]);
            view.PickPathProjectionAt(ProjectionScreen(view, 10.5, 12));
            Assert.IsFalse(view.IsPickingPathProjection); Assert.IsTrue(dialog.IsVisible);
            Assert.AreEqual(0, ((ComboBox)dialog.FindName("Source")).SelectedIndex);
            StringAssert.Contains(((TextBlock)dialog.FindName("Status")).Text, "快照不一致");
            Assert.AreEqual(0, client.Writes);
        }
        finally { main.Close(); }
    }
}
