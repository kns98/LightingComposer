using LightingShowcase.CameraSystem;
using LightingShowcase.CommandLine;
using LightingShowcase.Math3D;
using LightingShowcase.Rendering;
using LightingShowcase.SceneGraph;
using Xunit;

namespace LightingShowcase.Composer.Tests;

public sealed class MovieRendererTests
{
    private static Scene TestScene(out int boxId)
    {
        Scene scene = new();
        scene.BeginGroup("box");
        scene.AddTriangle(new Vec3(0, 0, 0), new Vec3(1, 0, 0), new Vec3(0, 1, 0), new Material(new Vec3(1, 1, 1)));
        scene.EndGroup();
        boxId = scene.ObjectGroups[0].Id;
        return scene;
    }

    private static (IReadOnlyList<StudioFrame> Frames, MovieSettings Settings) TestTimeline(Scene scene, int boxId)
    {
        SceneCamera camera = scene.AddStudioCamera("Wide", new CameraDefinition
        {
            Position = new Vec3(4, 2, 0),
            Target = new Vec3(0, 1, 0)
        });
        scene.StudioShots.Add(new StudioShot("A", camera.Id, 2));
        scene.StudioShots.Add(new StudioShot("B", camera.Id, 2, StudioShotMove.Push, 0.5));
        MotionTrack track = scene.GetOrAddMotionTrack(boxId);
        track.AddKey(new MotionKeyframe(0, Vec3.Zero, Vec3.Zero, new Vec3(1, 1, 1)));
        track.AddKey(new MotionKeyframe(3, new Vec3(1, 0, 0), Vec3.Zero, Vec3.Zero));
        MovieSettings settings = new() { Fps = 12, Width = 32, Height = 24, OutputName = "take" };
        return (StudioTimeline.ResolveFrames(scene.StudioCameras, scene.StudioShots), settings);
    }

    [Fact]
    public void RenderTimeline_WritesPngsAndGifAndRestores()
    {
        string directory = Directory.CreateTempSubdirectory("movie-test").FullName;
        try
        {
            Scene scene = TestScene(out int boxId);
            (IReadOnlyList<StudioFrame> frames, MovieSettings settings) = TestTimeline(scene, boxId);
            int progressCalls = 0;
            RenderImage RenderStub(CameraDefinition view) => new(32, 24, new uint[32 * 24]);

            MovieRenderResult result = MovieRenderer.RenderTimeline(
                scene, frames, scene.MotionTracks, settings, directory,
                RenderStub,
                (done, total, _) => { progressCalls++; Assert.Equal(4, total); },
                CancellationToken.None);

            Assert.Equal(4, result.FrameCount);
            Assert.Equal(4, result.PngPaths.Count);
            Assert.EndsWith("take.gif", result.GifPath, StringComparison.Ordinal);
            foreach (string png in result.PngPaths)
                Assert.True(File.Exists(png));
            Assert.True(File.Exists(result.GifPath));
            Assert.Equal(4, progressCalls);
            Assert.Equal(Vec3.Zero, scene.GroupById(boxId)!.Position);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExportWritesOnlySelectedFormatAtConfiguredDimensions(bool gif)
    {
        using TemporaryOutput directory = new();
        Scene scene = TestScene(out int boxId);
        (IReadOnlyList<StudioFrame> frames, MovieSettings settings) = TestTimeline(scene, boxId);
        settings.Width = 65;
        settings.Height = 41;
        IReadOnlyList<StudioFrame> selectedFrames = gif ? frames : [frames[2]];
        int rendered = 0;

        MovieRenderResult result = MovieRenderer.RenderTimeline(
            scene, selectedFrames, scene.MotionTracks, settings, directory.Path,
            _ => new RenderImage(65, 41, Enumerable.Repeat(rendered++ % 2 == 0 ? 0xff0000ffu : 0xff00ff00u, 65 * 41).ToArray()),
            (_, _, _) => { }, CancellationToken.None, gif ? MovieOutput.Gif : MovieOutput.Png);

        string file = Assert.Single(Directory.GetFiles(directory.Path));
        using FileStream stream = File.OpenRead(file);
        if (gif)
        {
            Assert.Empty(result.PngPaths);
            Assert.Equal(file, result.GifPath);
            Assert.Equal(4, result.FrameCount);
            int decoded = 0;
            foreach (var frame in StbImageSharp.ImageResult.AnimatedGifFramesFromStream(stream, StbImageSharp.ColorComponents.RedGreenBlueAlpha))
            {
                Assert.Equal(65, frame.Width);
                Assert.Equal(41, frame.Height);
                Assert.Equal(decoded % 2 == 0 ? 255 : 0, frame.Data[0]);
                Assert.Equal(decoded % 2 == 0 ? 0 : 255, frame.Data[1]);
                decoded++;
            }
            Assert.Equal(4, decoded);
        }
        else
        {
            Assert.Null(result.GifPath);
            Assert.EndsWith("take.frame-0003.png", Assert.Single(result.PngPaths));
            var image = StbImageSharp.ImageResult.FromStream(stream, StbImageSharp.ColorComponents.RedGreenBlueAlpha);
            Assert.Equal(65, image.Width);
            Assert.Equal(41, image.Height);
            Assert.Equal(255, image.Data[0]);
        }
    }

    private sealed class TemporaryOutput : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("composer-export-").FullName;
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }

    [Fact]
    public void RenderTimeline_RestoresAfterCancel()
    {
        string directory = Directory.CreateTempSubdirectory("movie-cancel-test").FullName;
        try
        {
            Scene scene = TestScene(out int boxId);
            (IReadOnlyList<StudioFrame> frames, MovieSettings settings) = TestTimeline(scene, boxId);
            using CancellationTokenSource cts = new();
            RenderImage RenderStub(CameraDefinition view)
            {
                cts.Cancel();
                return new RenderImage(32, 24, new uint[32 * 24]);
            }

            Assert.Throws<OperationCanceledException>(() => MovieRenderer.RenderTimeline(
                scene, frames, scene.MotionTracks, settings, directory,
                RenderStub, (_, _, _) => { }, cts.Token));
            Assert.Equal(Vec3.Zero, scene.GroupById(boxId)!.Position);
            Assert.Empty(Directory.GetFiles(directory));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void RenderTimeline_RejectsEmptyTimeline()
    {
        Scene scene = TestScene(out _);
        Assert.Throws<ArgumentException>(() => MovieRenderer.RenderTimeline(
            scene, Array.Empty<StudioFrame>(), scene.MotionTracks, new MovieSettings(), ".",
            _ => new RenderImage(32, 24, new uint[32 * 24]), (_, _, _) => { }, CancellationToken.None));
    }

    [Fact]
    public void TimelineFlag_ParsesAndRejectsConflicts()
    {
        RenderRequest request = RenderRequest.FromCommandLine(CommandLineArguments.Parse(new[] { "--timeline", "scene.lscn" }));
        Assert.True(request.Timeline);
        Assert.Equal("scene.lscn", request.Input);

        Assert.Throws<ArgumentException>(() => RenderRequest.FromCommandLine(
            CommandLineArguments.Parse(new[] { "--timeline", "--frames", "5", "scene.lscn" })));
        Assert.Throws<ArgumentException>(() => RenderRequest.FromCommandLine(
            CommandLineArguments.Parse(new[] { "--timeline", "--fps=24", "scene.lscn" })));
        Assert.Throws<ArgumentException>(() => RenderRequest.FromCommandLine(
            CommandLineArguments.Parse(new[] { "--timeline", "--camera-position=1,2,3", "scene.lscn" })));
        Assert.Throws<ArgumentException>(() => RenderRequest.FromCommandLine(
            CommandLineArguments.Parse(new[] { "--timeline", "--output=movie.png", "scene.lscn" })));
    }
}
