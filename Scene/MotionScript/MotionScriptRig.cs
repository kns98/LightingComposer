// -----------------------------------------------------------------------------
// File: Scene/MotionScript/MotionScriptRig.cs
// Purpose: Shared rig naming and forward-kinematics chain solver.
//
// Rig members resolve by naming convention (root plus near|far limbs); the
// FK solver pins chain base joints from rest geometry and re-solves segment
// centers from joint rotations so limbs stay connected. The script expander
// and the rig animate UI both solve through MotionFk, so previews match
// expanded motion exactly.
// -----------------------------------------------------------------------------
using LightingShowcase.Math3D;

namespace LightingShowcase.SceneGraph;

/// <summary>Rig naming convention and joint enumeration.</summary>
public static class MotionRig
{
    public static readonly string[] Sides = ["near", "far"];
    public static readonly string[] LegParts = ["thigh", "shin", "boot"];
    public static readonly string[] ArmParts = ["upperarm", "forearm", "hand"];

    /// <summary>One enumerated rig joint: its dotted path, display name, and group.</summary>
    public sealed record Joint(string JointPath, string DisplayName, SceneObjectGroup Group);

    /// <summary>Maps a lowercase part token to its group display-name suffix.</summary>
    public static string PartDisplayName(string part) => part.ToLowerInvariant() switch
    {
        "thigh" => "thigh",
        "shin" => "shin",
        "boot" => "boot",
        "upperarm" => "upper arm",
        "forearm" => "forearm",
        "hand" => "hand",
        _ => part
    };

    /// <summary>Resolves a joint path (alias plus root or side.part) under the rig root.</summary>
    public static SceneObjectGroup? TryFindMember(SceneObjectGroup rigRoot, IReadOnlyList<string> path)
    {
        if (rigRoot == null) throw new ArgumentNullException(nameof(rigRoot));
        if (path == null) throw new ArgumentNullException(nameof(path));
        // Path shape was validated by the parser: root or near|far . part.
        string wanted = path.Count == 2
            ? rigRoot.Name
            : (path[1].Equals("near", StringComparison.OrdinalIgnoreCase) ? "Near " : "Far ") + PartDisplayName(path[2]);
        return rigRoot.SelfAndDescendants().FirstOrDefault(g => g.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Returns the nearest enclosing rig root, or null when the group is outside any rig.</summary>
    public static SceneObjectGroup? EnclosingRig(SceneObjectGroup group)
    {
        if (group == null) throw new ArgumentNullException(nameof(group));
        SceneObjectGroup? current = group;
        while (current != null)
        {
            if (IsRig(current))
                return current;
            current = current.Parent;
        }
        return null;
    }

    /// <summary>Returns true when the group has at least one rig limb member.</summary>
    public static bool IsRig(SceneObjectGroup group)
    {
        if (group == null) throw new ArgumentNullException(nameof(group));
        foreach (SceneObjectGroup descendant in group.SelfAndDescendants().Skip(1))
        {
            if (SlotOf(descendant.Name) != null)
                return true;
        }
        return false;
    }

    /// <summary>Enumerates the root plus existing limb joints in chain order.</summary>
    public static IReadOnlyList<Joint> EnumerateJoints(SceneObjectGroup rigRoot)
    {
        if (rigRoot == null) throw new ArgumentNullException(nameof(rigRoot));
        List<Joint> joints = new() { new Joint("root", "Root", rigRoot) };
        foreach (string side in Sides)
        {
            AddChain(joints, rigRoot, side, LegParts);
            AddChain(joints, rigRoot, side, ArmParts);
        }
        return joints;
    }

    /// <summary>Returns the joint path (side.part) for a limb group name, or null.</summary>
    public static string? SlotOf(string groupName)
    {
        if (string.IsNullOrEmpty(groupName))
            return null;
        string lower = groupName.ToLowerInvariant();
        string? side = null;
        string rest;
        if (lower.StartsWith("near ", StringComparison.Ordinal))
        {
            side = "near";
            rest = lower.Substring("near ".Length);
        }
        else if (lower.StartsWith("far ", StringComparison.Ordinal))
        {
            side = "far";
            rest = lower.Substring("far ".Length);
        }
        else
        {
            return null;
        }
        string part = rest switch
        {
            "thigh" => "thigh",
            "shin" => "shin",
            "boot" => "boot",
            "upper arm" => "upperarm",
            "forearm" => "forearm",
            "hand" => "hand",
            _ => string.Empty
        };
        return part.Length == 0 ? null : side + "." + part;
    }

    private static void AddChain(List<Joint> joints, SceneObjectGroup rigRoot, string side, string[] parts)
    {
        foreach (string part in parts)
        {
            string display = (side == "near" ? "Near " : "Far ") + PartDisplayName(part);
            SceneObjectGroup? group = rigRoot.SelfAndDescendants()
                .FirstOrDefault(g => g.Name.Equals(display, StringComparison.OrdinalIgnoreCase));
            if (group != null)
                joints.Add(new Joint(side + "." + part, display, group));
        }
    }
}

/// <summary>Three-segment FK chain solver shared by expansion and UI preview.</summary>
public static class MotionFk
{
    /// <summary>Rest-geometry pinning for one three-segment chain.</summary>
    public sealed record Chain(
        int Id0, int Id1, int Id2,
        Vec3 Joint0, double Sign0, double Sign1, Vec3 LocalEndOffset,
        double Length0, double Length1, double Length2,
        Vec3 RestRot0, Vec3 RestRot1, Vec3 RestRot2,
        Vec3 RestScale0, Vec3 RestScale1, Vec3 RestScale2);

    /// <summary>Pins the chain base joints from rest poses.</summary>
    public static Chain Build(
        int id0, int id1, int id2,
        MotionPose rest0, MotionPose rest1, MotionPose rest2)
    {
        if (rest0 == null) throw new ArgumentNullException(nameof(rest0));
        if (rest1 == null) throw new ArgumentNullException(nameof(rest1));
        if (rest2 == null) throw new ArgumentNullException(nameof(rest2));
        Vec3 up = new(0, 1, 0);
        Vec3 dir0 = TransformConverter.RotateEuler(up, rest0.Rotation);
        Vec3 dir1 = TransformConverter.RotateEuler(up, rest1.Rotation);
        double length0 = rest0.Scale.Y;
        double length1 = rest1.Scale.Y;
        double length2 = rest2.Scale.Y;
        // Pin signs from rest geometry: the base joint (hip/shoulder) is the end
        // of segment 0 farther from segment 1; each child pins the end nearer
        // its parent joint. This holds for any rest orientation.
        Vec3 end0A = rest0.Position + dir0 * (length0 / 2.0);
        Vec3 end0B = rest0.Position - dir0 * (length0 / 2.0);
        double sign0 = (end0A - rest1.Position).Length() >= (end0B - rest1.Position).Length() ? 1.0 : -1.0;
        Vec3 joint0 = rest0.Position + dir0 * (sign0 * length0 / 2.0);
        Vec3 joint1Rest = joint0 - dir0 * (sign0 * length0);
        Vec3 end1A = rest1.Position + dir1 * (length1 / 2.0);
        Vec3 end1B = rest1.Position - dir1 * (length1 / 2.0);
        double sign1 = (end1A - joint1Rest).Length() <= (end1B - joint1Rest).Length() ? 1.0 : -1.0;
        Vec3 joint2Rest = joint1Rest - dir1 * (sign1 * length1);
        // End-effector offset in the segment's own local frame, so per-frame
        // orientation applies exactly with no euler arithmetic.
        Vec3 localEndOffset = TransformConverter.RotateEulerInverse(rest2.Position - joint2Rest, rest2.Rotation);
        return new Chain(
            id0, id1, id2, joint0, sign0, sign1, localEndOffset,
            length0, length1, length2,
            rest0.Rotation, rest1.Rotation, rest2.Rotation,
            rest0.Scale, rest1.Scale, rest2.Scale);
    }

    /// <summary>Derives the segment length multiplier from sampled and rest Y scale.</summary>
    public static double LengthScale(double sampledY, double restY)
    {
        double restLength = Math.Abs(restY) < 1e-9 ? 1.0 : restY;
        double lengthScale = sampledY / restLength;
        return double.IsFinite(lengthScale) ? lengthScale : 1.0;
    }

    /// <summary>Solves segment poses from joint rotations, scales, and length multipliers.</summary>
    public static (MotionPose P0, MotionPose P1, MotionPose P2) Solve(
        Chain chain,
        Vec3 rot0, Vec3 rot1, Vec3 rot2,
        Vec3 scale0, Vec3 scale1, Vec3 scale2,
        double lengthScale0, double lengthScale1, double lengthScale2)
    {
        if (chain == null) throw new ArgumentNullException(nameof(chain));
        // Segment directions come straight from sampled local orientation,
        // exactly as the renderer will draw them.
        Vec3 up = new(0, 1, 0);
        Vec3 dir0 = TransformConverter.RotateEuler(up, rot0);
        double len0 = chain.Length0 * lengthScale0;
        Vec3 center0 = chain.Joint0 - dir0 * (chain.Sign0 * len0 / 2.0);
        Vec3 joint1 = chain.Joint0 - dir0 * (chain.Sign0 * len0);

        Vec3 dir1 = TransformConverter.RotateEuler(up, rot1);
        double len1 = chain.Length1 * lengthScale1;
        Vec3 center1 = joint1 - dir1 * (chain.Sign1 * len1 / 2.0);
        Vec3 joint2 = joint1 - dir1 * (chain.Sign1 * len1);

        Vec3 dir2 = TransformConverter.RotateEuler(up, rot2);
        double len2 = chain.Length2 * lengthScale2;
        Vec3 center2 = joint2 + TransformConverter.RotateEuler(chain.LocalEndOffset, rot2);

        return (
            Segment(center0, dir0, len0, rot0, scale0),
            Segment(center1, dir1, len1, rot1, scale1),
            Segment(center2, dir2, len2, rot2, scale2));
    }

    private static MotionPose Segment(Vec3 center, Vec3 direction, double length, Vec3 rotation, Vec3 scale)
    {
        if (direction.Length() > 1e-9)
        {
            Vec3 unit = direction / direction.Length();
            double xy = Math.Sqrt(unit.X * unit.X + unit.Y * unit.Y);
            rotation = new Vec3(Math.Atan2(unit.Z, xy), 0, Math.Atan2(-unit.X, unit.Y));
        }
        // Local Y spans one unit of geometry, so Y scale equals segment length.
        return new MotionPose(center, rotation, new Vec3(scale.X, length, scale.Z));
    }

    /// <summary>
    /// FK-follows every rig chain containing the given groups: chains pin from
    /// the rest poses and solve from live rotations, so dragged joints pull
    /// their followers along. Pinning rides the live root offset, so dragging
    /// the root carries the limbs. Returns how many groups moved.
    /// </summary>
    public static int FollowDrag(
        Scene scene,
        IEnumerable<int> ids,
        IReadOnlyDictionary<int, IReadOnlyDictionary<int, MotionPose>> restByRig)
    {
        if (scene == null) throw new ArgumentNullException(nameof(scene));
        if (ids == null) throw new ArgumentNullException(nameof(ids));
        if (restByRig == null) throw new ArgumentNullException(nameof(restByRig));
        HashSet<int> targets = ids.ToHashSet();
        if (targets.Count == 0)
            return 0;
        int moved = 0;
        foreach (SceneObjectGroup rig in scene.ObjectGroups.SelectMany(static g => g.SelfAndDescendants()))
        {
            if (!MotionRig.IsRig(rig))
                continue;
            restByRig.TryGetValue(rig.Id, out IReadOnlyDictionary<int, MotionPose>? rest);
            MotionPose restRoot = RestOrLive(rig, rest);
            Vec3 rootPosDelta = rig.Position - restRoot.Position;
            Vec3 rootRotDelta = rig.Rotation - restRoot.Rotation;
            bool rootTargeted = targets.Contains(rig.Id);
            foreach (string side in MotionRig.Sides)
            {
                moved += FollowChain(rig, targets, rootTargeted, rest, restRoot, rootPosDelta, rootRotDelta, side, MotionRig.LegParts);
                moved += FollowChain(rig, targets, rootTargeted, rest, restRoot, rootPosDelta, rootRotDelta, side, MotionRig.ArmParts);
            }
        }
        return moved;
    }

    private static int FollowChain(
        SceneObjectGroup rig,
        HashSet<int> targets,
        bool rootTargeted,
        IReadOnlyDictionary<int, MotionPose>? rest,
        MotionPose restRoot,
        Vec3 rootPosDelta,
        Vec3 rootRotDelta,
        string side,
        string[] parts)
    {
        SceneObjectGroup?[] groups = parts
            .Select(part => rig.SelfAndDescendants().FirstOrDefault(g =>
                g.Name.Equals((side == "near" ? "Near " : "Far ") + MotionRig.PartDisplayName(part), StringComparison.OrdinalIgnoreCase)))
            .ToArray();
        if (groups.Any(static g => g == null) || (!rootTargeted && !groups.Any(g => targets.Contains(g!.Id))))
            return 0;
        MotionPose[] rests = groups
            .Select(group => ShiftRest(RestOrLive(group!, rest), restRoot, rootPosDelta, rootRotDelta))
            .ToArray();
        Chain chain = Build(groups[0]!.Id, groups[1]!.Id, groups[2]!.Id, rests[0], rests[1], rests[2]);
        Vec3[] rots = groups.Select(static group => group!.Rotation).ToArray();
        Vec3[] scales = groups.Select(static group => group!.Scale).ToArray();
        (MotionPose solved0, MotionPose solved1, MotionPose solved2) = Solve(
            chain, rots[0], rots[1], rots[2], scales[0], scales[1], scales[2],
            LengthScale(scales[0].Y, rests[0].Scale.Y),
            LengthScale(scales[1].Y, rests[1].Scale.Y),
            LengthScale(scales[2].Y, rests[2].Scale.Y));
        groups[0]!.Position = solved0.Position;
        groups[0]!.Rotation = solved0.Rotation;
        groups[0]!.Scale = solved0.Scale;
        groups[1]!.Position = solved1.Position;
        groups[1]!.Rotation = solved1.Rotation;
        groups[1]!.Scale = solved1.Scale;
        groups[2]!.Position = solved2.Position;
        groups[2]!.Rotation = solved2.Rotation;
        groups[2]!.Scale = solved2.Scale;
        return 3;
    }

    private static MotionPose RestOrLive(SceneObjectGroup group, IReadOnlyDictionary<int, MotionPose>? rest) =>
        rest != null && rest.TryGetValue(group.Id, out MotionPose? pose) && pose != null
            ? pose
            : new MotionPose(group.Position, group.Rotation, group.Scale);

    /// <summary>Rigidly shifts a rest pose by the live root offset for pinning.</summary>
    private static MotionPose ShiftRest(MotionPose rest, MotionPose restRoot, Vec3 rootPosDelta, Vec3 rootRotDelta) =>
        new(restRoot.Position + rootPosDelta + TransformConverter.RotateEuler(rest.Position - restRoot.Position, rootRotDelta),
            rest.Rotation,
            rest.Scale);

    /// <summary>Returns the member groups of every chain containing the given ids.</summary>
    public static IReadOnlyList<SceneObjectGroup> ChainGroups(Scene scene, IEnumerable<int> ids)
    {
        if (scene == null) throw new ArgumentNullException(nameof(scene));
        if (ids == null) throw new ArgumentNullException(nameof(ids));
        HashSet<int> targets = ids.ToHashSet();
        List<SceneObjectGroup> members = new();
        foreach (SceneObjectGroup rig in scene.ObjectGroups.SelectMany(static g => g.SelfAndDescendants()))
        {
            if (!MotionRig.IsRig(rig))
                continue;
            bool rootTargeted = targets.Contains(rig.Id);
            foreach (string side in MotionRig.Sides)
            {
                CollectChain(rig, targets, rootTargeted, members, side, MotionRig.LegParts);
                CollectChain(rig, targets, rootTargeted, members, side, MotionRig.ArmParts);
            }
        }
        return members;
    }

    private static void CollectChain(
        SceneObjectGroup rig,
        HashSet<int> targets,
        bool rootTargeted,
        List<SceneObjectGroup> members,
        string side,
        string[] parts)
    {
        SceneObjectGroup?[] groups = parts
            .Select(part => rig.SelfAndDescendants().FirstOrDefault(g =>
                g.Name.Equals((side == "near" ? "Near " : "Far ") + MotionRig.PartDisplayName(part), StringComparison.OrdinalIgnoreCase)))
            .ToArray();
        if (groups.Any(static g => g == null) || (!rootTargeted && !groups.Any(g => targets.Contains(g!.Id))))
            return;
        members.AddRange(groups.Select(static g => g!));
    }
}
