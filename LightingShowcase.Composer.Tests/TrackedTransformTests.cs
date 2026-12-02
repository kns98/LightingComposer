using LightingShowcase.Composer;
using LightingShowcase.Math3D;
using LightingShowcase.SceneGraph;
using Xunit;

namespace LightingShowcase.Composer.Tests;

public sealed class TrackedTransformTests
{
    private static readonly Vec3 PoseA = new(1.0, 2.0, 3.0);
    private static readonly Vec3 RotA = new(0.1, 0.2, 0.3);
    private static readonly Vec3 PoseB = new(4.0, 5.0, 6.0);
    private static readonly Vec3 RotB = new(0.4, 0.5, 0.6);
    private static readonly Vec3 One = new(1.0, 1.0, 1.0);
    private static readonly Vec3 Two = new(2.0, 2.0, 2.0);

    private static (int Parent, int Thigh, int Shin) BuildRig(ComposerSceneSession session)
    {
        int thigh = session.InsertPrimitive("Cube");
        int shin = session.InsertPrimitive("Cube");
        int? parent = session.GroupObjects(new[] { thigh, shin }, "rig");
        Assert.True(parent.HasValue);
        return (parent.Value, thigh, shin);
    }

    private static void AddTrackKey(ComposerSceneSession session, int id, Vec3 position, Vec3 rotation, Vec3 scale)
    {
        session.WithScene(scene =>
        {
            scene.GetOrAddMotionTrack(id).AddKey(new MotionKeyframe(0, position, rotation, scale));
            return 0;
        }, CancellationToken.None);
    }

    private static Vec3 PivotOf(ComposerSceneSession session, int id) =>
        session.WithScene(scene => scene.GroupById(id)!.Pivot, CancellationToken.None);

    private static Aabb LiveWorldBounds(ComposerSceneSession session, int id) =>
        session.WithScene(scene =>
        {
            // GetWorldBounds stops at the group itself, so compose every
            // subtree vertex through its own full chain for true world space.
            SceneObjectGroup group = scene.GroupById(id)!;
            bool hasPoint = false;
            Vec3 min = Vec3.Zero;
            Vec3 max = Vec3.Zero;
            foreach (SceneObjectGroup node in group.SelfAndDescendants())
            {
                foreach (Triangle triangle in node.LocalTriangles)
                {
                    foreach (Vec3 vertex in new[] { triangle.A, triangle.B, triangle.C })
                    {
                        Vec3 world = node.TransformPointToWorld(vertex);
                        if (!hasPoint)
                        {
                            min = world;
                            max = world;
                            hasPoint = true;
                        }
                        else
                        {
                            min = new Vec3(Math.Min(min.X, world.X), Math.Min(min.Y, world.Y), Math.Min(min.Z, world.Z));
                            max = new Vec3(Math.Max(max.X, world.X), Math.Max(max.Y, world.Y), Math.Max(max.Z, world.Z));
                        }
                    }
                }
            }
            return new Aabb(min, max);
        }, CancellationToken.None);

    private static void AssertAabbsNear(Aabb expected, Aabb actual, double tolerance = 1e-9)
    {
        double delta = Math.Max((expected.Min - actual.Min).Length(), (expected.Max - actual.Max).Length());
        Assert.True(delta <= tolerance, $"Bounds differ by {delta}.");
    }

    [Fact]
    public void OverlayBoundsMatchWorldBoundsForPosedNestedPart()
    {
        using ComposerSceneSession session = new();
        (int parent, int thigh, _) = BuildRig(session);
        AddTrackKey(session, thigh, PoseA, RotA, One);
        Assert.True(session.UpdateTransformTarget(parent, new Vec3(10, 0, 0), new Vec3(0, 0.3, 0), One));
        Assert.True(session.UpdateTransformTarget(thigh, PoseA, RotA, One));
        Assert.True(session.SetSelectedObject(thigh));

        Aabb? overlay = session.GetSelectionOverlayBoundsForTests();
        Assert.NotNull(overlay);
        AssertAabbsNear(LiveWorldBounds(session, thigh), overlay!.Value);

        // A mid-drag field change must move the gizmo with no cache rebuild.
        Assert.True(session.UpdateTransformTarget(thigh, PoseB, RotB, One));
        Aabb? moved = session.GetSelectionOverlayBoundsForTests();
        Assert.NotNull(moved);
        AssertAabbsNear(LiveWorldBounds(session, thigh), moved!.Value);
    }

    [Fact]
    public void PressReleaseCommitOnTrackedPartIsNoOp()
    {
        using ComposerSceneSession session = new();
        (_, int thigh, _) = BuildRig(session);
        AddTrackKey(session, thigh, PoseA, RotA, One);
        Assert.True(session.UpdateTransformTarget(thigh, PoseA, RotA, One));
        ulong localHash = session.GetModelEvidence(thigh)!.LocalGeometryHash;
        Vec3 pivot = PivotOf(session, thigh);
        long revision = session.GetModelEvidence(thigh)!.SceneRevision;
        bool undoBefore = session.CanUndo;
        string? undoDescriptionBefore = session.UndoDescription;

        // Releasing the pointer reapplies the unchanged preview, then commits.
        Assert.True(session.UpdateTransformTarget(thigh, PoseA, RotA, One));
        int committed = session.CommitPendingTransforms(new[] { new PendingTransformEdit(thigh, PoseA, RotA, One) });

        Assert.Equal(0, committed);
        Assert.Equal(undoBefore, session.CanUndo);
        Assert.Equal(undoDescriptionBefore, session.UndoDescription);
        Assert.Equal(revision, session.GetModelEvidence(thigh)!.SceneRevision);
        Assert.Equal(localHash, session.GetModelEvidence(thigh)!.LocalGeometryHash);
        Assert.Equal(pivot, PivotOf(session, thigh));
        Assert.Equal(PoseA, session.GetObjectState(thigh)!.Position);
    }

    [Fact]
    public void DragCommitOnTrackedPartPreservesRestAndUndoesExactly()
    {
        using ComposerSceneSession session = new();
        (_, int thigh, _) = BuildRig(session);
        AddTrackKey(session, thigh, PoseA, RotA, One);
        Assert.True(session.UpdateTransformTarget(thigh, PoseA, RotA, One));
        ulong localHash = session.GetModelEvidence(thigh)!.LocalGeometryHash;
        Vec3 pivot = PivotOf(session, thigh);

        Assert.True(session.UpdateTransformTarget(thigh, PoseB, RotB, Two));
        int committed = session.CommitPendingTransforms(new[] { new PendingTransformEdit(thigh, PoseA, RotA, One) });

        Assert.Equal(1, committed);
        Assert.True(session.CanUndo);
        Assert.Equal("Transform object", session.UndoDescription);
        Assert.Equal(PoseB, session.GetObjectState(thigh)!.Position);
        Assert.Equal(RotB, session.GetObjectState(thigh)!.Rotation);
        Assert.Equal(Two, session.GetObjectState(thigh)!.Scale);
        Assert.Equal(localHash, session.GetModelEvidence(thigh)!.LocalGeometryHash);
        Assert.Equal(pivot, PivotOf(session, thigh));

        Assert.Equal(thigh, session.Undo());
        Assert.Equal(PoseA, session.GetObjectState(thigh)!.Position);
        Assert.Equal(RotA, session.GetObjectState(thigh)!.Rotation);
        Assert.Equal(One, session.GetObjectState(thigh)!.Scale);
        Assert.Equal(localHash, session.GetModelEvidence(thigh)!.LocalGeometryHash);

        Assert.Equal(thigh, session.Redo());
        Assert.Equal(PoseB, session.GetObjectState(thigh)!.Position);
        Assert.Equal(localHash, session.GetModelEvidence(thigh)!.LocalGeometryHash);
    }

    [Fact]
    public void DragCommitOnUntrackedPartStillBakes()
    {
        using ComposerSceneSession session = new();
        int cube = session.InsertPrimitive("Cube");
        ulong localHash = session.GetModelEvidence(cube)!.LocalGeometryHash;

        Assert.True(session.UpdateTransformTarget(cube, PoseB, RotB, One));
        int committed = session.CommitPendingTransforms(new[] { new PendingTransformEdit(cube, Vec3.Zero, Vec3.Zero, One) });

        Assert.Equal(1, committed);
        ComposerObjectState state = session.GetObjectState(cube)!;
        Assert.True(Math.Abs(state.Position.X) <= 1e-8 && Math.Abs(state.Position.Y) <= 1e-8 && Math.Abs(state.Position.Z) <= 1e-8);
        Assert.True(Math.Abs(state.Rotation.X) <= 1e-8 && Math.Abs(state.Rotation.Y) <= 1e-8 && Math.Abs(state.Rotation.Z) <= 1e-8);
        Assert.True(Math.Abs(state.Scale.X - 1.0) <= 1e-8 && Math.Abs(state.Scale.Y - 1.0) <= 1e-8 && Math.Abs(state.Scale.Z - 1.0) <= 1e-8);
        Assert.NotEqual(localHash, session.GetModelEvidence(cube)!.LocalGeometryHash);

        session.Undo();
        Assert.Equal(localHash, session.GetModelEvidence(cube)!.LocalGeometryHash);
    }

    [Fact]
    public void CancelRestoresDragStartOnTrackedPart()
    {
        using ComposerSceneSession session = new();
        (_, int thigh, _) = BuildRig(session);
        AddTrackKey(session, thigh, PoseA, RotA, One);
        Assert.True(session.UpdateTransformTarget(thigh, PoseA, RotA, One));
        ulong localHash = session.GetModelEvidence(thigh)!.LocalGeometryHash;

        Assert.True(session.UpdateTransformTarget(thigh, PoseB, RotB, Two));
        bool undoBefore = session.CanUndo;
        string? undoDescriptionBefore = session.UndoDescription;
        int restored = session.CancelPendingTransforms(new[] { new PendingTransformEdit(thigh, PoseA, RotA, One) });

        Assert.Equal(1, restored);
        Assert.Equal(undoBefore, session.CanUndo);
        Assert.Equal(undoDescriptionBefore, session.UndoDescription);
        Assert.Equal(PoseA, session.GetObjectState(thigh)!.Position);
        Assert.Equal(RotA, session.GetObjectState(thigh)!.Rotation);
        Assert.Equal(One, session.GetObjectState(thigh)!.Scale);
        Assert.Equal(localHash, session.GetModelEvidence(thigh)!.LocalGeometryHash);
    }

    [Fact]
    public void InspectorApplyOnTrackedPartPreservesRest()
    {
        using ComposerSceneSession session = new();
        (_, int thigh, _) = BuildRig(session);
        AddTrackKey(session, thigh, PoseA, RotA, One);
        Assert.True(session.UpdateTransformTarget(thigh, PoseA, RotA, One));
        ulong localHash = session.GetModelEvidence(thigh)!.LocalGeometryHash;
        Vec3 pivot = PivotOf(session, thigh);

        Assert.True(session.UpdateObject(thigh, string.Empty, true, PoseB, RotB, Two));

        Assert.Equal("Transform object", session.UndoDescription);
        Assert.Equal(PoseB, session.GetObjectState(thigh)!.Position);
        Assert.Equal(RotB, session.GetObjectState(thigh)!.Rotation);
        Assert.Equal(Two, session.GetObjectState(thigh)!.Scale);
        Assert.Equal(localHash, session.GetModelEvidence(thigh)!.LocalGeometryHash);
        Assert.Equal(pivot, PivotOf(session, thigh));

        session.Undo();
        Assert.Equal(PoseA, session.GetObjectState(thigh)!.Position);
        Assert.Equal(localHash, session.GetModelEvidence(thigh)!.LocalGeometryHash);
    }

    [Fact]
    public void InspectorNoOpApplyRecordsNothing()
    {
        using ComposerSceneSession session = new();
        int cube = session.InsertPrimitive("Cube");
        long revision = session.GetModelEvidence(cube)!.SceneRevision;
        bool undoBefore = session.CanUndo;
        string? undoDescriptionBefore = session.UndoDescription;

        Assert.True(session.UpdateObject(cube, string.Empty, true, Vec3.Zero, Vec3.Zero, One));

        Assert.Equal(undoBefore, session.CanUndo);
        Assert.Equal(undoDescriptionBefore, session.UndoDescription);
        Assert.Equal(revision, session.GetModelEvidence(cube)!.SceneRevision);
    }

    [Fact]
    public void InspectorApplyWithinDisplayRoundingIsNoOp()
    {
        using ComposerSceneSession session = new();
        int cube = session.InsertPrimitive("Cube");
        Vec3 precise = new(0.123456789, -2.345678901, 3.456789012);
        Assert.True(session.UpdateTransformTarget(cube, precise, Vec3.Zero, One));
        long revision = session.GetModelEvidence(cube)!.SceneRevision;
        bool undoBefore = session.CanUndo;
        string? undoDescriptionBefore = session.UndoDescription;

        // Re-applying the six-decimal display text must not count as a change.
        Assert.True(session.UpdateObject(cube, string.Empty, true, new Vec3(0.123457, -2.345679, 3.456789), Vec3.Zero, One));

        Assert.Equal(undoBefore, session.CanUndo);
        Assert.Equal(undoDescriptionBefore, session.UndoDescription);
        Assert.Equal(revision, session.GetModelEvidence(cube)!.SceneRevision);
        Assert.Equal(precise, session.GetObjectState(cube)!.Position);
    }

    [Fact]
    public void ScrubKeepsParentOverlayOnLiveWorld()
    {
        using ComposerSceneSession session = new();
        (int parent, int thigh, int shin) = BuildRig(session);
        session.SetSelectedObject(parent);
        Assert.Equal(parent, session.SelectedObjectId);

        Dictionary<int, MotionPose> frameA = new()
        {
            [parent] = new MotionPose(Vec3.Zero, Vec3.Zero, One),
            [thigh] = new MotionPose(PoseA, RotA, One),
            [shin] = new MotionPose(Vec3.Zero, Vec3.Zero, One)
        };
        session.ApplyStudioPoses(frameA);
        Aabb? overlayA = session.GetSelectionOverlayBoundsForTests();
        Assert.NotNull(overlayA);
        AssertAabbsNear(LiveWorldBounds(session, parent), overlayA!.Value);

        Dictionary<int, MotionPose> frameB = new()
        {
            [parent] = new MotionPose(Vec3.Zero, Vec3.Zero, One),
            [thigh] = new MotionPose(PoseB, RotB, Two),
            [shin] = new MotionPose(Vec3.Zero, Vec3.Zero, One)
        };
        session.ApplyStudioPoses(frameB);
        Aabb? overlayB = session.GetSelectionOverlayBoundsForTests();
        Assert.NotNull(overlayB);
        AssertAabbsNear(LiveWorldBounds(session, parent), overlayB!.Value);
    }

    [Fact]
    public void HasMotionTrackDoesNotCreateTracks()
    {
        using ComposerSceneSession session = new();
        int cube = session.InsertPrimitive("Cube");
        Assert.False(session.HasMotionTrack(cube));
        int before = session.WithScene(scene => scene.MotionTracks.Count, CancellationToken.None);

        Assert.False(session.HasMotionTrack(cube));

        Assert.Equal(before, session.WithScene(scene => scene.MotionTracks.Count, CancellationToken.None));
        AddTrackKey(session, cube, Vec3.Zero, Vec3.Zero, One);
        Assert.True(session.HasMotionTrack(cube));
    }

    [Fact]
    public void MixedCommitRoutesEachTargetAndUndoesTogether()
    {
        using ComposerSceneSession session = new();
        (_, int thigh, _) = BuildRig(session);
        int prop = session.InsertPrimitive("Cube");
        AddTrackKey(session, thigh, PoseA, RotA, One);
        Assert.True(session.UpdateTransformTarget(thigh, PoseA, RotA, One));
        ulong thighHash = session.GetModelEvidence(thigh)!.LocalGeometryHash;
        ulong propHash = session.GetModelEvidence(prop)!.LocalGeometryHash;

        Assert.True(session.UpdateTransformTarget(thigh, PoseB, RotB, One));
        Assert.True(session.UpdateTransformTarget(prop, PoseB, RotB, One));
        int committed = session.CommitPendingTransforms(new[]
        {
            new PendingTransformEdit(thigh, PoseA, RotA, One),
            new PendingTransformEdit(prop, Vec3.Zero, Vec3.Zero, One)
        });

        Assert.Equal(2, committed);
        Assert.Equal("Transform 2 objects", session.UndoDescription);
        Assert.Equal(PoseB, session.GetObjectState(thigh)!.Position);
        Assert.Equal(thighHash, session.GetModelEvidence(thigh)!.LocalGeometryHash);
        ComposerObjectState propState = session.GetObjectState(prop)!;
        Assert.True(Math.Abs(propState.Position.X) <= 1e-8 && Math.Abs(propState.Position.Y) <= 1e-8 && Math.Abs(propState.Position.Z) <= 1e-8);
        Assert.NotEqual(propHash, session.GetModelEvidence(prop)!.LocalGeometryHash);

        Assert.Equal(thigh, session.Undo());
        Assert.Equal(PoseA, session.GetObjectState(thigh)!.Position);
        Assert.Equal(thighHash, session.GetModelEvidence(thigh)!.LocalGeometryHash);
        Assert.Equal(propHash, session.GetModelEvidence(prop)!.LocalGeometryHash);
    }

    [Fact]
    public void VulkanTransformPreviewAbsentWithoutActiveDrag()
    {
        using ComposerSceneSession session = new();
        (_, int thigh, _) = BuildRig(session);
        AddTrackKey(session, thigh, PoseA, RotA, One);
        Assert.True(session.UpdateTransformTarget(thigh, PoseA, RotA, One));
        Assert.True(session.SetSelectedObject(thigh));

        Assert.Null(session.CreateVulkanTransformPreviewForTests());
    }

    [Fact]
    public void VulkanTransformPreviewExpressesDragDelta()
    {
        using ComposerSceneSession session = new();
        (_, int thigh, _) = BuildRig(session);
        Assert.True(session.UpdateTransformTarget(thigh, PoseA, RotA, One));
        Assert.True(session.SetSelectedObject(thigh));
        session.BeginTransformPreview(new[] { new PendingTransformEdit(thigh, PoseA, RotA, One) });

        Assert.True(session.UpdateTransformTarget(thigh, PoseB, RotB, Two));
        var preview = session.CreateVulkanTransformPreviewForTests();
        Assert.NotNull(preview);
        Assert.Equal(PoseB - PoseA, preview!.Position);
        Assert.Equal(RotB - RotA, preview.Rotation);
        Assert.Equal(new Vec3(Two.X / One.X, Two.Y / One.Y, Two.Z / One.Z), preview.Scale);

        session.EndTransformPreview();
        Assert.Null(session.CreateVulkanTransformPreviewForTests());
    }
}
