using LightingShowcase.CameraSystem;
using LightingShowcase.Composer;
using LightingShowcase.Math3D;
using LightingShowcase.SceneGraph;
using Xunit;

namespace LightingShowcase.Composer.Tests;

public sealed class RigAnimateTests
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

    private static Scene LegRigScene()
    {
        Scene scene = new();
        Material material = new(new Vec3(0.5, 0.5, 0.5));
        scene.BeginGroup("Rig");
        scene.Box(new Vec3(-0.1, 1, -0.1), new Vec3(0.1, 1.9, 0.1), material);
        foreach (string part in new[] { "Near thigh", "Near shin", "Near boot" })
        {
            scene.BeginGroup(part);
            scene.Box(new Vec3(0, -0.5, 0), new Vec3(0.01, 0.5, 0.01), material);
            scene.EndGroup();
        }
        SceneObjectGroup rig = scene.EndGroup();
        SceneObjectGroup thigh = rig.Children.Single(g => g.Name == "Near thigh");
        SceneObjectGroup shin = rig.Children.Single(g => g.Name == "Near shin");
        SceneObjectGroup boot = rig.Children.Single(g => g.Name == "Near boot");
        thigh.Position = new Vec3(0, 0.86, 0.18);
        thigh.Rotation = new Vec3(0, 0, Math.PI);
        thigh.Scale = new Vec3(1, 0.48, 1);
        shin.Position = new Vec3(0, 0.385, 0.18);
        shin.Rotation = new Vec3(0, 0, Math.PI);
        shin.Scale = new Vec3(1, 0.47, 1);
        boot.Position = new Vec3(0.05, 0.122, 0.18);
        boot.Rotation = new Vec3(0, 0, -Math.PI / 2.0);
        boot.Scale = new Vec3(1, 0.3, 1);
        return scene;
    }

    private static SceneObjectGroup RigRoot(Scene scene) =>
        scene.ObjectGroups.SelectMany(g => g.SelfAndDescendants()).Single(g => g.Name == "Rig");

    private static MotionPose PoseOf(SceneObjectGroup group) =>
        new(group.Position, group.Rotation, group.Scale);

    private static void AssertVec3(Vec3 expected, Vec3 actual, int precision)
    {
        Assert.Equal(expected.X, actual.X, precision);
        Assert.Equal(expected.Y, actual.Y, precision);
        Assert.Equal(expected.Z, actual.Z, precision);
    }

    private static Vec3 SegmentEnd(MotionPose pose, double sign)
    {
        Vec3 dir = TransformConverter.RotateEuler(new Vec3(0, 1, 0), pose.Rotation);
        return pose.Position + dir * (sign * pose.Scale.Y / 2.0);
    }

    [Fact]
    public void Rig_DetectsMembers()
    {
        Scene scene = LegRigScene();
        SceneObjectGroup rig = RigRoot(scene);

        Assert.True(MotionRig.IsRig(rig));
        Assert.False(MotionRig.IsRig(rig.Children.Single(g => g.Name == "Near thigh")));
        Assert.Equal("near.thigh", MotionRig.SlotOf("Near thigh"));
        Assert.Equal("near.upperarm", MotionRig.SlotOf("Near Upper Arm"));
        Assert.Null(MotionRig.SlotOf("Rig"));
        Assert.Equal(
            new[] { "root", "near.thigh", "near.shin", "near.boot" },
            MotionRig.EnumerateJoints(rig).Select(joint => joint.JointPath));
        Assert.NotNull(MotionRig.TryFindMember(rig, new[] { "r", "near", "thigh" }));
        Assert.Null(MotionRig.TryFindMember(rig, new[] { "r", "far", "thigh" }));
    }

    [Fact]
    public void RigPose_RoundTripsWithMarkers()
    {
        Scene scene = LegRigScene();
        SceneObjectGroup rig = RigRoot(scene);
        ManualFlatScript flat = MotionScriptManual.Empty("Studio");
        List<MotionScriptManual.RigPoseInput> rest = RestInputs(rig);
        MotionScriptManual.CaptureRigPose(flat, "r", "Rig", rest, 0.0, 12, "Stand");
        List<MotionScriptManual.RigPoseInput> lifted = RestInputs(rig);
        lifted[1] = lifted[1] with { Live = new MotionPose(lifted[1].Live.Position, new Vec3(0, 0, Math.PI / 2.0), lifted[1].Live.Scale) };
        MotionScriptManual.CaptureRigPose(flat, "r", "Rig", lifted, 1.0, 12, "Lift \"quad\"");

        string script = MotionScriptManual.EmitPoses(scene, flat);

        Assert.Contains("rig r \"Rig\"", script);
        Assert.Contains("rotate r.near.thigh", script);
        Assert.Contains("# @pose t=1 name=\"Lift \\\"quad\\\"\"", script);
        Assert.DoesNotContain("scale r.", script);
        Assert.True(RigPoseTrack.TryRead(scene, script, "Rig", out RigPoseTrack? track, out string error), error);
        Assert.Equal("r", track!.Alias);
        Assert.Equal(2, track.Keys.Count);
        Assert.Equal("Stand", track.Keys[0].Name);
        Assert.Equal("Lift \"quad\"", track.Keys[1].Name);
        Assert.Equal(Math.PI / 2.0, track.Keys[1].Joints["near.thigh"].RotationRadians!.Value.Z, 9);
    }

    [Fact]
    public void RigPose_DerivesTimesWithoutMarkers()
    {
        Scene scene = LegRigScene();
        SceneObjectGroup rig = RigRoot(scene);
        ManualFlatScript flat = MotionScriptManual.Empty("Studio");
        MotionScriptManual.CaptureRigPose(flat, "r", "Rig", RestInputs(rig), 0.0, 12, null);
        List<MotionScriptManual.RigPoseInput> lifted = RestInputs(rig);
        lifted[1] = lifted[1] with { Live = new MotionPose(lifted[1].Live.Position, new Vec3(0, 0, 0), lifted[1].Live.Scale) };
        MotionScriptManual.CaptureRigPose(flat, "r", "Rig", lifted, 2.0, 12, null);
        string script = string.Join('\n',
            MotionScriptManual.EmitPoses(scene, flat).Split('\n').Where(line => !line.TrimStart().StartsWith("# @pose")));

        Assert.True(RigPoseTrack.TryRead(scene, script, "Rig", out RigPoseTrack? track, out string error), error);
        Assert.Equal(new[] { 0.0, 2.0 }, track!.Keys.Select(key => key.TimeSeconds).ToArray());
        Assert.All(track.Keys, key => Assert.Null(key.Name));
    }

    [Fact]
    public void RigPose_RejectsSubroutines()
    {
        Scene scene = LegRigScene();
        string script = """
            motion "T" duration 2s
            cast
              rig r "Rig"
            end
            sub lift(rig: rig, start: time, end: time)
              rotate rig.near.thigh to (0,0,90deg) from start to end
            end
            call lift(r, 0s, 1s)
            """;

        Assert.False(RigPoseTrack.TryRead(scene, script, "Rig", out _, out string error));
        Assert.Contains("Flatten", error);
    }

    [Fact]
    public void RigPose_RejectsPropCast()
    {
        Scene scene = LegRigScene();
        string script = """
            motion "T" duration 2s
            cast
              prop r "Rig"
            end
            move r to (1,0,0) from 0s to 1s
            """;

        Assert.False(RigPoseTrack.TryRead(scene, script, "Rig", out _, out string error));
        Assert.Contains("plain props", error);
    }

    private static List<MotionScriptManual.RigPoseInput> RestInputs(SceneObjectGroup rig)
    {
        List<MotionScriptManual.RigPoseInput> inputs = new()
        {
            new MotionScriptManual.RigPoseInput("root", rig.Name, PoseOf(rig), PoseOf(rig))
        };
        foreach (MotionRig.Joint joint in MotionRig.EnumerateJoints(rig).Where(joint => joint.JointPath != "root"))
            inputs.Add(new MotionScriptManual.RigPoseInput(joint.JointPath, joint.Group.Name, PoseOf(joint.Group), PoseOf(joint.Group)));
        return inputs;
    }

    [Fact]
    public void FlattenRig_KeepsRigCastAndRotations()
    {
        Scene scene = LegRigScene();
        scene.MotionScript = """
            motion "T" duration 2s
            cast
              rig r "Rig"
            end
            sub lift(rig: rig, start: time, end: time)
              rotate rig.near.thigh by (0,0,-30deg) from start to end back
            end
            call lift(r, 0s, 1s)
            call lift(r, 1s, 2s)
            """;
        scene.MovieSettings.Fps = 12;
        scene.ExpandMotionScript();

        string flat = MotionScriptManual.FlattenTracks(scene, 12);

        Assert.Contains("rig r \"Rig\"", flat);
        Assert.Contains("rotate r.near.thigh", flat);
        Assert.DoesNotContain("move r.near.thigh", flat);
        Assert.DoesNotContain("scale r.near", flat);
        scene.MotionScript = flat;
        scene.ExpandMotionScript();
        SceneObjectGroup rig = RigRoot(scene);
        SceneObjectGroup thigh = rig.Children.Single(g => g.Name == "Near thigh");
        SceneObjectGroup shin = rig.Children.Single(g => g.Name == "Near shin");
        foreach (int frame in new[] { 0, 6, 12, 18 })
        {
            IReadOnlyDictionary<int, MotionPose> poses = StudioTimeline.SamplePoses(scene.MotionTracks, frame);
            double gap = (SegmentEnd(poses[thigh.Id], +1) - SegmentEnd(poses[shin.Id], -1)).Length();
            Assert.True(gap < 1e-6, $"gap {gap} at frame {frame}");
        }
    }

    [Fact]
    public void FlattenExercise_StaysConnected()
    {
        Scene scene = new();
        BinarySceneFile.LoadIntoScene(scene, FindRepoFile("models", "Exercise", "Exercise.lscene"));
        List<MotionPose?> before = Enumerable.Range(0, 240)
            .Select(frame => StudioTimeline.SamplePoses(scene.MotionTracks, frame)[RigRootId(scene)])
            .ToList();

        string flat = MotionScriptManual.FlattenTracks(scene, 12);

        Assert.Contains("rig athlete \"Athlete\"", flat);
        Assert.Contains("# @pose t=", flat);
        Assert.DoesNotContain("move athlete.near.thigh", flat);
        Assert.True(RigPoseTrack.TryRead(scene, flat, "Athlete", out RigPoseTrack? track, out string error), error);
        Assert.NotEmpty(track!.Keys);
        scene.MotionScript = flat;
        scene.ExpandMotionScript();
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
            Assert.Equal(before[frame]!.Position.X, poses[root.Id].Position.X, 1);
            Assert.Equal(before[frame]!.Position.Y, poses[root.Id].Position.Y, 1);
        }
    }

    private static int RigRootId(Scene scene) =>
        scene.ObjectGroups.SelectMany(static g => g.SelfAndDescendants()).Single(g => g.Name == "Athlete").Id;

    private static int BuildLegRig(ComposerSceneSession session)
    {
        int thigh = session.InsertPrimitive("Cube");
        Assert.True(session.RenameObject(thigh, "Near thigh"));
        int shin = session.InsertPrimitive("Cube");
        Assert.True(session.RenameObject(shin, "Near shin"));
        int boot = session.InsertPrimitive("Cube");
        Assert.True(session.RenameObject(boot, "Near boot"));
        int? rig = session.GroupObjects(new[] { thigh, shin, boot }, "Rig");
        Assert.True(rig.HasValue);
        Vec3 one = new(1, 1, 1);
        Assert.True(session.UpdateTransformTarget(thigh, new Vec3(0, 0.86, 0.18), new Vec3(0, 0, Math.PI), new Vec3(1, 0.48, 1)));
        Assert.True(session.UpdateTransformTarget(shin, new Vec3(0, 0.385, 0.18), new Vec3(0, 0, Math.PI), new Vec3(1, 0.47, 1)));
        Assert.True(session.UpdateTransformTarget(boot, new Vec3(0.05, 0.122, 0.18), new Vec3(0, 0, -Math.PI / 2.0), new Vec3(1, 0.3, 1)));
        Assert.True(session.UpdateTransformTarget(rig.Value, Vec3.Zero, Vec3.Zero, one));
        return rig.Value;
    }

    [Fact]
    public void Session_RigPoseRoundTrip()
    {
        using ComposerSceneSession session = new();
        int rig = BuildLegRig(session);
        Assert.True(session.IsRigGroup(rig));
        Assert.Equal(4, session.GetRigJoints(rig).Count);
        Dictionary<int, MotionPose> rest = session.CaptureStudioPoses();
        Dictionary<string, MotionPose> restPose = session.GetRigJoints(rig)
            .ToDictionary(joint => joint.JointPath, joint => rest[joint.GroupId]);

        (string _, int _, int _, int _) = session.SetRigPoseKey(rig, 0.0, "Stand", restPose, rest);
        Dictionary<string, MotionPose> lifted = new(restPose)
        {
            ["root"] = new MotionPose(new Vec3(0, 0.5, 0), restPose["root"].Rotation, restPose["root"].Scale),
            ["near.thigh"] = new MotionPose(restPose["near.thigh"].Position, new Vec3(0, 0, Math.PI / 2.0), restPose["near.thigh"].Scale)
        };
        (string script, int tracks, _, _) = session.SetRigPoseKey(rig, 1.0, "Lift", lifted, rest);

        Assert.Equal(4, tracks);
        Assert.Contains("# @pose t=1 name=\"Lift\"", script);
        (RigPoseTrack? track, string? error) = session.GetRigPoseTrack(rig);
        Assert.Null(error);
        Assert.Equal(2, track!.Keys.Count);
        (string _, int _, int _) = session.DeleteRigPoseKey(rig, 1.0, rest);
        Assert.Empty(session.GetRigPoseTrack(rig).Track!.Keys);

        MotionScriptException guard = Assert.Throws<MotionScriptException>(() =>
            session.CaptureManualKey(session.GetRigJoints(rig)[1].GroupId, 0.0, rest));
        Assert.Contains("Animate", guard.Message);
    }

    [Fact]
    public void FollowDrag_PullsFollowersFromLive()
    {
        Scene scene = LegRigScene();
        SceneObjectGroup rig = RigRoot(scene);
        SceneObjectGroup thigh = rig.Children.Single(g => g.Name == "Near thigh");
        SceneObjectGroup shin = rig.Children.Single(g => g.Name == "Near shin");
        Dictionary<int, MotionPose> rest = StudioPosing.Capture(scene);
        thigh.Rotation = new Vec3(0, 0, Math.PI / 2.0);

        int moved = MotionFk.FollowDrag(scene, new[] { thigh.Id },
            new Dictionary<int, IReadOnlyDictionary<int, MotionPose>> { [rig.Id] = rest });

        Assert.Equal(3, moved);
        MotionPose solvedThigh = PoseOf(thigh);
        MotionPose solvedShin = PoseOf(shin);
        double gap = (SegmentEnd(solvedThigh, +1) - SegmentEnd(solvedShin, -1)).Length();
        Assert.True(gap < 1e-9, $"gap {gap}");
        Vec3 hip = SegmentEnd(solvedThigh, -1);
        Assert.Equal(0.0, hip.X, 9);
        Assert.Equal(1.1, hip.Y, 9);
        Assert.Equal(0.18, hip.Z, 9);
    }

    [Fact]
    public void FollowDrag_IgnoresProps()
    {
        Scene scene = LegRigScene();
        SceneObjectGroup rig = RigRoot(scene);
        Dictionary<int, MotionPose> rest = StudioPosing.Capture(scene);
        var restByRig = new Dictionary<int, IReadOnlyDictionary<int, MotionPose>> { [rig.Id] = rest };

        Assert.Equal(0, MotionFk.FollowDrag(scene, new[] { -99 }, restByRig));
        Assert.Empty(MotionFk.ChainGroups(scene, new[] { -99 }));
        Assert.Equal(3, MotionFk.ChainGroups(scene,
            new[] { rig.Children.Single(g => g.Name == "Near shin").Id }).Count);
    }

    [Fact]
    public void FollowDrag_RootCarriesChains()
    {
        Scene scene = LegRigScene();
        SceneObjectGroup rig = RigRoot(scene);
        SceneObjectGroup thigh = rig.Children.Single(g => g.Name == "Near thigh");
        SceneObjectGroup shin = rig.Children.Single(g => g.Name == "Near shin");
        Dictionary<int, MotionPose> rest = StudioPosing.Capture(scene);
        var restByRig = new Dictionary<int, IReadOnlyDictionary<int, MotionPose>> { [rig.Id] = rest };
        rig.Position = new Vec3(2, 0, 0);

        int moved = MotionFk.FollowDrag(scene, new[] { rig.Id }, restByRig);

        Assert.Equal(3, moved);
        Assert.Equal(rest[thigh.Id].Position.X + 2.0, thigh.Position.X, 9);
        Assert.Equal(rest[shin.Id].Position.X + 2.0, shin.Position.X, 9);
        double gap = (SegmentEnd(PoseOf(thigh), +1) - SegmentEnd(PoseOf(shin), -1)).Length();
        Assert.True(gap < 1e-9, $"gap {gap}");
    }

    [Fact]
    public void Session_FollowRigDragKeepsChainConnected()
    {
        using ComposerSceneSession session = new();
        int rig = BuildLegRig(session);
        IReadOnlyList<RigJointInfo> joints = session.GetRigJoints(rig);
        int thigh = joints.Single(joint => joint.JointPath == "near.thigh").GroupId;
        int shin = joints.Single(joint => joint.JointPath == "near.shin").GroupId;
        Dictionary<int, MotionPose> rest = session.CaptureStudioPoses();
        Assert.True(session.UpdateTransformTarget(thigh, rest[thigh].Position, new Vec3(0, 0, Math.PI / 2.0), rest[thigh].Scale));

        int moved = session.FollowRigDrag(new[] { thigh },
            new Dictionary<int, IReadOnlyDictionary<int, MotionPose>> { [rig] = rest });
        session.FinishRigDragPose();

        Assert.Equal(3, moved);
        Assert.Equal(3, session.CaptureRigChainPoses(new[] { thigh }).Count);
        MotionPose solvedThigh = session.GetGroupPose(thigh)!;
        MotionPose solvedShin = session.GetGroupPose(shin)!;
        double gap = (SegmentEnd(solvedThigh, +1) - SegmentEnd(solvedShin, -1)).Length();
        Assert.True(gap < 1e-9, $"gap {gap}");
        Assert.Equal(rig, session.TryGetEnclosingRigRoot(thigh));
        Assert.Equal(rig, session.TryGetEnclosingRigRoot(rig));
        Assert.Null(session.TryGetEnclosingRigRoot(-99));
    }

    [Fact]
    public void FollowDrag_RootYawSwingsHips()
    {
        Scene scene = LegRigScene();
        SceneObjectGroup rig = RigRoot(scene);
        SceneObjectGroup thigh = rig.Children.Single(g => g.Name == "Near thigh");
        SceneObjectGroup shin = rig.Children.Single(g => g.Name == "Near shin");
        Dictionary<int, MotionPose> rest = StudioPosing.Capture(scene);
        var restByRig = new Dictionary<int, IReadOnlyDictionary<int, MotionPose>> { [rig.Id] = rest };
        rig.Rotation = new Vec3(0, Math.PI / 2.0, 0);

        int moved = MotionFk.FollowDrag(scene, new[] { rig.Id }, restByRig);

        Assert.Equal(3, moved);
        Vec3 hip = SegmentEnd(PoseOf(thigh), -1);
        Assert.Equal(0.18, hip.X, 6);
        Assert.Equal(1.1, hip.Y, 6);
        Assert.Equal(0.0, hip.Z, 6);
        double gap = (SegmentEnd(PoseOf(thigh), +1) - SegmentEnd(PoseOf(shin), -1)).Length();
        Assert.True(gap < 1e-9, $"gap {gap}");
    }

    [Fact]
    public void Session_JointDotsAreAllPickable()
    {
        using ComposerSceneSession session = new();
        int rig = BuildLegRig(session);
        IReadOnlyList<RigJointInfo> joints = session.GetRigJoints(rig);
        int shin = joints.Single(joint => joint.JointPath == "near.shin").GroupId;
        int boot = joints.Single(joint => joint.JointPath == "near.boot").GroupId;
        // Spread the chunky test cubes so no two dots overlap on screen.
        Assert.True(session.UpdateTransformTarget(shin, new Vec3(2, 0.385, 0.18), new Vec3(0, 0, Math.PI), new Vec3(1, 0.47, 1)));
        Assert.True(session.UpdateTransformTarget(boot, new Vec3(8, 0.122, 0.18), new Vec3(0, 0, -Math.PI / 2.0), new Vec3(1, 0.3, 1)));
        session.SetSelectedObject(null);
        session.SetRigAnimateOpen(rig, true);
        int[] jointIds = joints.Select(joint => joint.GroupId).ToArray();
        CameraDefinition camera = new() { Position = new Vec3(4, 1.0, -12), Target = new Vec3(4, 0.9, 0) };
        HashSet<int> picked = new();
        for (int iy = 0; iy < 60; iy++)
        {
            for (int ix = 0; ix < 80; ix++)
            {
                int? hit = session.PickRigJointDot(camera, (ix + 0.5) / 80.0, (iy + 0.5) / 60.0, 640, 480);
                if (hit.HasValue)
                    picked.Add(hit.Value);
            }
        }
        Assert.Equal(jointIds.OrderBy(id => id), picked.OrderBy(id => id));
    }

    [Fact]
    public void Session_JointGizmosTrackOpenWindows()
    {
        using ComposerSceneSession session = new();
        int rig = BuildLegRig(session);
        Assert.Empty(session.GetRigJointGizmos());

        session.SetRigAnimateOpen(rig, true);
        session.SetRigAnimateOpen(999, true);
        IReadOnlyList<RigJointGizmo> gizmos = session.GetRigJointGizmos();

        Assert.Equal(4, gizmos.Count);
        Assert.Single(gizmos, gizmo => gizmo.IsRoot && gizmo.GroupId == rig);
        Assert.Equal(3, gizmos.Count(gizmo => !gizmo.IsRoot));
        foreach (RigJointGizmo gizmo in gizmos)
        {
            Assert.True(double.IsFinite(gizmo.Bounds.Min.X + gizmo.Bounds.Max.X));
            Assert.True(gizmo.Bounds.Min.X < gizmo.Bounds.Max.X ||
                gizmo.Bounds.Min.Y < gizmo.Bounds.Max.Y ||
                gizmo.Bounds.Min.Z < gizmo.Bounds.Max.Z);
        }

        session.SetRigAnimateOpen(rig, false);
        Assert.Empty(session.GetRigJointGizmos());
    }

    [Fact]
    public void Session_JointGizmosFollowNestedRoot()
    {
        using ComposerSceneSession session = new();
        int rig = BuildLegRig(session);
        session.SetRigAnimateOpen(rig, true);
        IReadOnlyList<RigJointInfo> joints = session.GetRigJoints(rig);
        int thigh = joints.Single(joint => joint.JointPath == "near.thigh").GroupId;
        Vec3 before = Center(session.GetRigJointGizmos().Single(gizmo => gizmo.GroupId == thigh).Bounds);

        Assert.True(session.UpdateTransformTarget(rig, new Vec3(5, 0, 0), Vec3.Zero, new Vec3(1, 1, 1)));
        Vec3 after = Center(session.GetRigJointGizmos().Single(gizmo => gizmo.GroupId == thigh).Bounds);

        Assert.Equal(5.0, after.X - before.X, 3);
        Assert.Equal(0.0, after.Y - before.Y, 3);
    }

    private static Vec3 Center(Aabb bounds) => (bounds.Min + bounds.Max) * 0.5;

    [Fact]
    public void PoseAction_RoundTripsWithEscaping()
    {
        string line = PoseAction.Emit("Walk \"fast\" \\ now", 1.0, 3.5);
        IReadOnlyList<PoseAction> actions = PoseAction.ReadAll(
            "# hi\n" + line + "\n# @action bogus\n# @action name=\"x\" from=2 to=1\n");
        PoseAction action = Assert.Single(actions);
        Assert.Equal("Walk \"fast\" \\ now", action.Name);
        Assert.Equal(1.0, action.FromSeconds);
        Assert.Equal(3.5, action.ToSeconds);
    }

    [Fact]
    public void PoseAction_FindMatchesRanges()
    {
        PoseAction[] actions = new[] { new PoseAction("A", 1.0, 2.0), new PoseAction("B", 3.0, 4.0) };
        Assert.Equal("A", PoseAction.Find(actions, 1.5)!.Name);
        Assert.Equal("A", PoseAction.Find(actions, 1.0)!.Name);
        Assert.Equal("A", PoseAction.Find(actions, 2.0)!.Name);
        Assert.Null(PoseAction.Find(actions, 2.5));
        Assert.Null(PoseAction.Find(actions, 0.5));
    }

    [Fact]
    public void PoseAction_NameWithEqualsDoesNotCorrupt()
    {
        IReadOnlyList<PoseAction> actions = PoseAction.ReadAll("# @action name=\"walk from=1\" from=2 to=3\n");
        PoseAction action = Assert.Single(actions);
        Assert.Equal("walk from=1", action.Name);
        Assert.Equal(2.0, action.FromSeconds);
        Assert.Equal(3.0, action.ToSeconds);
    }

    [Fact]
    public void ManualFlat_PreservesActions()
    {
        Scene scene = LegRigScene();
        ManualFlatScript flat = MotionScriptManual.Empty("Studio");
        flat.Actions.Add(new PoseAction("Walk", 0.0, 2.0));
        string script = MotionScriptManual.EmitPoses(scene, flat);

        Assert.Contains("# @action name=\"Walk\" from=0 to=2", script);
        Assert.True(MotionScriptManual.TryRead(scene, script, out ManualFlatScript? reread, out string reason), reason);
        Assert.Equal(new PoseAction("Walk", 0.0, 2.0), Assert.Single(reread!.Actions));
    }

    [Fact]
    public void Flatten_PreservesActions()
    {
        Scene scene = LegRigScene();
        scene.MotionScript = """
            motion "T" duration 2s
            cast
              rig r "Rig"
            end
            # @action name="Lift" from=0 to=2
            sub lift(rig: rig, start: time, end: time)
              rotate rig.near.thigh to (0,0,90deg) from start to end
            end
            call lift(r, 0s, 1s)
            """;
        scene.MovieSettings.Fps = 12;
        scene.ExpandMotionScript();

        string flat = MotionScriptManual.FlattenTracks(scene, 12);

        Assert.Contains("# @action name=\"Lift\" from=0 to=2", flat);
    }

    [Fact]
    public void Session_SetScriptActionsSplices()
    {
        using ComposerSceneSession session = new();
        string body = """
            motion "T" duration 2s
            cast
              prop b "Box"
            end
            sub hop(prop: prop, start: time, end: time)
              move prop by (0,1,0) from start to end back
            end
            call hop(b, 0s, 1s)
            """;
        session.WithScene(scene => { scene.MotionScript = body; return 0; }, CancellationToken.None);

        string updated = session.SetScriptActions(new[] { new PoseAction("Hop", 0.0, 1.0) });

        Assert.Equal(StripActions(body), StripActions(updated));
        Assert.Contains("# @action name=\"Hop\" from=0 to=1", updated);
        string[] lines = updated.Split('\n');
        int endIndex = Array.FindIndex(lines, static line => line.Trim() == "end");
        Assert.Contains("Named action ranges", lines[endIndex + 1]);
        Assert.Equal(new PoseAction("Hop", 0.0, 1.0), Assert.Single(session.GetScriptActions()));

        string cleared = session.SetScriptActions(Array.Empty<PoseAction>());
        Assert.DoesNotContain("@action", cleared);
        Assert.Equal(StripActions(body), StripActions(cleared));

        static string StripActions(string script) => string.Join("\n", script.Split('\n').Where(static line =>
        {
            string trimmed = line.Trim();
            return trimmed.Length > 0 &&
                !trimmed.StartsWith("# @action") &&
                trimmed != "# Named action ranges; the animate UI reads these back.";
        }));
    }

    [Fact]
    public void Session_SetScriptActionsSeedsSkeleton()
    {
        using ComposerSceneSession session = new();

        string script = session.SetScriptActions(new[] { new PoseAction("Intro", 0.0, 5.0) });

        MotionScriptProgram program = MotionScriptParser.Parse(script);
        Assert.Equal(5.0, program.DurationSeconds);
        Assert.Contains("# @action name=\"Intro\" from=0 to=5", script);
        (int tracks, _, _) = session.ApplyMotionScript(script);
        Assert.Equal(0, tracks);
    }

    [Fact]
    public void Session_SetScriptActionsValidates()
    {
        using ComposerSceneSession session = new();
        Assert.Throws<ArgumentException>(() => session.SetScriptActions(new[] { new PoseAction("  ", 0, 1) }));
        Assert.Throws<ArgumentException>(() => session.SetScriptActions(new[] { new PoseAction("X", 2, 1) }));
    }

    [Fact]
    public void Session_RigKeysPreserveActions()
    {
        using ComposerSceneSession session = new();
        int rig = BuildLegRig(session);
        Dictionary<int, MotionPose> rest = session.CaptureStudioPoses();
        session.SetScriptActions(new[] { new PoseAction("Stand", 0.0, 2.0) });
        Dictionary<string, MotionPose> pose = session.GetRigJoints(rig)
            .ToDictionary(joint => joint.JointPath, joint => rest[joint.GroupId]);

        (string script, _, _, _) = session.SetRigPoseKey(rig, 1.0, "Mid", pose, rest);

        Assert.Contains("# @action name=\"Stand\" from=0 to=2", script);
        Assert.Equal("Stand", PoseAction.Find(session.GetScriptActions(), 1.0)!.Name);
    }

    [Fact]
    public void Session_IntegrateRigDragKeysRange()
    {
        using ComposerSceneSession session = new();
        int rig = BuildLegRig(session);
        IReadOnlyList<RigJointInfo> joints = session.GetRigJoints(rig);
        int thigh = joints.Single(joint => joint.JointPath == "near.thigh").GroupId;
        Dictionary<int, MotionPose> rest = session.CaptureStudioPoses();
        Assert.True(session.UpdateTransformTarget(thigh, rest[thigh].Position, new Vec3(0, 0, Math.PI / 2.0), rest[thigh].Scale));
        Dictionary<int, MotionPose> snapshot = session.CaptureStudioPoses();

        (string script, int tracks, _) = session.IntegrateRigDrag(rig, new[] { thigh }, "Lift", 1.0, 2.0, snapshot, rest);

        Assert.Equal(3, tracks);
        Assert.Contains("# @action name=\"Lift\" from=1 to=2", script);
        MotionTrack track = session.GetStudioState().Tracks.Single(t => t.ObjectId == thigh);
        AssertVec3(rest[thigh].Rotation, track.Sample(12)!.Rotation, 6);
        AssertVec3(new Vec3(0, 0, Math.PI / 2.0), track.Sample(24)!.Rotation, 6);
        Assert.Equal("Lift", PoseAction.Find(session.GetScriptActions(), 1.5)!.Name);
    }

    [Fact]
    public void Session_IntegrateRigDragContinuesFromTracks()
    {
        using ComposerSceneSession session = new();
        int rig = BuildLegRig(session);
        Dictionary<int, MotionPose> rest = session.CaptureStudioPoses();
        Dictionary<string, MotionPose> poseA = session.GetRigJoints(rig)
            .ToDictionary(joint => joint.JointPath, joint => rest[joint.GroupId]);
        poseA["near.thigh"] = new MotionPose(poseA["near.thigh"].Position, new Vec3(0, 0, Math.PI / 2.0), poseA["near.thigh"].Scale);
        session.SetRigPoseKey(rig, 0.0, null, poseA, rest);
        int thigh = session.GetRigJoints(rig).Single(joint => joint.JointPath == "near.thigh").GroupId;
        Assert.True(session.UpdateTransformTarget(thigh, rest[thigh].Position, Vec3.Zero, rest[thigh].Scale));
        Dictionary<int, MotionPose> snapshot = session.CaptureStudioPoses();

        session.IntegrateRigDrag(rig, new[] { thigh }, "Lower", 1.0, 2.0, snapshot, rest);

        MotionTrack track = session.GetStudioState().Tracks.Single(t => t.ObjectId == thigh);
        AssertVec3(new Vec3(0, 0, Math.PI / 2.0), track.Sample(12)!.Rotation, 6);
        AssertVec3(Vec3.Zero, track.Sample(24)!.Rotation, 6);
    }

    [Fact]
    public void Session_IntegrateRigDragValidates()
    {
        using ComposerSceneSession session = new();
        int rig = BuildLegRig(session);
        Dictionary<int, MotionPose> rest = session.CaptureStudioPoses();
        int thigh = session.GetRigJoints(rig).Single(joint => joint.JointPath == "near.thigh").GroupId;
        int cube = session.InsertPrimitive("Cube");

        Assert.Throws<ArgumentException>(() =>
            session.IntegrateRigDrag(rig, new[] { thigh }, "  ", 0.0, 1.0, rest, rest));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            session.IntegrateRigDrag(rig, new[] { thigh }, "X", 2.0, 1.0, rest, rest));
        Assert.Throws<ArgumentException>(() =>
            session.IntegrateRigDrag(rig, Array.Empty<int>(), "X", 0.0, 1.0, rest, rest));
        Assert.Throws<ArgumentException>(() =>
            session.IntegrateRigDrag(rig, new[] { cube }, "X", 0.0, 1.0, rest, rest));

        session.WithScene(scene =>
        {
            scene.MotionScript = "motion \"T\" duration 2s\ncast\nrig r \"Rig\"\nend\n" +
                "sub lift(rig: rig, start: time, end: time)\n" +
                "  rotate rig.near.thigh to (0,0,90deg) from start to end\n" +
                "end\ncall lift(r, 0s, 1s)\n";
            return 0;
        }, CancellationToken.None);
        MotionScriptException nonFlat = Assert.Throws<MotionScriptException>(() =>
            session.IntegrateRigDrag(rig, new[] { thigh }, "X", 0.0, 1.0, rest, rest));
        Assert.Contains("Flatten", nonFlat.Message);
    }

    [Fact]
    public void Session_RigPreviewSolvesChains()
    {
        using ComposerSceneSession session = new();
        int rig = BuildLegRig(session);
        Dictionary<int, MotionPose> rest = session.CaptureStudioPoses();
        Dictionary<string, Vec3> rotations = session.GetRigJoints(rig)
            .ToDictionary(joint => joint.JointPath, joint => rest[joint.GroupId].Rotation);
        rotations["near.thigh"] = new Vec3(0, 0, Math.PI / 2.0);

        IReadOnlyDictionary<int, MotionPose> solved = session.SolveRigPreview(rig, Vec3.Zero, rotations, rest);

        IReadOnlyList<RigJointInfo> joints = session.GetRigJoints(rig);
        int thigh = joints.Single(joint => joint.JointPath == "near.thigh").GroupId;
        int shin = joints.Single(joint => joint.JointPath == "near.shin").GroupId;
        double gap = (SegmentEnd(solved[thigh], +1) - SegmentEnd(solved[shin], -1)).Length();
        Assert.True(gap < 1e-9, $"gap {gap}");
        Assert.True(Math.Abs(solved[thigh].Position.X) > 0.01);
    }
}
