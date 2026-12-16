using LightingShowcase.Composer;
using LightingShowcase.Math3D;
using LightingShowcase.SceneGraph;
using Xunit;

namespace LightingShowcase.Composer.Tests;

public sealed class MotionManualTests
{
    private static Scene BoxScene()
    {
        Scene scene = new();
        Material material = new(new Vec3(0.5, 0.5, 0.5));
        scene.BeginGroup("Box");
        scene.Box(new Vec3(0, 0, 0), new Vec3(1, 1, 1), material);
        scene.EndGroup();
        return scene;
    }

    private static SceneObjectGroup BoxGroup(Scene scene) =>
        scene.ObjectGroups.SelectMany(g => g.SelfAndDescendants()).Single(g => g.Name == "Box");

    private static MotionPose PoseOf(SceneObjectGroup group) =>
        new(group.Position, group.Rotation, group.Scale);

    private static void Expand(Scene scene, string script, int fps)
    {
        scene.MotionScript = script;
        scene.MovieSettings.Fps = fps;
        scene.ExpandMotionScript();
    }

    private static void AssertVec3(Vec3 expected, Vec3 actual, int precision)
    {
        Assert.Equal(expected.X, actual.X, precision);
        Assert.Equal(expected.Y, actual.Y, precision);
        Assert.Equal(expected.Z, actual.Z, precision);
    }

    [Fact]
    public void Capture_FirstKeyCreatesFlatScript()
    {
        Scene scene = BoxScene();
        SceneObjectGroup group = BoxGroup(scene);
        ManualFlatScript flat = MotionScriptManual.Empty("Studio");
        MotionPose live = new(new Vec3(2, 0, 0), Vec3.Zero, new Vec3(1, 1, 1));

        MotionScriptManual.Capture(flat, group, PoseOf(group), 0.0, live, 12);
        string script = MotionScriptManual.Emit(scene, flat);

        Assert.Contains("prop Box \"Box\"", script);
        Assert.Contains("move Box to (2,0,0) at 0s", script);
        Expand(scene, script, 12);
        MotionTrack track = scene.MotionTracks.Single(t => t.ObjectId == group.Id);
        AssertVec3(new Vec3(2, 0, 0), track.Sample(0)!.Position, 9);
    }

    [Fact]
    public void Capture_TwoKeysChainAndInterpolate()
    {
        Scene scene = BoxScene();
        SceneObjectGroup group = BoxGroup(scene);
        MotionFlatScriptCapture(out ManualFlatScript flat, out string script, scene, group);

        Assert.Contains("from 0s to 1s", script);
        Expand(scene, script, 12);
        MotionTrack track = scene.MotionTracks.Single(t => t.ObjectId == group.Id);
        // Frame 12 is exactly t=1s: the captured pose. Frame 6 is the smooth midpoint.
        AssertVec3(new Vec3(2, 0, 0), track.Sample(12)!.Position, 6);
        AssertVec3(new Vec3(1, 0, 0), track.Sample(6)!.Position, 6);
        AssertVec3(new Vec3(0, Math.PI / 2.0, 0), track.Sample(12)!.Rotation, 6);
    }

    private static void MotionFlatScriptCapture(
        out ManualFlatScript flat, out string script, Scene scene, SceneObjectGroup group)
    {
        flat = MotionScriptManual.Empty("Studio");
        MotionPose rest = PoseOf(group);
        MotionScriptManual.Capture(flat, group, rest, 0.0, rest, 12);
        MotionPose moved = new(new Vec3(2, 0, 0), new Vec3(0, Math.PI / 2.0, 0), new Vec3(1, 1, 1));
        MotionScriptManual.Capture(flat, group, rest, 1.0, moved, 12);
        script = MotionScriptManual.Emit(scene, flat);
    }

    [Fact]
    public void Capture_MidSplitsWindow()
    {
        Scene scene = BoxScene();
        SceneObjectGroup group = BoxGroup(scene);
        MotionFlatScriptCapture(out ManualFlatScript flat, out _, scene, group);

        MotionPose rest = PoseOf(group);
        MotionScriptManual.Capture(flat, group, rest, 0.5, new MotionPose(new Vec3(9, 0, 0), Vec3.Zero, new Vec3(1, 1, 1)), 12);
        string script = MotionScriptManual.Emit(scene, flat);

        Assert.Contains("from 0s to 0.5s", script);
        Assert.Contains("from 0.5s to 1s", script);
        Assert.True(MotionScriptManual.TryRead(scene, script, out ManualFlatScript? reread, out _));
        Assert.Equal(3, MotionScriptManual.KeyInfos(reread!.Targets.Single()).Count);
    }

    [Fact]
    public void Delete_RechainsWindows()
    {
        Scene scene = BoxScene();
        SceneObjectGroup group = BoxGroup(scene);
        MotionFlatScriptCapture(out ManualFlatScript flat, out _, scene, group);
        MotionPose rest = PoseOf(group);
        MotionScriptManual.Capture(flat, group, rest, 0.5, rest, 12);
        string alias = flat.Targets.Single().Alias;

        Assert.True(MotionScriptManual.Delete(flat, alias, 0.5));
        Assert.False(MotionScriptManual.Delete(flat, alias, 0.5));
        string script = MotionScriptManual.Emit(scene, flat);

        Assert.Contains("from 0s to 1s", script);
        Assert.DoesNotContain("0.5s", script);
    }

    [Fact]
    public void KeyInfos_ReportsDegrees()
    {
        Scene scene = BoxScene();
        SceneObjectGroup group = BoxGroup(scene);
        MotionFlatScriptCapture(out ManualFlatScript flat, out string script, scene, group);

        Assert.True(MotionScriptManual.TryRead(scene, script, out ManualFlatScript? reread, out _));
        IReadOnlyList<ManualKeyInfo> keys = MotionScriptManual.KeyInfos(reread!.Targets.Single());

        Assert.Equal(2, keys.Count);
        AssertVec3(new Vec3(0, 90, 0), keys[1].RotationDegrees!.Value, 6);
    }

    [Fact]
    public void ReadFlat_RejectsSubroutines()
    {
        Scene scene = BoxScene();
        string script = """
            motion "T" duration 2s
            cast
              prop b "Box"
            end
            sub hop(prop: prop, start: time, end: time)
              move prop by (0,1,0) from start to end back
            end
            call hop(b, 0s, 1s)
            """;

        Assert.False(MotionScriptManual.TryRead(scene, script, out _, out string reason));
        Assert.Contains("subroutine", reason);
        MotionScriptException ex = Assert.Throws<MotionScriptException>(() => MotionScriptManual.ReadFlat(scene, script));
        Assert.Contains("Flatten", ex.Message);
    }

    [Fact]
    public void ReadFlat_RejectsByLayers()
    {
        Scene scene = BoxScene();
        string script = """
            motion "T" duration 2s
            cast
              prop b "Box"
            end
            move b by (0,1,0) from 0s to 1s
            """;

        Assert.False(MotionScriptManual.TryRead(scene, script, out _, out string reason));
        Assert.Contains("'by'", reason);
    }

    [Fact]
    public void PruneMissingGroups_DropsRenamedCast()
    {
        Scene scene = BoxScene();
        SceneObjectGroup group = BoxGroup(scene);
        ManualFlatScript flat = MotionScriptManual.Empty("Studio");
        MotionScriptManual.Capture(flat, group, PoseOf(group), 0.0, PoseOf(group), 12);

        group.Name = "Box renamed";
        Assert.Equal(1, MotionScriptManual.PruneMissingGroups(flat, scene));
        Assert.Empty(flat.Targets);
    }

    [Fact]
    public void Flatten_SimplifiesDenseTracks()
    {
        Scene scene = BoxScene();
        Expand(scene, """
            motion "T" duration 2s
            cast
              prop b "Box"
            end
            move b to (2,0,0) from 0s to 2s
            move b by (0,1,0) from 0.5s to 1.5s back
            """, 12);
        MotionTrack dense = scene.MotionTracks.Single();
        Assert.Equal(24, dense.Keys.Count);
        List<MotionPose?> before = Enumerable.Range(0, 24).Select(dense.Sample).ToList();

        string flat = MotionScriptManual.FlattenTracks(scene, 12);

        Assert.True(MotionScriptManual.TryRead(scene, flat, out ManualFlatScript? reread, out string reason), reason);
        Assert.True(MotionScriptManual.KeyInfos(reread!.Targets.Single()).Count < 24);
        Expand(scene, flat, 12);
        MotionTrack after = scene.MotionTracks.Single();
        for (int frame = 0; frame < 24; frame++)
        {
            AssertVec3(before[frame]!.Position, after.Sample(frame)!.Position, 1);
            AssertVec3(before[frame]!.Rotation, after.Sample(frame)!.Rotation, 3);
        }
    }

    [Fact]
    public void Flatten_RejectsEmptyTracks()
    {
        Scene scene = BoxScene();
        Assert.Throws<InvalidOperationException>(() => MotionScriptManual.FlattenTracks(scene, 12));
    }

    [Fact]
    public void Session_CaptureDeleteRoundTrip()
    {
        using ComposerSceneSession session = new();
        int cube = session.InsertPrimitive("Cube");
        Assert.Contains(session.GetMotionObjects(), entry => entry.Id == cube);
        Dictionary<int, MotionPose> rest = session.CaptureStudioPoses();

        (string script0, _, _, _) = session.CaptureManualKey(cube, 0.0, rest);
        Assert.Contains("cast", script0);
        Assert.True(session.UpdateTransformTarget(cube, new Vec3(2, 0, 0), Vec3.Zero, new Vec3(1, 1, 1)));
        (string script1, int tracks, _, _) = session.CaptureManualKey(cube, 1.0, rest);

        Assert.Equal(1, tracks);
        Assert.Contains("from 0s to 1s", script1);
        (bool flat, string? reason, _, IReadOnlyList<ManualKeyInfo> keys) = session.GetManualKeys(cube);
        Assert.True(flat, reason);
        Assert.Equal(2, keys.Count);
        MotionTrack track = session.GetStudioState().Tracks.Single(t => t.ObjectId == cube);
        AssertVec3(new Vec3(2, 0, 0), track.Sample(12)!.Position, 6);

        (string script2, _, _) = session.DeleteManualKey(cube, 1.0, rest);
        Assert.DoesNotContain("from 0s to 1s", script2);
        // The remaining t=0 anchor equals the rest pose, so it elides from the script.
        Assert.Empty(session.GetManualKeys(cube).Keys);
    }

    [Fact]
    public void Session_FlattenEmptyThrows()
    {
        using ComposerSceneSession session = new();
        session.InsertPrimitive("Cube");
        Assert.Throws<InvalidOperationException>(() => session.FlattenMotionScript());
    }

    [Fact]
    public void ExpandWithRest_IgnoresScrubPose()
    {
        Scene scene = BoxScene();
        SceneObjectGroup group = BoxGroup(scene);
        MotionPose rest = PoseOf(group);
        ManualFlatScript flat = MotionScriptManual.Empty("Studio");
        MotionScriptManual.Capture(flat, group, rest, 0.0, rest, 12);
        MotionScriptManual.Capture(flat, group, rest, 1.0,
            new MotionPose(new Vec3(2, 0, 0), Vec3.Zero, new Vec3(1, 1, 1)), 12);
        string script = MotionScriptManual.Emit(scene, flat);
        scene.MotionScript = script;
        scene.MovieSettings.Fps = 12;

        // Simulate a scrub pose: the live transform no longer matches the rest.
        group.Position = new Vec3(5, 0, 0);
        Dictionary<int, MotionPose> restPoses = new() { [group.Id] = rest };
        scene.ExpandMotionScriptWithRest(restPoses);

        MotionTrack track = scene.MotionTracks.Single(t => t.ObjectId == group.Id);
        AssertVec3(Vec3.Zero, track.Sample(0)!.Position, 9);
        AssertVec3(new Vec3(2, 0, 0), track.Sample(12)!.Position, 6);
        AssertVec3(new Vec3(5, 0, 0), group.Position, 9);
    }
}
