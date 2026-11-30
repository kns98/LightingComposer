using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using LightingShowcase.CameraSystem;
using LightingShowcase.Composer;
using LightingShowcase.Math3D;
using LightingShowcase.SceneGraph;
using Xunit;

namespace LightingShowcase.Composer.UiTests;

public sealed class StudioExportTests
{
    [Fact]
    public Task StudioUsesSecondsForShotEditingAndThePlayhead() =>
        HeadlessUnitTestSession.GetOrStartForAssembly(typeof(StudioExportTests).Assembly)
            .Dispatch(() =>
            {
                using ComposerSceneSession session = new();
                int camera = session.AddStudioCamera("Start", new CameraDefinition());
                session.AddStudioShot("First shot", camera, 24, StudioShotMove.Static, 0);
                AnimationStudioWindow studio = new(session, () => { }, () => { }, _ => { },
                    () => ComposerRenderOptions.DefaultsFor(ComposerRendererKind.Raster), () => { }, () => { }, () => { });
                try
                {
                    var controls = studio.GetLogicalDescendants().OfType<Control>().ToList();
                    var fps = Assert.IsType<TextBox>(controls.Single(control => control.Name == "StudioFps"));
                    var duration = Assert.IsType<TextBox>(controls.Single(control => control.Name == "ShotDuration"));
                    var playhead = Assert.IsType<Slider>(controls.Single(control => control.Name == "StudioPlayhead"));
                    var time = Assert.IsType<TextBlock>(controls.Single(control => control.Name == "StudioTime"));
                    Assert.Equal("2", duration.Text);
                    playhead.Value = 1;

                    fps.Text = "30";
                    Click("Apply FPS");
                    Assert.Equal(60, Assert.Single(session.GetStudioState().Shots).FrameCount);
                    Assert.Equal("1 s / 2 s · 30 FPS", time.Text);
                    Assert.Equal(1, playhead.Value);

                    duration.Text = "2.5";
                    Click("Update");
                    Assert.Equal(75, Assert.Single(session.GetStudioState().Shots).FrameCount);

                    void Click(string label) => controls.OfType<Button>().Single(button => Equals(button.Content, label))
                        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                finally
                {
                    studio.Close();
                }
            }, CancellationToken.None);

    [Fact]
    public Task CurrentFrameUsesViewportRenderSizeWithoutTimeline() =>
        HeadlessUnitTestSession.GetOrStartForAssembly(typeof(StudioExportTests).Assembly)
            .Dispatch(async () =>
            {
                DirectoryInfo output = Directory.CreateTempSubdirectory("studio-still-");
                using ComposerSceneSession session = new();
                AnimationStudioWindow? studio = null;
                try
                {
                    Scene scene = new();
                    scene.BeginGroup("Box");
                    scene.Box(Vec3.Zero, new Vec3(1, 1, 1), new Material(new Vec3(0.8, 0.8, 0.8)));
                    scene.EndGroup();
                    string scenePath = Path.Combine(output.FullName, "test.lscene");
                    BinarySceneFile.Save(scene, scenePath);
                    session.Load(scenePath, CancellationToken.None);

                    ComposerRenderOptions options = ComposerRenderOptions.DefaultsFor(ComposerRendererKind.Raster)
                        with { Width = 65, Height = 41 };
                    studio = new AnimationStudioWindow(session, () => { }, () => { }, _ => { },
                        () => options, () => { }, () => { }, () => { });
                    var controls = studio.GetLogicalDescendants().OfType<Control>().ToList();
                    var size = Assert.IsType<TextBlock>(controls.Single(control => control.Name == "StudioRenderSize"));
                    var format = Assert.IsType<ComboBox>(controls.Single(control => control.Name == "StudioExportFormat"));
                    var export = Assert.IsType<Button>(controls.Single(control => control.Name == "StudioExport"));
                    var status = Assert.IsType<TextBlock>(controls.Single(control => control.Name == "StudioExportStatus"));
                    Assert.Equal("65 × 41", size.Text);

                    format.SelectedIndex = 0;
                    export.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
                    while (!export.IsEnabled)
                        await Task.Delay(20, timeout.Token);

                    Assert.True(status.Text?.StartsWith("PNG saved:", StringComparison.Ordinal) == true, status.Text);
                    string path = Assert.Single(Directory.GetFiles(output.FullName, "*.png"));
                    byte[] png = File.ReadAllBytes(path);
                    Assert.Equal(65, System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16, 4)));
                    Assert.Equal(41, System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20, 4)));
                    Assert.Empty(Directory.GetFiles(output.FullName, "*.gif"));
                    return true;
                }
                finally
                {
                    studio?.Close();
                    output.Delete(recursive: true);
                }
            }, CancellationToken.None);
}
