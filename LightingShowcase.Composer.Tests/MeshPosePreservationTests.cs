using LightingShowcase.CameraSystem;
using LightingShowcase.Composer;
using LightingShowcase.Math3D;
using LightingShowcase.SceneGraph;
using Xunit;

namespace LightingShowcase.Composer.Tests;

public sealed class MeshPosePreservationTests
{
    private static readonly Vec3 RestPosition = new(1.0, 2.0, 3.0);
    private static readonly Vec3 RestRotation = new(0.1, 0.2, 0.3);
    private static readonly Vec3 One = new(1.0, 1.0, 1.0);

    private static int BuildPosedPart(ComposerSceneSession session)
    {
        int cube = session.InsertPrimitive("Cube");
        int other = session.InsertPrimitive("Cube");
        int? parent = session.GroupObjects(new[] { cube, other }, "rig");
        Assert.True(parent.HasValue);
        Assert.True(session.UpdateTransformTarget(parent.Value, new Vec3(10, 0, 0), new Vec3(0, 0.3, 0), One));
        Assert.True(session.UpdateTransformTarget(cube, RestPosition, RestRotation, One));
        session.WithScene(scene => { scene.RebuildWorldGeometry(); return 0; }, CancellationToken.None);
        return cube;
    }

    private static CameraDefinition FrameCamera(ComposerSceneSession session, int id)
    {
        Vec3 center = session.WithScene(scene =>
        {
            SceneObjectGroup group = scene.GroupById(id)!;
            Aabb bounds = group.GetWorldBounds(includeHidden: true);
            Vec3 local = (bounds.Min + bounds.Max) * 0.5;
            return group.Parent == null ? local : group.Parent.TransformPointToWorld(local);
        }, CancellationToken.None);
        return new CameraDefinition() { Position = center + new Vec3(0, 0.6, -3.0), Target = center };
    }

    private static ComposerMeshPickResult ScanPick(ComposerSceneSession session, CameraDefinition camera, int width, int height, ComposerSelectionMode mode)
    {
        for (double ny = 0.1; ny <= 0.9; ny += 0.025)
            for (double nx = 0.1; nx <= 0.9; nx += 0.025)
            {
                ComposerMeshPickResult? pick = session.PickMeshElement(camera, nx, ny, width, height, mode);
                if (pick != null)
                    return pick;
            }
        throw new InvalidOperationException("No mesh element picked.");
    }

    private static Vec3 PivotOf(ComposerSceneSession session, int id) =>
        session.WithScene(scene => scene.GroupById(id)!.Pivot, CancellationToken.None);

    private static Triangle[] LocalTriangles(ComposerSceneSession session, int id) =>
        session.WithScene(scene => scene.GroupById(id)!.LocalTriangles.ToArray(), CancellationToken.None);

    private static int PixelDiff(uint[] a, uint[] b)
    {
        int n = 0;
        for (int i = 0; i < a.Length && i < b.Length; i++)
            if (a[i] != b[i])
                n++;
        return n;
    }

    [Fact]
    public void VertexSelectAloneChangesNothing()
    {
        using ComposerSceneSession session = new();
        int cube = BuildPosedPart(session);
        CameraDefinition camera = FrameCamera(session, cube);
        ulong localHash = session.GetModelEvidence(cube)!.LocalGeometryHash;
        Vec3 pivot = PivotOf(session, cube);
        long revision = session.GetModelEvidence(cube)!.SceneRevision;
        bool undoBefore = session.CanUndo;
        string? undoDescriptionBefore = session.UndoDescription;

        ComposerMeshPickResult pick = ScanPick(session, camera, 320, 240, ComposerSelectionMode.Vertex);

        Assert.Equal(cube, pick.GroupId);
        Assert.Equal(localHash, session.GetModelEvidence(cube)!.LocalGeometryHash);
        Assert.Equal(RestPosition, session.GetObjectState(cube)!.Position);
        Assert.Equal(pivot, PivotOf(session, cube));
        Assert.Equal(revision, session.GetModelEvidence(cube)!.SceneRevision);
        Assert.Equal(undoBefore, session.CanUndo);
        Assert.Equal(undoDescriptionBefore, session.UndoDescription);
    }

    [Fact]
    public void MeshMoveCommitOnPosedPartPreservesFieldsAndPivots()
    {
        using ComposerSceneSession session = new();
        int cube = BuildPosedPart(session);
        CameraDefinition camera = FrameCamera(session, cube);
        ScanPick(session, camera, 320, 240, ComposerSelectionMode.Vertex);
        Triangle[] before = LocalTriangles(session, cube);
        Vec3 pivot = PivotOf(session, cube);

        Assert.True(session.UpdateMeshElementMovePreview(cube, new Vec3(0.1, 0, 0)));
        Assert.True(session.CommitMeshElementMove(cube));

        Assert.Equal("Move vertex", session.UndoDescription);
        Assert.Equal(RestPosition, session.GetObjectState(cube)!.Position);
        Assert.Equal(RestRotation, session.GetObjectState(cube)!.Rotation);
        Assert.Equal(One, session.GetObjectState(cube)!.Scale);
        Assert.Equal(pivot, PivotOf(session, cube));
        Triangle[] after = LocalTriangles(session, cube);
        Assert.Equal(before.Length, after.Length);
        int untouched = 0;
        for (int i = 0; i < before.Length; i++)
            if (ReferenceEquals(before[i], after[i]))
                untouched++;
        Assert.True(untouched > 0 && untouched < before.Length, $"Untouched triangles: {untouched} of {before.Length}.");
    }

    [Fact]
    public void MeshMoveUndoRestoresTrianglesAndKeepsPose()
    {
        using ComposerSceneSession session = new();
        int cube = BuildPosedPart(session);
        CameraDefinition camera = FrameCamera(session, cube);
        ScanPick(session, camera, 320, 240, ComposerSelectionMode.Vertex);
        ulong localHash = session.GetModelEvidence(cube)!.LocalGeometryHash;
        Vec3 pivot = PivotOf(session, cube);

        Assert.True(session.UpdateMeshElementMovePreview(cube, new Vec3(0.1, 0, 0)));
        Assert.True(session.CommitMeshElementMove(cube));
        ulong committedHash = session.GetModelEvidence(cube)!.LocalGeometryHash;
        Assert.NotEqual(localHash, committedHash);

        Assert.Equal(cube, session.Undo());
        Assert.Equal(localHash, session.GetModelEvidence(cube)!.LocalGeometryHash);
        Assert.Equal(RestPosition, session.GetObjectState(cube)!.Position);
        Assert.Equal(pivot, PivotOf(session, cube));

        Assert.Equal(cube, session.Redo());
        Assert.Equal(committedHash, session.GetModelEvidence(cube)!.LocalGeometryHash);
        Assert.Equal(RestPosition, session.GetObjectState(cube)!.Position);
    }

    [Fact]
    public void MeshMoveCommitOnIdentityPartKeepsLegacyBehavior()
    {
        using ComposerSceneSession session = new();
        int cube = session.InsertPrimitive("Cube");
        CameraDefinition camera = FrameCamera(session, cube);
        ScanPick(session, camera, 320, 240, ComposerSelectionMode.Vertex);
        ulong localHash = session.GetModelEvidence(cube)!.LocalGeometryHash;

        Assert.True(session.UpdateMeshElementMovePreview(cube, new Vec3(0.1, 0, 0)));
        Assert.True(session.CommitMeshElementMove(cube));

        Assert.Equal("Move vertex", session.UndoDescription);
        ComposerObjectState state = session.GetObjectState(cube)!;
        Assert.True(Math.Abs(state.Position.X) <= 1e-8 && Math.Abs(state.Position.Y) <= 1e-8 && Math.Abs(state.Position.Z) <= 1e-8);
        Assert.NotEqual(localHash, session.GetModelEvidence(cube)!.LocalGeometryHash);

        session.Undo();
        Assert.Equal(localHash, session.GetModelEvidence(cube)!.LocalGeometryHash);
    }

    [Fact]
    public void ExtrudeOnPosedPartPreservesFields()
    {
        using ComposerSceneSession session = new();
        int cube = BuildPosedPart(session);
        CameraDefinition camera = FrameCamera(session, cube);
        ComposerMeshPickResult pick = ScanPick(session, camera, 320, 240, ComposerSelectionMode.Face);
        Assert.Equal(cube, pick.GroupId);
        int trianglesBefore = LocalTriangles(session, cube).Length;

        Assert.True(session.ExtrudeSelectedFace(cube, 0.1));

        Assert.Equal("Extrude face", session.UndoDescription);
        Assert.Equal(RestPosition, session.GetObjectState(cube)!.Position);
        Assert.True(LocalTriangles(session, cube).Length > trianglesBefore);

        session.Undo();
        Assert.Equal(trianglesBefore, LocalTriangles(session, cube).Length);
        Assert.Equal(RestPosition, session.GetObjectState(cube)!.Position);
    }

    [Fact]
    public void VulkanPreviewMatchesCommitOnPosedPart()
    {
        int plainDiff = PreviewCommitDiff(static session => session.InsertPrimitive("Cube"));
        int posedDiff = PreviewCommitDiff(BuildPosedPart);
        Assert.True(posedDiff <= Math.Max(500, 4 * plainDiff), $"Posed preview/commit diff {posedDiff} exceeds bound from plain diff {plainDiff}.");
    }

    private static int PreviewCommitDiff(Func<ComposerSceneSession, int> setup)
    {
        using ComposerSceneSession session = new();
        int id = setup(session);
        CameraDefinition camera = FrameCamera(session, id);
        const int W = 320;
        const int H = 240;
        ScanPick(session, camera, W, H, ComposerSelectionMode.Vertex);
        Assert.True(session.UpdateMeshElementMovePreview(id, new Vec3(0.1, 0, 0)));
        uint[] preview = session.Render(ComposerRendererKind.VulkanRaster, camera, W, H, interactive: false, CancellationToken.None).Image.PackedRgba32;
        Assert.True(session.CommitMeshElementMove(id));
        uint[] committed = session.Render(ComposerRendererKind.VulkanRaster, camera, W, H, interactive: false, CancellationToken.None).Image.PackedRgba32;
        return PixelDiff(preview, committed);
    }
}
