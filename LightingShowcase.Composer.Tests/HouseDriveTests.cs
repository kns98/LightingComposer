using LightingShowcase.CameraSystem;
using LightingShowcase.Math3D;
using LightingShowcase.Rendering;
using LightingShowcase.SceneGraph;
using Xunit;

namespace LightingShowcase.Composer.Tests;

public sealed class HouseDriveTests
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
        return Path.Combine(new[] { AppContext.BaseDirectory }.Concat(parts).ToArray());
    }

    private static Scene LoadMovie()
    {
        Scene scene = new();
        BinarySceneFile.LoadIntoScene(scene, FindRepoFile("models", "HouseDrive", "HouseDrive.lscene"));
        scene.RebuildWorldGeometry(buildAccelerationStructure: false);
        return scene;
    }

    [Fact]
    public void HouseDrive_HasTimelineAndTrack()
    {
        Scene scene = LoadMovie();

        Assert.Equal(new[] { "Establishing", "Tracking", "Arrival" }, scene.StudioCameras.Select(static c => c.Name));
        Assert.Equal(3, scene.StudioShots.Count);
        Assert.Equal(new[] { "Wide hold", "Drive by", "Arrival" }, scene.StudioShots.Select(static s => s.Name));
        Assert.Equal(60, scene.StudioShots.Sum(static s => s.FrameCount));
        Assert.Equal(12, scene.MovieSettings.Fps);
        Assert.Equal("housedrive", scene.MovieSettings.OutputName);

        Assert.Contains("prop Car", scene.MotionScript);
        MotionTrack track = Assert.Single(scene.MotionTracks);
        SceneObjectGroup car = scene.GroupById(track.ObjectId)!;
        Assert.NotNull(car);
        Assert.Equal("Car", car.Name);
        Assert.True(car.Children.Count >= 2);
        Assert.Equal(48, track.Keys.Count);
        Assert.DoesNotContain(scene.ObjectGroups.SelectMany(static g => g.SelfAndDescendants()),
            static g => g.Name.IndexOf("fabric", StringComparison.OrdinalIgnoreCase) >= 0);
    }

    [Fact]
    public void HouseDrive_MotionSpansFrames()
    {
        Scene scene = LoadMovie();

        IReadOnlyList<StudioFrame> frames = StudioTimeline.ResolveFrames(scene.StudioCameras, scene.StudioShots);
        Assert.Equal(60, frames.Count);

        MotionTrack track = Assert.Single(scene.MotionTracks);
        MotionPose? start = track.Sample(0);
        MotionPose? end = track.Sample(47);
        Assert.NotNull(start);
        Assert.NotNull(end);
        Assert.True(Math.Abs(start.Position.X - end.Position.X) > 5.0);
        Assert.Equal(Math.PI, start.Rotation.Y, precision: 9);
        // A second turn begins at 3.91s, barely started by frame 47.
        Assert.True(end.Rotation.Y < Math.PI / 2.0);
        Assert.True(Math.Abs(end.Rotation.Y - Math.PI / 2.0) < 0.001);
    }

    [Fact]
    public void HouseDrive_TrackDerivesFromScript()
    {
        Scene scene = LoadMovie();

        Assert.Contains("prop Car", scene.MotionScript);
        MotionTrack track = Assert.Single(scene.MotionTracks);
        Assert.Equal(48, track.Keys.Count);
        MotionPose first = track.Sample(0)!;
        Assert.Equal(-11.0, first.Position.X, precision: 9);
        Assert.Equal(8.0, first.Position.Z, precision: 9);
        MotionPose mid = track.Sample(31)!;
        Assert.Equal(-11.0, mid.Position.X, precision: 9);
        Assert.Equal(-11.0, mid.Position.Z, precision: 9);
        Assert.Equal(Math.PI, mid.Rotation.Y, precision: 9);
        MotionPose turn = track.Sample(32)!;
        Assert.Equal(Math.PI / 2.0, turn.Rotation.Y, precision: 9);
    }

    [Fact]
    public void HouseDrive_ShadowedFloorHasNoAcneBanding()
    {
        Scene scene = LoadMovie();
        CameraDefinition view = new() { Position = new Vec3(-16, 2.2, -1.5), Target = new Vec3(-11, 1, -2) };
        RenderImage image = ShadowRasterRenderer.Render(scene, view.Position, view.ToBasis(), 480, 360,
            CancellationToken.None, out string details);

        Assert.Contains("shadowMaps=3", details, StringComparison.Ordinal);
        int min = 255;
        int max = 0;
        for (int x = 2; x <= 36; x++)
        {
            int green = (int)((image.PackedRgba32[180 * 480 + x] >> 8) & 0xFF);
            min = Math.Min(min, green);
            max = Math.Max(max, green);
        }
        Assert.True(max - min <= 4, $"Road banding detected: green ranged {min}..{max}.");
    }
}
