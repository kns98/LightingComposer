// -----------------------------------------------------------------------------
// File: Scene/MotionScript/MotionScriptManual.cs
// Purpose: Manual keyframes stored as flat motion script statements.
//
// The Animation Studio timeline captures viewport poses as plain `to` anchors
// (no subs, calls, or `by` layers), so the generated script stays readable and
// editable. This file reads such flat scripts back into anchors, applies
// capture/delete edits, emits normalized script text, and flattens dense
// scripted tracks into editable anchors with span-fit simplification.
// -----------------------------------------------------------------------------
using System.Globalization;
using System.Text;
using LightingShowcase.Math3D;

namespace LightingShowcase.SceneGraph;

/// <summary>One flat anchor: an absolute value at a time in seconds.</summary>
public sealed record ManualAnchor(double TimeSeconds, Vec3 Value, bool Linear);

/// <summary>Per-channel anchors for one cast alias, or one rig joint of an alias.</summary>
public sealed class ManualTargetKeys
{
    public ManualTargetKeys(string alias, string sceneName, string? jointPath, string rootSceneName)
    {
        Alias = alias;
        SceneName = sceneName;
        JointPath = jointPath;
        RootSceneName = rootSceneName;
    }

    public string Alias { get; }
    public string SceneName { get; }
    public string? JointPath { get; }
    public string RootSceneName { get; }
    public List<ManualAnchor> Position { get; } = new();
    public List<ManualAnchor> RotationRadians { get; } = new();
    public List<ManualAnchor> Scale { get; } = new();

    /// <summary>Dotted script target: the alias, or alias plus joint path.</summary>
    public string Dotted => JointPath == null ? Alias : Alias + "." + JointPath;

    /// <summary>Returns true when no channel holds anchors.</summary>
    public bool IsEmpty => Position.Count == 0 && RotationRadians.Count == 0 && Scale.Count == 0;
}

/// <summary>One cast entry of a flat script: a prop group or a rig root.</summary>
public sealed record ManualCastEntry(string Alias, string SceneName, bool IsRig);

/// <summary>Flat manual script: cast plus per-target anchors.</summary>
public sealed class ManualFlatScript
{
    public ManualFlatScript(string name, double durationSeconds)
    {
        Name = name;
        DurationSeconds = durationSeconds;
    }

    public string Name { get; set; }
    public double DurationSeconds { get; set; }
    public List<ManualCastEntry> Cast { get; } = new();
    public List<ManualTargetKeys> Targets { get; } = new();
    public Dictionary<double, string> KeyNames { get; } = new();
    public List<PoseAction> Actions { get; } = new();
}

/// <summary>One timeline key for UI display; a channel is null when it holds no anchor there.</summary>
public sealed record ManualKeyInfo(double TimeSeconds, Vec3? Position, Vec3? RotationDegrees, Vec3? Scale);

/// <summary>Reads, edits, and emits flat manual-key motion scripts.</summary>
public static class MotionScriptManual
{
    private const double TimeEpsilon = 1e-9;

    /// <summary>Returns true when the program holds only flat `to` anchors on props or rig joints.</summary>
    public static bool IsFlat(MotionScriptProgram program, out string? reason)
    {
        if (program == null) throw new ArgumentNullException(nameof(program));
        if (program.Subs.Count > 0)
        {
            reason = "The script defines subroutines.";
            return false;
        }
        HashSet<string> rigAliases = program.Cast
            .Where(entry => entry.IsRig).Select(entry => entry.Alias).ToHashSet(StringComparer.Ordinal);
        foreach (MotionScriptStatement statement in program.Body)
        {
            if (statement is MotionCallStatement)
            {
                reason = "The script calls subroutines.";
                return false;
            }
            if (statement is not MotionPrimitiveStatement primitive)
            {
                reason = "The script holds an unknown statement.";
                return false;
            }
            if (primitive.Mode != MotionMoveMode.To)
            {
                reason = $"Line {primitive.Line}: relative 'by' layers need flattening before manual editing.";
                return false;
            }
            if (primitive.Target.Path.Count != 1 && !rigAliases.Contains(primitive.Target.Path[0]))
            {
                reason = $"Line {primitive.Line}: member access needs a rig cast entry.";
                return false;
            }
        }
        reason = null;
        return true;
    }

    /// <summary>
    /// Parses flat script text into anchors. Syntax errors throw MotionScriptException;
    /// valid but non-flat scripts return false with a reason. Pass rest overrides
    /// when the live scene is scrub-posed.
    /// </summary>
    public static bool TryRead(
        Scene scene,
        string text,
        out ManualFlatScript? flat,
        out string reason,
        IReadOnlyDictionary<int, MotionPose>? restOverride = null)
    {
        if (scene == null) throw new ArgumentNullException(nameof(scene));
        MotionScriptProgram program = MotionScriptParser.Parse(text ?? string.Empty);
        if (!IsFlat(program, out string? flatReason))
        {
            flat = null;
            reason = flatReason ?? "The script is not flat.";
            return false;
        }
        flat = new ManualFlatScript(program.Name, program.DurationSeconds);
        foreach (MotionScriptCastEntry entry in program.Cast)
            flat.Cast.Add(new ManualCastEntry(entry.Alias, entry.SceneName, entry.IsRig));
        foreach (PoseMarker marker in PoseMarker.ReadAll(text ?? string.Empty))
            flat.KeyNames[marker.TimeSeconds] = marker.Name ?? string.Empty;
        flat.Actions.AddRange(PoseAction.ReadAll(text ?? string.Empty));
        foreach (MotionPrimitiveStatement primitive in program.Body.OfType<MotionPrimitiveStatement>())
        {
            ManualCastEntry? cast = flat.Cast.FirstOrDefault(entry => entry.Alias == primitive.Target.Path[0]);
            if (cast == null)
                throw new MotionScriptException(primitive.Line, $"Unknown cast alias '{primitive.Target.Path[0]}'.");
            string? jointPath = primitive.Target.Path.Count == 1
                ? (cast.IsRig ? "root" : null)
                : string.Join(".", primitive.Target.Path.Skip(1)).ToLowerInvariant();
            SceneObjectGroup? leaf = ResolveLeaf(scene, cast, jointPath, primitive.Line);
            ManualTargetKeys? target = flat.Targets.FirstOrDefault(candidate =>
                candidate.Alias == cast.Alias && candidate.JointPath == jointPath);
            if (target == null)
            {
                target = new ManualTargetKeys(cast.Alias, leaf?.Name ?? cast.SceneName, jointPath, cast.SceneName);
                flat.Targets.Add(target);
            }
            List<ManualAnchor> anchors = Channel(target, primitive.Kind);
            Vec3 value = MotionScriptModel.ToVec3(primitive.Value);
            if (primitive.Window.IsSnap)
            {
                SetAnchor(anchors, TimeOf(primitive.Window.Start), value, linear: false);
            }
            else
            {
                double start = TimeOf(primitive.Window.Start);
                double end = TimeOf(primitive.Window.End!);
                EnsureAnchor(anchors, start, ValueBefore(anchors, start, RestFor(scene, target.SceneName, primitive.Kind, restOverride)));
                SetAnchor(anchors, end, value, primitive.Linear);
            }
        }
        reason = string.Empty;
        return true;
    }

    /// <summary>Reads flat text, throwing MotionScriptException when it is valid but non-flat.</summary>
    public static ManualFlatScript ReadFlat(Scene scene, string text, IReadOnlyDictionary<int, MotionPose>? restOverride = null)
    {
        if (!TryRead(scene, text, out ManualFlatScript? flat, out string reason, restOverride) || flat == null)
            throw new MotionScriptException(0, reason + " Flatten the script first.");
        return flat;
    }

    /// <summary>Creates an empty flat script with the given name.</summary>
    public static ManualFlatScript Empty(string name) => new(string.IsNullOrWhiteSpace(name) ? "Studio" : name.Trim(), 0.0);

    /// <summary>Resolves the leaf group for one flat target, throwing when a rig part is missing.</summary>
    private static SceneObjectGroup? ResolveLeaf(Scene scene, ManualCastEntry cast, string? jointPath, int line)
    {
        SceneObjectGroup? root = scene.ObjectGroups.SelectMany(static g => g.SelfAndDescendants())
            .FirstOrDefault(g => g.Name == cast.SceneName);
        if (root == null || jointPath == null || jointPath == "root")
            return root;
        List<string> path = new() { cast.Alias };
        path.AddRange(jointPath.Split('.'));
        return MotionRig.TryFindMember(root, path)
            ?? throw new MotionScriptException(line, $"Rig '{cast.Alias}' has no part '{cast.Alias}.{jointPath}'.");
    }

    /// <summary>
    /// Captures the live pose as anchors at the given time, adding a cast entry
    /// and a rest anchor at zero when missing. Extends the duration past the key.
    /// </summary>
    public static void Capture(
        ManualFlatScript flat,
        SceneObjectGroup group,
        MotionPose rest,
        double timeSeconds,
        MotionPose live,
        int fps)
    {
        if (flat == null) throw new ArgumentNullException(nameof(flat));
        if (group == null) throw new ArgumentNullException(nameof(group));
        if (rest == null) throw new ArgumentNullException(nameof(rest));
        if (live == null) throw new ArgumentNullException(nameof(live));
        if (fps < 1) throw new ArgumentOutOfRangeException(nameof(fps));
        if (timeSeconds < 0 || !double.IsFinite(timeSeconds))
            throw new ArgumentOutOfRangeException(nameof(timeSeconds));
        ManualTargetKeys target = flat.Targets.FirstOrDefault(t => t.SceneName == group.Name)
            ?? AddTarget(flat, group.Name);
        SetAnchor(target.Position, 0.0, rest.Position, linear: false, onlyIfMissing: true);
        SetAnchor(target.RotationRadians, 0.0, rest.Rotation, linear: false, onlyIfMissing: true);
        SetAnchor(target.Scale, 0.0, rest.Scale, linear: false, onlyIfMissing: true);
        SetAnchor(target.Position, timeSeconds, live.Position, linear: false);
        SetAnchor(target.RotationRadians, timeSeconds, live.Rotation, linear: false);
        SetAnchor(target.Scale, timeSeconds, live.Scale, linear: false);
        CoverTime(flat, timeSeconds, fps);
    }

    /// <summary>One rig joint pose for capture: rest and live values by joint path.</summary>
    public sealed record RigPoseInput(string JointPath, string LeafSceneName, MotionPose Rest, MotionPose Live);

    /// <summary>
    /// Captures a rig pose key: root position plus root and limb rotations.
    /// Limb positions stay FK-solved, so only rotations anchor them.
    /// </summary>
    public static void CaptureRigPose(
        ManualFlatScript flat,
        string alias,
        string rootSceneName,
        IReadOnlyList<RigPoseInput> joints,
        double timeSeconds,
        int fps,
        string? keyName)
    {
        if (flat == null) throw new ArgumentNullException(nameof(flat));
        if (joints == null) throw new ArgumentNullException(nameof(joints));
        if (fps < 1) throw new ArgumentOutOfRangeException(nameof(fps));
        if (timeSeconds < 0 || !double.IsFinite(timeSeconds))
            throw new ArgumentOutOfRangeException(nameof(timeSeconds));
        EnsureRigCast(flat, alias, rootSceneName);
        foreach (RigPoseInput joint in joints)
        {
            ManualTargetKeys target = flat.Targets.FirstOrDefault(candidate =>
                    candidate.Alias == alias && candidate.JointPath == joint.JointPath)
                ?? AddRigTarget(flat, alias, rootSceneName, joint.JointPath, joint.LeafSceneName);
            bool isRoot = joint.JointPath == "root";
            if (isRoot)
                SetAnchor(target.Position, 0.0, joint.Rest.Position, linear: false, onlyIfMissing: true);
            SetAnchor(target.RotationRadians, 0.0, joint.Rest.Rotation, linear: false, onlyIfMissing: true);
            if (isRoot)
                SetAnchor(target.Position, timeSeconds, joint.Live.Position, linear: false);
            SetAnchor(target.RotationRadians, timeSeconds, joint.Live.Rotation, linear: false);
        }
        SetKeyName(flat, timeSeconds, keyName);
        CoverTime(flat, timeSeconds, fps);
    }

    /// <summary>Extends the duration past the given key time.</summary>
    private static void CoverTime(ManualFlatScript flat, double timeSeconds, int fps)
    {
        double cover = (Math.Floor(timeSeconds * fps + 1e-6) + 1.0) / fps;
        flat.DurationSeconds = Math.Max(flat.DurationSeconds, cover);
    }

    /// <summary>Deletes every anchor at the given time for the alias. Returns true when any existed.</summary>
    public static bool Delete(ManualFlatScript flat, string alias, double timeSeconds)
    {
        if (flat == null) throw new ArgumentNullException(nameof(flat));
        bool removed = false;
        foreach (ManualTargetKeys target in flat.Targets.Where(t => t.Alias == alias))
        {
            removed |= RemoveAnchor(target.Position, timeSeconds)
                | RemoveAnchor(target.RotationRadians, timeSeconds)
                | RemoveAnchor(target.Scale, timeSeconds);
        }
        return removed;
    }

    /// <summary>Deletes a rig pose key and its name. Returns true when any anchor existed.</summary>
    public static bool DeleteRigPose(ManualFlatScript flat, string alias, double timeSeconds)
    {
        if (flat == null) throw new ArgumentNullException(nameof(flat));
        bool removed = Delete(flat, alias, timeSeconds);
        if (removed)
            RemoveKeyName(flat, timeSeconds);
        return removed;
    }

    /// <summary>Names the key at the given time, or clears it when blank.</summary>
    public static void SetKeyName(ManualFlatScript flat, double timeSeconds, string? name)
    {
        if (flat == null) throw new ArgumentNullException(nameof(flat));
        RemoveKeyName(flat, timeSeconds);
        if (!string.IsNullOrWhiteSpace(name))
            flat.KeyNames[timeSeconds] = name.Trim();
    }

    /// <summary>Returns the key name at the given time, if any.</summary>
    public static string? KeyNameFor(ManualFlatScript flat, double timeSeconds)
    {
        if (flat == null) throw new ArgumentNullException(nameof(flat));
        foreach ((double time, string name) in flat.KeyNames)
        {
            if (Math.Abs(time - timeSeconds) <= TimeEpsilon)
                return name;
        }
        return null;
    }

    private static void RemoveKeyName(ManualFlatScript flat, double timeSeconds)
    {
        foreach (double time in flat.KeyNames.Keys.Where(t => Math.Abs(t - timeSeconds) <= TimeEpsilon).ToArray())
            flat.KeyNames.Remove(time);
    }

    /// <summary>Reuses the rig alias for a root, or mints a fresh one.</summary>
    public static string AliasForRig(ManualFlatScript flat, string rootSceneName)
    {
        if (flat == null) throw new ArgumentNullException(nameof(flat));
        ManualCastEntry? existing = flat.Cast.FirstOrDefault(entry => entry.IsRig && entry.SceneName == rootSceneName);
        if (existing != null)
            return existing.Alias;
        HashSet<string> used = flat.Cast.Select(entry => entry.Alias).ToHashSet(StringComparer.Ordinal);
        return SanitizeAlias(rootSceneName, used);
    }

    /// <summary>Ensures a rig cast entry for the alias and root.</summary>
    public static void EnsureRigCast(ManualFlatScript flat, string alias, string rootSceneName)
    {
        if (flat == null) throw new ArgumentNullException(nameof(flat));
        if (!flat.Cast.Any(entry => entry.Alias == alias))
            flat.Cast.Add(new ManualCastEntry(alias, rootSceneName, IsRig: true));
    }

    /// <summary>Returns the merged key list for one alias, with rotation in degrees.</summary>
    public static IReadOnlyList<ManualKeyInfo> KeyInfos(ManualTargetKeys target)
    {
        if (target == null) throw new ArgumentNullException(nameof(target));
        List<double> times = target.Position.Select(a => a.TimeSeconds)
            .Concat(target.RotationRadians.Select(a => a.TimeSeconds))
            .Concat(target.Scale.Select(a => a.TimeSeconds))
            .OrderBy(t => t)
            .ToList();
        List<ManualKeyInfo> keys = new();
        foreach (double time in times)
        {
            if (keys.Count > 0 && Math.Abs(keys[^1].TimeSeconds - time) <= TimeEpsilon)
                continue;
            keys.Add(new ManualKeyInfo(
                time,
                At(target.Position, time),
                At(target.RotationRadians, time) is Vec3 radians ? RadiansToDegrees(radians) : null,
                At(target.Scale, time)));
        }
        return keys;
    }

    /// <summary>Drops cast entries whose scene group no longer exists. Returns the pruned count.</summary>
    public static int PruneMissingGroups(ManualFlatScript flat, Scene scene)
    {
        if (flat == null) throw new ArgumentNullException(nameof(flat));
        if (scene == null) throw new ArgumentNullException(nameof(scene));
        HashSet<string> names = scene.ObjectGroups
            .SelectMany(g => g.SelfAndDescendants()).Select(g => g.Name).ToHashSet(StringComparer.Ordinal);
        int before = flat.Cast.Count;
        flat.Cast.RemoveAll(entry => !names.Contains(entry.SceneName));
        flat.Targets.RemoveAll(target => flat.Cast.All(entry => entry.Alias != target.Alias));
        return before - flat.Cast.Count;
    }

    /// <summary>
    /// Emits normalized flat script text with round-trip number precision.
    /// Pass rest overrides when the live scene is scrub-posed so rest elision
    /// compares against the authored rest pose instead of the preview pose.
    /// </summary>
    public static string Emit(Scene scene, ManualFlatScript flat, IReadOnlyDictionary<int, MotionPose>? restOverride = null)
    {
        if (scene == null) throw new ArgumentNullException(nameof(scene));
        if (flat == null) throw new ArgumentNullException(nameof(flat));
        StringBuilder text = new();
        text.AppendLine("# Manual keyframes captured from the Animation Studio timeline.");
        text.AppendLine("# Each target holds plain `to` anchors; edit values or times, then Apply.");
        text.AppendLine();
        text.AppendLine($"motion \"{Escape(flat.Name)}\" duration {FormatDouble(Math.Max(flat.DurationSeconds, 1e-9))}s");
        text.AppendLine();
        EmitCast(text, flat);
        text.AppendLine();
        EmitActions(text, flat);
        foreach (ManualTargetKeys target in flat.Targets)
            EmitTargetChannels(text, scene, flat, target, restOverride);
        return text.ToString();
    }

    /// <summary>
    /// Emits time-grouped flat text with `# @pose` markers per key time, so the
    /// rig animate UI can read keys (and names) back. Statement order is the only
    /// difference from Emit; expansion is identical.
    /// </summary>
    public static string EmitPoses(Scene scene, ManualFlatScript flat, IReadOnlyDictionary<int, MotionPose>? restOverride = null)
    {
        if (scene == null) throw new ArgumentNullException(nameof(scene));
        if (flat == null) throw new ArgumentNullException(nameof(flat));
        StringBuilder text = new();
        text.AppendLine("# @animate v=1 rig pose keys; the animate UI reads these markers back.");
        text.AppendLine("# Each key holds plain `to` anchors ending at its time; edit values or times, then Apply.");
        text.AppendLine();
        text.AppendLine($"motion \"{Escape(flat.Name)}\" duration {FormatDouble(Math.Max(flat.DurationSeconds, 1e-9))}s");
        text.AppendLine();
        EmitCast(text, flat);
        text.AppendLine();
        EmitActions(text, flat);
        SortedDictionary<double, List<(string Dotted, int Channel, string Line)>> blocks = new();
        foreach (ManualTargetKeys target in flat.Targets)
        {
            MotionPose rest = RestForTarget(scene, target, restOverride);
            CollectChannel(blocks, target, channel: 0, "move", target.Position, rest.Position, v => v);
            CollectChannel(blocks, target, channel: 1, "rotate", target.RotationRadians, rest.Rotation, RadiansToDegrees);
            CollectChannel(blocks, target, channel: 2, "scale", target.Scale, rest.Scale, v => v);
        }
        foreach (double named in flat.KeyNames.Keys)
        {
            if (!blocks.Keys.Any(time => Math.Abs(time - named) <= TimeEpsilon))
                blocks[named] = new List<(string Dotted, int Channel, string Line)>();
        }
        foreach ((double time, List<(string Dotted, int Channel, string Line)> lines) in blocks)
        {
            text.AppendLine(PoseMarker.Emit(time, KeyNameFor(flat, time)));
            foreach ((_, _, string line) in lines.OrderBy(static entry => entry.Dotted, StringComparer.Ordinal)
                         .ThenBy(static entry => entry.Channel))
                text.AppendLine(line);
            text.AppendLine();
        }
        return text.ToString();
    }

    private static void EmitCast(StringBuilder text, ManualFlatScript flat)
    {
        text.AppendLine("cast");
        foreach (ManualCastEntry entry in flat.Cast)
        {
            string kind = entry.IsRig ? "rig" : "prop";
            text.AppendLine($"  {kind} {entry.Alias} \"{Escape(entry.SceneName)}\"");
        }
        text.AppendLine("end");
    }

    private static void EmitActions(StringBuilder text, ManualFlatScript flat)
    {
        if (flat.Actions.Count == 0)
            return;
        text.AppendLine("# Named action ranges; the animate UI reads these back.");
        foreach (PoseAction action in flat.Actions.OrderBy(static action => action.FromSeconds))
            text.AppendLine(PoseAction.Emit(action.Name, action.FromSeconds, action.ToSeconds));
        text.AppendLine();
    }

    private static void EmitTargetChannels(
        StringBuilder text,
        Scene scene,
        ManualFlatScript flat,
        ManualTargetKeys target,
        IReadOnlyDictionary<int, MotionPose>? restOverride)
    {
        MotionPose rest = RestForTarget(scene, target, restOverride);
        EmitChannel(text, "move", target.Dotted, target.Position, rest.Position, v => v);
        EmitChannel(text, "rotate", target.Dotted, target.RotationRadians, rest.Rotation, RadiansToDegrees);
        EmitChannel(text, "scale", target.Dotted, target.Scale, rest.Scale, v => v);
    }

    private static MotionPose RestForTarget(
        Scene scene,
        ManualTargetKeys target,
        IReadOnlyDictionary<int, MotionPose>? restOverride)
    {
        SceneObjectGroup? group = scene.ObjectGroups.SelectMany(static g => g.SelfAndDescendants())
            .FirstOrDefault(g => g.Name == target.SceneName);
        return RestPose(group, restOverride);
    }

    private static void CollectChannel(
        SortedDictionary<double, List<(string Dotted, int Channel, string Line)>> blocks,
        ManualTargetKeys target,
        int channel,
        string verb,
        List<ManualAnchor> anchors,
        Vec3 rest,
        Func<Vec3, Vec3> convert)
    {
        List<ManualAnchor> sorted = anchors.OrderBy(static a => a.TimeSeconds).ToList();
        if (sorted.Count == 0 || sorted.All(a => a.Value.Equals(rest)))
            return;
        if (!sorted[0].Value.Equals(rest))
            AddBlock(blocks, 0.0, target.Dotted, channel,
                $"{verb} {target.Dotted} to {FormatVec(convert(sorted[0].Value))} at 0s");
        for (int i = 1; i < sorted.Count; i++)
        {
            string linear = sorted[i].Linear ? " linear" : string.Empty;
            AddBlock(blocks, sorted[i].TimeSeconds, target.Dotted, channel,
                $"{verb} {target.Dotted} to {FormatVec(convert(sorted[i].Value))} " +
                $"from {FormatDouble(sorted[i - 1].TimeSeconds)}s to {FormatDouble(sorted[i].TimeSeconds)}s{linear}");
        }
    }

    private static void AddBlock(
        SortedDictionary<double, List<(string Dotted, int Channel, string Line)>> blocks,
        double time,
        string dotted,
        int channel,
        string line)
    {
        if (!blocks.TryGetValue(time, out List<(string Dotted, int Channel, string Line)>? lines) || lines == null)
        {
            lines = new List<(string Dotted, int Channel, string Line)>();
            blocks[time] = lines;
        }
        lines.Add((dotted, channel, line));
    }

    /// <summary>
    /// Flattens the scene's current tracks into editable flat text, simplifying
    /// dense scripted motion into sparse anchors. Throws when no keys exist.
    /// Pass rest overrides when the live scene is scrub-posed.
    /// </summary>
    public static string FlattenTracks(Scene scene, int fps, IReadOnlyDictionary<int, MotionPose>? restOverride = null)
    {
        if (scene == null) throw new ArgumentNullException(nameof(scene));
        if (fps < 1) throw new ArgumentOutOfRangeException(nameof(fps));
        List<MotionTrack> tracks = scene.MotionTracks
            .Where(track => track.Keys.Count > 0)
            .OrderBy(track => track.ObjectId)
            .ToList();
        if (tracks.Count == 0)
            throw new InvalidOperationException("Scene has no motion keyframes to flatten.");
        MotionScriptProgram? existing = null;
        if (!string.IsNullOrWhiteSpace(scene.MotionScript))
        {
            try
            {
                existing = MotionScriptParser.Parse(scene.MotionScript);
            }
            catch (MotionScriptException)
            {
            }
        }
        string name = existing?.Name ?? "Studio";
        double duration = existing?.DurationSeconds ?? 0.0;
        HashSet<string> scriptAliases = existing?.Cast.Select(static entry => entry.Alias)
            .ToHashSet(StringComparer.Ordinal) ?? new HashSet<string>(StringComparer.Ordinal);
        Dictionary<string, string> rigRoots = new(StringComparer.Ordinal);
        if (existing != null)
        {
            foreach (MotionScriptCastEntry entry in existing.Cast)
            {
                if (entry.IsRig)
                    rigRoots[entry.SceneName] = entry.Alias;
            }
        }
        ManualFlatScript flat = new(name, duration);
        if (!string.IsNullOrWhiteSpace(scene.MotionScript))
            flat.Actions.AddRange(PoseAction.ReadAll(scene.MotionScript));
        foreach (MotionTrack track in tracks)
        {
            SceneObjectGroup? group = scene.GroupById(track.ObjectId)
                ?? throw new InvalidOperationException($"Motion track targets missing object id {track.ObjectId}.");
            SceneObjectGroup? rigRoot = EnclosingRigRoot(group);
            string? slot = rigRoot != null && group != rigRoot ? MotionRig.SlotOf(group.Name) : null;
            List<(int Frame, MotionPose Pose)> keys = track.AbsolutePoses();
            duration = Math.Max(duration, (keys.Max(key => key.Frame) + 1.0) / fps);
            if (rigRoot != null && (group == rigRoot || slot != null))
            {
                if (!rigRoots.TryGetValue(rigRoot.Name, out string? alias) || alias == null)
                {
                    HashSet<string> used = new(scriptAliases, StringComparer.Ordinal);
                    foreach (ManualCastEntry entry in flat.Cast)
                        used.Add(entry.Alias);
                    alias = SanitizeAlias(rigRoot.Name, used);
                    rigRoots[rigRoot.Name] = alias;
                }
                EnsureRigCast(flat, alias, rigRoot.Name);
                string jointPath = group == rigRoot ? "root" : slot!;
                ManualTargetKeys target = AddRigTarget(flat, alias, rigRoot.Name, jointPath, group.Name);
                if (group == rigRoot)
                {
                    AddSimplified(target.Position, keys, static pose => pose.Position, fps, 0.01);
                    AddSimplified(target.RotationRadians, keys, static pose => pose.Rotation, fps, 0.01);
                    AddSimplified(target.Scale, keys, static pose => pose.Scale, fps, 0.01);
                }
                else
                {
                    // Limb positions stay FK-solved; only rotations anchor them.
                    AddSimplified(target.RotationRadians, keys, static pose => pose.Rotation, fps, 0.01);
                }
            }
            else
            {
                ManualTargetKeys target = AddTarget(flat, group.Name);
                AddSimplified(target.Position, keys, static pose => pose.Position, fps, 0.01);
                AddSimplified(target.RotationRadians, keys, static pose => pose.Rotation, fps, 0.01);
                AddSimplified(target.Scale, keys, static pose => pose.Scale, fps, 0.01);
            }
        }
        flat.DurationSeconds = duration;
        return EmitPoses(scene, flat, restOverride);
    }

    private static SceneObjectGroup? EnclosingRigRoot(SceneObjectGroup group) => MotionRig.EnclosingRig(group);

    private static MotionPose RestPose(SceneObjectGroup? group, IReadOnlyDictionary<int, MotionPose>? restOverride)
    {
        if (group != null && restOverride != null && restOverride.TryGetValue(group.Id, out MotionPose? pose) && pose != null)
            return pose;
        return group == null
            ? new MotionPose(Vec3.Zero, Vec3.Zero, new Vec3(1, 1, 1))
            : new MotionPose(group.Position, group.Rotation, group.Scale);
    }

    /// <summary>
    /// Greedy span fit: extends each anchor as far as smooth (then linear)
    /// interpolation reproduces the dense samples within epsilon, so flat
    /// re-expansion approximates the scripted motion with few anchors.
    /// </summary>
    private static void AddSimplified(
        List<ManualAnchor> anchors,
        List<(int Frame, MotionPose Pose)> keys,
        Func<MotionPose, Vec3> select,
        int fps,
        double epsilon)
    {
        const int maxSpan = 120;
        int index = 0;
        anchors.Add(new ManualAnchor((double)keys[0].Frame / fps, select(keys[0].Pose), Linear: false));
        while (index < keys.Count - 1)
        {
            int best = index + 1;
            bool bestLinear = false;
            for (int end = index + 1; end < keys.Count && end - index <= maxSpan; end++)
            {
                if (Fits(keys, select, index, end, linear: false, epsilon))
                {
                    best = end;
                    bestLinear = false;
                }
                else if (Fits(keys, select, index, end, linear: true, epsilon))
                {
                    best = end;
                    bestLinear = true;
                }
                else
                {
                    break;
                }
            }
            anchors.Add(new ManualAnchor((double)keys[best].Frame / fps, select(keys[best].Pose), bestLinear));
            index = best;
        }
    }

    private static bool Fits(
        List<(int Frame, MotionPose Pose)> keys,
        Func<MotionPose, Vec3> select,
        int first,
        int last,
        bool linear,
        double epsilon)
    {
        Vec3 from = select(keys[first].Pose);
        Vec3 to = select(keys[last].Pose);
        double start = keys[first].Frame;
        double span = keys[last].Frame - start;
        for (int i = first + 1; i < last; i++)
        {
            double p = (keys[i].Frame - start) / span;
            double eased = linear ? p : p * p * (3.0 - 2.0 * p);
            Vec3 got = Vec3.Lerp(from, to, eased);
            Vec3 want = select(keys[i].Pose);
            if (Math.Abs(got.X - want.X) > epsilon ||
                Math.Abs(got.Y - want.Y) > epsilon ||
                Math.Abs(got.Z - want.Z) > epsilon)
                return false;
        }
        return true;
    }

    private static void EmitChannel(
        StringBuilder text,
        string verb,
        string alias,
        List<ManualAnchor> anchors,
        Vec3 rest,
        Func<Vec3, Vec3> convert)
    {
        List<ManualAnchor> sorted = anchors.OrderBy(a => a.TimeSeconds).ToList();
        if (sorted.Count == 0 || sorted.All(a => a.Value.Equals(rest)))
            return;
        if (!sorted[0].Value.Equals(rest))
            text.AppendLine($"{verb} {alias} to {FormatVec(convert(sorted[0].Value))} at 0s");
        for (int i = 1; i < sorted.Count; i++)
        {
            string linear = sorted[i].Linear ? " linear" : string.Empty;
            text.AppendLine($"{verb} {alias} to {FormatVec(convert(sorted[i].Value))} " +
                $"from {FormatDouble(sorted[i - 1].TimeSeconds)}s to {FormatDouble(sorted[i].TimeSeconds)}s{linear}");
        }
        text.AppendLine();
    }

    private static ManualTargetKeys AddTarget(ManualFlatScript flat, string sceneName)
    {
        HashSet<string> used = flat.Cast.Select(entry => entry.Alias).ToHashSet(StringComparer.Ordinal);
        string alias = SanitizeAlias(sceneName, used);
        flat.Cast.Add(new ManualCastEntry(alias, sceneName, IsRig: false));
        ManualTargetKeys target = new(alias, sceneName, null, sceneName);
        flat.Targets.Add(target);
        return target;
    }

    private static ManualTargetKeys AddRigTarget(
        ManualFlatScript flat,
        string alias,
        string rootSceneName,
        string jointPath,
        string leafSceneName)
    {
        ManualTargetKeys target = new(alias, leafSceneName, jointPath, rootSceneName);
        flat.Targets.Add(target);
        return target;
    }

    private static List<ManualAnchor> Channel(ManualTargetKeys target, MotionPrimitiveKind kind) => kind switch
    {
        MotionPrimitiveKind.Move => target.Position,
        MotionPrimitiveKind.Rotate => target.RotationRadians,
        MotionPrimitiveKind.Scale => target.Scale,
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    private static Vec3 RestFor(Scene scene, string sceneName, MotionPrimitiveKind kind, IReadOnlyDictionary<int, MotionPose>? restOverride)
    {
        SceneObjectGroup? group = scene.ObjectGroups.SelectMany(g => g.SelfAndDescendants())
            .FirstOrDefault(g => g.Name == sceneName);
        MotionPose rest = RestPose(group, restOverride);
        return kind switch
        {
            MotionPrimitiveKind.Move => rest.Position,
            MotionPrimitiveKind.Rotate => rest.Rotation,
            MotionPrimitiveKind.Scale => rest.Scale,
            _ => Vec3.Zero
        };
    }

    private static Vec3 ValueBefore(List<ManualAnchor> anchors, double time, Vec3 rest)
    {
        Vec3 value = rest;
        foreach (ManualAnchor anchor in anchors.OrderBy(a => a.TimeSeconds))
        {
            if (anchor.TimeSeconds >= time - TimeEpsilon)
                break;
            value = anchor.Value;
        }
        return value;
    }

    private static void EnsureAnchor(List<ManualAnchor> anchors, double time, Vec3 value)
    {
        if (anchors.Any(a => Math.Abs(a.TimeSeconds - time) <= TimeEpsilon))
            return;
        anchors.Add(new ManualAnchor(time, value, Linear: false));
    }

    private static void SetAnchor(List<ManualAnchor> anchors, double time, Vec3 value, bool linear, bool onlyIfMissing = false)
    {
        for (int i = 0; i < anchors.Count; i++)
        {
            if (Math.Abs(anchors[i].TimeSeconds - time) <= TimeEpsilon)
            {
                if (!onlyIfMissing)
                    anchors[i] = new ManualAnchor(time, value, linear);
                return;
            }
        }
        anchors.Add(new ManualAnchor(time, value, linear));
    }

    private static bool RemoveAnchor(List<ManualAnchor> anchors, double time) =>
        anchors.RemoveAll(a => Math.Abs(a.TimeSeconds - time) <= TimeEpsilon) > 0;

    private static Vec3? At(List<ManualAnchor> anchors, double time)
    {
        foreach (ManualAnchor anchor in anchors)
        {
            if (Math.Abs(anchor.TimeSeconds - time) <= TimeEpsilon)
                return anchor.Value;
        }
        return null;
    }

    private static double TimeOf(MotionScriptValue value) => value switch
    {
        MotionTimeValue time => time.Seconds,
        _ => throw new MotionScriptException(value.Line, "Expected a timestamp.")
    };

    private static Vec3 RadiansToDegrees(Vec3 radians) =>
        new(radians.X * 180.0 / Math.PI, radians.Y * 180.0 / Math.PI, radians.Z * 180.0 / Math.PI);

    private static string FormatVec(Vec3 value) =>
        $"({FormatDouble(value.X)},{FormatDouble(value.Y)},{FormatDouble(value.Z)})";

    private static string FormatDouble(double value) =>
        value.ToString("R", CultureInfo.InvariantCulture);

    private static string Escape(string name) =>
        name.Replace("\\", "\\\\").Replace("\"", "\\\"");

    private static string SanitizeAlias(string name, HashSet<string> used)
    {
        StringBuilder alias = new();
        foreach (char c in name)
            alias.Append(char.IsLetterOrDigit(c) || c == '_' ? c : '_');
        if (alias.Length == 0 || char.IsDigit(alias[0]))
            alias.Insert(0, '_');
        string candidate = alias.ToString();
        if (candidate is "end" or "sub" or "call")
            candidate += "_";
        string unique = candidate;
        for (int suffix = 2; used.Contains(unique); suffix++)
            unique = $"{candidate}_{suffix}";
        return unique;
    }
}
