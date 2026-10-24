using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace WpfArgumentMap;

public partial class MapLocateWindow : Window
{
    private readonly Func<MapLocationRequest, string?> locate;

    internal MapLocateWindow(Func<MapLocationRequest, string?> locate)
    {
        this.locate = locate;
        InitializeComponent();
        ContentRendered += (_, _) => FocusInput();
    }

    internal bool TryLocate()
    {
        MapLocationRequest? request;
        string error;
        var valid = LocationTabs.SelectedItem == CoordinatesTab
            ? MapLocationRequest.TryParseCoordinates(XInput.Text, YInput.Text, out request, out error)
            : MapLocationRequest.TryParseCode(CodeInput.Text, out request, out error);
        if (!valid)
        {
            Status.Text = error;
            return false;
        }

        var failure = locate(request!);
        Status.Text = failure ?? "";
        return failure is null;
    }

    private void Locate_Click(object sender, RoutedEventArgs e)
    {
        if (TryLocate()) DialogResult = true;
    }

    private void LocationTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.Source != LocationTabs || !IsLoaded) return;
        Status.Text = "";
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(FocusInput));
    }

    private void Input_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (Status is not null) Status.Text = "";
    }

    private void FocusInput()
    {
        var input = LocationTabs.SelectedItem == CoordinatesTab ? XInput : CodeInput;
        input.Focus();
        input.SelectAll();
    }
}
