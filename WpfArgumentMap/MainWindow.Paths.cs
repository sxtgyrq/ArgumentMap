using System.Windows;

namespace WpfArgumentMap;

public partial class MainWindow
{
    private PathDisplayWindow? pathWindow;
    private readonly PathDisplaySession pathSession = new();
    private void ShowPath_Click(object sender, RoutedEventArgs e)
    {
        if (pathWindow is not null) { pathWindow.ReturnFromMapPick(); return; }
        if (MapView.LocationBlockedReason is { } blocked) { MapView.ClipboardNotice(blocked); return; }
        pathWindow = new PathDisplayWindow(MapView, pathSession) { Owner = this };
        pathWindow.Closed += (_, _) => { pathWindow = null; MapView.Focus(); };
        pathWindow.Show();
    }
    private void ClearPath_Click(object sender, RoutedEventArgs e) => MapView.ClearCalculatedRoute();
}
