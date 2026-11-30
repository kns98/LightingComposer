using LightingShowcase.Math3D;
using LightingShowcase.SceneGraph;
using Xunit;

namespace LightingShowcase.Composer.Tests;

public sealed class ExerciseTests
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

    private static Scene LoadCircuit()
    {
        Scene scene = new();
        BinarySceneFile.LoadIntoScene(scene, FindRepoFile("models", "Exercise", "Exercise.lscene"));
        scene.RebuildWorldGeometry(buildAccelerationStructure: false);
        return scene;
    }

    private static Vec3 SegmentEnd(MotionPose pose, double sign)
    {
        Vec3 dir = TransformConverter.RotateEuler(new Vec3(0, 1, 0), pose.Rotation);
        return pose.Position + dir * (sign * pose.Scale.Y / 2.0);
    }

    private static Vec3 World(MotionPose root, Vec3 local) =>
        root.Position + TransformConverter.RotateEuler(local, root.Rotation);

    private static (Vec3 A, Vec3 B) SegmentEndsWorld(SceneObjectGroup root, MotionPose rootPose,
        IReadOnlyDictionary<int, MotionPose> poses, string part)
    {
        SceneObjectGroup group = root.Children.Single(g => g.Name == part);
        MotionPose local = poses[group.Id];
        return (World(rootPose, SegmentEnd(local, +1)), World(rootPose, SegmentEnd(local, -1)));
    }

    [Fact]
    public void Exercise_HasTimelineAndScript()
    {
        Scene scene = LoadCircuit();

        Assert.Contains("sub armsup(", scene.MotionScript);
        Assert.Contains("sub tpose(", scene.MotionScript);
        Assert.Contains("sub squat(", scene.MotionScript);
        Assert.Contains("sub lunge(", scene.MotionScript);
        Assert.Contains("sub jack(", scene.MotionScript);
        Assert.Equal(240, scene.StudioShots.Sum(static s => s.FrameCount));
        Assert.Equal(12, scene.MovieSettings.Fps);
        Assert.Equal("exercise", scene.MovieSettings.OutputName);
        Assert.Equal(13, scene.MotionTracks.Count);
    }

    [Fact]
    public void Exercise_LimbsStayConnected()
    {
        Scene scene = LoadCircuit();
        SceneObjectGroup root = scene.ObjectGroups.SelectMany(static g => g.SelfAndDescendants()).Single(g => g.Name == "Athlete");
        string[][] chains =
        {
            new[] { "Near thigh", "Near shin" },
            new[] { "Far thigh", "Far shin" },
            new[] { "Near upper arm", "Near forearm" },
            new[] { "Far upper arm", "Far forearm" }
        };

        foreach (int frame in new[] { 48, 90, 120, 150, 198 })
        {
            IReadOnlyDictionary<int, MotionPose> poses = StudioTimeline.SamplePoses(scene.MotionTracks, frame);
            foreach (string[] chain in chains)
            {
                SceneObjectGroup parent = root.Children.Single(g => g.Name == chain[0]);
                SceneObjectGroup child = root.Children.Single(g => g.Name == chain[1]);
                double gap = (SegmentEnd(poses[parent.Id], +1) - SegmentEnd(poses[child.Id], -1)).Length();
                Assert.True(gap < 1e-6, $"{chain[0]}/{chain[1]} gap {gap} at frame {frame}.");
            }
        }
    }

    [Fact]
    public void Exercise_MovesHitTheirMarks()
    {
        Scene scene = LoadCircuit();
        SceneObjectGroup root = scene.ObjectGroups.SelectMany(static g => g.SelfAndDescendants()).Single(g => g.Name == "Athlete");

        // Arms up: wrists high above the head.
        {
            IReadOnlyDictionary<int, MotionPose> poses = StudioTimeline.SamplePoses(scene.MotionTracks, 66);
            MotionPose rootPose = poses[root.Id];
            foreach (string part in new[] { "Near forearm", "Far forearm" })
            {
                (Vec3 a, Vec3 b) = SegmentEndsWorld(root, rootPose, poses, part);
                double wrist = Math.Max(a.Y, b.Y);
                Assert.True(wrist > 2.2, $"{part} wrist {wrist} at frame 66.");
            }
        }

        // T-pose: wrists out level with the shoulders.
        {
            IReadOnlyDictionary<int, MotionPose> poses = StudioTimeline.SamplePoses(scene.MotionTracks, 102);
            MotionPose rootPose = poses[root.Id];
            (Vec3 a, Vec3 b) = SegmentEndsWorld(root, rootPose, poses, "Near forearm");
            Assert.True(Math.Abs(a.Y - b.Y) < 0.05, "T-pose arm should be level.");
            Assert.True(Math.Max(Math.Abs(a.Z), Math.Abs(b.Z)) > 0.8, "T-pose wrist should reach sideways.");
        }

        // Squat and lunge: soles on the mat (boot center line ~0.12, sole ~0.03).
        CheckSoles(scene, root, frame: 132, low: 0.08, high: 0.17, "squat");
        CheckSoles(scene, root, frame: 168, low: 0.05, high: 0.17, "lunge");

        // Jumping jack peak: airborne with arms in a V.
        {
            IReadOnlyDictionary<int, MotionPose> poses = StudioTimeline.SamplePoses(scene.MotionTracks, 198);
            MotionPose rootPose = poses[root.Id];
            Assert.True(rootPose.Position.Y > 0.2, $"Jack root {rootPose.Position.Y}.");
            foreach (string part in new[] { "Near forearm", "Far forearm" })
            {
                (Vec3 a, Vec3 b) = SegmentEndsWorld(root, rootPose, poses, part);
                double wrist = Math.Max(a.Y, b.Y);
                Assert.True(wrist > 1.9, $"{part} wrist {wrist} at frame 198.");
            }
        }
    }

    private static void CheckSoles(Scene scene, SceneObjectGroup root, int frame, double low, double high, string move)
    {
        IReadOnlyDictionary<int, MotionPose> poses = StudioTimeline.SamplePoses(scene.MotionTracks, frame);
        MotionPose rootPose = poses[root.Id];
        foreach (string part in new[] { "Near boot", "Far boot" })
        {
            (Vec3 a, Vec3 b) = SegmentEndsWorld(root, rootPose, poses, part);
            double sole = Math.Min(a.Y, b.Y);
            Assert.True(sole > low && sole < high, $"{move} {part} sole {sole} at frame {frame}.");
        }
    }
}
