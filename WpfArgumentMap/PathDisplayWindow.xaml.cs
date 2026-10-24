using System.Windows;
using Microsoft.Win32;
using ArgumentMap.CudaObj;

namespace WpfArgumentMap;

public partial class PathDisplayWindow : Window
{
    private readonly CoordinateMapView mapView;
    private readonly PathDisplaySession session;
    private CalculatedPaths? paths;
    private bool closed;
    internal sealed record Choice(int Row, string Label);
    public PathDisplayWindow(CoordinateMapView view) : this(view, new PathDisplaySession()) { }

    internal PathDisplayWindow(CoordinateMapView view, PathDisplaySession session)
    {
        InitializeComponent(); mapView = view; this.session = session;
        MapDirectory.Text = session.MapDirectory;
        ResultDirectory.Text = session.ResultDirectory;
        if (session.Paths is { } loaded)
        {
            if (mapView.CheckPathMap(loaded) is { } stale)
            {
                session.Paths = null;
                Status.Text = stale;
            }
            else
            {
                SetLoadedPaths(loaded, session.SourceRow, session.TargetRow);
                Status.Text = "已恢复上次加载的结果和起终点，可直接选择或显示路径。结果更新后可点“重新加载”。";
            }
        }
        Closed += (_, _) => { closed = true; SaveSession(); mapView.CancelPathProjectionPick(false); };
        MapDirectory.TextChanged += (_, _) => InvalidateSelection();
        ResultDirectory.TextChanged += (_, _) => InvalidateSelection();
    }
    private void SaveSession()
    {
        session.MapDirectory = MapDirectory.Text;
        session.ResultDirectory = ResultDirectory.Text;
        session.Paths = paths;
        session.SourceRow = Source.SelectedIndex;
        session.TargetRow = Target.SelectedIndex;
    }

    private void SetLoadedPaths(CalculatedPaths loaded, int source, int target)
    {
        paths = loaded;
        var choices = loaded.Graph.FpEntries.Select((p, i) => new Choice(i,
            $"{p.LogicPositionID} · {loaded.Map.Positions.Single(n => n.LogicPositionID == p.LogicPositionID && n.RoadCode == p.RoadCode && n.RoadOrder == p.RoadOrder).Value} · {p.RoadCode} 第 {p.RoadOrder} 段 · ({p.PositionX:0.####}, {p.PositionY:0.####})")).ToArray();
        Source.ItemsSource = choices; Target.ItemsSource = choices;
        Source.SelectedIndex = source >= 0 && source < choices.Length ? source : -1;
        Target.SelectedIndex = target >= 0 && target < choices.Length ? target : -1;
        ShowButton.IsEnabled = SwapButton.IsEnabled = PickSourceButton.IsEnabled = PickTargetButton.IsEnabled = true;
        LoadButton.Content = "重新加载";
    }
    private void InvalidateSelection()
    {
        paths = null;
        session.Paths = null;
        LoadButton.Content = "加载结果";
        Source.ItemsSource = Target.ItemsSource = null;
        mapView.CancelPathProjectionPick(false);
        ShowButton.IsEnabled = SwapButton.IsEnabled = PickSourceButton.IsEnabled = PickTargetButton.IsEnabled = false;
        Status.Text = "目录已改变，请重新加载结果。";
    }
    private void BrowseMap_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "选择地图导出目录" };
        if (dialog.ShowDialog(this) == true) { MapDirectory.Text = dialog.FolderName; ResultDirectory.Text = dialog.FolderName; }
    }
    private void BrowseResult_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "选择路径结果目录" };
        if (dialog.ShowDialog(this) == true) ResultDirectory.Text = dialog.FolderName;
    }
    private async void Load_Click(object sender, RoutedEventArgs e) => await LoadResultsAsync();
    internal async Task<bool> LoadResultsAsync()
    {
        if (mapView.LocationBlockedReason is { } blocked) { Status.Text = blocked; return false; }
        mapView.CancelPathProjectionPick(false);
        paths = null; ShowButton.IsEnabled = SwapButton.IsEnabled = LoadButton.IsEnabled = PickSourceButton.IsEnabled = PickTargetButton.IsEnabled = false;
        session.Paths = null;
        Source.ItemsSource = Target.ItemsSource = null;
        var mapFolder = MapDirectory.Text.Trim(); var resultFolder = ResultDirectory.Text.Trim();
        Status.Text = "正在校验地图、路径文件和前驱关系…";
        try
        {
            var loaded = await Task.Run(() => CalculatedPaths.Read(mapFolder, resultFolder));
            if (closed) return false;
            if (mapView.LocationBlockedReason is { } busy) throw new InvalidOperationException(busy);
            if (!await mapView.RefreshLinesAsync() || !await mapView.RefreshCrossesAsync() || !await mapView.RefreshLogicalNodesAsync())
                throw new InvalidOperationException("刷新当前地图失败，请检查服务连接后重试。");
            if (closed) return false;
            if (MapDirectory.Text.Trim() != mapFolder || ResultDirectory.Text.Trim() != resultFolder)
                throw new InvalidOperationException("加载期间目录已改变，请重新加载结果。");
            if (mapView.CheckPathMap(loaded) is { } mismatch) throw new InvalidOperationException(mismatch);
            SetLoadedPaths(loaded, 0, Math.Min(1, loaded.Graph.FpEntries.Length - 1));
            SaveSession();
            Status.Text = $"已加载 {loaded.Graph.FpEntries.Length} 个线路关联位置。可输入 LN 编码查找；多个位置请从列表选择。";
            return true;
        }
        catch (Exception error) { if (!closed) Status.Text = "无法加载：" + error.Message; return false; }
        finally { if (!closed) LoadButton.IsEnabled = true; }
    }
    private void Swap_Click(object sender, RoutedEventArgs e)
    {
        (Source.SelectedIndex, Target.SelectedIndex) = (Target.SelectedIndex, Source.SelectedIndex);
    }
    private void PickSource_Click(object sender, RoutedEventArgs e) => PickOnMap(true);
    private void PickTarget_Click(object sender, RoutedEventArgs e) => PickOnMap(false);
    private void PickOnMap(bool source)
    {
        if (paths is null) { Status.Text = "请先加载路径结果。"; return; }
        var error = mapView.BeginPathProjectionPick(paths, source, (row, message) =>
        {
            if (closed) return;
            if (row is { } selected) (source ? Source : Target).SelectedIndex = selected;
            Status.Text = message;
            Show(); Activate();
        });
        if (error is not null) { Status.Text = error; return; }
        Hide(); Owner?.Activate(); mapView.Focus();
    }
    internal void ReturnFromMapPick()
    {
        mapView.CancelPathProjectionPick();
        if (!closed) { Show(); Activate(); }
    }
    private void Show_Click(object sender, RoutedEventArgs e)
    {
        if (paths is null || Source.SelectedItem is not Choice source || Target.SelectedItem is not Choice target)
        { Status.Text = "请从列表选中起点和终点的具体线路位置。"; return; }
        try
        {
            var error = mapView.ShowCalculatedRoute(paths, source.Row, target.Row);
            if (error is not null) { Status.Text = error; return; }
            Close();
        }
        catch (Exception error) { Status.Text = "无法显示：" + error.Message; }
    }
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
