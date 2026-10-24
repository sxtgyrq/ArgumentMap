using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ArgumentMap.Storage;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WpfArgumentMap;

namespace ArgumentMap.Tests;

[TestClass, TestCategory("Unit"), TestCategory("Rendering")]
public sealed class MapLocateWindowRenderingTests
{
    public TestContext TestContext { get; set; } = null!;

    [STATestMethod]
    public void ToolbarAndMenuOpenOwnedModal_WithDefaultLocateAndCancelKeys()
    {
        var main = Offscreen(new MainWindow());
        try
        {
            main.Show();
            var map = (CoordinateMapView)main.FindName("MapView");
            var original = map.Center;
            foreach (var useMenu in new[] { false, true })
            {
                Exception? callbackError = null;
                var opened = false;
                main.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                {
                    MapLocateWindow? dialog = null;
                    try
                    {
                        dialog = main.OwnedWindows.OfType<MapLocateWindow>().Single();
                        opened = true;
                        Assert.AreSame(main, dialog.Owner);
                        Assert.IsTrue(dialog.IsVisible);
                        Assert.IsFalse(dialog.ShowInTaskbar);
                        Assert.IsTrue(((Button)dialog.FindName("LocateButton")).IsDefault);
                        Assert.IsTrue(((Button)dialog.FindName("CancelButton")).IsCancel);

                        if (useMenu)
                        {
                            ((TextBox)dialog.FindName("CodeInput")).Text = "UNSAVED";
                            // IsCancel uses WPF's Esc access key; exercise that wiring.
                            PressDialogKey(dialog, "\x1B");
                            Assert.IsFalse(dialog.IsVisible);
                            Assert.AreEqual(false, dialog.DialogResult);
                        }
                        else
                        {
                            // IsDefault uses WPF's Enter access key. Empty input stays open.
                            PressDialogKey(dialog, "\r");
                            Assert.IsTrue(dialog.IsVisible);
                            StringAssert.Contains(((TextBlock)dialog.FindName("Status")).Text, "编码");
                            ((TabControl)dialog.FindName("LocationTabs")).SelectedItem = dialog.FindName("CoordinatesTab");
                            ((TextBox)dialog.FindName("XInput")).Text = "18001.5";
                            ((TextBox)dialog.FindName("YInput")).Text = "482682.5";
                            PressDialogKey(dialog, "\r");
                            Assert.IsFalse(dialog.IsVisible);
                            Assert.AreEqual(true, dialog.DialogResult);
                        }
                    }
                    catch (Exception error) { callbackError = error; }
                    finally { if (dialog?.IsVisible == true) dialog.Close(); }
                }));

                if (useMenu)
                    ((MenuItem)main.FindName("LocateMapMenu")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                else
                    ((Button)main.FindName("LocateMapButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

                Assert.IsTrue(opened, "The real main-window entry must open the locate dialog.");
                if (callbackError is not null) Assert.Fail(callbackError.ToString());
                Assert.AreEqual(0, main.OwnedWindows.OfType<MapLocateWindow>().Count());
                if (!useMenu)
                {
                    Assert.AreEqual(original, map.Center, "Starting a locate must not teleport the map.");
                    map.AdvanceMapNavigation(CoordinateMapView.NavigationDuration);
                }
                Assert.AreEqual(new Point(18001.5, 482682.5), map.Center);
                Assert.IsFalse(map.IsNavigating);
            }
        }
        finally
        {
            foreach (var dialog in main.OwnedWindows.OfType<MapLocateWindow>().ToArray()) dialog.Close();
            main.Close();
        }
    }

    [STATestMethod]
    public void LocateTabsAndToolbarRenderWithoutClipping()
    {
        var main = Offscreen(new MainWindow { Width = 1600, Height = 900 });
        var dialog = Offscreen(new MapLocateWindow(_ => null));
        try
        {
            main.Show();
            main.UpdateLayout();
            Assert.IsTrue(((Button)main.FindName("LocateMapButton")).IsVisible);
            SaveImage(main, "map-locate-toolbar.png");

            dialog.Owner = main;
            dialog.Show();
            ((TextBox)dialog.FindName("CodeInput")).Text = "ABPIIJKMEM";
            SaveImage(dialog, "map-locate-code.png");

            ((TabControl)dialog.FindName("LocationTabs")).SelectedItem = dialog.FindName("CoordinatesTab");
            ((TextBox)dialog.FindName("XInput")).Text = "18001.5";
            ((TextBox)dialog.FindName("YInput")).Text = "482682.5";
            SaveImage(dialog, "map-locate-coordinates.png");
            Assert.IsTrue(((TextBox)dialog.FindName("XInput")).IsVisible);
            Assert.IsTrue(((TextBox)dialog.FindName("YInput")).IsVisible);
            Assert.IsTrue(((Button)dialog.FindName("LocateButton")).IsVisible);
        }
        finally { dialog.Close(); main.Close(); }
    }

    private static void PressDialogKey(Window dialog, string key)
    {
        dialog.UpdateLayout();
        // Default access-key scope is the window's PresentationSource, not the Window.
        // An explicit scope keeps this offscreen test independent of foreground focus.
        var scope = PresentationSource.FromVisual(dialog);
        Assert.IsNotNull(scope);
        Assert.IsTrue(AccessKeyManager.IsKeyRegistered(scope, key), "The dialog must register its Enter/Esc button.");
        AccessKeyManager.ProcessKey(scope, key, false);
    }

    private static T Offscreen<T>(T window) where T : Window
    {
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = -10000;
        window.Top = -10000;
        window.ShowActivated = false;
        window.ShowInTaskbar = false;
        return window;
    }

    private void SaveImage(Window window, string name)
    {
        window.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth),
            (int)Math.Ceiling(window.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var path = Path.Combine(ProjectPaths.Root, ".artifacts", "renders", name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var stream = File.Create(path)) encoder.Save(stream);
        TestContext.AddResultFile(path);
    }
}
