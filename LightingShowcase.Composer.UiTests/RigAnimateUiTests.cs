// Regression tests: the animate timeline stays scrubbable across gestures,
// and the action dialog never disables (pins) the other windows.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Themes.Fluent;
using LightingShowcase.Composer;
using LightingShowcase.Math3D;
using LightingShowcase.SceneGraph;
using Xunit;

namespace LightingShowcase.Composer.UiTests;

public sealed class RigAnimateUiTests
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

    private static void MouseDown(Window window, Point point) =>
        window.MouseDown(point, MouseButton.Left, RawInputModifiers.LeftMouseButton);

    private static void MouseMove(Window window, Point point, bool pressed) =>
        window.MouseMove(point, pressed ? RawInputModifiers.LeftMouseButton : RawInputModifiers.None);

    private static void MouseUp(Window window, Point point) =>
        window.MouseUp(point, MouseButton.Left, RawInputModifiers.None);

    private static Point CenterOf(Window window, Control control)
    {
        if (control.Bounds.Width <= 0 || control.Bounds.Height <= 0)
            throw new InvalidOperationException("Control has empty bounds: " + control.GetType().Name);
        Point? point = control.TranslatePoint(
            new Point(control.Bounds.Width / 2.0, control.Bounds.Height / 2.0), window);
        if (point == null)
            throw new InvalidOperationException("Cannot map control center: " + control.GetType().Name);
        return point.Value;
    }

    private static Point TimelinePoint(Window window, PoseTimeline timeline, double time, double localY = 30.0)
    {
        double span = timeline.Bounds.Width - 20.0;
        double x = 10.0 + Math.Clamp(time / Math.Max(timeline.DurationSeconds, 1e-9), 0.0, 1.0) * span;
        Point? point = timeline.TranslatePoint(new Point(x, localY), window);
        if (point == null)
            throw new InvalidOperationException("Cannot map timeline point.");
        return point.Value;
    }

    [Fact]
    public Task TimelineScrubAndRangeStayResponsive() =>
        HeadlessUnitTestSession.GetOrStartForAssembly(typeof(RigAnimateUiTests).Assembly)
            .Dispatch(async () =>
            {
                Application.Current!.Styles.Add(new FluentTheme());
                string scenePath = FindRepoFile("models", "Exercise", "Exercise.lscene");
                ComposerWindow window = new([scenePath]) { Width = 1280, Height = 800 };
                try
                {
                    MenuItem renderer = FindMenuItem(FindTopMenu("_Render"), "_Renderer");
                    ClickMenuItem(FindMenuItem(renderer, "Raster"));
                    window.Show();
                    using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(60));
                    await WaitForAsync(() => FindRow("Athlete") != null, "rig row", timeout.Token);
                    await WaitForAsync(() => FindMenuItem(FindTopMenu("_File"), "_Open…").IsEnabled,
                        "load done", timeout.Token);
                    ClickRow("Athlete");
                    await WaitForAsync(() => window.Session.SelectedObjectId.HasValue,
                        "session selection", timeout.Token);
                    await WaitForAsync(() => FindMenuItem(FindTopMenu("_Object"), "_Animate…").IsEnabled,
                        "animate enabled", timeout.Token);
                    ClickMenuItem(FindMenuItem(FindTopMenu("_Object"), "_Animate…"));
                    RigAnimateWindow? animate = null;
                    await WaitForAsync(() =>
                    {
                        animate = window.OwnedWindows.OfType<RigAnimateWindow>().SingleOrDefault();
                        return animate != null;
                    }, "animate window", timeout.Token);
                    PoseTimeline timeline = animate!.GetLogicalDescendants().OfType<PoseTimeline>().Single();
                    await WaitForAsync(() => timeline.Bounds.Width > 0, "timeline layout", timeout.Token);

                    // Scrub right, release, then scrub again: the second gesture
                    // must work, proving no stuck capture or wedged state.
                    double before = animate.PlayheadTime;
                    Point from = TimelinePoint(animate, timeline, 1.0);
                    Point to = TimelinePoint(animate, timeline, 3.0);
                    MouseDown(animate, from);
                    MouseMove(animate, new Point((from.X + to.X) / 2.0, from.Y), pressed: true);
                    MouseMove(animate, to, pressed: true);
                    Assert.True(animate.PlayheadTime > before, "Playhead did not scrub right.");
                    MouseUp(animate, to);
                    Point back = TimelinePoint(animate, timeline, 0.5);
                    MouseDown(animate, back);
                    MouseUp(animate, back);
                    Assert.True(animate.PlayheadTime < 1.0, "Second gesture did not scrub.");

                    // Hover and stray releases are harmless.
                    MouseMove(animate, TimelinePoint(animate, timeline, 5.0), pressed: false);
                    MouseUp(animate, TimelinePoint(animate, timeline, 5.0));
                    double hovered = animate.PlayheadTime;
                    MouseMove(animate, TimelinePoint(animate, timeline, 6.0), pressed: false);
                    Assert.Equal(hovered, animate.PlayheadTime);

                    // Drag the range end handle, then add the action end to end.
                    double rangeBefore = timeline.RangeEndSeconds;
                    Point handle = TimelinePoint(animate, timeline, rangeBefore, localY: 6);
                    MouseDown(animate, handle);
                    Point handleTo = TimelinePoint(animate, timeline, rangeBefore + 2.0, localY: 6);
                    MouseMove(animate, handleTo, pressed: true);
                    MouseUp(animate, handleTo);
                    Assert.True(timeline.RangeEndSeconds > rangeBefore, "Range end did not drag.");
                    TextBox desc = animate.GetLogicalDescendants().OfType<TextBox>()
                        .Single(box => box.Name == "RigAnimateActionDescription");
                    desc.Text = "UiTest hop";
                    Button add = animate.GetLogicalDescendants().OfType<Button>()
                        .Single(button => button.Name == "RigAnimateActionNew");
                    add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await WaitForAsync(() => window.Session.GetScriptActions().Count > 0, "action added", timeout.Token);
                    Assert.Contains(window.Session.GetScriptActions(), action => action.Name == "UiTest hop");

                    Assert.True(window.IsEnabled);
                    Assert.True(animate.IsEnabled);
                    return true;
                }
                finally
                {
                    window.Close();
                }

                MenuItem FindTopMenu(string header) => window.GetLogicalDescendants().OfType<Menu>().Single()
                    .Items.OfType<MenuItem>().Single(item => Equals(item.Header, header));

                MenuItem FindMenuItem(MenuItem parent, string header) =>
                    parent.Items.OfType<MenuItem>().Single(item => Equals(item.Header, header));

                void ClickMenuItem(MenuItem item) => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

                Button[] Rows() => window.GetLogicalDescendants().OfType<Button>()
                    .Where(button => ((button.Content as TextBlock)?.Text ?? string.Empty).Contains("tris", StringComparison.Ordinal)).ToArray();

                Button? FindRow(string name) => Rows()
                    .FirstOrDefault(button => ((button.Content as TextBlock)?.Text ?? string.Empty).Contains(name, StringComparison.Ordinal));

                void ClickRow(string name)
                {
                    Button row = FindRow(name) ?? throw new InvalidOperationException("Tree row not found: " + name);
                    row.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }

                void MouseClickRow(string name)
                {
                    Button row = FindRow(name) ?? throw new InvalidOperationException("Tree row not found: " + name);
                    if (row.Bounds.Width <= 0 || row.Bounds.Height <= 0)
                        throw new InvalidOperationException("Row has empty bounds: " + name);
                    Point point = row.TranslatePoint(
                        new Point(row.Bounds.Width / 2.0, row.Bounds.Height / 2.0), window)
                        ?? throw new InvalidOperationException("Cannot map row center: " + name);
                    window.MouseMove(point, RawInputModifiers.None);
                    window.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
                    window.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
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

    [Fact]
    public Task ActionDialogLeavesWindowsEnabled() =>
        HeadlessUnitTestSession.GetOrStartForAssembly(typeof(RigAnimateUiTests).Assembly)
            .Dispatch(async () =>
            {
                Application.Current!.Styles.Add(new FluentTheme());
                string scenePath = FindRepoFile("models", "Exercise", "Exercise.lscene");
                ComposerWindow window = new([scenePath]) { Width = 1280, Height = 800 };
                try
                {
                    MenuItem renderer = FindMenuItem(FindTopMenu("_Render"), "_Renderer");
                    ClickMenuItem(FindMenuItem(renderer, "Raster"));
                    window.Show();
                    using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(60));
                    await WaitForAsync(() => FindRow("Athlete") != null, "rig row", timeout.Token);

                    int rigId = window.Session.WithScene(
                        scene => scene.ObjectGroups.SelectMany(g => g.SelfAndDescendants()).Single(g => g.Name == "Athlete").Id,
                        CancellationToken.None);
                    Dictionary<int, MotionPose> snapshot = window.Session.CaptureStudioPoses();
                    IReadOnlyList<RigJointInfo> joints = window.Session.GetRigJoints(rigId);
                    int thigh = joints.Single(joint => joint.JointPath == "near.thigh").GroupId;
                    RigActionDialogModel model = new(
                        rigId, "Athlete", new[] { "Near thigh" }, new[] { thigh }, snapshot, snapshot,
                        12, 20.0, 1.0, Array.Empty<double>(), Array.Empty<PoseAction>(), 1.0, 2.0);
                    RigActionDialog dialog = new(window.Session, model);
                    Task<RigActionResult?> pending = dialog.ShowForResultAsync(window);
                    Assert.False(pending.IsCompleted);
                    Assert.True(dialog.IsVisible, "Dialog did not show.");

                    // The main window must stay interactive while the dialog is
                    // open: click its File menu for real (the dialog never covers
                    // it). Note: headless input flows even under ShowDialog, so this
                    // probe only bites on a desktop runner; the modeless Show plus
                    // completion source in ShowForResultAsync is what keeps the
                    // owner enabled there.
                    MenuItem fileMenu = FindTopMenu("_File");
                    await WaitForAsync(() => fileMenu.Bounds.Width > 0, "menu layout", timeout.Token);
                    Point menuPoint = fileMenu.TranslatePoint(new Point(10, 5), window)
                        ?? throw new InvalidOperationException("Cannot map menu point.");
                    window.MouseMove(menuPoint, RawInputModifiers.None);
                    window.MouseDown(menuPoint, MouseButton.Left, RawInputModifiers.None);
                    window.MouseUp(menuPoint, MouseButton.Left, RawInputModifiers.None);
                    Assert.True(fileMenu.IsSubMenuOpen, "Main window ignored input while the dialog was open.");

                    Button cancel = dialog.GetLogicalDescendants().OfType<Button>()
                        .Single(button => button.Name == "RigActionCancel");
                    cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.Null(await pending);

                    // A fresh dialog integrates end to end, offering flatten first.
                    RigActionDialog accept = new(window.Session, model);
                    Task<RigActionResult?> accepted = accept.ShowForResultAsync(window);
                    TextBox desc = accept.GetLogicalDescendants().OfType<TextBox>()
                        .Single(box => box.Name == "RigActionDesc");
                    desc.Text = "UiTest wave";
                    Button key = accept.GetLogicalDescendants().OfType<Button>()
                        .Single(button => button.Name == "RigActionKey");
                    Button flatten = accept.GetLogicalDescendants().OfType<Button>()
                        .Single(button => button.Name == "RigActionFlatten");
                    key.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.True(flatten.IsVisible);
                    flatten.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    flatten.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    key.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    RigActionResult? result = await accepted;
                    Assert.NotNull(result);
                    Assert.Equal("UiTest wave", result!.Name);
                    Assert.Contains(window.Session.GetScriptActions(), action => action.Name == "UiTest wave");
                    return true;
                }
                finally
                {
                    window.Close();
                }

                MenuItem FindTopMenu(string header) => window.GetLogicalDescendants().OfType<Menu>().Single()
                    .Items.OfType<MenuItem>().Single(item => Equals(item.Header, header));

                MenuItem FindMenuItem(MenuItem parent, string header) =>
                    parent.Items.OfType<MenuItem>().Single(item => Equals(item.Header, header));

                void ClickMenuItem(MenuItem item) => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

                Button[] Rows() => window.GetLogicalDescendants().OfType<Button>()
                    .Where(button => ((button.Content as TextBlock)?.Text ?? string.Empty).Contains("tris", StringComparison.Ordinal)).ToArray();

                Button? FindRow(string name) => Rows()
                    .FirstOrDefault(button => ((button.Content as TextBlock)?.Text ?? string.Empty).Contains(name, StringComparison.Ordinal));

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
