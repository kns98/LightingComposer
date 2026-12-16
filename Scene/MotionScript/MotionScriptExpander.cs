// -----------------------------------------------------------------------------
// File: Scene/MotionScript/MotionScriptExpander.cs
// Purpose: Samples a checked motion script into MotionTrack keys.
//
// Anchors (to) chain per target and channel while deltas (by) sum on top,
// holding after their windows unless marked back. Limb rotations pivot about
// their joints through a forward-kinematics pass so segments stay connected.
// Expansion is deterministic: same script, scene rest pose, and fps always
// produce identical keys.
// -----------------------------------------------------------------------------

using LightingShowcase.Math3D;

namespace LightingShowcase.SceneGraph;

/// <summary>Expands checked motion scripts into motion tracks.</summary>
public static class MotionScriptExpander
{
    private enum Channel
    {
        Position,
        Rotation,
        Scale
    }

    private sealed record FlatOp(
        int GroupId,
        Channel Channel,
        MotionMoveMode Mode,
        Vec3 Value,
        double Start,
        double? End,
        bool Linear,
        bool Back,
        int Line);

    private sealed record ResolvedRig(SceneObjectGroup Root, Dictionary<string, SceneObjectGroup> Members);

    private const int MaxFrames = StudioTimeline.MaxTotalFrames;

    /// <summary>Samples the program against the scene rest pose into motion tracks.</summary>
    public static List<MotionTrack> Expand(MotionScriptProgram program, Scene scene, int fps)
    {
        if (program == null) throw new ArgumentNullException(nameof(program));
        if (scene == null) throw new ArgumentNullException(nameof(scene));
        if (fps < 1)
            throw new MotionScriptException(0, $"Cannot expand at {fps} fps.");
        int frameCount = (int)Math.Round(program.DurationSeconds * fps);
        if (frameCount < 1)
            throw new MotionScriptException(0, "Script duration is too short to sample.");
        if (frameCount > MaxFrames)
            throw new MotionScriptException(0, $"Script samples to {frameCount} frames, over the {MaxFrames} limit; shorten it.");

        Expander expander = new(program, scene, fps, frameCount);
        return expander.Run();
    }

    /// <summary>Single-expansion state: resolution caches and sampled poses.</summary>
    private sealed class Expander
    {
        private readonly MotionScriptProgram program;
        private readonly Scene scene;
        private readonly int fps;
        private readonly int frameCount;
        private readonly Dictionary<string, MotionScriptSub> subs;
        private readonly Dictionary<string, SceneObjectGroup> castGroups = new(StringComparer.Ordinal);
        private readonly Dictionary<string, ResolvedRig> rigs = new(StringComparer.Ordinal);
        private readonly Dictionary<int, SceneObjectGroup> groupsById = new();
        private readonly List<FlatOp> ops = new();

        public Expander(MotionScriptProgram program, Scene scene, int fps, int frameCount)
        {
            this.program = program;
            this.scene = scene;
            this.fps = fps;
            this.frameCount = frameCount;
            subs = program.Subs.ToDictionary(sub => sub.Name, StringComparer.Ordinal);
        }

        public List<MotionTrack> Run()
        {
            ResolveCast();
            Flatten(program.Body, new Dictionary<string, MotionScriptValue>(StringComparer.Ordinal));
            ValidateOverlaps();
            Dictionary<int, MotionPose[]> sampled = SampleChannels();
            ApplyForwardKinematics(sampled);
            return BuildTracks(sampled);
        }

        private void ResolveCast()
        {
            List<SceneObjectGroup> all = scene.ObjectGroups.SelectMany(g => g.SelfAndDescendants()).ToList();
            foreach (SceneObjectGroup group in all)
                groupsById[group.Id] = group;
            foreach (MotionScriptCastEntry entry in program.Cast)
            {
                SceneObjectGroup? group = all.FirstOrDefault(g => g.Name == entry.SceneName);
                if (group == null)
                    throw new MotionScriptException(entry.Line, $"Cast alias '{entry.Alias}' names a missing group '{entry.SceneName}'.");
                castGroups[entry.Alias] = group;
                if (entry.IsRig)
                    rigs[entry.Alias] = new ResolvedRig(group, new Dictionary<string, SceneObjectGroup>(StringComparer.OrdinalIgnoreCase));
            }
        }

        private void Flatten(IReadOnlyList<MotionScriptStatement> body, Dictionary<string, MotionScriptValue> args)
        {
            foreach (MotionScriptStatement statement in body)
            {
                if (statement is MotionPrimitiveStatement primitive)
                {
                    FlattenPrimitive(primitive, args);
                }
                else if (statement is MotionCallStatement call)
                {
                    MotionScriptSub sub = subs[call.Sub];
                    Dictionary<string, MotionScriptValue> next = new(StringComparer.Ordinal);
                    for (int i = 0; i < call.Positional.Count; i++)
                        next[sub.Params[i].Name] = ResolveValue(call.Positional[i], args);
                    foreach ((string name, MotionScriptValue value) in call.Named)
                        next[name] = ResolveValue(value, args);
                    foreach (MotionScriptParam param in sub.Params)
                    {
                        if (!next.ContainsKey(param.Name))
                            next[param.Name] = param.Default!;
                    }
                    Flatten(sub.Body, next);
                }
                else
                {
                    throw new MotionScriptException(statement.Line, "Unknown statement.");
                }
            }
        }

        private void FlattenPrimitive(MotionPrimitiveStatement primitive, Dictionary<string, MotionScriptValue> args)
        {
            SceneObjectGroup group = ResolveTarget(primitive.Target, args, primitive.Line);
            Channel channel = primitive.Kind switch
            {
                MotionPrimitiveKind.Move => Channel.Position,
                MotionPrimitiveKind.Rotate => Channel.Rotation,
                MotionPrimitiveKind.Scale => Channel.Scale,
                _ => throw new MotionScriptException(primitive.Line, "Unknown primitive.")
            };
            MotionScriptValue resolvedValue = ResolveValue(primitive.Value, args);
            if (resolvedValue is not MotionTupleValue tuple)
                throw new MotionScriptException(primitive.Line, "Primitive value must be a (x, y, z) tuple.");
            Vec3 value = new(
                MotionScriptModel.ToDouble(ResolveValue(tuple.X, args)),
                MotionScriptModel.ToDouble(ResolveValue(tuple.Y, args)),
                MotionScriptModel.ToDouble(ResolveValue(tuple.Z, args)));
            double start = TimeOf(ResolveValue(primitive.Window.Start, args));
            double? end = primitive.Window.IsSnap ? null : TimeOf(ResolveValue(primitive.Window.End!, args));
            if (start < 0 || start > program.DurationSeconds)
                throw new MotionScriptException(primitive.Line, $"Window start ({start}s) falls outside the 0s..{program.DurationSeconds}s film.");
            if (end != null && end <= start)
                throw new MotionScriptException(primitive.Line, $"Window end ({end}s) must be after start ({start}s).");
            ops.Add(new FlatOp(group.Id, channel, primitive.Mode, value, start, end, primitive.Linear, primitive.Back, primitive.Line));
        }

        private static double TimeOf(MotionScriptValue value) => value switch
        {
            MotionTimeValue time => time.Seconds,
            _ => throw new MotionScriptException(value.Line, "Expected a timestamp.")
        };

        private static MotionScriptValue ResolveValue(MotionScriptValue value, Dictionary<string, MotionScriptValue> args)
        {
            MotionScriptValue current = value;
            while (current is MotionParamRef paramRef)
                current = paramRef.Resolve(args);
            return current;
        }

        private SceneObjectGroup ResolveTarget(MotionScriptTarget target, Dictionary<string, MotionScriptValue> args, int line)
        {
            List<string> path = target.Path.ToList();
            if (args.TryGetValue(path[0], out MotionScriptValue? bound) && bound != null)
            {
                MotionScriptValue resolved = ResolveValue(bound, args);
                if (resolved is not MotionTargetValue targetValue)
                    throw new MotionScriptException(line, $"Target '{target}' does not resolve to a cast entry.");
                path = targetValue.Target.Path.Concat(path.Skip(1)).ToList();
            }
            if (!castGroups.TryGetValue(path[0], out SceneObjectGroup? root) || root == null)
                throw new MotionScriptException(line, $"Unknown cast alias '{path[0]}'.");
            if (path.Count == 1)
                return root;
            if (!rigs.TryGetValue(path[0], out ResolvedRig? rig) || rig == null)
                throw new MotionScriptException(line, $"Member access is only allowed on rigs ('{path[0]}' is not a rig).");
            string key = string.Join(".", path.Skip(1)).ToLowerInvariant();
            if (key == "root")
                return rig.Root;
            if (!rig.Members.TryGetValue(key, out SceneObjectGroup? member) || member == null)
            {
                member = MotionRig.TryFindMember(rig.Root, path);
                if (member == null)
                {
                    string children = string.Join(", ", rig.Root.SelfAndDescendants().Skip(1).Select(g => "'" + g.Name + "'"));
                    throw new MotionScriptException(line, $"Rig '{path[0]}' has no part '{target}'. Parts: {children}.");
                }
                rig.Members[key] = member;
            }
            return member;
        }

        private void ValidateOverlaps()
        {
            foreach (IGrouping<(int, Channel), FlatOp> group in ops.Where(op => op.Mode == MotionMoveMode.To).GroupBy(op => (op.GroupId, op.Channel)))
            {
                List<FlatOp> anchors = group.OrderBy(op => op.Start).ThenBy(op => op.Line).ToList();
                for (int i = 0; i < anchors.Count; i++)
                {
                    for (int j = i + 1; j < anchors.Count; j++)
                    {
                        if (WindowsOverlap(anchors[i], anchors[j]))
                            throw new MotionScriptException(anchors[j].Line,
                                $"Overlapping 'to' windows on the same target (lines {anchors[i].Line} and {anchors[j].Line}); 'by' layers may overlap, 'to' windows may only chain.");
                    }
                }
            }
        }

        private static bool WindowsOverlap(FlatOp a, FlatOp b)
        {
            double aEnd = a.End ?? a.Start;
            double bEnd = b.End ?? b.Start;
            bool aSnap = a.End == null;
            bool bSnap = b.End == null;
            if (aSnap && bSnap)
                return a.Start == b.Start;
            // A snap strictly inside a window would be dead: reject it. A snap at a
            // shared endpoint is meaningful: it seeds a starting window and
            // overrides after an ending one.
            if (aSnap)
                return b.Start < a.Start && a.Start < bEnd;
            if (bSnap)
                return a.Start < b.Start && b.Start < aEnd;
            return a.Start < bEnd && b.Start < aEnd;
        }

        private Dictionary<int, MotionPose[]> SampleChannels()
        {
            Dictionary<int, MotionPose[]> sampled = new();
            foreach (IGrouping<int, FlatOp> group in ops.GroupBy(op => op.GroupId))
            {
                SceneObjectGroup rest = groupsById[group.Key];
                MotionPose[] poses = new MotionPose[frameCount];
                List<FlatOp> byChannel = group.ToList();
                for (int frame = 0; frame < frameCount; frame++)
                {
                    double time = (double)frame / fps;
                    poses[frame] = new MotionPose(
                        SampleChannel(Channel.Position, rest.Position, byChannel, time),
                        SampleChannel(Channel.Rotation, rest.Rotation, byChannel, time),
                        SampleChannel(Channel.Scale, rest.Scale, byChannel, time));
                }
                sampled[group.Key] = poses;
            }
            return sampled;
        }

        private static Vec3 SampleChannel(Channel channel, Vec3 rest, List<FlatOp> ops, double time)
        {
            Vec3 anchor = rest;
            List<FlatOp> anchors = ops
                .Where(op => op.Channel == channel && op.Mode == MotionMoveMode.To && op.Start <= time)
                .OrderBy(op => op.Start)
                .ThenBy(op => op.End == null ? 0 : 1)
                .ThenBy(op => op.Line)
                .ToList();
            foreach (FlatOp op in anchors)
            {
                if (op.End == null)
                {
                    anchor = op.Value;
                }
                else if (time <= op.End.Value)
                {
                    double p = (time - op.Start) / (op.End.Value - op.Start);
                    anchor = Vec3.Lerp(anchor, op.Value, op.Linear ? p : Smooth(p));
                    break;
                }
                else
                {
                    anchor = op.Value;
                }
            }
            Vec3 offset = Vec3.Zero;
            foreach (FlatOp op in ops)
            {
                if (op.Channel != channel || op.Mode != MotionMoveMode.By || time < op.Start)
                    continue;
                if (op.End == null)
                {
                    // Step delta: applies in full from its instant on.
                    offset += op.Value;
                }
                else if (time <= op.End.Value)
                {
                    double p = (time - op.Start) / (op.End.Value - op.Start);
                    offset += op.Back
                        ? op.Value * (op.Linear ? 1.0 - Math.Abs(2.0 * p - 1.0) : Math.Pow(Math.Sin(Math.PI * p), 2.0))
                        : op.Value * (op.Linear ? p : Smooth(p));
                }
                else if (!op.Back)
                {
                    // Plain deltas hold after their window; excursions return.
                    offset += op.Value;
                }
            }
            return anchor + offset;
        }

        private static double Smooth(double t)
        {
            t = Math.Clamp(t, 0.0, 1.0);
            return t * t * (3.0 - 2.0 * t);
        }

        private void ApplyForwardKinematics(Dictionary<int, MotionPose[]> sampled)
        {
            foreach (ResolvedRig rig in rigs.Values)
            {
                foreach (string side in MotionRig.Sides)
                {
                    SolveChain(sampled, rig, side, MotionRig.LegParts);
                    SolveChain(sampled, rig, side, MotionRig.ArmParts);
                }
            }
        }

        private void SolveChain(Dictionary<int, MotionPose[]> sampled, ResolvedRig rig, string side, string[] parts)
        {
            SceneObjectGroup?[] groups = parts
                .Select(part => rig.Root.SelfAndDescendants().FirstOrDefault(g =>
                    g.Name.Equals((side == "near" ? "Near " : "Far ") + MotionRig.PartDisplayName(part), StringComparison.OrdinalIgnoreCase)))
                .ToArray();
            if (groups.Any(g => g == null))
                return;
            if (!groups.Any(g => sampled.ContainsKey(g!.Id)))
                return;

            MotionFk.Chain chain = MotionFk.Build(
                groups[0]!.Id, groups[1]!.Id, groups[2]!.Id,
                PoseOf(groups[0]!), PoseOf(groups[1]!), PoseOf(groups[2]!));
            for (int frame = 0; frame < frameCount; frame++)
            {
                Vec3 rot0 = chain.RestRot0;
                Vec3 rot1 = chain.RestRot1;
                Vec3 rot2 = chain.RestRot2;
                Vec3 scale0 = chain.RestScale0;
                Vec3 scale1 = chain.RestScale1;
                Vec3 scale2 = chain.RestScale2;
                double lengthScale0 = 1.0;
                double lengthScale1 = 1.0;
                double lengthScale2 = 1.0;
                if (sampled.TryGetValue(groups[0]!.Id, out MotionPose[]? poses0) && poses0 != null)
                {
                    rot0 = poses0[frame].Rotation;
                    scale0 = poses0[frame].Scale;
                    lengthScale0 = MotionFk.LengthScale(scale0.Y, chain.RestScale0.Y);
                }
                if (sampled.TryGetValue(groups[1]!.Id, out MotionPose[]? poses1) && poses1 != null)
                {
                    rot1 = poses1[frame].Rotation;
                    scale1 = poses1[frame].Scale;
                    lengthScale1 = MotionFk.LengthScale(scale1.Y, chain.RestScale1.Y);
                }
                if (sampled.TryGetValue(groups[2]!.Id, out MotionPose[]? poses2) && poses2 != null)
                {
                    rot2 = poses2[frame].Rotation;
                    scale2 = poses2[frame].Scale;
                    lengthScale2 = MotionFk.LengthScale(scale2.Y, chain.RestScale2.Y);
                }
                (MotionPose solved0, MotionPose solved1, MotionPose solved2) = MotionFk.Solve(
                    chain, rot0, rot1, rot2, scale0, scale1, scale2,
                    lengthScale0, lengthScale1, lengthScale2);
                WriteSolvedPose(sampled, groups[0]!, frame, solved0);
                WriteSolvedPose(sampled, groups[1]!, frame, solved1);
                WriteSolvedPose(sampled, groups[2]!, frame, solved2);
            }
        }

        private static MotionPose PoseOf(SceneObjectGroup group) =>
            new(group.Position, group.Rotation, group.Scale);

        private void WriteSolvedPose(Dictionary<int, MotionPose[]> sampled, SceneObjectGroup group, int frame, MotionPose pose)
        {
            if (!sampled.TryGetValue(group.Id, out MotionPose[]? poses) || poses == null)
            {
                poses = new MotionPose[frameCount];
                for (int i = 0; i < frameCount; i++)
                    poses[i] = new MotionPose(group.Position, group.Rotation, group.Scale);
                sampled[group.Id] = poses;
            }
            poses[frame] = pose;
        }

        private List<MotionTrack> BuildTracks(Dictionary<int, MotionPose[]> sampled)
        {
            List<MotionTrack> tracks = new();
            foreach (int id in sampled.Keys.OrderBy(key => key))
            {
                MotionTrack track = new(id);
                List<MotionKeyframe> absolute = new(sampled[id].Length);
                for (int frame = 0; frame < sampled[id].Length; frame++)
                {
                    MotionPose pose = sampled[id][frame];
                    absolute.Add(new MotionKeyframe(frame, pose.Position, pose.Rotation, pose.Scale));
                }
                track.Keys.AddRange(MotionTrack.ToRelative(absolute));
                tracks.Add(track);
            }
            return tracks;
        }
    }
}
