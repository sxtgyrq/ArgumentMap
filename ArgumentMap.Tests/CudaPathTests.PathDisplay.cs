using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ArgumentMap.Contracts;
using ArgumentMap.CudaObj;
using ArgumentMap.Export;
using ArgumentMap.Storage;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WpfArgumentMap;

namespace ArgumentMap.Tests;

public sealed partial class CudaPathTests
{
    [TestMethod, TestCategory("Integration")]
    [DataRow("hash"), DataRow("algorithm"), DataRow("snapshot"), DataRow("cycle"), DataRow("source"), DataRow("index")]
    public void PathDisplay_RejectsInvalidPublishedResultsBeforeDrawing(string damage)
    {
        var input = PublishFixture(TwoFpRoad(true));
        var output = TemporaryPath("display-invalid");
        PathCalculation.Run(input, output, () => new CpuPathSolver());
        var manifestPath = Path.Combine(output, "path-manifest.json");
        var manifest = JsonNode.Parse(File.ReadAllBytes(manifestPath))!;
        var file = "resultommm22x.txt";
        if (damage == "algorithm") manifest["Algorithm"] = "UnsupportedAlgorithm.v0";
        else if (damage == "snapshot") manifest["SourceManifestSha256"] = new string('0', 64);
        else if (damage == "hash") File.AppendAllText(Path.Combine(output, file), " ");
        else
        {
            var graph = PathGraphBuilder.Build(PublishedMapReader.Read(input));
            byte[] bytes;
            if (damage == "index")
            {
                file = "fpOrder.json";
                bytes = JsonSerializer.SerializeToUtf8Bytes(graph.FpOrder.Reverse().ToArray());
            }
            else
            {
                var matrix = JsonSerializer.Deserialize<int[]>(File.ReadAllBytes(Path.Combine(output, file)))!;
                if (damage == "source") matrix[graph.FpOrder[0]] = -1;
                else matrix[graph.FpOrder[1]] = graph.FpOrder[1];
                bytes = JsonSerializer.SerializeToUtf8Bytes(matrix);
            }
            File.WriteAllBytes(Path.Combine(output, file), bytes);
            var item = manifest["Files"]!.AsArray().Single(f => f!["Path"]!.GetValue<string>() == file)!;
            item["Bytes"] = bytes.Length;
            item["Sha256"] = Convert.ToHexString(SHA256.HashData(bytes));
        }
        File.WriteAllBytes(manifestPath, JsonSerializer.SerializeToUtf8Bytes(manifest));
        Assert.ThrowsExactly<InvalidDataException>(() => CalculatedPaths.Read(input, output));
    }

    [STATestMethod, TestCategory("Integration"), TestCategory("Cuda"), TestCategory("Rendering")]
    public void PathDisplay_ActualToolbarLoadsGpuOutput_SelectsSwapsRendersAndClearsWithoutWrites()
    {
        var snapshot = Snapshot([Road(RoadA, true, 0, 10, 30, 10, 40, 20, 60, 20)],
            [Node(NodeA, 10.5m, 10.5m), Node(NodeB, 50.5m, 20.5m)],
            [Position(NodeA, RoadA, .35m, 10.5m, 10), Position(NodeB, RoadA, .525m, 50.5m, 20) with { RoadOrder = 2 }]);
        var input = PublishFixture(snapshot); var output = TemporaryPath("display-gpu");
        PathCalculation.Run(input, output, () => new CudaPathSolver(), verifyWithCpu: true, batchSize: 2);
        var client = new PathReadClient(snapshot);
        var main = new MainWindow(client) { Width = 1600, Height = 900, Left = -10000, Top = -10000,
            WindowStartupLocation = WindowStartupLocation.Manual, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            main.Show(); main.UpdateLayout();
            var view = (CoordinateMapView)main.FindName("MapView");
            ((Button)main.FindName("ShowPathButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var dialog = main.OwnedWindows.OfType<PathDisplayWindow>().Single();
            Assert.AreSame(main, dialog.Owner);
            // Reopening the menu activates the same dialog, preserving its choices.
            ((MenuItem)main.FindName("ShowPathMenu")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.AreEqual(1, main.OwnedWindows.OfType<PathDisplayWindow>().Count());
            ((TextBox)dialog.FindName("MapDirectory")).Text = input;
            ((TextBox)dialog.FindName("ResultDirectory")).Text = output;
            Assert.IsTrue(LoadPathDialog(dialog));
            var source = (ComboBox)dialog.FindName("Source"); var target = (ComboBox)dialog.FindName("Target");
            Assert.AreEqual(2, source.Items.Count);
            StringAssert.Contains(((PathDisplayWindow.Choice)source.Items[0]).Label, RoadA);
            StringAssert.Contains(((PathDisplayWindow.Choice)source.Items[1]).Label, "第 2 段");
            SavePathImage(dialog, "path-display-dialog.png");
            ((Button)dialog.FindName("SwapButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.AreEqual(1, source.SelectedIndex); Assert.AreEqual(0, target.SelectedIndex);
            ((Button)dialog.FindName("ShowButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.IsFalse(dialog.IsVisible);
            Assert.IsNotNull(view.DisplayedRoute);
            CollectionAssert.AreEqual(new RoutePoint[] { new(50.5m, 20), new(40, 20), new(30, 10), new(10.5m, 10) }, view.DisplayedRoute.Points);
            Assert.IsTrue(view.RouteStatus.Contains("耗时权重"));
            Assert.AreEqual(Visibility.Visible, ((TextBlock)main.FindName("PathStatus")).Visibility);
            SavePathImage(main, "path-display-map.png");
            var route = view.DisplayedRoute;
            view.ZoomAtCenter(1.2);
            Assert.AreSame(route, view.DisplayedRoute);
            ((Button)main.FindName("ClearPathButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.IsNull(view.DisplayedRoute);
            Assert.AreEqual(Visibility.Collapsed, ((TextBlock)main.FindName("PathStatus")).Visibility);
            Assert.AreEqual(0, client.Writes);
        }
        finally { main.Close(); }
    }

    [STATestMethod, TestCategory("Integration")]
    [DataRow("geometry"), DataRow("direction"), DataRow("cross"), DataRow("ln")]
    public void PathDisplay_MapChangesInvalidateOverlayAndRejectStaleRoutes(string change)
    {
        var snapshot = CrossingFpRoads(1); var input = PublishFixture(snapshot); var output = TemporaryPath("display-stale");
        PathCalculation.Run(input, output, () => new CpuPathSolver());
        var paths = CalculatedPaths.Read(input, output);
        var client = new PathReadClient(snapshot); var view = new CoordinateMapView(); view.ConfigureClient(client);
        Assert.IsTrue(PumpPathTask(view.RefreshLinesAsync())); Assert.IsTrue(PumpPathTask(view.RefreshCrossesAsync()));
        Assert.IsTrue(PumpPathTask(view.RefreshLogicalNodesAsync()));
        Assert.IsNull(view.ShowCalculatedRoute(paths, 0, 1));
        Assert.IsNotNull(view.DisplayedRoute);
        if (change is "geometry" or "direction")
        {
            var line = client.Lines[0];
            client.Lines[0] = change == "geometry" ? line with { Nodes = [line.Nodes[0] with { X = 1 }, line.Nodes[1]] }
                : line with { Properties = line.Properties with { PassInOpposeDirection = 0 } };
            PumpPathTask(view.RefreshLinesAsync());
        }
        else if (change == "cross") { client.Crosses[0] = client.Crosses[0] with { State = CrossState.Disconnected }; PumpPathTask(view.RefreshCrossesAsync()); }
        else { client.Nodes[0] = client.Nodes[0] with { X = 11.5m }; PumpPathTask(view.RefreshLogicalNodesAsync()); }
        Assert.IsNull(view.DisplayedRoute);
        StringAssert.Contains(view.ShowCalculatedRoute(paths, 0, 1)!, "快照不一致");
        Assert.AreEqual(0, client.Writes);
    }

    [STATestMethod, TestCategory("Integration")]
    public void PathDisplay_FolderChangeDisablesLoadedSelection_AndEditingKeepsDraft()
    {
        var snapshot = TwoFpRoad(true); var input = PublishFixture(snapshot); var output = TemporaryPath("display-edit");
        PathCalculation.Run(input, output, () => new CpuPathSolver());
        var paths = CalculatedPaths.Read(input, output);
        var client = new PathReadClient(snapshot); var view = new CoordinateMapView(); view.ConfigureClient(client);
        var dialog = new PathDisplayWindow(view);
        try
        {
            ((TextBox)dialog.FindName("MapDirectory")).Text = input; ((TextBox)dialog.FindName("ResultDirectory")).Text = output;
            Assert.IsTrue(LoadPathDialog(dialog));
            ((TextBox)dialog.FindName("ResultDirectory")).Text = output + "-other";
            Assert.IsFalse(((Button)dialog.FindName("ShowButton")).IsEnabled);
            Assert.AreEqual(0, ((ComboBox)dialog.FindName("Source")).Items.Count);
            var editor = (LineEditor)typeof(CoordinateMapView).GetField("editor", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(view)!;
            FrontAdditionTests.Edit(editor, new(20, 10)).GetAwaiter().GetResult();
            var draft = editor.DraftNodes.ToArray();
            Assert.IsNotNull(view.ShowCalculatedRoute(paths, 0, 1));
            Assert.IsFalse(LoadPathDialog(dialog));
            CollectionAssert.AreEqual(draft, editor.DraftNodes.ToArray());
            Assert.AreEqual(0, client.Writes);
        }
        finally { dialog.Close(); }
    }

    private static bool LoadPathDialog(PathDisplayWindow dialog) =>
        PumpPathTask(dialog.Dispatcher.InvokeAsync(() => dialog.LoadResultsAsync()).Task.Unwrap());

    private static T PumpPathTask<T>(Task<T> task)
    {
        if (!task.IsCompleted)
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(10) };
            var deadline = DateTime.UtcNow.AddSeconds(30);
            timer.Tick += (_, _) => { if (task.IsCompleted || DateTime.UtcNow > deadline) frame.Continue = false; };
            timer.Start(); try { Dispatcher.PushFrame(frame); } finally { timer.Stop(); }
            Assert.IsTrue(task.IsCompleted, "WPF asynchronous load did not complete within 30 seconds.");
        }
        return task.GetAwaiter().GetResult();
    }

    private static void SavePathImage(Window window, string name)
    {
        window.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth), (int)Math.Ceiling(window.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var path = Path.Combine(ProjectPaths.Root, ".artifacts", "renders", name); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path); encoder.Save(stream);
    }

    // Any unexpected write fails the UI test; only snapshot reads are supported.
    private sealed class PathReadClient : ILineClient, ICrossClient, ILogicalNodeClient
    {
        internal LineSnapshot[] Lines; internal CrossSnapshot[] Crosses; internal LogicalNodeSnapshot[] Nodes; internal int Writes, Reads;
        internal PathReadClient(ExportSnapshot map)
        {
            Lines = map.Lines.Select(l => new LineSnapshot(l.RoadCode, l.Owner, l.IsLocked, l.Version,
                l.Nodes.Select(n => new LineNode(l.RoadCode, n.Order, n.X, n.Y)).ToArray()) { Properties = l.Properties }).ToArray();
            Crosses = map.Crosses.Select(c => new CrossSnapshot(new(c.RoadCode1, c.RoadCode2, new(c.X * 2, c.Y * 2)),
                c.RoadOrder1, c.RoadOrder2, c.RoadVersion1, c.RoadVersion2, c.CrossState, c.Version, (double)c.Percent1, (double)c.Percent2)).ToArray();
            Nodes = map.LogicalNodes.Select(n => new LogicalNodeSnapshot(n.LogicPositionID, n.Owner, n.Version, n.X, n.Y, n.SideLength, n.Properties)
            { Positions = map.Positions.Where(p => p.LogicPositionID == n.LogicPositionID).Select(p => new LogicalNodePosition(p.LogicPositionID, p.RoadCode, p.RoadOrder, (double)p.RoadPercent, p.X, p.Y, p.RoadVersion)).ToArray() }).ToArray();
        }
        private Task<ServiceResult<T>> Write<T>() { Writes++; throw new InvalidOperationException("Path display must not write map data."); }
        public Task<ServiceResult<LineSnapshot[]>> GetAllAsync() { Reads++; return Task.FromResult(ServiceResult<LineSnapshot[]>.Ok(Lines, "")); }
        public Task<ServiceResult<CrossSnapshot[]>> GetCrossesAsync() { Reads++; return Task.FromResult(ServiceResult<CrossSnapshot[]>.Ok(Crosses, "")); }
        public Task<ServiceResult<LogicalNodeSnapshot[]>> GetLogicalNodesAsync() { Reads++; return Task.FromResult(ServiceResult<LogicalNodeSnapshot[]>.Ok(Nodes, "")); }
        public Task<ServiceResult<LineSnapshot>> StartDrawingAsync(string code) => Task.FromResult(ServiceResult<LineSnapshot>.Ok(Lines.Single(l => l.Code == code), ""));
        public Task<ServiceResult<LineSnapshot>> CreateAsync() => Write<LineSnapshot>();
        public Task<ServiceResult<LineSnapshot>> SaveAsync(string code, long version, LineNode[] nodes) => Write<LineSnapshot>();
        public Task<ServiceResult<bool>> DeleteAsync(string code, long version) => Write<bool>();
        public Task<ServiceResult<CrossCalculationProgress>> CalculateCrossAsync() => Write<CrossCalculationProgress>();
        public Task<ServiceResult<CrossSnapshot>> SetCrossStateAsync(CrossKey key, long version, CrossState state) => Write<CrossSnapshot>();
        public Task<ServiceResult<LogicalNodeSnapshot>> CreateLogicalNodeAsync(decimal x, decimal y, int sideLength, LogicalNodeProperties properties) => Write<LogicalNodeSnapshot>();
        public Task<ServiceResult<LogicalNodeSnapshot>> UpdateLogicalNodeAsync(string code, long version, string value, string info) => Write<LogicalNodeSnapshot>();
        public Task<ServiceResult<bool>> DeleteLogicalNodeAsync(string code, long version) => Write<bool>();
        public Task<ServiceResult<LogicalNodeCalculationProgress>> CalculateLogicalNodeAsync() => Write<LogicalNodeCalculationProgress>();
    }
}
