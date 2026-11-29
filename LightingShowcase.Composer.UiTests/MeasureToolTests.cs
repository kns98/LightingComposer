using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Themes.Fluent;
using Xunit;
using LightingShowcase.Composer;

namespace LightingShowcase.Composer.UiTests;

public sealed class MeasureToolTests
{
    [Fact]
    public Task MeasureMenuShowsNumericReadoutAndReturnsToSelection() =>
        HeadlessUnitTestSession.GetOrStartForAssembly(typeof(MeasureToolTests).Assembly)
            .Dispatch(async () =>
            {
                Application.Current!.Styles.Add(new FluentTheme());
                ComposerWindow window = new(Array.Empty<string>()) { Width = 1100, Height = 720 };
                try
                {
                    window.Show();
                    MenuItem modeMenu = window.GetLogicalDescendants().OfType<MenuItem>().Single(m => Equals(m.Header, "_Mode"));
                    MenuItem measure = FindMenuItem(modeMenu, "_Measure");
                    MenuItem renderMenu = window.GetLogicalDescendants().OfType<MenuItem>().Single(m => Equals(m.Header, "_Render"));
                    MenuItem raster = FindMenuItem(FindMenuItem(renderMenu, "_Renderer"), "Raster");
                    raster.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    Border viewport = window.GetLogicalDescendants().OfType<Border>().Single(b => b.Name == "Viewport");
                    Border panel = viewport.GetLogicalDescendants().OfType<Border>().Single(b => b.Name == "MeasurementPanel");
                    TextBlock readout = Assert.IsType<TextBlock>(panel.Child);
                    Image image = viewport.GetLogicalDescendants().OfType<Image>().Single();
                    Assert.False(panel.IsVisible);

                    int objectId = window.Session.InsertPrimitive("Cube");
                    Assert.True(window.Session.FrameObject(objectId));
                    measure.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    Assert.True(measure.IsChecked);
                    Assert.True(panel.IsVisible);

                    await WaitForAsync(() => image.Source != null, "viewport render");
                    Point center = viewport.TranslatePoint(new Point(viewport.Bounds.Width / 2, viewport.Bounds.Height / 2), window)!.Value;
                    window.MouseDown(center, MouseButton.Left, RawInputModifiers.None);
                    window.MouseUp(center, MouseButton.Left, RawInputModifiers.None);
                    await WaitForAsync(() => readout.Text?.Contains("Size (world axes)") == true, "numeric measurement");
                    Assert.Contains("Location (center)  X ", readout.Text);
                    Assert.Contains("Size (world axes)  X ", readout.Text);

                    MenuItem selection = FindMenuItem(modeMenu, "_Selection mode");
                    FindMenuItem(selection, "Face (3)").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    Assert.True(measure.IsChecked);
                    Assert.Contains("Measure face", readout.Text);
                    window.MouseDown(center, MouseButton.Left, RawInputModifiers.None);
                    window.MouseUp(center, MouseButton.Left, RawInputModifiers.None);
                    await WaitForAsync(() => readout.Text?.Contains("square units") == true, "face area");
                    Assert.Contains("Perimeter", readout.Text);

                    measure.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    Assert.False(measure.IsChecked);
                    Assert.False(panel.IsVisible);

                    measure.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
                    Assert.False(measure.IsChecked);
                    Assert.False(panel.IsVisible);
                    return true;
                }
                finally
                {
                    window.Close();
                }
            }, CancellationToken.None);

    private static async Task WaitForAsync(Func<bool> condition, string operation)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        while (!condition())
        {
            if (timeout.IsCancellationRequested)
                throw new TimeoutException($"Timed out waiting for {operation}.");
            await Task.Delay(20);
        }
    }

    private static MenuItem FindMenuItem(MenuItem parent, string header) =>
        parent.Items.OfType<MenuItem>().Single(item => Equals(item.Header, header));
}
