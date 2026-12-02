// -----------------------------------------------------------------------------
// File: LightingShowcase.Composer.Avalonia/ComposerSceneSession.Parameters.cs
// Purpose: Procedural primitive parameters side of the scene session.
//
// Tracks parameter edits and live previews for parameterized primitives before they are baked into geometry.
// -----------------------------------------------------------------------------

using LightingShowcase.Math3D;
using LightingShowcase.SceneGraph;

namespace LightingShowcase.Composer;

internal sealed record ComposerPrimitiveParameterModel(
    int ObjectId,
    string ObjectName,
    string PrimitiveName,
    IReadOnlyList<PrimitiveParameterDescriptor> Parameters,
    IReadOnlyDictionary<string, double> Values);

internal sealed partial class ComposerSceneSession
{
    private sealed record PrimitiveParameterPreviewState(
        int GroupId,
        BakedGeometryState BeforeGeometry,
        KeyValuePair<string, double>[] BeforeParameters);

    private PrimitiveParameterPreviewState? primitiveParameterPreview;

    /// <summary>Returns true when the given object has editable primitive parameters.</summary>
    public bool CanEditPrimitiveParameters(int id)
    {
        sceneGate.Wait();
        try
        {
            return TryGetEditablePrimitive(id, out _, out _, out _);
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Returns the editable parameter model for the given object.</summary>
    public ComposerPrimitiveParameterModel? GetPrimitiveParameterModel(int id)
    {
        sceneGate.Wait();
        try
        {
            if (!TryGetEditablePrimitive(id, out SceneObjectGroup group, out ISceneObjectDefinition definition, out IEditablePrimitiveDefinition editable))
                return null;

            return new ComposerPrimitiveParameterModel(
                group.Id,
                group.Name,
                definition.DisplayName,
                editable.EditableParameters,
                new Dictionary<string, double>(group.PrimitiveParameters, StringComparer.OrdinalIgnoreCase));
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Begins a parameter edit session and snapshots the current geometry.</summary>
    public ComposerPrimitiveParameterModel? BeginPrimitiveParameterEdit(int id)
    {
        sceneGate.Wait();
        try
        {
            if (!TryGetEditablePrimitive(id, out SceneObjectGroup group, out ISceneObjectDefinition definition, out IEditablePrimitiveDefinition editable))
                return null;

            if (primitiveParameterPreview != null && primitiveParameterPreview.GroupId != id)
                CommitPrimitiveParameterEditCore(primitiveParameterPreview.GroupId);

            primitiveParameterPreview ??= new PrimitiveParameterPreviewState(
                id,
                BakedGeometryState.Capture(group),
                group.PrimitiveParameters.ToArray());

            return new ComposerPrimitiveParameterModel(
                group.Id,
                group.Name,
                definition.DisplayName,
                editable.EditableParameters,
                new Dictionary<string, double>(group.PrimitiveParameters, StringComparer.OrdinalIgnoreCase));
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Previews new parameter values by rebuilding the parametric object.</summary>
    public bool PreviewPrimitiveParameters(int id, IReadOnlyDictionary<string, double> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        sceneGate.Wait();
        try
        {
            if (primitiveParameterPreview == null || primitiveParameterPreview.GroupId != id)
            {
                if (!TryGetEditablePrimitive(id, out SceneObjectGroup beginGroup, out _, out _))
                    return false;
                primitiveParameterPreview = new PrimitiveParameterPreviewState(
                    id,
                    BakedGeometryState.Capture(beginGroup),
                    beginGroup.PrimitiveParameters.ToArray());
            }

            if (!TryGetEditablePrimitive(id, out SceneObjectGroup group, out _, out IEditablePrimitiveDefinition editable))
                return false;

            bool changed = false;
            foreach (PrimitiveParameterDescriptor descriptor in editable.EditableParameters)
            {
                if (!values.TryGetValue(descriptor.Key, out double requested))
                    continue;
                double normalized = descriptor.Normalize(requested);
                if (!group.PrimitiveParameters.TryGetValue(descriptor.Key, out double current) || Math.Abs(current - normalized) > 1e-12)
                {
                    group.PrimitiveParameters[descriptor.Key] = normalized;
                    changed = true;
                }
            }

            if (!changed)
                return true;

            if (!scene.RebuildParametricObject(group))
                return false;

            Scene.RecalculatePivotsToRoot(group.Parent);
            scene.RebuildWorldGeometry();
            meshTopologyByGroup.Remove(group.Id);
            selectedMeshSelection = null;
            hoveredMeshSelection = null;
            meshMovePreviewLocal = Vec3.Zero;
            meshMovePreviewWorld = Vec3.Zero;
            selectionMode = ComposerSelectionMode.Object;
            RebuildSelectionOverlayCache();
            ScenePath = null;
            RefreshRendererCachesAfterGeometryBake(CancellationToken.None);
            return true;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Commits the pending parameter edit for the given object.</summary>
    public bool CommitPrimitiveParameterEdit(int id)
    {
        sceneGate.Wait();
        try
        {
            return CommitPrimitiveParameterEditCore(id);
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Cancels the pending parameter edit and restores the original geometry.</summary>
    public bool CancelPrimitiveParameterEdit(int id)
    {
        sceneGate.Wait();
        try
        {
            PrimitiveParameterPreviewState? preview = primitiveParameterPreview;
            if (preview == null || preview.GroupId != id)
                return false;

            SceneObjectGroup? group = scene.GroupById(id);
            if (group == null)
            {
                primitiveParameterPreview = null;
                return false;
            }

            preview.BeforeGeometry.Restore(scene);
            foreach (SceneObjectGroup node in group.SelfAndDescendants().Reverse())
                node.RecalculatePivot();
            Scene.RecalculatePivotsToRoot(group.Parent);
            scene.RebuildWorldGeometry();
            primitiveParameterPreview = null;
            meshTopologyByGroup.Remove(id);
            RebuildSelectionOverlayCache();
            ScenePath = null;
            RefreshRendererCachesAfterGeometryBake(CancellationToken.None);
            return true;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Converts a parametric object into an ordinary mesh.</summary>
    public bool ConvertParametricObjectToMesh(int id)
    {
        sceneGate.Wait();
        try
        {
            if (primitiveParameterPreview != null && primitiveParameterPreview.GroupId == id)
                CommitPrimitiveParameterEditCore(id);

            SceneObjectGroup? group = scene.GroupById(id);
            if (group == null || !group.HasParametricPrimitive)
                return false;

            // Materialize the primitive's authored polygon partition before
            // discarding the procedural definition. The resulting mesh keeps
            // real logical faces (Cube = six quads) rather than falling back to
            // raw render triangles.
            _ = GetMeshTopology(group);
            BakedGeometryState before = BakedGeometryState.Capture(group);
            group.PrimitiveKind = null;
            group.PrimitiveSourceName = null;
            group.PrimitiveParameters.Clear();
            BakedGeometryState after = BakedGeometryState.Capture(group);
            editHistory.PushApplied(new GeometryStateEditCommand(
                "Convert primitive to mesh", id, before, after,
                preservePose: !IsIdentityTransform(group.Position, group.Rotation, group.Scale)));
            meshTopologyByGroup.Remove(id);
            RebuildSelectionOverlayCache();
            ScenePath = null;
            return true;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Records the pending parameter edit in the undo history when values changed.</summary>
    private bool CommitPrimitiveParameterEditCore(int id)
    {
        PrimitiveParameterPreviewState? preview = primitiveParameterPreview;
        if (preview == null || preview.GroupId != id)
            return false;

        primitiveParameterPreview = null;
        SceneObjectGroup? group = scene.GroupById(id);
        if (group == null)
            return false;

        bool parametersChanged = !ParameterSetsEqual(preview.BeforeParameters, group.PrimitiveParameters);
        if (!parametersChanged)
            return true;

        BakedGeometryState after = BakedGeometryState.Capture(group);
        editHistory.PushApplied(new GeometryStateEditCommand(
            $"Edit {group.PrimitiveSourceName ?? group.PrimitiveKind ?? "primitive"} parameters",
            id,
            preview.BeforeGeometry,
            after,
            preservePose: !IsIdentityTransform(group.Position, group.Rotation, group.Scale)));
        ScenePath = null;
        return true;
    }

    /// <summary>Tries to resolve the editable primitive backing the given object.</summary>
    private bool TryGetEditablePrimitive(
        int id,
        out SceneObjectGroup group,
        out ISceneObjectDefinition definition,
        out IEditablePrimitiveDefinition editable)
    {
        group = null!;
        definition = null!;
        editable = null!;
        SceneObjectGroup? candidate = scene.GroupById(id);
        if (candidate == null || !candidate.HasParametricPrimitive || candidate.Children.Count > 0)
            return false;
        if (ScenePrimitiveRegistry.Find(candidate.PrimitiveKind ?? candidate.PrimitiveSourceName) is not ISceneObjectDefinition found ||
            found is not IEditablePrimitiveDefinition editableDefinition ||
            editableDefinition.EditableParameters.Count == 0)
        {
            return false;
        }

        group = candidate;
        definition = found;
        editable = editableDefinition;
        return true;
    }

    /// <summary>Returns true when two parameter sets hold equal values.</summary>
    private static bool ParameterSetsEqual(
        IReadOnlyCollection<KeyValuePair<string, double>> before,
        IReadOnlyDictionary<string, double> after)
    {
        if (before.Count != after.Count)
            return false;
        foreach (KeyValuePair<string, double> pair in before)
        {
            if (!after.TryGetValue(pair.Key, out double value) || Math.Abs(pair.Value - value) > 1e-12)
                return false;
        }
        return true;
    }
}
