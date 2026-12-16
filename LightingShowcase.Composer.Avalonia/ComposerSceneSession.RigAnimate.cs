// -----------------------------------------------------------------------------
// File: LightingShowcase.Composer.Avalonia/ComposerSceneSession.RigAnimate.cs
// Purpose: Rig animate side of the scene session.
//
// Pose-key capture, deletion, track queries, and FK preview solving for one
// rig. Like the studio edits these mutate scene metadata directly without
// undo steps; callers mark the document modified through their own callback.
// -----------------------------------------------------------------------------
using LightingShowcase.CameraSystem;
using LightingShowcase.Math3D;
using LightingShowcase.SceneGraph;

namespace LightingShowcase.Composer;

/// <summary>One rig joint for the animate UI: its path, display name, and group id.</summary>
internal sealed record RigJointInfo(int GroupId, string JointPath, string DisplayName);

/// <summary>One joint gizmo: its group, root flag, and world bounds.</summary>
internal sealed record RigJointGizmo(int GroupId, bool IsRoot, Aabb Bounds);

internal sealed partial class ComposerSceneSession
{
    private readonly HashSet<int> animateRigIds = new();

    /// <summary>Tracks open rig animate windows so the viewport can draw joint gizmos.</summary>
    public void SetRigAnimateOpen(int rigId, bool open)
    {
        sceneGate.Wait();
        try
        {
            if (open)
                animateRigIds.Add(rigId);
            else
                animateRigIds.Remove(rigId);
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Returns the world-bounds gizmos for every joint of every open animate rig.</summary>
    public IReadOnlyList<RigJointGizmo> GetRigJointGizmos()
    {
        sceneGate.Wait();
        try
        {
            List<RigJointGizmo> gizmos = new();
            foreach (int rigId in animateRigIds)
            {
                SceneObjectGroup? rig = scene.GroupById(rigId);
                if (rig == null || !MotionRig.IsRig(rig))
                    continue;
                foreach (MotionRig.Joint joint in MotionRig.EnumerateJoints(rig))
                {
                    if (!joint.Group.Visible)
                        continue;
                    // GetWorldBounds stops at the group itself; compose the ancestors
                    // so rings land in world space for nested posed parts.
                    Aabb bounds = TransformMemberBoundsToWorld(
                        joint.Group, joint.Group.GetWorldBounds(includeHidden: true));
                    gizmos.Add(new RigJointGizmo(joint.Group.Id, joint.JointPath == "root", bounds));
                }
            }
            return gizmos;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Returns true when the object is a rig root with limb members.</summary>
    public bool IsRigGroup(int objectId)
    {
        sceneGate.Wait();
        try
        {
            SceneObjectGroup? group = scene.GroupById(objectId);
            return group != null && MotionRig.IsRig(group);
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Returns the rig joints for a rig root, or empty when it is not a rig.</summary>
    public IReadOnlyList<RigJointInfo> GetRigJoints(int rigId)
    {
        sceneGate.Wait();
        try
        {
            SceneObjectGroup? rig = scene.GroupById(rigId);
            if (rig == null || !MotionRig.IsRig(rig))
                return Array.Empty<RigJointInfo>();
            return MotionRig.EnumerateJoints(rig)
                .Select(static joint => new RigJointInfo(joint.Group.Id, joint.JointPath, joint.DisplayName))
                .ToArray();
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Reads the editable pose track for one rig root, or the reason it cannot load.</summary>
    public (RigPoseTrack? Track, string? Error) GetRigPoseTrack(int rigId)
    {
        sceneGate.Wait();
        try
        {
            SceneObjectGroup? rig = scene.GroupById(rigId);
            if (rig == null)
                return (null, "The rig no longer exists.");
            if (!MotionRig.IsRig(rig))
                return (null, $"'{rig.Name}' is not a rigged figure.");
            return RigPoseTrack.TryRead(scene, scene.MotionScript, rig.Name, out RigPoseTrack? track, out string error)
                ? (track, null)
                : (null, error);
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>
    /// Captures a named rig pose key at the given time, regenerating the script
    /// with pose markers and expanding it. Joint poses arrive by joint path.
    /// </summary>
    public (string Script, int TrackCount, int KeyCount, int PrunedCast) SetRigPoseKey(
        int rigId,
        double timeSeconds,
        string? keyName,
        IReadOnlyDictionary<string, MotionPose> joints,
        IReadOnlyDictionary<int, MotionPose>? restPoses)
    {
        if (joints == null) throw new ArgumentNullException(nameof(joints));
        if (timeSeconds < 0 || !double.IsFinite(timeSeconds))
            throw new ArgumentOutOfRangeException(nameof(timeSeconds));
        sceneGate.Wait();
        try
        {
            SceneObjectGroup? rig = scene.GroupById(rigId)
                ?? throw new ArgumentException("The rig no longer exists.", nameof(rigId));
            if (!MotionRig.IsRig(rig))
                throw new ArgumentException($"'{rig.Name}' is not a rigged figure.", nameof(rigId));
            ManualFlatScript flat = string.IsNullOrWhiteSpace(scene.MotionScript)
                ? MotionScriptManual.Empty("Studio")
                : MotionScriptManual.ReadFlat(scene, scene.MotionScript, restPoses);
            string alias = MotionScriptManual.AliasForRig(flat, rig.Name);
            List<MotionScriptManual.RigPoseInput> inputs = new(joints.Count);
            foreach ((string jointPath, MotionPose live) in joints)
            {
                SceneObjectGroup? leaf = jointPath == "root"
                    ? rig
                    : MotionRig.TryFindMember(rig, JointTargetPath(alias, jointPath));
                if (leaf == null)
                    throw new ArgumentException($"The rig has no joint '{jointPath}'.", nameof(joints));
                MotionPose rest = restPoses != null && restPoses.TryGetValue(leaf.Id, out MotionPose? snapshot) && snapshot != null
                    ? snapshot
                    : new MotionPose(leaf.Position, leaf.Rotation, leaf.Scale);
                inputs.Add(new MotionScriptManual.RigPoseInput(jointPath, leaf.Name, rest, live));
            }
            MotionScriptManual.CaptureRigPose(flat, alias, rig.Name, inputs, timeSeconds, scene.MovieSettings.Fps, keyName);
            int pruned = MotionScriptManual.PruneMissingGroups(flat, scene);
            scene.MotionScript = MotionScriptManual.EmitPoses(scene, flat, restPoses);
            (int tracks, int keys) = restPoses == null
                ? scene.ExpandMotionScript()
                : scene.ExpandMotionScriptWithRest(restPoses);
            RebuildSelectionOverlayCache();
            return (scene.MotionScript, tracks, keys, pruned);
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>
    /// Integrates a viewport drag into the timeline: keys every dragged joint
    /// from its timeline pose at the range start to its dragged pose at the
    /// range end, and records the named action. Dragged poses come from the
    /// snapshot so later scrubbing cannot disturb them.
    /// </summary>
    public (string Script, int TrackCount, int KeyCount) IntegrateRigDrag(
        int rigId,
        IReadOnlyList<int> targetIds,
        string name,
        double fromSeconds,
        double toSeconds,
        IReadOnlyDictionary<int, MotionPose> liveSnapshot,
        IReadOnlyDictionary<int, MotionPose>? restPoses)
    {
        if (targetIds == null) throw new ArgumentNullException(nameof(targetIds));
        if (liveSnapshot == null) throw new ArgumentNullException(nameof(liveSnapshot));
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("An action description is required.", nameof(name));
        if (!double.IsFinite(fromSeconds) || !double.IsFinite(toSeconds) || fromSeconds < 0 || toSeconds <= fromSeconds)
            throw new ArgumentOutOfRangeException(nameof(toSeconds), "The action end must be after its start.");
        if (targetIds.Count == 0)
            throw new ArgumentException("At least one dragged joint is required.", nameof(targetIds));
        sceneGate.Wait();
        try
        {
            SceneObjectGroup? rig = scene.GroupById(rigId)
                ?? throw new ArgumentException("The rig no longer exists.", nameof(rigId));
            if (!MotionRig.IsRig(rig))
                throw new ArgumentException($"'{rig.Name}' is not a rigged figure.", nameof(rigId));
            Dictionary<int, MotionRig.Joint> joints = MotionRig.EnumerateJoints(rig)
                .ToDictionary(static joint => joint.Group.Id);
            foreach (int targetId in targetIds)
            {
                if (!joints.ContainsKey(targetId))
                    throw new ArgumentException("Dragged objects must all be joints of the rig.", nameof(targetIds));
            }
            ManualFlatScript flat = string.IsNullOrWhiteSpace(scene.MotionScript)
                ? MotionScriptManual.Empty("Studio")
                : MotionScriptManual.ReadFlat(scene, scene.MotionScript, restPoses);
            string alias = MotionScriptManual.AliasForRig(flat, rig.Name);
            int fps = scene.MovieSettings.Fps;
            int fromFrame = (int)Math.Round(fromSeconds * fps);
            List<MotionScriptManual.RigPoseInput> fromInputs = new(targetIds.Count);
            List<MotionScriptManual.RigPoseInput> toInputs = new(targetIds.Count);
            foreach (int targetId in targetIds.Distinct())
            {
                MotionRig.Joint joint = joints[targetId];
                if (!liveSnapshot.TryGetValue(targetId, out MotionPose? dragged) || dragged == null)
                    throw new ArgumentException($"The drag snapshot is missing '{joint.DisplayName}'.", nameof(liveSnapshot));
                MotionPose rest = RestOf(joint.Group, restPoses);
                MotionPose start = scene.MotionTracks
                    .FirstOrDefault(track => track.ObjectId == targetId)?.Sample(fromFrame) ?? rest;
                fromInputs.Add(new MotionScriptManual.RigPoseInput(joint.JointPath, joint.Group.Name, rest, start));
                toInputs.Add(new MotionScriptManual.RigPoseInput(joint.JointPath, joint.Group.Name, rest, dragged));
            }
            string? fromName = MotionScriptManual.KeyNameFor(flat, fromSeconds);
            string? toName = MotionScriptManual.KeyNameFor(flat, toSeconds);
            MotionScriptManual.CaptureRigPose(flat, alias, rig.Name, fromInputs, fromSeconds, fps, fromName);
            MotionScriptManual.CaptureRigPose(flat, alias, rig.Name, toInputs, toSeconds, fps, toName);
            flat.Actions.RemoveAll(action => action.Name == name.Trim());
            flat.Actions.Add(new PoseAction(name.Trim(), fromSeconds, toSeconds));
            MotionScriptManual.PruneMissingGroups(flat, scene);
            scene.MotionScript = MotionScriptManual.EmitPoses(scene, flat, restPoses);
            (int tracks, int keys) = restPoses == null
                ? scene.ExpandMotionScript()
                : scene.ExpandMotionScriptWithRest(restPoses);
            RebuildSelectionOverlayCache();
            return (scene.MotionScript, tracks, keys);
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Deletes the rig pose key at the given time, regenerating the script.</summary>
    public (string Script, int TrackCount, int KeyCount) DeleteRigPoseKey(
        int rigId,
        double timeSeconds,
        IReadOnlyDictionary<int, MotionPose>? restPoses)
    {
        sceneGate.Wait();
        try
        {
            SceneObjectGroup? rig = scene.GroupById(rigId)
                ?? throw new ArgumentException("The rig no longer exists.", nameof(rigId));
            if (string.IsNullOrWhiteSpace(scene.MotionScript))
                throw new MotionScriptException(0, "There are no pose keys to delete.");
            ManualFlatScript flat = MotionScriptManual.ReadFlat(scene, scene.MotionScript, restPoses);
            ManualCastEntry? cast = flat.Cast.FirstOrDefault(entry => entry.IsRig && entry.SceneName == rig.Name);
            if (cast == null || !MotionScriptManual.DeleteRigPose(flat, cast.Alias, timeSeconds))
                throw new MotionScriptException(0, "There is no pose key at that time.");
            scene.MotionScript = MotionScriptManual.EmitPoses(scene, flat, restPoses);
            (int tracks, int keys) = restPoses == null
                ? scene.ExpandMotionScript()
                : scene.ExpandMotionScriptWithRest(restPoses);
            RebuildSelectionOverlayCache();
            return (scene.MotionScript, tracks, keys);
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>
    /// Solves a preview pose for one rig: the root exactly, limbs through the
    /// shared FK chains so previews match expanded motion. Rotations arrive in
    /// radians by joint path; missing joints hold their rest.
    /// </summary>
    public IReadOnlyDictionary<int, MotionPose> SolveRigPreview(
        int rigId,
        Vec3 rootPosition,
        IReadOnlyDictionary<string, Vec3> rotations,
        IReadOnlyDictionary<int, MotionPose>? restPoses)
    {
        if (rotations == null) throw new ArgumentNullException(nameof(rotations));
        sceneGate.Wait();
        try
        {
            SceneObjectGroup? rig = scene.GroupById(rigId);
            Dictionary<int, MotionPose> solved = new();
            if (rig == null || !MotionRig.IsRig(rig))
                return solved;
            MotionPose RestOf(SceneObjectGroup group) =>
                restPoses != null && restPoses.TryGetValue(group.Id, out MotionPose? snapshot) && snapshot != null
                    ? snapshot
                    : new MotionPose(group.Position, group.Rotation, group.Scale);
            MotionPose restRoot = RestOf(rig);
            solved[rig.Id] = new MotionPose(
                rootPosition,
                rotations.TryGetValue("root", out Vec3 rootRot) ? rootRot : restRoot.Rotation,
                restRoot.Scale);
            foreach (string side in MotionRig.Sides)
            {
                SolvePreviewChain(solved, rig, restPoses, rotations, side, MotionRig.LegParts);
                SolvePreviewChain(solved, rig, restPoses, rotations, side, MotionRig.ArmParts);
            }
            // Joints outside complete chains still preview their typed rotation.
            foreach (MotionRig.Joint joint in MotionRig.EnumerateJoints(rig))
            {
                if (joint.JointPath == "root" || solved.ContainsKey(joint.Group.Id) || !rotations.ContainsKey(joint.JointPath))
                    continue;
                MotionPose rest = RestOf(joint.Group);
                solved[joint.Group.Id] = new MotionPose(rest.Position, rotations[joint.JointPath], rest.Scale);
            }
            return solved;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Picks the nearest visible rig joint dot under normalized viewport coordinates.</summary>
    public int? PickRigJointDot(
        CameraDefinition camera,
        double normalizedX,
        double normalizedY,
        int width,
        int height)
    {
        ArgumentNullException.ThrowIfNull(camera);
        sceneGate.Wait();
        try
        {
            if (width <= 0 || height <= 0)
                return null;
            return ComposerOverlayRenderer.TryPickRigJointDot(
                CollectRigJointDots(), camera, width, height,
                normalizedX * width, normalizedY * height, out int groupId)
                ? groupId
                : null;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Returns the enclosing rig root id, or null when outside any rig.</summary>
    public int? TryGetEnclosingRigRoot(int objectId)
    {
        sceneGate.Wait();
        try
        {
            SceneObjectGroup? group = scene.GroupById(objectId);
            return group == null ? null : MotionRig.EnclosingRig(group)?.Id;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Captures live poses of every chain member around the given groups.</summary>
    public IReadOnlyDictionary<int, MotionPose> CaptureRigChainPoses(IEnumerable<int> ids)
    {
        if (ids == null) throw new ArgumentNullException(nameof(ids));
        sceneGate.Wait();
        try
        {
            Dictionary<int, MotionPose> poses = new();
            foreach (SceneObjectGroup group in MotionFk.ChainGroups(scene, ids))
                poses[group.Id] = new MotionPose(group.Position, group.Rotation, group.Scale);
            return poses;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>
    /// FK-follows every rig chain containing the given live-dragged groups.
    /// Chains pin from the rest poses so hips never drift mid-drag.
    /// </summary>
    public int FollowRigDrag(
        IEnumerable<int> ids,
        IReadOnlyDictionary<int, IReadOnlyDictionary<int, MotionPose>> restByRig)
    {
        if (ids == null) throw new ArgumentNullException(nameof(ids));
        if (restByRig == null) throw new ArgumentNullException(nameof(restByRig));
        sceneGate.Wait();
        try
        {
            return MotionFk.FollowDrag(scene, ids, restByRig);
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Rebuilds geometry after a transient rig posing drag, without undo or bake.</summary>
    public void FinishRigDragPose()
    {
        sceneGate.Wait();
        try
        {
            scene.RebuildWorldGeometry();
            RebuildSelectionOverlayCache();
            RefreshRendererCachesAfterGeometryBake(CancellationToken.None);
        }
        finally
        {
            sceneGate.Release();
        }
    }

    private static IReadOnlyList<string> JointTargetPath(string alias, string jointPath)
    {
        List<string> path = new() { alias };
        path.AddRange(jointPath.Split('.'));
        return path;
    }

    private static void SolvePreviewChain(
        Dictionary<int, MotionPose> solved,
        SceneObjectGroup rig,
        IReadOnlyDictionary<int, MotionPose>? restPoses,
        IReadOnlyDictionary<string, Vec3> rotations,
        string side,
        string[] parts)
    {
        SceneObjectGroup?[] groups = parts
            .Select(part => rig.SelfAndDescendants().FirstOrDefault(g =>
                g.Name.Equals((side == "near" ? "Near " : "Far ") + MotionRig.PartDisplayName(part), StringComparison.OrdinalIgnoreCase)))
            .ToArray();
        if (groups.Any(static g => g == null))
            return;
        MotionPose[] rests = groups.Select(group => RestOf(group!, restPoses)).ToArray();
        MotionFk.Chain chain = MotionFk.Build(
            groups[0]!.Id, groups[1]!.Id, groups[2]!.Id, rests[0], rests[1], rests[2]);
        Vec3[] rots = new Vec3[3];
        for (int i = 0; i < 3; i++)
        {
            string jointPath = side + "." + parts[i];
            rots[i] = rotations.TryGetValue(jointPath, out Vec3 typed) ? typed : rests[i].Rotation;
        }
        (MotionPose solved0, MotionPose solved1, MotionPose solved2) = MotionFk.Solve(
            chain, rots[0], rots[1], rots[2], rests[0].Scale, rests[1].Scale, rests[2].Scale, 1.0, 1.0, 1.0);
        solved[groups[0]!.Id] = solved0;
        solved[groups[1]!.Id] = solved1;
        solved[groups[2]!.Id] = solved2;
    }

    private static MotionPose RestOf(SceneObjectGroup group, IReadOnlyDictionary<int, MotionPose>? restPoses) =>
        restPoses != null && restPoses.TryGetValue(group.Id, out MotionPose? snapshot) && snapshot != null
            ? snapshot
            : new MotionPose(group.Position, group.Rotation, group.Scale);
}
