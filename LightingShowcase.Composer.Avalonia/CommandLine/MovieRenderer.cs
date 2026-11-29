// -----------------------------------------------------------------------------
// File: LightingShowcase.Composer.Avalonia/CommandLine/MovieRenderer.cs
// Purpose: Shared timeline movie loop for headless and UI rendering.
//
// Poses each frame, renders through the injected backend callback, writes a
// selected PNG and GIF outputs, and always restores the authored scene
// transforms afterwards.
// -----------------------------------------------------------------------------
using System.Diagnostics;
using LightingShowcase.CameraSystem;
using LightingShowcase.Rendering;
using LightingShowcase.SceneGraph;

namespace LightingShowcase.CommandLine;

[Flags]
internal enum MovieOutput
{
    Png = 1,
    Gif = 2,
    PngAndGif = Png | Gif
}

internal sealed record MovieRenderResult(
    IReadOnlyList<string> PngPaths,
    string? GifPath,
    int FrameCount,
    IReadOnlyList<double> FrameTimes,
    string Details);

internal static class MovieRenderer
{
    /// <summary>Renders every timeline frame, posing the scene per frame and restoring it afterwards.</summary>
    public static MovieRenderResult RenderTimeline(
        Scene scene,
        IReadOnlyList<StudioFrame> frames,
        IReadOnlyList<MotionTrack> tracks,
        MovieSettings settings,
        string outputDirectory,
        Func<CameraDefinition, RenderImage> renderFrame,
        Action<int, int, double> progress,
        CancellationToken cancellationToken,
        MovieOutput output = MovieOutput.PngAndGif)
    {
        if (scene == null) throw new ArgumentNullException(nameof(scene));
        if (frames == null) throw new ArgumentNullException(nameof(frames));
        if (tracks == null) throw new ArgumentNullException(nameof(tracks));
        if (settings == null) throw new ArgumentNullException(nameof(settings));
        ArgumentNullException.ThrowIfNull(renderFrame);
        ArgumentNullException.ThrowIfNull(progress);
        if (frames.Count == 0) throw new ArgumentException("The timeline has no frames. Add a shot first.");
        if (!Enum.IsDefined(output)) throw new ArgumentOutOfRangeException(nameof(output));
        settings.Validate();
        Directory.CreateDirectory(outputDirectory);

        Dictionary<int, MotionPose> snapshot = StudioPosing.Capture(scene);
        try
        {
            List<string> pngPaths = new(frames.Count);
            List<double> frameTimes = new(frames.Count);
            bool writePng = output.HasFlag(MovieOutput.Png);
            string? gif = output.HasFlag(MovieOutput.Gif) ? Path.Combine(outputDirectory, $"{settings.OutputName}.gif") : null;
            if (gif != null)
                GifWriter.WriteTimeline(gif, settings.Width, settings.Height, settings.Fps, RenderFrames(), cancellationToken);
            else
                foreach (RenderImage _ in RenderFrames()) { }

            string details = $"{frames.Count} frame(s) at {settings.Width}x{settings.Height}, " +
                             $"avg={frameTimes.Average():0.0}ms min={frameTimes.Min():0.0}ms max={frameTimes.Max():0.0}ms, {settings.Fps} fps";
            return new MovieRenderResult(pngPaths, gif, frames.Count, frameTimes, details);

            IEnumerable<RenderImage> RenderFrames()
            {
                foreach (StudioFrame frame in frames)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    StudioPosing.ApplyPoses(scene, StudioTimeline.SamplePoses(tracks, frame.GlobalFrame));
                    scene.RebuildWorldGeometry();
                    Stopwatch timer = Stopwatch.StartNew();
                    RenderImage image = renderFrame(frame.Camera);
                    timer.Stop();
                    cancellationToken.ThrowIfCancellationRequested();
                    if (image.Width != settings.Width || image.Height != settings.Height)
                        throw new InvalidOperationException("The rendered frame dimensions differ from the export settings.");
                    if (writePng)
                    {
                        string png = Path.Combine(outputDirectory, $"{settings.OutputName}.frame-{frame.GlobalFrame + 1:0000}.png");
                        image.SavePng(png);
                        pngPaths.Add(png);
                    }
                    frameTimes.Add(timer.Elapsed.TotalMilliseconds);
                    progress(frameTimes.Count, frames.Count, timer.Elapsed.TotalMilliseconds);
                    yield return image;
                }
            }
        }
        finally
        {
            StudioPosing.ApplyPoses(scene, snapshot);
            scene.RebuildWorldGeometry();
        }
    }
}
