using LightingShowcase.Math3D;
using LightingShowcase.SceneGraph;
using Xunit;

namespace LightingShowcase.Composer.Tests;

public sealed class MotionScriptTests
{
    private const string Header = "motion \"T\" duration 2s\ncast\nrig r \"Rig\"\nprop b \"Box\"\nend\n";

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

    private static Scene BoxScene()
    {
        Scene scene = new();
        Material material = new(new Vec3(0.5, 0.5, 0.5));
        scene.BeginGroup("Box");
        scene.Box(new Vec3(0, 0, 0), new Vec3(1, 1, 1), material);
        scene.EndGroup();
        return scene;
    }

    private static Scene RigScene()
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

        // Rest pose mimicking the generator: hip at (0, 1.1, 0.18), segments
        // hanging straight down with Bone-style euler orientations.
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

    private static MotionTrack TrackFor(Scene scene, string name)
    {
        SceneObjectGroup group = scene.ObjectGroups.SelectMany(g => g.SelfAndDescendants()).Single(g => g.Name == name);
        return scene.MotionTracks.Single(t => t.ObjectId == group.Id);
    }

    [Fact]
    public void FootballScript_Parses()
    {
        MotionScriptProgram program = MotionScriptParser.Parse(
            File.ReadAllText(FindRepoFile("models", "FootBall", "FootBall.motion")));

        Assert.Equal("Foot Ball", program.Name);
        Assert.Equal(30.0, program.DurationSeconds);
        Assert.Equal(6, program.Cast.Count);
        Assert.Equal(new[] { "keeper", "passer", "striker" },
            program.Cast.Where(e => e.IsRig).Select(e => e.Alias).OrderBy(a => a));
        Assert.Equal(new[] { "dive", "hop", "kick", "pump", "roll", "squash", "step" },
            program.Subs.Select(s => s.Name).OrderBy(n => n));
        Assert.NotEmpty(program.Body);
    }

    [Fact]
    public void Parse_RejectsTypeMismatch()
    {
        string text = Header + """
            sub step(rig: rig, start: time, end: time, swing: angle = 28deg)
              rotate rig.root by (0,0,swing) from start to end
            end
            call step(r, 0s, 1s, swing=3s)
            """;

        MotionScriptException ex = Assert.Throws<MotionScriptException>(() => MotionScriptParser.Parse(text));
        Assert.Contains("swing", ex.Message);
        Assert.Contains("Angle", ex.Message);
    }

    [Fact]
    public void Parse_RejectsUnknownSub()
    {
        MotionScriptException ex = Assert.Throws<MotionScriptException>(() =>
            MotionScriptParser.Parse(Header + "call stride(r, 0s, 1s)\n"));
        Assert.Contains("stride", ex.Message);
    }

    [Fact]
    public void Parse_RejectsMissingRequiredArg()
    {
        string text = Header + """
            sub roll(prop: prop, pos: pos, start: time, end: time)
              move prop to pos from start to end
            end
            call roll(b, pos=(1,2,3), start=0s)
            """;

        MotionScriptException ex = Assert.Throws<MotionScriptException>(() => MotionScriptParser.Parse(text));
        Assert.Contains("end", ex.Message);
    }

    [Fact]
    public void Parse_RejectsBadWindowWithLine()
    {
        string text = Header + "move b to (1,2,3) from 1s to 1s linear\n";

        MotionScriptException ex = Assert.Throws<MotionScriptException>(() => MotionScriptParser.Parse(text));
        Assert.Equal(6, ex.Line);
    }

    [Fact]
    public void Parse_RejectsUnknownName()
    {
        MotionScriptException ex = Assert.Throws<MotionScriptException>(() =>
            MotionScriptParser.Parse(Header + "move bogus to (1,2,3) from 0s to 1s\n"));
        Assert.Contains("bogus", ex.Message);
    }

    [Fact]
    public void Parse_RejectsMemberOnProp()
    {
        MotionScriptException ex = Assert.Throws<MotionScriptException>(() =>
            MotionScriptParser.Parse(Header + "move b.root to (1,2,3) from 0s to 1s\n"));
        Assert.Contains("rig", ex.Message);
    }

    [Fact]
    public void Parse_RejectsUnknownMember()
    {
        MotionScriptException ex = Assert.Throws<MotionScriptException>(() =>
            MotionScriptParser.Parse(Header + "move r.near.elbow to (1,2,3) from 0s to 1s\n"));
        Assert.Contains("elbow", ex.Message);
    }

    [Fact]
    public void Parse_RejectsBareRigTarget()
    {
        MotionScriptException ex = Assert.Throws<MotionScriptException>(() =>
            MotionScriptParser.Parse(Header + "move r to (1,2,3) from 0s to 1s\n"));
        Assert.Contains(".root", ex.Message);
    }

    [Fact]
    public void Parse_RejectsRecursion()
    {
        string text = Header + """
            sub a(x: num)
              call b(x)
            end
            sub b(x: num)
              call a(x)
            end
            call a(1)
            """;

        MotionScriptException ex = Assert.Throws<MotionScriptException>(() => MotionScriptParser.Parse(text));
        Assert.Contains("Recursive", ex.Message);
    }

    [Fact]
    public void Parse_RejectsBadTupleArity()
    {
        MotionScriptException ex = Assert.Throws<MotionScriptException>(() =>
            MotionScriptParser.Parse(Header + "move b to (1,2) from 0s to 1s\n"));
        Assert.Equal(6, ex.Line);
    }

    [Fact]
    public void Parse_RejectsBackSnap()
    {
        MotionScriptException ex = Assert.Throws<MotionScriptException>(() =>
            MotionScriptParser.Parse(Header + "move b by (1,0,0) at 1s back\n"));
        Assert.Contains("range", ex.Message);
    }

    [Fact]
    public void Parse_AcceptsEndAsParamName()
    {
        string text = Header + """
            sub hop(prop: prop, start: time, end: time)
              move prop by (0,1,0) from start to end
            end
            call hop(b, 0s, 1s)
            """;

        MotionScriptProgram program = MotionScriptParser.Parse(text);
        Assert.Equal("end", program.Subs.Single().Params[2].Name);
    }

    [Fact]
    public void Expand_ToChainsAcrossWindows()
    {
        Scene scene = BoxScene();
        scene.MotionScript = """
            motion "T" duration 2s
            cast
              prop b "Box"
            end
            move b to (2,0,0) from 0s to 1s linear
            move b to (2,4,0) from 1s to 2s linear
            """;

        (int tracks, int keys) = scene.ExpandMotionScript();

        Assert.Equal(1, tracks);
        Assert.Equal(2 * 12, keys);
        MotionTrack track = TrackFor(scene, "Box");
        MotionPose start = track.Sample(0)!;
        Assert.Equal(0.0, start.Position.X, precision: 9);
        Assert.Equal(0.0, start.Position.Y, precision: 9);
        Assert.Equal(0.0, start.Position.Z, precision: 9);
        MotionPose joint = track.Sample(12)!;
        Assert.Equal(2.0, joint.Position.X, precision: 9);
        Assert.Equal(0.0, joint.Position.Y, precision: 9);
        Assert.Equal(0.0, joint.Position.Z, precision: 9);
        MotionPose mid = track.Sample(18)!;
        Assert.Equal(2.0, mid.Position.X, precision: 9);
        Assert.Equal(2.0, mid.Position.Y, precision: 9);
    }

    [Fact]
    public void Expand_ByExcursionReturnsToRest()
    {
        Scene scene = BoxScene();
        scene.MotionScript = """
            motion "T" duration 1s
            cast
              prop b "Box"
            end
            move b by (0,2,0) from 0s to 1s back
            """;
        scene.MovieSettings.Fps = 10;

        scene.ExpandMotionScript();

        MotionTrack track = TrackFor(scene, "Box");
        Assert.Equal(0.0, track.Sample(0)!.Position.Y, precision: 9);
        Assert.Equal(2.0, track.Sample(5)!.Position.Y, precision: 9);
        // The last sampled frame precedes the window end, so it is nearly home.
        Assert.True(Math.Abs(track.Sample(9)!.Position.Y) < 0.25);
    }

    [Fact]
    public void Expand_ByHoldsAfterWindow()
    {
        Scene scene = BoxScene();
        scene.MotionScript = """
            motion "T" duration 1s
            cast
              prop b "Box"
            end
            move b by (0,2,0) from 0s to 0.5s linear
            """;
        scene.MovieSettings.Fps = 10;

        scene.ExpandMotionScript();

        MotionTrack track = TrackFor(scene, "Box");
        Assert.Equal(0.8, track.Sample(2)!.Position.Y, precision: 9);
        Assert.Equal(2.0, track.Sample(5)!.Position.Y, precision: 9);
        Assert.Equal(2.0, track.Sample(9)!.Position.Y, precision: 9);
    }

    [Fact]
    public void Expand_BySnapIsStepChange()
    {
        Scene scene = BoxScene();
        scene.MotionScript = """
            motion "T" duration 1s
            cast
              prop b "Box"
            end
            move b by (0,2,0) at 0.5s
            """;
        scene.MovieSettings.Fps = 10;

        scene.ExpandMotionScript();

        MotionTrack track = TrackFor(scene, "Box");
        Assert.Equal(0.0, track.Sample(4)!.Position.Y, precision: 9);
        Assert.Equal(2.0, track.Sample(5)!.Position.Y, precision: 9);
    }

    [Fact]
    public void Expand_ToAndBySum()
    {
        Scene scene = BoxScene();
        scene.MotionScript = """
            motion "T" duration 1s
            cast
              prop b "Box"
            end
            move b to (4,0,0) from 0s to 1s linear
            move b by (0,2,0) from 0s to 1s back
            """;
        scene.MovieSettings.Fps = 10;

        scene.ExpandMotionScript();

        MotionPose mid = TrackFor(scene, "Box").Sample(5)!;
        Assert.Equal(2.0, mid.Position.X, precision: 9);
        Assert.Equal(2.0, mid.Position.Y, precision: 9);
    }

    [Fact]
    public void Expand_SnapAppliesFromItsTime()
    {
        Scene scene = BoxScene();
        scene.MotionScript = """
            motion "T" duration 1s
            cast
              prop b "Box"
            end
            move b to (5,0,0) at 0.5s
            """;
        scene.MovieSettings.Fps = 10;

        scene.ExpandMotionScript();

        MotionTrack track = TrackFor(scene, "Box");
        Assert.Equal(0.0, track.Sample(4)!.Position.X, precision: 9);
        Assert.Equal(5.0, track.Sample(5)!.Position.X, precision: 9);
        Assert.Equal(5.0, track.Sample(9)!.Position.X, precision: 9);
    }

    [Fact]
    public void Expand_RejectsOverlappingToWindows()
    {
        Scene scene = BoxScene();
        scene.MotionScript = """
            motion "T" duration 2s
            cast
              prop b "Box"
            end
            move b to (1,0,0) from 0s to 1s
            move b to (2,0,0) from 0.5s to 1.5s
            """;

        MotionScriptException ex = Assert.Throws<MotionScriptException>(() => scene.ExpandMotionScript());
        Assert.Equal(6, ex.Line);
    }

    [Fact]
    public void Expand_RejectsMissingGroup()
    {
        Scene scene = BoxScene();
        scene.MotionScript = """
            motion "T" duration 1s
            cast
              prop b "Missing"
            end
            move b to (1,0,0) from 0s to 1s
            """;

        MotionScriptException ex = Assert.Throws<MotionScriptException>(() => scene.ExpandMotionScript());
        Assert.Contains("Missing", ex.Message);
    }

    [Fact]
    public void Expand_IsDeterministic()
    {
        static List<MotionTrack> ExpandFresh()
        {
            Scene scene = BoxScene();
            scene.MotionScript = """
                motion "T" duration 1s
                cast
                  prop b "Box"
                end
                move b to (4,1,2) from 0s to 1s
                move b by (0,2,0) from 0s to 1s
                rotate b by (10deg,0,-20deg) from 0s to 1s
                """;
            scene.MovieSettings.Fps = 24;
            scene.ExpandMotionScript();
            return scene.MotionTracks;
        }

        List<MotionTrack> first = ExpandFresh();
        List<MotionTrack> second = ExpandFresh();

        MotionTrack a = Assert.Single(first);
        MotionTrack b = Assert.Single(second);
        Assert.Equal(a.Keys.Count, b.Keys.Count);
        for (int i = 0; i < a.Keys.Count; i++)
        {
            Assert.Equal(a.Keys[i].Position, b.Keys[i].Position);
            Assert.Equal(a.Keys[i].Rotation, b.Keys[i].Rotation);
            Assert.Equal(a.Keys[i].Scale, b.Keys[i].Scale);
        }
    }

    [Fact]
    public void Expand_ForwardKinematicsKeepsChainConnected()
    {
        Scene scene = RigScene();
        scene.MotionScript = """
            motion "T" duration 1s
            cast
              rig r "Rig"
            end
            rotate r.near.thigh by (0,0,-30deg) from 0s to 1s back
            """;
        scene.MovieSettings.Fps = 10;

        scene.ExpandMotionScript();

        // The addressed thigh plus its shin/boot followers all gain tracks.
        Assert.Equal(3, scene.MotionTracks.Count);
        MotionPose thigh = TrackFor(scene, "Near thigh").Sample(5)!;
        MotionPose shin = TrackFor(scene, "Near shin").Sample(5)!;
        MotionPose boot = TrackFor(scene, "Near boot").Sample(5)!;

        // Segments hang down, so the parent joint sits at each segment's -Y end.
        // Hip stays pinned, knee stays shared, and the boot rides its ankle.
        Vec3 hip = new(0, 1.1, 0.18);
        Vec3 thighHip = SegmentEnd(thigh, -1);
        Vec3 thighKnee = SegmentEnd(thigh, +1);
        Vec3 shinKnee = SegmentEnd(shin, -1);
        Vec3 ankle = SegmentEnd(shin, +1);
        Assert.True((thighHip - hip).Length() < 1e-9);
        Assert.True((thighKnee - shinKnee).Length() < 1e-9);
        Vec3 expectedBootCenter = ankle + new Vec3(0.05, -0.028, 0);
        Assert.True((boot.Position - expectedBootCenter).Length() < 1e-9);
        // And the swing actually moved: thigh center left its rest x = 0.
        Assert.True(Math.Abs(thigh.Position.X) > 0.01);
    }

    private static Vec3 SegmentEnd(MotionPose pose, double sign)
    {
        Vec3 dir = TransformConverter.RotateEuler(new Vec3(0, 1, 0), pose.Rotation);
        return pose.Position + dir * (sign * pose.Scale.Y / 2.0);
    }

    [Fact]
    public void FootballScene_KickStrikesForward()
    {
        Scene scene = new();
        BinarySceneFile.LoadIntoScene(scene, FindRepoFile("models", "FootBall", "FootBall.lscene"));

        SceneObjectGroup passer = scene.ObjectGroups.SelectMany(g => g.SelfAndDescendants()).Single(g => g.Name == "Home 04 | Passer");
        SceneObjectGroup thighGroup = passer.Children.Single(g => g.Name == "Near thigh");
        MotionTrack thigh = scene.MotionTracks.Single(t => t.ObjectId == thighGroup.Id);
        Vec3 dir = SegmentDir(thigh.Sample(91)!);
        Assert.True(dir.X > 0.3, $"Kick should swing forward (+X) at frame 91, got {dir.X}.");
    }

    [Fact]
    public void FootballScene_PumpRaisesOutward()
    {
        Scene scene = new();
        BinarySceneFile.LoadIntoScene(scene, FindRepoFile("models", "FootBall", "FootBall.lscene"));

        SceneObjectGroup passer = scene.ObjectGroups.SelectMany(g => g.SelfAndDescendants()).Single(g => g.Name == "Home 04 | Passer");
        SceneObjectGroup arm = passer.Children.Single(g => g.Name == "Near upper arm");
        MotionTrack track = scene.MotionTracks.Single(t => t.ObjectId == arm.Id);
        Vec3 dir = SegmentDir(track.Sample(293)!);
        Assert.True(dir.Z > 0.5, $"Near arm should splay outward (+Z) at frame 293, got {dir.Z}.");
    }

    private static Vec3 SegmentDir(MotionPose pose)
    {
        Vec3 dir = SegmentEnd(pose, +1) - SegmentEnd(pose, -1);
        return dir / dir.Length();
    }

    [Fact]
    public void FootballScene_LimbsStayConnected()
    {
        Scene scene = new();
        BinarySceneFile.LoadIntoScene(scene, FindRepoFile("models", "FootBall", "FootBall.lscene"));

        // Segments hang down, so joints sit at -Y ends; each chain shares joints.
        string[][] chains =
        {
            new[] { "Near thigh", "Near shin" },
            new[] { "Far thigh", "Far shin" },
            new[] { "Near upper arm", "Near forearm" },
            new[] { "Far upper arm", "Far forearm" }
        };
        foreach (string rig in new[] { "Home 04 | Passer", "Home 09 | Striker" })
        {
            SceneObjectGroup root = scene.ObjectGroups.SelectMany(g => g.SelfAndDescendants()).Single(g => g.Name == rig);
            foreach (int frame in new[] { 0, 45, 91, 150, 200, 246, 300, 359 })
            {
                IReadOnlyDictionary<int, MotionPose> poses = StudioTimeline.SamplePoses(scene.MotionTracks, frame);
                foreach (string[] chain in chains)
                {
                    SceneObjectGroup parent = root.Children.Single(g => g.Name == chain[0]);
                    SceneObjectGroup child = root.Children.Single(g => g.Name == chain[1]);
                    MotionPose parentPose = poses.TryGetValue(parent.Id, out MotionPose? pp) && pp != null
                        ? pp : new MotionPose(parent.Position, parent.Rotation, parent.Scale);
                    MotionPose childPose = poses.TryGetValue(child.Id, out MotionPose? cp) && cp != null
                        ? cp : new MotionPose(child.Position, child.Rotation, child.Scale);
                    double gap = (SegmentEnd(parentPose, +1) - SegmentEnd(childPose, -1)).Length();
                    Assert.True(gap < 1e-6, $"{rig} {chain[0]}/{chain[1]} gap {gap} at frame {frame}.");
                }
            }
        }
    }

    [Fact]
    public void Converter_RoundTripsSamples()
    {
        Scene scene = BoxScene();
        MotionTrack track = scene.GetOrAddMotionTrack(
            scene.ObjectGroups.Single(g => g.Name == "Box").Id);
        track.AddKey(new MotionKeyframe(0, new Vec3(1, 2, 3), new Vec3(0, 0.5, 0), new Vec3(1, 1, 1)));
        track.AddKey(new MotionKeyframe(5, new Vec3(3, 3, 3), new Vec3(0, 0.5, 0.2), new Vec3(1, 1, 1)));
        track.AddKey(new MotionKeyframe(10, new Vec3(3, 3, 3), new Vec3(0, 1.0, 0), new Vec3(1, 1, 1)));
        List<MotionPose?> before = Enumerable.Range(0, 11).Select(track.Sample).ToList();

        string script = MotionScriptConverter.ConvertTracksToScript(scene, 10, "Boxy");
        Assert.Contains("at 0s", script);
        scene.MotionScript = script;
        scene.MovieSettings.Fps = 10;
        scene.ExpandMotionScript();

        MotionTrack after = TrackFor(scene, "Box");
        Assert.Equal(11, after.Keys.Count);
        for (int frame = 0; frame <= 10; frame++)
        {
            MotionPose? want = before[frame];
            MotionPose? got = after.Sample(frame);
            Assert.NotNull(want);
            Assert.NotNull(got);
            Assert.Equal(want!.Position.X, got!.Position.X, precision: 9);
            Assert.Equal(want.Position.Y, got.Position.Y, precision: 9);
            Assert.Equal(want.Position.Z, got.Position.Z, precision: 9);
            Assert.Equal(want.Rotation.X, got.Rotation.X, precision: 9);
            Assert.Equal(want.Rotation.Y, got.Rotation.Y, precision: 9);
            Assert.Equal(want.Rotation.Z, got.Rotation.Z, precision: 9);
        }
    }

    [Fact]
    public void Converter_SanitizesAliases()
    {
        Scene scene = new();
        Material material = new(new Vec3(0.5, 0.5, 0.5));
        foreach (string name in new[] { "My Box!", "end", "My Box?" })
        {
            scene.BeginGroup(name);
            scene.Box(new Vec3(0, 0, 0), new Vec3(1, 1, 1), material);
            SceneObjectGroup group = scene.EndGroup();
            scene.GetOrAddMotionTrack(group.Id)
                .AddKey(new MotionKeyframe(0, new Vec3(1, 0, 0), Vec3.Zero, new Vec3(1, 1, 1)));
        }

        string script = MotionScriptConverter.ConvertTracksToScript(scene, 12, "Aliases");

        Assert.Contains("prop My_Box_ \"My Box!\"", script);
        Assert.Contains("prop end_ \"end\"", script);
        Assert.Contains("prop My_Box__2 \"My Box?\"", script);
        MotionScriptProgram program = MotionScriptParser.Parse(script);
        Assert.Equal(3, program.Cast.Count);
    }

    [Fact]
    public void Converter_RejectsEmptyTracks()
    {
        Scene scene = BoxScene();
        Assert.Throws<InvalidOperationException>(() => MotionScriptConverter.ConvertTracksToScript(scene, 12, "Empty"));
    }

    [Fact]
    public void FootballScene_EmbedsScriptAndDerivesTracks()
    {
        Scene scene = new();
        BinarySceneFile.LoadIntoScene(scene, FindRepoFile("models", "FootBall", "FootBall.lscene"));

        Assert.False(string.IsNullOrWhiteSpace(scene.MotionScript));
        Assert.Contains("sub step(", scene.MotionScript);
        Assert.Equal(360, scene.StudioShots.Sum(s => s.FrameCount));
        // Passer 13 + striker 13 + keeper root/arms (5) + keeper hand followers (2) + ball + 2 score digits.
        Assert.Equal(36, scene.MotionTracks.Count);

        MotionTrack ball = TrackFor(scene, "Football");
        MotionPose kickoff = ball.Sample(91)!;
        Assert.Equal(-9.1, kickoff.Position.X, precision: 2);
        Assert.Equal(0.31, kickoff.Position.Y, precision: 2);
        Assert.Equal(2.4, kickoff.Position.Z, precision: 2);
        MotionPose shot = ball.Sample(246)!;
        Assert.Equal(7.65, shot.Position.X, precision: 6);
        Assert.Equal(0.31, shot.Position.Y, precision: 6);
        Assert.Equal(-0.55, shot.Position.Z, precision: 6);
        MotionTrack passer = TrackFor(scene, "Home 04 | Passer");
        MotionPose start = passer.Sample(0)!;
        Assert.Equal(-11.55, start.Position.X, precision: 9);
        Assert.Equal(0.0, start.Position.Y, precision: 9);
        Assert.Equal(2.6, start.Position.Z, precision: 9);
        MotionPose run = passer.Sample(89)!;
        Assert.Equal(-10.05, run.Position.X, precision: 3);
        Assert.Equal(2.4, run.Position.Z, precision: 3);
    }
}
