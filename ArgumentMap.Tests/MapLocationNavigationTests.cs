using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ArgumentMap.Contracts;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WpfArgumentMap;

namespace ArgumentMap.Tests;

[TestClass, TestCategory("Unit")]
public sealed class MapLocationNavigationTests
{
    private static CoordinateMapView View()
    {
        var view = new CoordinateMapView();
        view.Measure(new Size(1000, 600));
        view.Arrange(new Rect(0, 0, 1000, 600));
        return view;
    }

    private static T Field<T>(CoordinateMapView view, string name) =>
        (T)typeof(CoordinateMapView).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(view)!;

    private static void Pointer(CoordinateMapView view, Point point) =>
        typeof(CoordinateMapView).GetField("lastPointer", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(view, point);

    private static LogicalNodeSnapshot Node(string code = "ABCDEFGHIJ", decimal x = 18001.5m, decimal y = 482682.5m) =>
        new(code, "owner", 0, x, y, 6, new() { Value = "命题", LogicLanguage = "P" });

    [TestMethod, DataRow(null), DataRow(""), DataRow(" \t ")]
    public void EmptyCodesAreRejected(string? input)
    {
        Assert.IsFalse(MapLocationRequest.TryParseCode(input, out var request, out var error));
        Assert.IsNull(request);
        StringAssert.Contains(error, "编码");
    }

    [TestMethod]
    public void CodeParsingTrimsAndNormalizesInvariantly()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
            Assert.IsTrue(MapLocationRequest.TryParseCode("  abcdefghij \r\n", out var request, out var error));
            Assert.AreEqual("ABCDEFGHIJ", request!.LogicalNodeCode);
            Assert.IsNull(request.Coordinates);
            Assert.AreEqual("", error);
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [TestMethod, DataRow(""), DataRow("NaN"), DataRow("Infinity"), DataRow("-0.1"), DataRow("500000.1"),
        DataRow("18001,5"), DataRow("18,001.5"), DataRow("1e4"), DataRow("9999999999999999999999999999999999999999999")]
    public void InvalidCoordinateOnEitherAxisIsRejected(string input)
    {
        Assert.IsFalse(MapLocationRequest.TryParseCoordinates(input, "100", out var first, out var xError));
        Assert.IsFalse(MapLocationRequest.TryParseCoordinates("100", input, out var second, out var yError));
        Assert.IsNull(first);
        Assert.IsNull(second);
        Assert.IsFalse(string.IsNullOrEmpty(xError));
        Assert.IsFalse(string.IsNullOrEmpty(yError));
    }

    [TestMethod, DataRow("0", "500000", 0d, 500000d), DataRow(" 18001.5 ", "482682.125", 18001.5d, 482682.125d)]
    public void DecimalCoordinatesAndBoundsAreIndependentOfCurrentCulture(string x, string y, double expectedX, double expectedY)
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            Assert.IsTrue(MapLocationRequest.TryParseCoordinates(x, y, out var request, out var error), error);
            Assert.AreEqual(new Point(expectedX, expectedY), request!.Coordinates);
            Assert.IsNull(request.LogicalNodeCode);
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [STATestMethod]
    public void CodeLookupStartsWithoutJumping_ThenMovesThroughIntermediatePositionsAndArrivesExactly()
    {
        var view = View();
        var nodes = Field<LogicalNodeEditor>(view, "logicalNodes");
        var target = Node();
        var other = Node("KLMNOPQRST", 134000.75m, 366341.25m);
        nodes.ReplaceNodes([target, other]);
        view.ZoomAtCenter(4);
        var start = view.Center;
        var scale = view.Scale;
        try
        {
            Assert.IsNull(view.NavigateToLocation(new(" abcdefghij ", null)));
            Assert.AreEqual(start, view.Center, "Submitting must not teleport before the first animation frame.");
            Assert.IsTrue(view.IsNavigating);
            Assert.AreEqual(target.Code, nodes.SelectedCode);
            Pointer(view, new Point(536, 315)); // A stationary mouse over the intermediate map center.
            view.AdvanceMapNavigation(CoordinateMapView.NavigationDuration / 2);
            Assert.AreEqual(new Point((start.X + (double)target.X) / 2, (start.Y + (double)target.Y) / 2), view.Center);
            Assert.IsTrue(view.IsNavigating);
            Assert.AreEqual(target.Code, nodes.SelectedCode, "Hovering over a different node must not replace the requested selection.");
            view.AdvanceMapNavigation(CoordinateMapView.NavigationDuration);
            Assert.AreEqual(new Point((double)target.X, (double)target.Y), view.Center);
            Assert.IsFalse(view.IsNavigating);
            Assert.AreEqual(scale, view.Scale);
            Assert.AreEqual(target.Code, nodes.SelectedCode);
            CollectionAssert.AreEqual(new[] { target, other }, nodes.Nodes.ToArray());
            StringAssert.Contains(view.OperationMessage, "已定位");
        }
        finally { view.StopMapNavigation(); }
    }

    [STATestMethod]
    public void MissingCodeAndMalformedRequestKeepCurrentSelectionAndRunningNavigation()
    {
        var view = View();
        var nodes = Field<LogicalNodeEditor>(view, "logicalNodes");
        nodes.ReplaceNodes([Node()]);
        try
        {
            Assert.IsNull(view.NavigateToLocation(new("ABCDEFGHIJ", null)));
            view.AdvanceMapNavigation(CoordinateMapView.NavigationDuration / 4);
            var center = view.Center;
            foreach (var request in new MapLocationRequest[]
            {
                new("ZZZZZZZZZZ", null), new(null, null), new(null, new Point(double.NaN, 1)),
                new(null, new Point(1, double.PositiveInfinity)), new(null, new Point(500001, 1)),
                new("ABCDEFGHIJ", new Point(1, 2))
            })
            {
                Assert.IsNotNull(view.NavigateToLocation(request));
                Assert.AreEqual(center, view.Center);
                Assert.IsTrue(view.IsNavigating);
                Assert.AreEqual("ABCDEFGHIJ", nodes.SelectedCode);
            }
            view.AdvanceMapNavigation(CoordinateMapView.NavigationDuration);
            Assert.AreEqual(new Point(18001.5, 482682.5), view.Center);
        }
        finally { view.StopMapNavigation(); }
    }

    [STATestMethod]
    public void ReplacingDestinationStartsAtCurrentIntermediatePositionAndKeepsZoom()
    {
        var view = View();
        var scale = view.Scale;
        try
        {
            Assert.IsNull(view.NavigateToLocation(new(null, new Point(100, 200))));
            view.AdvanceMapNavigation(CoordinateMapView.NavigationDuration / 2);
            var interrupted = view.Center;
            var replacement = new Point(499999.75, 0.25);
            Assert.IsNull(view.NavigateToLocation(new(null, replacement)));
            Assert.AreEqual(interrupted, view.Center);
            view.AdvanceMapNavigation(CoordinateMapView.NavigationDuration / 2);
            Assert.AreEqual(new Point((interrupted.X + replacement.X) / 2, (interrupted.Y + replacement.Y) / 2), view.Center);
            view.AdvanceMapNavigation(CoordinateMapView.NavigationDuration * 2);
            Assert.AreEqual(replacement, view.Center);
            Assert.AreEqual(scale, view.Scale);
            Assert.IsFalse(view.IsNavigating);
        }
        finally { view.StopMapNavigation(); }
    }

    [STATestMethod, DataRow("zoom"), DataRow("reset"), DataRow("fit"), DataRow("escape")]
    public void ManualViewCommandsInterruptTheOldAnimation(string action)
    {
        var view = View();
        try
        {
            Assert.IsNull(view.NavigateToLocation(new(null, new Point(100, 200))));
            view.AdvanceMapNavigation(CoordinateMapView.NavigationDuration / 2);
            switch (action)
            {
                case "zoom": view.ZoomAtCenter(1.25); break;
                case "reset": view.ResetView(); break;
                case "fit": view.FitView(); break;
                case "escape": Assert.IsTrue(view.HandleEditorKeyAsync(Key.Escape).GetAwaiter().GetResult()); break;
            }
            var center = view.Center;
            var scale = view.Scale;
            Assert.IsFalse(view.IsNavigating);
            view.AdvanceMapNavigation(CoordinateMapView.NavigationDuration);
            Assert.AreEqual(center, view.Center);
            Assert.AreEqual(scale, view.Scale);
        }
        finally { view.StopMapNavigation(); }
    }

    [STATestMethod]
    public void AlreadyCenteredCoordinatesDoNotStartAnAnimation()
    {
        var view = View();
        Assert.IsNull(view.NavigateToLocation(new(null, view.Center)));
        Assert.IsFalse(view.IsNavigating);
        StringAssert.Contains(view.OperationMessage, "已定位");
        view.StopMapNavigation();
    }

    [STATestMethod]
    public void CompletedImportOrAreaMessagesDoNotHideTheLocationStatus()
    {
        var view = View();
        foreach (var field in new[] { "flowImportAction", "areaMoveAction" })
            typeof(CoordinateMapView).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(view, true);
        Assert.IsNull(view.NavigateToLocation(new(null, view.Center)));
        StringAssert.Contains(view.OperationMessage, "已定位坐标");
        StringAssert.Contains(view.OperationMessage, "X=250000");
        view.StopMapNavigation();
    }

    [STATestMethod, DataRow(false), DataRow(true)]
    public void UnsavedLineDraftBlocksLocationAndPreservesAllDraftNodes(bool drawing)
    {
        var map = new TestMap();
        var client = new NodeEditUiTests.Client(map);
        var view = View();
        view.ConfigureClient(client);
        Assert.IsTrue(view.NewLineAsync().GetAwaiter().GetResult());
        var editor = Field<LineEditor>(view, "editor");
        if (drawing)
        {
            Assert.IsTrue(view.BeginDrawingAsync().GetAwaiter().GetResult());
            Assert.IsTrue(editor.AddPoint(new Point(100, 100)));
            Assert.IsTrue(editor.AddPoint(new Point(110, 100)));
        }
        var before = editor.DraftNodes.ToArray();
        var draftCode = editor.DraftCode;
        var center = view.Center;
        var database = map.Snapshot();
        Assert.IsNotNull(view.LocationBlockedReason);
        Assert.IsNotNull(view.NavigateToLocation(new(null, new Point(1, 2))));
        Assert.IsFalse(view.IsNavigating);
        Assert.AreEqual(center, view.Center);
        Assert.AreEqual(draftCode, editor.DraftCode);
        Assert.AreEqual(drawing ? LineEditorMode.Drawing : LineEditorMode.Ready, editor.Mode);
        CollectionAssert.AreEqual(before, editor.DraftNodes.ToArray());
        Assert.AreEqual(database, map.Snapshot());
        Assert.AreEqual(0, client.Saves);
        Assert.AreEqual(0, client.Deletes);
    }

    [STATestMethod]
    public void LogicalNodePlacementIsNotCancelledByLocationRequest()
    {
        var view = View();
        Assert.IsTrue(view.BeginLogicalNodePlacement(6));
        var center = view.Center;
        Assert.IsNotNull(view.LocationBlockedReason);
        Assert.IsNotNull(view.NavigateToLocation(new("ABCDEFGHIJ", null)));
        Assert.IsTrue(view.IsPlacingLogicalNode);
        Assert.AreEqual(6, view.LogicalNodePlacementSize);
        Assert.AreEqual(center, view.Center);
        Assert.IsFalse(view.IsNavigating);
    }

    [STATestMethod]
    public void DialogKeepsFailedInputsAndCanBeCorrectedWithoutClosing()
    {
        var calls = new List<MapLocationRequest>();
        var dialog = new MapLocateWindow(request =>
        {
            calls.Add(request);
            return request.LogicalNodeCode == "ABCDEFGHIJ" || request.Coordinates is not null ? null : "找不到 LN";
        });
        try
        {
            var code = (TextBox)dialog.FindName("CodeInput");
            var status = (TextBlock)dialog.FindName("Status");
            code.Text = "missing";
            Assert.IsFalse(dialog.TryLocate());
            Assert.AreEqual("missing", code.Text);
            StringAssert.Contains(status.Text, "找不到");
            code.Text = "abcdefghij";
            Assert.AreEqual("", status.Text);
            Assert.IsTrue(dialog.TryLocate());
            Assert.AreEqual("ABCDEFGHIJ", calls.Last().LogicalNodeCode);
            ((TabControl)dialog.FindName("LocationTabs")).SelectedItem = dialog.FindName("CoordinatesTab");
            var x = (TextBox)dialog.FindName("XInput");
            var y = (TextBox)dialog.FindName("YInput");
            x.Text = "18001.5";
            y.Text = "bad";
            Assert.IsFalse(dialog.TryLocate());
            Assert.AreEqual(2, calls.Count, "Parse failures must not invoke navigation.");
            Assert.AreEqual("18001.5", x.Text);
            Assert.AreEqual("bad", y.Text);
            y.Text = "482682.5";
            Assert.IsTrue(dialog.TryLocate());
            Assert.AreEqual(new Point(18001.5, 482682.5), calls.Last().Coordinates);
        }
        finally { dialog.Close(); }
    }

    [STATestMethod, TestCategory("Rendering")]
    public void LoadedMapUsesRenderingClockAndUnloadingStopsAnActiveAnimation()
    {
        var view = new CoordinateMapView();
        var window = new Window
        {
            Content = view, Width = 1000, Height = 600, WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -10000, Top = -10000, ShowInTaskbar = false, ShowActivated = false
        };
        try
        {
            window.Show();
            window.UpdateLayout();
            var start = view.Center;
            var target = new Point(249900.5, 250200.5);
            var sawIntermediate = false;
            view.ViewChanged += (_, _) => sawIntermediate |= view.IsNavigating && view.Center != start && view.Center != target;
            Assert.IsNull(view.NavigateToLocation(new(null, target)));
            LogicalNodeWindowEntryTests.DrainUntil(() => !view.IsNavigating);
            Assert.IsTrue(sawIntermediate, "At least one actual rendering frame must show movement before arrival.");
            Assert.AreEqual(target, view.Center);
            Assert.IsNull(view.NavigateToLocation(new(null, start)));
            Assert.IsTrue(view.IsNavigating);
            window.Content = null;
            LogicalNodeWindowEntryTests.DrainUntil(() => !view.IsLoaded);
            Assert.IsFalse(view.IsNavigating, "Detached controls must release the static rendering subscription.");
        }
        finally { view.StopMapNavigation(); window.Close(); }
    }
}
