// Regression test: scrub the timeline, then click a rig sub-part in the
// left tree. The clicked part must stay connected to the body.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Themes.Fluent;
using Avalonia.LogicalTree;
using LightingShowcase.Composer;
using LightingShowcase.Math3D;
using LightingShowcase.SceneGraph;
using Xunit;

namespace LightingShowcase.Composer.UiTests;

public sealed class StudioScrubSelectTests
{
    private static string FindRepoFile(params string[] parts)
    {
        string? directory = AppContext.BaseDirectory;
        for (int i = 0; i < 8 && directory != null; i++)
        {
            string candidate = Path.Combine(new[] { directory }.Concat(parts).ToArray());
            if (File.Exists(candidate))
                return candidate;
            directory = Path.GetDirectoryName(directory);
        }
        throw new FileNotFoundException("Repo file not found: " + string.Join("/", parts));
    }

    private static void Click(Avalonia.Controls.Window window, Control control)
    {
        if (control.Bounds.Width <= 0 || control.Bounds.Height <= 0)
            throw new InvalidOperationException("Control has empty bounds: " + control.GetType().Name);
        Point? point = control.TranslatePoint(
            new Point(control.Bounds.Width / 2.0, control.Bounds.Height / 2.0), window);
        if (point == null)
            throw new InvalidOperationException("Cannot map control center: " + control.GetType().Name);
        window.MouseMove(point.Value, RawInputModifiers.None);
        window.MouseDown(point.Value, MouseButton.Left, RawInputModifiers.None);
        window.MouseUp(point.Value, MouseButton.Left, RawInputModifiers.None);
    }

    private static double ChainGap(Scene scene, string rig, string parent, string child)
    {
        SceneObjectGroup root = scene.ObjectGroups.SelectMany(g => g.SelfAndDescendants()).Single(g => g.Name == rig);
        SceneObjectGroup a = root.Children.Single(g => g.Name == parent);
        SceneObjectGroup b = root.Children.Single(g => g.Name == child);
        Vec3 dirA = TransformConverter.RotateEuler(new Vec3(0, 1, 0), a.Rotation);
        Vec3 dirB = TransformConverter.RotateEuler(new Vec3(0, 1, 0), b.Rotation);
        Vec3 endA = a.Position + dirA * (a.Scale.Y / 2.0);
        Vec3 endB = b.Position - dirB * (b.Scale.Y / 2.0);
        return (endA - endB).Length();
    }

    [Theory]
    [InlineData("FootBall", "FootBall.lscene", "Home 04 | Passer")]
    [InlineData("Exercise", "Exercise.lscene", "Athlete")]
    public Task ScrubThenTreeClickKeepsLimbsConnected(string folder, string file, string rig) =>
        HeadlessUnitTestSession.GetOrStartForAssembly(typeof(StudioScrubSelectTests).Assembly)
            .Dispatch(async () =>
            {
                Application.Current!.Styles.Add(new FluentTheme());
                string scenePath = FindRepoFile("models", folder, file);
                ComposerWindow window = new([scenePath]) { Width = 1280, Height = 800 };
                AnimationStudioWindow? studio = null;
                try
                {
                    MenuItem renderer = FindMenuItem(FindTopMenu("_Render"), "_Renderer");
                    ClickMenuItem(FindMenuItem(renderer, "Raster"));
                    window.Show();
                    using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(60));
                    await WaitForAsync(() => FindRow(rig) != null, "rig row", timeout.Token);

                    ComposerRenderOptions options =
                        ComposerRenderOptions.DefaultsFor(ComposerRendererKind.Raster);
                    studio = new AnimationStudioWindow(window.Session,
                        () => { }, () => { }, _ => { }, () => options,
                        () => { }, () => { }, () => { });
                    Slider playhead = studio.GetLogicalDescendants().OfType<Slider>()
                        .Single(s => s.Name == "StudioPlayhead");
                    playhead.Value = 10;

                    AssertConnectivity("before click");
                    ClickToggle(rig);
                    await WaitForAsync(() => FindRow("Near thigh") != null, "thigh row", timeout.Token);
                    ClickRow("Near thigh");
                    await Task.Delay(500, timeout.Token);
                    AssertConnectivity("after click");
                    return true;

                    MenuItem FindTopMenu(string header) => window.GetLogicalDescendants().OfType<Menu>().Single()
                        .Items.OfType<MenuItem>().Single(item => Equals(item.Header, header));

                    MenuItem FindMenuItem(MenuItem parent, string header) =>
                        parent.Items.OfType<MenuItem>().Single(item => Equals(item.Header, header));

                    void ClickMenuItem(MenuItem item) => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

                    Button[] Rows() => window.GetLogicalDescendants().OfType<Button>()
                        .Where(button => (button.Content as TextBlock)?.Text?.Contains("tris", StringComparison.Ordinal) == true)
                        .ToArray();

                    Button? FindRow(string name) => Rows()
                        .FirstOrDefault(button => ((button.Content as TextBlock)?.Text ?? string.Empty).Contains(name, StringComparison.Ordinal));

                    void ClickToggle(string name)
                    {
                        Button row = FindRow(name) ?? throw new InvalidOperationException("Tree row not found: " + name);
                        Grid? grid = row.Parent as Grid;
                        Button? toggle = grid?.Children.OfType<Button>().FirstOrDefault(b => b != row);
                        if (toggle == null)
                            throw new InvalidOperationException("Toggle not found for: " + name);
                        Click(window, toggle);
                    }

                    void ClickRow(string name)
                    {
                        Button row = FindRow(name) ?? throw new InvalidOperationException("Tree row not found: " + name);
                        Click(window, row);
                    }

                    void AssertConnectivity(string when)
                    {
                        double gap = window.Session.WithScene(scene =>
                            ChainGap(scene, rig, "Near thigh", "Near shin"),
                            CancellationToken.None);
                        Assert.True(gap < 1e-6, $"Thigh/shin gap {gap} {when}.");
                    }
                }
                finally
                {
                    studio?.Close();
                    window.Close();
                }

                async Task WaitForAsync(Func<bool> condition, string what, CancellationToken token)
                {
                    try
                    {
                        while (!condition())
                            await Task.Delay(100, token);
                    }
                    catch (TaskCanceledException)
                    {
                        throw new InvalidOperationException("Timed out waiting for: " + what);
                    }
                }
            }, CancellationToken.None);
}
