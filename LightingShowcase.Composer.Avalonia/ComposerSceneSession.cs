// -----------------------------------------------------------------------------
// File: LightingShowcase.Composer.Avalonia/ComposerSceneSession.cs
// Purpose: In-memory editing session for one open scene.
//
// Owns the scene, selection, and render caches. This partial class is split across Lights, Materials, MeshEdit, and Parameters files.
// -----------------------------------------------------------------------------

using System.Diagnostics;
using LightingShowcase.CameraSystem;
using LightingShowcase.CommandLine;
using LightingShowcase.Lighting;
using LightingShowcase.Math3D;
using LightingShowcase.Rendering;
using LightingShowcase.SceneGraph;

namespace LightingShowcase.Composer;

internal sealed record ComposerFrame(RenderImage Image, double ElapsedMilliseconds, string Details);
internal sealed record ComposerMeasurement(
    string ObjectName,
    Aabb Bounds,
    string? ComponentLabel = null,
    ComposerMeshSelectionVisual? Component = null)
{
    public Vec3 Center => (Bounds.Min + Bounds.Max) * 0.5;
    public Vec3 Size => Bounds.Max - Bounds.Min;
    public double FaceArea => Component?.Faces.Sum(face => (face.B - face.A).Cross(face.C - face.A).Length() * 0.5) ?? 0;
    public double BoundaryLength => Component?.Edges.Sum(edge => (edge.B - edge.A).Length()) ?? 0;
}

internal sealed record ComposerObjectState(
    int Id,
    string Name,
    bool Visible,
    Vec3 Position,
    Vec3 Rotation,
    Vec3 Scale,
    int? ParentId,
    int HighestAncestorId);

internal sealed record ComposerModelEvidence(
    int ObjectId,
    long SceneRevision,
    Vec3 Position,
    Vec3 Rotation,
    Vec3 Scale,
    Aabb WorldBounds,
    ulong WorldGeometryHash,
    ulong LocalGeometryHash,
    int TriangleCount);

internal sealed record ComposerTriangleInfo(int Index, string Label);
internal sealed record ComposerFaceInfo(int FaceIndex, int PrimaryTriangleIndex, int TriangleCount, string Label);

/// <summary>Captures one drag target with its drag-start transform for commit or cancel.</summary>
internal sealed record PendingTransformEdit(int Id, Vec3 StartPosition, Vec3 StartRotation, Vec3 StartScale);

internal sealed partial class ComposerSceneSession : IDisposable
{
    private readonly SemaphoreSlim sceneGate = new(1, 1);
    private Scene scene;
    private SceneDocument document;
    private readonly ComposerEditHistory editHistory = new();
    private ShadowRasterRenderer.PreviewCache? rasterCache;
    private int? selectedObjectId;
    private readonly HashSet<int> selectedObjectIds = new();
    private int? selectedTriangleGroupId;
    private int? selectedTriangleIndex;
    private Aabb? selectedOverlayParentBounds;
    private IReadOnlyList<Triangle> selectedOverlayParentTriangles = Array.Empty<Triangle>();
    private Dictionary<int, (Vec3 Position, Vec3 Rotation, Vec3 Scale)>? transformPreviewBases;
    private const int MaximumCachedSelectionTriangles = 256;

    /// <summary>Creates a new session with an empty scene and default lights.</summary>
    public ComposerSceneSession()
    {
        PluginBootstrap.EnsureLoaded();
        scene = CreateEmptyScene();
        document = new SceneDocument(scene);
        Camera.Reset(scene);
    }

    public ComposerCamera Camera { get; } = new();
    public string? ScenePath { get; private set; }
    public int TriangleCount => scene.Triangles.Count;
    public int LightCount => scene.Lights.Count;
    public int ObjectCount => scene.ObjectGroups.SelectMany(group => group.SelfAndDescendants()).Count();
    public bool HasRenderableScene => scene.Triangles.Count > 0;
    public bool CanUndo => editHistory.CanUndo;
    public bool CanRedo => editHistory.CanRedo;
    public string? UndoDescription => editHistory.UndoDescription;
    public string? RedoDescription => editHistory.RedoDescription;
    public string LastGeometryRefreshDetails { get; private set; } = string.Empty;
    public string? LastImportDetails { get; private set; }

    /// <summary>Returns the object hierarchy rows for the current scene.</summary>
    public IReadOnlyList<SceneObjectInfo> GetObjectInfos() => document.GetObjectInfos();

    public IEnumerable<SceneObjectInfo> GetAlphabeticalObjectInfos() => GetObjectInfos()
        .OrderBy(info => info.Name, StringComparer.CurrentCultureIgnoreCase)
        .ThenBy(info => info.Id);

    /// <summary>Returns a labeled page of local triangles for the given group.</summary>
    public IReadOnlyList<ComposerTriangleInfo> GetTriangleInfos(int groupId, int offset, int count)
    {
        sceneGate.Wait();
        try
        {
            SceneObjectGroup? group = scene.GroupById(groupId);
            if (group == null || count <= 0)
                return Array.Empty<ComposerTriangleInfo>();

            int start = Math.Clamp(offset, 0, group.LocalTriangles.Count);
            int end = Math.Min(group.LocalTriangles.Count, start + count);
            List<ComposerTriangleInfo> result = new(end - start);
            for (int i = start; i < end; i++)
            {
                Triangle triangle = group.LocalTriangles[i];
                result.Add(new ComposerTriangleInfo(
                    i,
                    $"Triangle {i + 1:N0}  [centroid {triangle.Centroid.X:F3}, {triangle.Centroid.Y:F3}, {triangle.Centroid.Z:F3}]"));
            }
            return result;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Returns logical polygon faces for the lazy hierarchy detail view.</summary>
    public IReadOnlyList<ComposerFaceInfo> GetFaceInfos(int groupId, int offset, int count)
    {
        sceneGate.Wait();
        try
        {
            SceneObjectGroup? group = scene.GroupById(groupId);
            if (group == null || count <= 0 || group.LocalTriangles.Count == 0)
                return Array.Empty<ComposerFaceInfo>();

            ComposerMeshTopology topology = GetMeshTopology(group);
            int start = Math.Clamp(offset, 0, topology.Faces.Count);
            int end = Math.Min(topology.Faces.Count, start + count);
            List<ComposerFaceInfo> result = new(end - start);
            for (int i = start; i < end; i++)
            {
                ComposerMeshFace face = topology.Faces[i];
                int triangleCount = face.TriangleIndices.Length;
                string triangleLabel = triangleCount == 1 ? "1 triangle" : $"{triangleCount:N0} triangles";
                result.Add(new ComposerFaceInfo(
                    i,
                    topology.PrimaryTriangleIndex(i),
                    triangleCount,
                    $"Face {i + 1:N0}  [{triangleLabel}]"));
            }
            return result;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Returns the number of logical faces in the given group.</summary>
    public int GetFaceCount(int groupId)
    {
        sceneGate.Wait();
        try
        {
            SceneObjectGroup? group = scene.GroupById(groupId);
            return group == null || group.LocalTriangles.Count == 0
                ? 0
                : GetMeshTopology(group).Faces.Count;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Returns the name, visibility, transform, and ancestry of the given object.</summary>
    public ComposerObjectState? GetObjectState(int id)
    {
        sceneGate.Wait();
        try
        {
            SceneObjectGroup? group = scene.GroupById(id);
            SceneObjectGroup? highest = scene.HighestAncestorById(id);
            return group == null || highest == null
                ? null
                : new ComposerObjectState(
                    group.Id,
                    group.Name,
                    group.Visible,
                    group.Position,
                    group.Rotation,
                    group.Scale,
                    group.Parent?.Id,
                    highest.Id);
        }
        finally
        {
            sceneGate.Release();
        }
    }

    public int? SelectedObjectId => selectedObjectId;

    /// <summary>Returns the current gizmo transform state for the selected object.</summary>
    public ComposerObjectState? GetTransformTargetState(int selectedId)
    {
        sceneGate.Wait();
        try
        {
            SceneObjectGroup? target = scene.GroupById(selectedId);
            if (target == null)
                return null;

            return new ComposerObjectState(
                target.Id,
                target.Name,
                target.Visible,
                target.Position,
                target.Rotation,
                target.Scale,
                target.Parent?.Id,
                target.Id);
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Returns the world-space bounds of the selected object.</summary>
    public Aabb? GetTransformTargetBounds(int selectedId)
    {
        sceneGate.Wait();
        try
        {
            return scene.GroupById(selectedId)?.GetWorldBounds(includeHidden: true);
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Returns geometry evidence including world and local hashes for the given object.</summary>
    public ComposerModelEvidence? GetModelEvidence(int objectId)
    {
        sceneGate.Wait();
        try
        {
            SceneObjectGroup? group = scene.GroupById(objectId);
            if (group == null)
                return null;

            List<Triangle> triangles = group.BuildWorldTriangles(includeHidden: true).ToList();
            return new ComposerModelEvidence(
                group.Id,
                scene.Revision,
                group.Position,
                group.Rotation,
                group.Scale,
                group.GetWorldBounds(includeHidden: true),
                ComputeGeometryHash(triangles),
                ComputeGeometryHash(group.SelfAndDescendants().SelectMany(node => node.LocalTriangles)),
                triangles.Count);
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Captures the current scene cache stamp for tests.</summary>
    internal SceneCacheStamp CaptureSceneCacheStampForTests()
    {
        sceneGate.Wait();
        try
        {
            return SceneCacheStamp.Capture(scene);
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Selects the given object and returns true when the selection changed.</summary>
    public bool SetSelectedObject(int? id) =>
        SetSelectedObjects(id.HasValue ? new[] { id.Value } : Array.Empty<int>(), id);

    /// <summary>
    /// Selects the given object set with the given active object and returns true
    /// when the selection changed. The active object drives the gizmo and the
    /// inspector; the full set drives multi-object commands and viewport cues.
    /// </summary>
    public bool SetSelectedObjects(IEnumerable<int> ids, int? activeId)
    {
        ArgumentNullException.ThrowIfNull(ids);
        sceneGate.Wait();
        try
        {
            HashSet<int> normalized = ids.Where(id => scene.GroupById(id) != null).ToHashSet();
            int? normalizedActive = activeId.HasValue && normalized.Contains(activeId.Value) ? activeId : null;
            if (activeId.HasValue && scene.GroupById(activeId.Value) != null)
            {
                normalized.Add(activeId.Value);
                normalizedActive = activeId;
            }
            bool changed = selectedObjectId != normalizedActive ||
                           !selectedObjectIds.SetEquals(normalized) ||
                           selectedTriangleIndex.HasValue ||
                           selectedMeshSelection.HasValue;
            if (!changed)
                return false;

            selectedObjectId = normalizedActive;
            selectedObjectIds.Clear();
            foreach (int id in normalized)
                selectedObjectIds.Add(id);
            if (normalizedActive.HasValue)
                selectedLightIndex = null;
            selectedTriangleGroupId = null;
            selectedTriangleIndex = null;
            selectedMeshSelection = null;
            hoveredMeshSelection = null;
            meshHoverVisible = true;
            meshMovePreviewLocal = Vec3.Zero;
            meshMovePreviewWorld = Vec3.Zero;
            meshMoveAxisLock = ComposerGizmoAxis.None;
            if (selectionMode != ComposerSelectionMode.Object)
                selectionMode = ComposerSelectionMode.Object;
            RebuildSelectionOverlayCache();
            return true;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>
    /// Returns the given ids without descendants of other given ids. Batch edits
    /// run on these topmost objects only so nested pairs are not applied twice.
    /// </summary>
    public IReadOnlyList<int> GetTopmostSelection(IEnumerable<int> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        sceneGate.Wait();
        try
        {
            return TopmostSelectionCore(ids);
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Collapses the tracked selection set onto the active object. The caller must hold the scene lock.</summary>
    private void SyncSelectionSetWithActive()
    {
        selectedObjectIds.Clear();
        if (selectedObjectId.HasValue)
            selectedObjectIds.Add(selectedObjectId.Value);
    }

    /// <summary>Filters the given ids to topmost objects. The caller must hold the scene lock.</summary>
    private IReadOnlyList<int> TopmostSelectionCore(IEnumerable<int> ids)
    {
        int[] distinct = ids.Distinct().ToArray();
        Dictionary<int, SceneObjectGroup> groups = new();
        foreach (int id in distinct)
        {
            SceneObjectGroup? group = scene.GroupById(id);
            if (group != null)
                groups[id] = group;
        }
        List<int> topmost = new(groups.Count);
        foreach ((int id, SceneObjectGroup group) in groups)
        {
            bool nested = false;
            for (SceneObjectGroup? parent = group.Parent; parent != null; parent = parent.Parent)
            {
                if (groups.ContainsKey(parent.Id))
                {
                    nested = true;
                    break;
                }
            }
            if (!nested)
                topmost.Add(id);
        }
        return topmost;
    }

    /// <summary>
    /// Selects a virtual triangle-row hit without creating a scene object. The
    /// raw triangle is mapped to its logical polygon face, so a cube side selects
    /// both render triangles and the overlay shows the complete quad boundary.
    /// </summary>
    public bool SetSelectedTriangle(int groupId, int localTriangleIndex)
    {
        sceneGate.Wait();
        try
        {
            SceneObjectGroup? group = scene.GroupById(groupId);
            if (group == null || localTriangleIndex < 0 || localTriangleIndex >= group.LocalTriangles.Count)
                return false;

            ComposerMeshTopology topology = GetMeshTopology(group);
            int faceIndex = topology.FaceIndexForTriangle(localTriangleIndex);
            if (faceIndex < 0)
                return false;

            selectedObjectId = groupId;
            SyncSelectionSetWithActive();
            selectedTriangleGroupId = groupId;
            selectedTriangleIndex = localTriangleIndex;
            selectionMode = ComposerSelectionMode.Face;
            selectedMeshSelection = new ComposerMeshSelection(groupId, ComposerSelectionMode.Face, faceIndex);
            hoveredMeshSelection = null;
            meshHoverVisible = true;
            meshSelectionSerial = unchecked(meshSelectionSerial + 1);
            meshMovePreviewLocal = Vec3.Zero;
            meshMovePreviewWorld = Vec3.Zero;
            RebuildSelectionOverlayCache();
            return true;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Replaces the current scene with an empty scene and clears the edit history.</summary>
    public void NewScene(CancellationToken cancellationToken)
    {
        sceneGate.Wait(cancellationToken);
        try
        {
            ReleaseRendererCaches();
            scene = CreateEmptyScene();
            document = new SceneDocument(scene);
            editHistory.Clear();
            ClearSelectionState();
            ScenePath = null;
            LastImportDetails = null;
            Camera.Reset(scene);
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Loads a scene or model file into the session, wrapping imported roots in one parent node.</summary>
    public void Load(string inputPath, CancellationToken cancellationToken)
    {
        string path = ResolveScenePath(inputPath);
        string assetDirectory = Path.GetDirectoryName(path)
            ?? throw new InvalidOperationException("The scene path has no parent directory.");

        sceneGate.Wait(cancellationToken);
        try
        {
            ReleaseRendererCaches();
            TextureMap.ConfigureAssetRoots([assetDirectory]);

            Scene loaded = new();
            bool isComposerScene = ComposerFileTypes.IsBinaryScenePath(path);
            ObjLoadResult? importResult = null;
            if (isComposerScene)
            {
                loaded.SetDescription(BinarySceneFile.LoadIntoScene(loaded, path));
            }
            else
            {
                importResult = loaded.OpenModelFile(path, progress => cancellationToken.ThrowIfCancellationRequested());
            }
            LastImportDetails = importResult?.Details;

            cancellationToken.ThrowIfCancellationRequested();
            if (loaded.Triangles.Count == 0)
                throw new InvalidDataException("The scene contains no renderable triangles.");

            List<int> loadedRootIds = loaded.ObjectGroups.Select(group => group.Id).ToList();
            if (!isComposerScene && loadedRootIds.Count > 0)
            {
                loaded.WrapRootGroups(
                    loadedRootIds,
                    Path.GetFileNameWithoutExtension(path));
            }

            scene = loaded;
            document = new SceneDocument(scene);
            editHistory.Clear();
            ScenePath = path;
            ClearSelectionState();
            Camera.Reset(scene);
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Imports a model file into the current scene and returns the new wrapper id.</summary>
    public int Insert(string inputPath, CancellationToken cancellationToken)
    {
        string path = ResolveInsertPath(inputPath);
        string assetDirectory = Path.GetDirectoryName(path)
            ?? throw new InvalidOperationException("The model path has no parent directory.");

        sceneGate.Wait(cancellationToken);
        try
        {
            bool wasEmpty = scene.Triangles.Count == 0;
            HashSet<int> rootsBeforeInsert = scene.ObjectGroups.Select(group => group.Id).ToHashSet();
            TextureMap.ConfigureAssetRoots([assetDirectory]);
            ObjLoadResult importResult = scene.InsertModelFromFile(path, progress => cancellationToken.ThrowIfCancellationRequested());
            LastImportDetails = importResult.Details;

            List<int> insertedRootIds = scene.ObjectGroups
                .Where(group => !rootsBeforeInsert.Contains(group.Id))
                .Select(group => group.Id)
                .ToList();
            if (insertedRootIds.Count == 0)
                throw new InvalidDataException("The imported model did not create any scene objects.");

            SceneObjectGroup wrapper = scene.WrapRootGroups(
                insertedRootIds,
                Path.GetFileNameWithoutExtension(path));
            editHistory.Clear();
            ScenePath = null;
            meshTopologyByGroup.Clear();
            selectedMeshSelection = null;
            hoveredMeshSelection = null;
            meshHoverVisible = true;
            meshMovePreviewLocal = Vec3.Zero;
            meshMovePreviewWorld = Vec3.Zero;
            meshMoveAxisLock = ComposerGizmoAxis.None;
            selectionMode = ComposerSelectionMode.Object;
            InvalidateRendererCaches();
            if (wasEmpty && scene.Triangles.Count > 0)
                Camera.Reset(scene);
            return wrapper.Id;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Saves the scene to the given path, appending the scene extension when missing.</summary>
    public void Save(string outputPath, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(outputPath))
            throw new ArgumentException("A scene output path is required.", nameof(outputPath));

        string path = Path.GetFullPath(outputPath);
        if (!path.EndsWith(".lscene", StringComparison.OrdinalIgnoreCase))
            path += ".lscene";

        sceneGate.Wait(cancellationToken);
        try
        {
            BinarySceneFile.Save(scene, path);
            ScenePath = path;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Exports the current scene to the given directory using the given format.</summary>
    public SceneExportPackageResult ExportPackage(
        string parentDirectory,
        SceneExportFormat format,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(parentDirectory))
            throw new ArgumentException("An export parent directory is required.", nameof(parentDirectory));

        sceneGate.Wait(cancellationToken);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            string baseName = ScenePath == null
                ? "composition"
                : Path.GetFileNameWithoutExtension(ScenePath);
            if (baseName.EndsWith(".prop", StringComparison.OrdinalIgnoreCase))
                baseName = Path.GetFileNameWithoutExtension(baseName);

            return new SceneExportPackageService().Export(
                scene,
                parentDirectory,
                baseName,
                format,
                cancellationToken);
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Changes an object's name without altering its geometry or transform.</summary>
    public bool RenameObject(int id, string name)
    {
        sceneGate.Wait();
        try
        {
            SceneObjectGroup? group = document.FindObject(id);
            if (group == null)
                return false;

            string previousName = group.Name;
            if (!document.RenameObject(id, name))
                return false;

            editHistory.PushApplied(new ObjectRenameEditCommand(id, previousName, group.Name, selectedObjectId));
            ScenePath = null;
            return true;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Bakes the given name, visibility, and transform into the object and records one undo step.</summary>
    public bool UpdateObject(
        int id,
        string name,
        bool visible,
        Vec3 position,
        Vec3 rotationRadians,
        Vec3 scale)
    {
        ValidateTransform(position, rotationRadians, scale);

        sceneGate.Wait();
        try
        {
            if (!TryUpdateObjectCore(id, name, visible, position, rotationRadians, scale, out IComposerEditCommand? command))
                return false;
            if (command == null)
                return true;

            editHistory.PushApplied(command);
            ScenePath = null;
            RefreshRendererCachesAfterGeometryBake(CancellationToken.None);
            return true;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>
    /// Bakes the given visibility and transform into every topmost object in the
    /// set — each about its own pivot — and records one undo step. Names are
    /// preserved; renaming stays a single-object operation. Returns how many
    /// objects were updated.
    /// </summary>
    public int UpdateObjects(
        IEnumerable<int> ids,
        bool visible,
        Vec3 position,
        Vec3 rotationRadians,
        Vec3 scale)
    {
        ArgumentNullException.ThrowIfNull(ids);
        ValidateTransform(position, rotationRadians, scale);

        sceneGate.Wait();
        try
        {
            IReadOnlyList<int> topmost = TopmostSelectionCore(ids);
            List<IComposerEditCommand> commands = new(topmost.Count);
            List<int> applied = new(topmost.Count);
            foreach (int id in topmost)
            {
                if (TryUpdateObjectCore(id, string.Empty, visible, position, rotationRadians, scale, out IComposerEditCommand? command) &&
                    command != null)
                {
                    commands.Add(command);
                    applied.Add(id);
                }
            }
            if (commands.Count == 0)
                return 0;

            editHistory.PushApplied(SingleOrBatch(
                $"Transform {applied.Count} objects",
                commands,
                applied[0]));
            ScenePath = null;
            RefreshRendererCachesAfterGeometryBake(CancellationToken.None);
            return applied.Count;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>
    /// Bakes one object transform without touching undo history. The caller must
    /// hold the scene lock and push the returned command when it is not null.
    /// </summary>
    private bool TryUpdateObjectCore(
        int id,
        string name,
        bool visible,
        Vec3 position,
        Vec3 rotationRadians,
        Vec3 scale,
        out IComposerEditCommand? command)
    {
        command = null;
        SceneObjectGroup? selectedGroup = scene.GroupById(id);
        if (selectedGroup == null)
            return false;

        string beforeName = selectedGroup.Name;
        bool beforeVisible = selectedGroup.Visible;
        string afterName = string.IsNullOrWhiteSpace(name) ? beforeName : name.Trim();
        Vec3 beforePosition = selectedGroup.Position;
        Vec3 beforeRotation = selectedGroup.Rotation;
        Vec3 beforeScale = selectedGroup.Scale;

        if (afterName == beforeName &&
            visible == beforeVisible &&
            NearlyEqualWithin(position, beforePosition, InspectorTextTolerance) &&
            NearlyEqualWithin(rotationRadians, beforeRotation, InspectorTextTolerance) &&
            NearlyEqualWithin(scale, beforeScale, InspectorTextTolerance))
        {
            // Every value already matches, including inspector text that was
            // only rounded for display. Report success with no undo step.
            return true;
        }

        if (scene.MotionTracks.Any(track => track.ObjectId == selectedGroup.Id))
        {
            // Tracked objects keep their rest geometry: baking here would fuse
            // the current pose into it. Only the fields are stored instead.
            selectedGroup.Position = position;
            selectedGroup.Rotation = rotationRadians;
            selectedGroup.Scale = scale;
            selectedGroup.Name = afterName;
            selectedGroup.Visible = visible;
            scene.RebuildWorldGeometry();
            RebuildSelectionOverlayCache();

            command = new FieldsTransformEditCommand(
                selectedGroup.Id,
                beforePosition,
                beforeRotation,
                beforeScale,
                position,
                rotationRadians,
                scale,
                beforeName,
                afterName,
                beforeVisible,
                visible);
            return true;
        }

        if (selectedGroup.HasParametricPrimitive && selectedGroup.Children.Count == 0)
        {
            // A modeless parameter window may have an active preview batch.
            // Finish that batch before changing the hidden authored transform
            // so closing the dialog later cannot restore pre-transform geometry.
            if (primitiveParameterPreview?.GroupId == selectedGroup.Id)
                CommitPrimitiveParameterEditCore(selectedGroup.Id);

            KeyValuePair<string, double>[] beforeParameters = selectedGroup.PrimitiveParameters.ToArray();
            Vec3 fixedPivot = selectedGroup.Pivot;
            if (!ObjectLibraryRegistry.AccumulateParametricTransform(
                    selectedGroup, fixedPivot, position, rotationRadians, scale) ||
                !scene.RebuildParametricObject(selectedGroup))
            {
                return false;
            }

            selectedGroup.Name = afterName;
            selectedGroup.Visible = visible;
            Scene.RecalculatePivotsToRoot(selectedGroup.Parent);
            scene.RebuildWorldGeometry();
            meshTopologyByGroup.Remove(selectedGroup.Id);
            RebuildSelectionOverlayCache();

            command = new ParametricTransformEditCommand(
                selectedGroup.Id,
                beforeParameters,
                selectedGroup.PrimitiveParameters,
                beforeName,
                afterName,
                beforeVisible,
                visible);
            return true;
        }

        // Ordinary meshes retain the original bake-to-geometry workflow.
        selectedGroup.BakeCurrentTransform();
        BakedGeometryState beforeGeometry = BakedGeometryState.Capture(selectedGroup);
        Vec3 meshFixedPivot = selectedGroup.Pivot;
        selectedGroup.BakeTransform(position, rotationRadians, scale);
        selectedGroup.Name = afterName;
        selectedGroup.Visible = visible;
        Scene.RecalculatePivotsToRoot(selectedGroup.Parent);
        scene.RebuildWorldGeometry();
        RebuildSelectionOverlayCache();

        command = new BakedTransformEditCommand(
            selectedGroup.Id,
            beforeGeometry,
            meshFixedPivot,
            position,
            rotationRadians,
            scale,
            beforeName,
            afterName,
            beforeVisible,
            visible);
        return true;
    }

    /// <summary>Returns the single command unwrapped, or one batch command for several children.</summary>
    private static IComposerEditCommand SingleOrBatch(string batchDescription, IReadOnlyList<IComposerEditCommand> commands, int selectionId) =>
        commands.Count == 1
            ? commands[0]
            : new CompositeEditCommand(batchDescription, commands, selectionId, selectionId);

    /// <summary>Throws when a transform vector is non-finite or a scale component is not positive.</summary>
    private static void ValidateTransform(Vec3 position, Vec3 rotationRadians, Vec3 scale)
    {
        ValidateFinite(position, nameof(position));
        ValidateFinite(rotationRadians, nameof(rotationRadians));
        ValidateFinite(scale, nameof(scale));
        if (scale.X <= 0 || scale.Y <= 0 || scale.Z <= 0)
            throw new ArgumentOutOfRangeException(nameof(scale), "Scale values must be greater than zero.");
    }

    /// <summary>
    /// Updates temporary gizmo transform metadata while dragging. The final mouse
    /// release calls <see cref="CommitPendingTransform"/> to bake it into geometry.
    /// </summary>
    public bool UpdateTransformTarget(
        int selectedId,
        Vec3 position,
        Vec3 rotationRadians,
        Vec3 scale)
    {
        ValidateTransform(position, rotationRadians, scale);

        sceneGate.Wait();
        try
        {
            SceneObjectGroup? target = scene.GroupById(selectedId);
            if (target == null)
                return false;

            // Gizmo movement is intentionally metadata-only until mouse release.
            // This avoids rebuilding every world triangle and reuploading the
            // Vulkan vertex buffers on every pointer-move event. CommitPendingTransform
            // bakes once and triggers one renderer refresh.
            target.Position = position;
            target.Rotation = rotationRadians;
            target.Scale = scale;
            ScenePath = null;
            return true;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>
    /// Updates temporary gizmo transform metadata on every given object. Each
    /// caller supplies per-object values so shared drag deltas combine with
    /// each object's own starting transform. Returns how many were updated.
    /// </summary>
    public int UpdateTransformTargets(IEnumerable<(int Id, Vec3 Position, Vec3 RotationRadians, Vec3 Scale)> targets)
    {
        ArgumentNullException.ThrowIfNull(targets);
        (int Id, Vec3 Position, Vec3 RotationRadians, Vec3 Scale)[] items = targets.ToArray();
        foreach ((_, Vec3 position, Vec3 rotationRadians, Vec3 scale) in items)
            ValidateTransform(position, rotationRadians, scale);

        sceneGate.Wait();
        try
        {
            int updated = 0;
            foreach ((int id, Vec3 position, Vec3 rotationRadians, Vec3 scale) in items)
            {
                SceneObjectGroup? target = scene.GroupById(id);
                if (target == null)
                    continue;
                target.Position = position;
                target.Rotation = rotationRadians;
                target.Scale = scale;
                updated++;
            }
            if (updated > 0)
                ScenePath = null;
            return updated;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Resets the pending gizmo transform on the given object to identity.</summary>
    public bool CancelPendingTransform(int selectedId)
    {
        sceneGate.Wait();
        try
        {
            SceneObjectGroup? target = scene.GroupById(selectedId);
            if (target == null)
                return false;
            target.Position = Vec3.Zero;
            target.Rotation = Vec3.Zero;
            target.Scale = new Vec3(1, 1, 1);
            return true;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Restores the drag-start transform on every given object. Returns how many were restored.</summary>
    public int CancelPendingTransforms(IEnumerable<PendingTransformEdit> edits)
    {
        ArgumentNullException.ThrowIfNull(edits);
        sceneGate.Wait();
        try
        {
            int reset = 0;
            HashSet<int> seen = new();
            foreach (PendingTransformEdit edit in edits)
            {
                if (!seen.Add(edit.Id))
                    continue;
                SceneObjectGroup? target = scene.GroupById(edit.Id);
                if (target == null)
                    continue;
                target.Position = edit.StartPosition;
                target.Rotation = edit.StartRotation;
                target.Scale = edit.StartScale;
                reset++;
            }
            if (reset > 0)
            {
                scene.RebuildWorldGeometry();
                RebuildSelectionOverlayCache();
            }
            return reset;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Bakes the current gizmo preview into geometry and records one undo step.</summary>
    public bool CommitPendingTransform(int selectedId)
    {
        sceneGate.Wait();
        try
        {
            CommitOutcome outcome = TryCommitPendingTransformCore(selectedId, out IComposerEditCommand? command);
            if (outcome is CommitOutcome.Missing or CommitOutcome.Failed)
                return false;
            if (outcome == CommitOutcome.Identity || command == null)
                return true;

            editHistory.PushApplied(command);
            ScenePath = null;
            RefreshRendererCachesAfterGeometryBake(CancellationToken.None);
            return true;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>
    /// Bakes the current gizmo preview on every topmost object in the set and
    /// records one undo step. Identity previews are skipped. Returns how many
    /// objects were committed.
    /// </summary>
    public int CommitPendingTransforms(IEnumerable<int> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        sceneGate.Wait();
        try
        {
            IReadOnlyList<int> topmost = TopmostSelectionCore(ids);
            List<IComposerEditCommand> commands = new(topmost.Count);
            List<int> applied = new(topmost.Count);
            foreach (int id in topmost)
            {
                if (TryCommitPendingTransformCore(id, out IComposerEditCommand? command) == CommitOutcome.Committed &&
                    command != null)
                {
                    commands.Add(command);
                    applied.Add(id);
                }
            }
            if (commands.Count == 0)
                return 0;

            editHistory.PushApplied(SingleOrBatch(
                $"Transform {applied.Count} objects",
                commands,
                applied[0]));
            ScenePath = null;
            RefreshRendererCachesAfterGeometryBake(CancellationToken.None);
            return applied.Count;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>
    /// Commits the current gizmo preview on every topmost drag target and
    /// records one undo step. Motion-tracked objects keep their rest geometry:
    /// only their transform fields are stored. Targets unchanged since their
    /// drag start are skipped. Returns how many objects were committed.
    /// </summary>
    public int CommitPendingTransforms(IEnumerable<PendingTransformEdit> edits)
    {
        ArgumentNullException.ThrowIfNull(edits);
        PendingTransformEdit[] items = edits.ToArray();
        sceneGate.Wait();
        try
        {
            IReadOnlyList<int> topmost = TopmostSelectionCore(items.Select(edit => edit.Id));
            Dictionary<int, PendingTransformEdit> byId = new();
            foreach (PendingTransformEdit edit in items)
                byId.TryAdd(edit.Id, edit);
            List<IComposerEditCommand> commands = new(topmost.Count);
            List<int> applied = new(topmost.Count);
            foreach (int id in topmost)
            {
                CommitOutcome outcome;
                IComposerEditCommand? command;
                if (scene.MotionTracks.Any(track => track.ObjectId == id))
                    outcome = TryCommitFieldsOnlyCore(byId[id], out command);
                else
                    outcome = TryCommitPendingTransformCore(id, out command);
                if (outcome == CommitOutcome.Committed && command != null)
                {
                    commands.Add(command);
                    applied.Add(id);
                }
            }
            if (commands.Count == 0)
                return 0;

            editHistory.PushApplied(SingleOrBatch(
                $"Transform {applied.Count} objects",
                commands,
                applied[0]));
            ScenePath = null;
            RefreshRendererCachesAfterGeometryBake(CancellationToken.None);
            return applied.Count;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    private enum CommitOutcome
    {
        Missing,
        Identity,
        Committed,
        Failed
    }

    /// <summary>
    /// Bakes one pending gizmo preview without touching undo history. The caller
    /// must hold the scene lock and push the returned command when the outcome
    /// is committed.
    /// </summary>
    private CommitOutcome TryCommitPendingTransformCore(int selectedId, out IComposerEditCommand? command)
    {
        command = null;
        SceneObjectGroup? target = scene.GroupById(selectedId);
        if (target == null)
            return CommitOutcome.Missing;

        Vec3 position = target.Position;
        Vec3 rotation = target.Rotation;
        Vec3 scale = target.Scale;
        if (IsIdentityTransform(position, rotation, scale))
            return CommitOutcome.Identity;

        Vec3 fixedPivot = target.Pivot;
        if (target.HasParametricPrimitive && target.Children.Count == 0)
        {
            if (primitiveParameterPreview?.GroupId == target.Id)
                CommitPrimitiveParameterEditCore(target.Id);

            KeyValuePair<string, double>[] beforeParameters = target.PrimitiveParameters.ToArray();
            if (!ObjectLibraryRegistry.AccumulateParametricTransform(target, fixedPivot, position, rotation, scale) ||
                !scene.RebuildParametricObject(target))
            {
                return CommitOutcome.Failed;
            }

            Scene.RecalculatePivotsToRoot(target.Parent);
            scene.RebuildWorldGeometry();
            meshTopologyByGroup.Remove(target.Id);
            RebuildSelectionOverlayCache();
            command = new ParametricTransformEditCommand(
                target.Id,
                beforeParameters,
                target.PrimitiveParameters,
                target.Name,
                target.Name,
                target.Visible,
                target.Visible);
            return CommitOutcome.Committed;
        }

        BakedGeometryState beforeGeometry = BakedGeometryState.Capture(target);
        target.BakeCurrentTransform();
        Scene.RecalculatePivotsToRoot(target.Parent);
        scene.RebuildWorldGeometry();
        RebuildSelectionOverlayCache();
        command = new BakedTransformEditCommand(
            target.Id,
            beforeGeometry,
            fixedPivot,
            position,
            rotation,
            scale,
            target.Name,
            target.Name,
            target.Visible,
            target.Visible);
        return CommitOutcome.Committed;
    }

    /// <summary>
    /// Commits one drag preview on a motion-tracked object without touching
    /// undo history. Rest triangles, pivots, and parameters are preserved; only
    /// the transform fields are stored, matching studio posing. The caller must
    /// hold the scene lock and push the returned command when the outcome is
    /// committed.
    /// </summary>
    private CommitOutcome TryCommitFieldsOnlyCore(PendingTransformEdit edit, out IComposerEditCommand? command)
    {
        command = null;
        SceneObjectGroup? target = scene.GroupById(edit.Id);
        if (target == null)
            return CommitOutcome.Missing;

        Vec3 position = target.Position;
        Vec3 rotation = target.Rotation;
        Vec3 scale = target.Scale;
        if (NearlyEqualWithin(position, edit.StartPosition, DragCommitTolerance) &&
            NearlyEqualWithin(rotation, edit.StartRotation, DragCommitTolerance) &&
            NearlyEqualWithin(scale, edit.StartScale, DragCommitTolerance))
            return CommitOutcome.Identity;

        scene.RebuildWorldGeometry();
        RebuildSelectionOverlayCache();
        command = new FieldsTransformEditCommand(
            target.Id,
            edit.StartPosition,
            edit.StartRotation,
            edit.StartScale,
            position,
            rotation,
            scale,
            target.Name,
            target.Name,
            target.Visible,
            target.Visible);
        return CommitOutcome.Committed;
    }

    /// <summary>Resets the transform of the given object to identity and refreshes the render caches.</summary>
    public bool ResetObjectTransform(int id)
    {
        sceneGate.Wait();
        try
        {
            SceneObjectGroup? group = scene.GroupById(id);
            if (group == null)
                return false;

            ResetTransformCore(group);
            scene.RebuildWorldGeometry();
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

    /// <summary>Resets the transform of every given object to identity. Returns how many were reset.</summary>
    public int ResetObjectTransforms(IEnumerable<int> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        sceneGate.Wait();
        try
        {
            int reset = 0;
            foreach (int id in ids.Distinct())
            {
                SceneObjectGroup? group = scene.GroupById(id);
                if (group == null)
                    continue;
                ResetTransformCore(group);
                reset++;
            }
            if (reset == 0)
                return 0;
            scene.RebuildWorldGeometry();
            RebuildSelectionOverlayCache();
            ScenePath = null;
            RefreshRendererCachesAfterGeometryBake(CancellationToken.None);
            return reset;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Resets one group transform to identity. The caller must hold the scene lock.</summary>
    private static void ResetTransformCore(SceneObjectGroup group)
    {
        group.Position = Vec3.Zero;
        group.Rotation = Vec3.Zero;
        group.Scale = new Vec3(1, 1, 1);
    }

    /// <summary>Returns true when the given objects can be grouped.</summary>
    public bool CanGroupObjects(IEnumerable<int> ids)
    {
        sceneGate.Wait();
        try
        {
            return scene.CanGroupSelectedObjects(ids);
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Groups the given objects under a new parent and returns its id.</summary>
    public int? GroupObjects(IEnumerable<int> ids, string name = "Group")
    {
        int[] selectedIds = ids.Distinct().ToArray();
        sceneGate.Wait();
        try
        {
            if (!scene.CanGroupSelectedObjects(selectedIds))
                return null;
            SceneSnapshot before = scene.CreateSnapshot();
            SceneObjectGroup parent = scene.GroupSelectedObjects(selectedIds, name);
            SceneSnapshot after = scene.CreateSnapshot();
            editHistory.PushApplied(new SceneSnapshotEditCommand("Group objects", before, after, selectedIds.FirstOrDefault(), parent.Id));
            selectedObjectId = parent.Id;
            SyncSelectionSetWithActive();
            selectedTriangleGroupId = null;
            selectedTriangleIndex = null;
            selectedMeshSelection = null;
            hoveredMeshSelection = null;
            meshTopologyByGroup.Clear();
            RebuildSelectionOverlayCache();
            ScenePath = null;
            InvalidateRendererCaches();
            return parent.Id;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Returns true when any of the given objects can be ungrouped.</summary>
    public bool CanUngroupObjects(IEnumerable<int> ids)
    {
        int[] selectedIds = ids.Distinct().ToArray();
        sceneGate.Wait();
        try
        {
            // For a Ctrl multi-selection, "Ungroup" means dissolve hierarchy
            // groups, not explode every selected leaf mesh into triangle objects.
            // Keep the historical single-selection geometry ungroup behavior.
            return selectedIds.Length > 1
                ? selectedIds.Any(id => scene.GroupById(id)?.Children.Count > 0)
                : selectedIds.Any(scene.CanUngroup);
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Ungroups the given objects and returns the promoted object ids.</summary>
    public IReadOnlyList<int> UngroupObjects(IEnumerable<int> ids)
    {
        int[] selectedIds = ids.Distinct().ToArray();
        sceneGate.Wait();
        try
        {
            int[] targets = selectedIds.Length > 1
                ? selectedIds.Where(id => scene.GroupById(id)?.Children.Count > 0).ToArray()
                : selectedIds.Where(scene.CanUngroup).ToArray();
            if (targets.Length == 0)
                return Array.Empty<int>();

            SceneSnapshot before = scene.CreateSnapshot();
            List<int> promotedIds = new();
            foreach (int id in targets)
            {
                if (!scene.CanUngroup(id))
                    continue;
                promotedIds.AddRange(scene.Ungroup(id).Select(group => group.Id));
            }
            SceneSnapshot after = scene.CreateSnapshot();
            int? preferred = promotedIds.Count > 0 ? promotedIds[0] : null;
            editHistory.PushApplied(new SceneSnapshotEditCommand("Ungroup objects", before, after, targets[0], preferred));
            selectedObjectId = preferred;
            selectedObjectIds.Clear();
            foreach (int promotedId in promotedIds)
                selectedObjectIds.Add(promotedId);
            selectedTriangleGroupId = null;
            selectedTriangleIndex = null;
            selectedMeshSelection = null;
            hoveredMeshSelection = null;
            meshTopologyByGroup.Clear();
            RebuildSelectionOverlayCache();
            ScenePath = null;
            InvalidateRendererCaches();
            return promotedIds;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Returns true when the given object can be ungrouped.</summary>
    public bool CanUngroupObject(int id)
    {
        sceneGate.Wait();
        try
        {
            return scene.CanUngroup(id);
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Ungroups the given object and returns the promoted object ids.</summary>
    public IReadOnlyList<int> UngroupObject(int id)
    {
        sceneGate.Wait();
        try
        {
            if (!scene.CanUngroup(id))
                return Array.Empty<int>();

            SceneSnapshot before = scene.CreateSnapshot();
            IReadOnlyList<SceneObjectGroup> promoted = scene.Ungroup(id);
            SceneSnapshot after = scene.CreateSnapshot();
            int? preferred = promoted.FirstOrDefault()?.Id;
            editHistory.PushApplied(new SceneSnapshotEditCommand("Ungroup", before, after, id, preferred));
            if (selectedObjectId == id)
                selectedObjectId = preferred;
            SyncSelectionSetWithActive();
            selectedTriangleGroupId = null;
            selectedTriangleIndex = null;
            RebuildSelectionOverlayCache();
            ScenePath = null;
            InvalidateRendererCaches();
            return promoted.Select(group => group.Id).ToList();
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Undoes the last edit and returns the restored selection id.</summary>
    public int? Undo()
    {
        sceneGate.Wait();
        try
        {
            bool fullRendererInvalidation = editHistory.UndoRequiresFullRendererInvalidation;
            int? preferred = editHistory.Undo(scene);
            selectedObjectId = preferred.HasValue && scene.GroupById(preferred.Value) != null ? preferred : null;
            SyncSelectionSetWithActive();
            lightMoveBefore = null;
            lightMoveIndex = null;
            cameraMoveBeforeCameras = null;
            cameraMoveBeforeShots = null;
            cameraMoveId = null;
            if (selectedLightIndex is int undoLight && (undoLight < 0 || undoLight >= scene.Lights.Count))
                selectedLightIndex = scene.Lights.Count == 0 ? null : scene.Lights.Count - 1;
            if (selectedCameraId.HasValue && scene.StudioCameras.All(camera => camera.Id != selectedCameraId.Value))
                selectedCameraId = null;
            ApplySelectionHighlightAndRebuild();
            selectedTriangleGroupId = null;
            selectedTriangleIndex = null;
            selectedMeshSelection = null;
            hoveredMeshSelection = null;
            meshHoverVisible = true;
            meshMovePreviewLocal = Vec3.Zero;
            meshMovePreviewWorld = Vec3.Zero;
            meshMoveAxisLock = ComposerGizmoAxis.None;
            selectionMode = ComposerSelectionMode.Object;
            meshTopologyByGroup.Clear();
            RebuildSelectionOverlayCache();
            ScenePath = null;
            if (fullRendererInvalidation)
                InvalidateRendererCaches();
            else
                RefreshRendererCachesAfterGeometryBake(CancellationToken.None);
            return selectedObjectId;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Redoes the next edit and returns the restored selection id.</summary>
    public int? Redo()
    {
        sceneGate.Wait();
        try
        {
            bool fullRendererInvalidation = editHistory.RedoRequiresFullRendererInvalidation;
            int? preferred = editHistory.Redo(scene);
            selectedObjectId = preferred.HasValue && scene.GroupById(preferred.Value) != null ? preferred : null;
            SyncSelectionSetWithActive();
            lightMoveBefore = null;
            lightMoveIndex = null;
            cameraMoveBeforeCameras = null;
            cameraMoveBeforeShots = null;
            cameraMoveId = null;
            if (selectedLightIndex is int redoLight && (redoLight < 0 || redoLight >= scene.Lights.Count))
                selectedLightIndex = scene.Lights.Count == 0 ? null : scene.Lights.Count - 1;
            if (selectedCameraId.HasValue && scene.StudioCameras.All(camera => camera.Id != selectedCameraId.Value))
                selectedCameraId = null;
            ApplySelectionHighlightAndRebuild();
            selectedTriangleGroupId = null;
            selectedTriangleIndex = null;
            selectedMeshSelection = null;
            hoveredMeshSelection = null;
            meshHoverVisible = true;
            meshMovePreviewLocal = Vec3.Zero;
            meshMovePreviewWorld = Vec3.Zero;
            meshMoveAxisLock = ComposerGizmoAxis.None;
            selectionMode = ComposerSelectionMode.Object;
            meshTopologyByGroup.Clear();
            RebuildSelectionOverlayCache();
            ScenePath = null;
            if (fullRendererInvalidation)
                InvalidateRendererCaches();
            else
                RefreshRendererCachesAfterGeometryBake(CancellationToken.None);
            return selectedObjectId;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Duplicates the given object and returns the new object id.</summary>
    public int? DuplicateObject(int id)
    {
        sceneGate.Wait();
        try
        {
            SceneObjectGroup duplicate = scene.DuplicateGroup(id);
            editHistory.Clear();
            ScenePath = null;
            InvalidateRendererCaches();
            return duplicate.Id;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>
    /// Duplicates every topmost object in the set and returns the new object
    /// ids. Descendants of other selected objects are skipped because the
    /// topmost clone already contains them.
    /// </summary>
    public IReadOnlyList<int> DuplicateObjects(IEnumerable<int> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        sceneGate.Wait();
        try
        {
            List<int> created = new();
            foreach (int id in TopmostSelectionCore(ids))
                created.Add(scene.DuplicateGroup(id).Id);
            if (created.Count == 0)
                return created;
            editHistory.Clear();
            ScenePath = null;
            InvalidateRendererCaches();
            return created;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Deletes the given object and returns true when it existed.</summary>
    public bool DeleteObject(int id)
    {
        sceneGate.Wait();
        try
        {
            if (scene.GroupById(id) == null)
                return false;

            bool deletingSelection = selectedObjectId.HasValue &&
                                     (selectedObjectId.Value == id ||
                                      scene.GroupById(id)?.ContainsDescendant(selectedObjectId.Value) == true);
            scene.DeleteGroup(id);
            editHistory.Clear();
            if (deletingSelection)
                ClearSelectionState();
            else
                RebuildSelectionOverlayCache();
            ScenePath = null;
            InvalidateRendererCaches();
            return true;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Deletes every topmost object in the set. Returns how many were deleted.</summary>
    public int DeleteObjects(IEnumerable<int> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        sceneGate.Wait();
        try
        {
            IReadOnlyList<int> topmost = TopmostSelectionCore(ids);
            int deleted = 0;
            bool deletingSelection = false;
            foreach (int id in topmost)
            {
                SceneObjectGroup? group = scene.GroupById(id);
                if (group == null)
                    continue;
                if (!deletingSelection && selectedObjectIds.Count > 0 &&
                    (selectedObjectIds.Contains(id) || selectedObjectIds.Any(group.ContainsDescendant)))
                    deletingSelection = true;
                scene.DeleteGroup(id);
                deleted++;
            }
            if (deleted == 0)
                return 0;
            editHistory.Clear();
            if (deletingSelection)
                ClearSelectionState();
            else
                RebuildSelectionOverlayCache();
            ScenePath = null;
            InvalidateRendererCaches();
            return deleted;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Moves the session camera to frame the given object.</summary>
    public bool FrameObject(int id)
    {
        sceneGate.Wait();
        try
        {
            SceneObjectGroup? group = scene.GroupById(id);
            if (group == null)
                return false;
            Camera.Frame(group.GetWorldBounds(includeHidden: true));
            return true;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Moves the session camera to frame the union of the given objects.</summary>
    public bool FrameObjects(IEnumerable<int> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        sceneGate.Wait();
        try
        {
            bool hasBounds = false;
            Vec3 min = Vec3.Zero;
            Vec3 max = Vec3.Zero;
            foreach (int id in ids.Distinct())
            {
                SceneObjectGroup? group = scene.GroupById(id);
                if (group == null)
                    continue;
                Aabb bounds = group.GetWorldBounds(includeHidden: true);
                if (!hasBounds)
                {
                    min = bounds.Min;
                    max = bounds.Max;
                    hasBounds = true;
                }
                else
                {
                    min = new Vec3(
                        Math.Min(min.X, bounds.Min.X),
                        Math.Min(min.Y, bounds.Min.Y),
                        Math.Min(min.Z, bounds.Min.Z));
                    max = new Vec3(
                        Math.Max(max.X, bounds.Max.X),
                        Math.Max(max.Y, bounds.Max.Y),
                        Math.Max(max.Z, bounds.Max.Z));
                }
            }
            if (!hasBounds)
                return false;
            Camera.Frame(new Aabb(min, max));
            return true;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Casts a ray through the given viewport point and returns the hit ancestor id.</summary>
    public int? PickObject(CameraDefinition camera, double normalizedX, double normalizedY, int width, int height)
    {
        if (width <= 0 || height <= 0)
            return null;

        sceneGate.Wait();
        try
        {
            return PickObjectGroup(camera, normalizedX, normalizedY, width, height);
        }
        finally
        {
            sceneGate.Release();
        }
    }

    public ComposerMeasurement? MeasureAt(
        CameraDefinition camera, double normalizedX, double normalizedY, int width, int height, ComposerSelectionMode mode)
    {
        if (width <= 0 || height <= 0)
            return null;

        sceneGate.Wait();
        try
        {
            if (mode != ComposerSelectionMode.Object)
            {
                return TryFindMeshElement(camera, normalizedX, normalizedY, width, height, mode,
                           out ComposerMeshSelection selection, preferSelectedObject: false) &&
                       scene.GroupById(selection.GroupId) is SceneObjectGroup mesh &&
                       TryBuildMeshSelectionVisual(selection, Vec3.Zero, out Aabb bounds, out ComposerMeshSelectionVisual visual)
                    ? new ComposerMeasurement(mesh.Name, bounds, MeshElementLabel(selection), visual)
                    : null;
            }

            int? id = PickObjectGroup(camera, normalizedX, normalizedY, width, height);
            return id is int objectId && scene.GroupById(objectId) is SceneObjectGroup group
                ? new ComposerMeasurement(group.Name, group.GetWorldBounds())
                : null;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    private int? PickObjectGroup(CameraDefinition camera, double normalizedX, double normalizedY, int width, int height)
    {
        double x = Math.Clamp(normalizedX, 0.0, 1.0) * width;
        double y = Math.Clamp(normalizedY, 0.0, 1.0) * height;
        Vec3 direction = RayTracer.RayDirection(x, y, width, height, camera.ToBasis(), camera.FieldOfViewDegrees);
        Hit? hit = scene.Intersect(new Ray(camera.Position, direction));
        // Treat a grouped asset as one object when picking from the viewport.
        return hit is { GroupId: >= 0 } ? scene.HighestAncestorById(hit.GroupId)?.Id ?? hit.GroupId : null;
    }

    /// <summary>Renders the scene with the given renderer, camera, and size, then draws selection and light overlays.</summary>
    public ComposerFrame Render(
        ComposerRendererKind renderer,
        CameraDefinition camera,
        int width,
        int height,
        bool interactive,
        CancellationToken cancellationToken,
        ComposerGizmoMode gizmoMode = ComposerGizmoMode.Translate,
        bool objectGizmoOnly = false,
        ComposerRenderOptions? renderOptions = null,
        bool measuring = false,
        ComposerMeasurement? measurement = null)
    {
        _ = objectGizmoOnly; // Retained for call-site compatibility; Object mode is always gizmo-only now.
        sceneGate.Wait(cancellationToken);
        try
        {
            if (scene.Triangles.Count == 0)
                throw new InvalidOperationException("Add or open a model before rendering.");

            switch (renderer)
            {
                case ComposerRendererKind.VulkanRaster:
                    VulkanSceneComputeRenderer.ReleasePreparedScene();
                    VulkanRasterRenderer.TryRefreshPreparedGeometry(scene, cancellationToken, out _);
                    break;
                case ComposerRendererKind.VulkanCompute:
                    VulkanRasterRenderer.ReleasePreparedScene();
                    break;
                default:
                    VulkanSceneComputeRenderer.ReleasePreparedScene();
                    VulkanRasterRenderer.ReleasePreparedScene();
                    break;
            }

            if (renderer == ComposerRendererKind.Raster &&
                (rasterCache == null || !rasterCache.IsCurrent(scene)))
            {
                rasterCache = ShadowRasterRenderer.BuildCache(scene, cancellationToken);
            }

            VulkanRasterMeshEditPreview? meshEditPreview = renderer == ComposerRendererKind.VulkanRaster
                ? CreateVulkanMeshEditPreview()
                : null;
            VulkanRasterTransformPreview? transformPreview = renderer == ComposerRendererKind.VulkanRaster && meshEditPreview == null
                ? CreateVulkanTransformPreview()
                : null;

            Stopwatch stopwatch = Stopwatch.StartNew();
            string details;
            RenderImage image = renderer switch
            {
                ComposerRendererKind.Raster => ShadowRasterRenderer.Render(
                    rasterCache ?? throw new InvalidOperationException("Raster cache was not prepared."),
                    camera.Position,
                    camera.ToBasis(),
                    width,
                    height,
                    cancellationToken,
                    out details,
                    interactiveFast: interactive,
                    wireframe: renderOptions?.Wireframe == true,
                    backgroundTop: renderOptions?.BackgroundTop,
                    backgroundBottom: renderOptions?.BackgroundBottom,
                    exposure: renderOptions?.Exposure ?? 1.0),

                ComposerRendererKind.VulkanRaster => VulkanRasterRenderer.Render(
                    scene,
                    camera.Position,
                    camera.ToBasis(),
                    width,
                    height,
                    transformPreview,
                    meshEditPreview,
                    cancellationToken,
                    out details,
                    wireframe: renderOptions?.Wireframe == true,
                    backgroundTop: renderOptions?.BackgroundTop,
                    backgroundBottom: renderOptions?.BackgroundBottom,
                    exposure: renderOptions?.Exposure ?? 1.0),

                ComposerRendererKind.VulkanCompute => RenderVulkanCompute(
                    scene,
                    camera,
                    width,
                    height,
                    interactive,
                    renderOptions ?? ComposerRenderOptions.DefaultsFor(ComposerRendererKind.VulkanCompute),
                    cancellationToken,
                    out details),

                ComposerRendererKind.Cpu => CpuComposerRenderer.Render(
                    scene,
                    camera,
                    width,
                    height,
                    renderOptions ?? ComposerRenderOptions.DefaultsFor(ComposerRendererKind.Cpu),
                    cancellationToken,
                    out details),

                _ => throw new ArgumentOutOfRangeException(nameof(renderer), renderer, "Unknown renderer.")
            };

            if (measuring)
            {
                if (measurement?.Component is ComposerMeshSelectionVisual component)
                    ComposerOverlayRenderer.DrawMeshSelection(image, camera, component);
                else if (measurement != null)
                    ComposerOverlayRenderer.DrawSelectionBounds(image, camera, measurement.Bounds);
            }
            else if (selectionMode != ComposerSelectionMode.Object)
            {
                if (meshHoverVisible && TryBuildMeshHoverVisual(out ComposerMeshSelectionVisual hoverVisual))
                    ComposerOverlayRenderer.DrawMeshHover(image, camera, hoverVisual);

                if (TryBuildMeshSelectionVisual(out Aabb componentBounds, out ComposerMeshSelectionVisual componentVisual))
                {
                    ComposerOverlayRenderer.DrawSelection(
                        image,
                        camera,
                        componentBounds,
                        componentVisual.Faces,
                        ComposerGizmoMode.Translate,
                        componentVisual,
                        drawBounds: false,
                        axisConstraint: meshMoveAxisLock);
                }
            }
            else if (TryGetSelectionOverlayForRender(out Aabb overlayBounds, out _))
            {
                // Object mode uses the transform gizmo as the sole cue for the
                // active object. Do not restore bounds or a sampled triangle
                // wireframe for it when a drag finishes; those extra outlines
                // obscure the shaded result. Non-active multi-selection members
                // have no gizmo, so they each get a plain bounds box instead.
                ComposerOverlayRenderer.DrawSelection(
                    image,
                    camera,
                    overlayBounds,
                    selectedTriangles: null,
                    gizmoMode: gizmoMode,
                    drawBounds: false);
                DrawMultiSelectionMemberBounds(image, camera);
            }

            if (!measuring && selectionMode == ComposerSelectionMode.Object && animateRigIds.Count > 0)
                DrawRigJointDots(image, camera);

            if (!measuring && showLightMarkers)
                ComposerOverlayRenderer.DrawLights(image, camera, scene.Lights, selectedLightIndex);
            if (!measuring && showCameraMarkers)
                ComposerOverlayRenderer.DrawCameras(image, camera, scene.StudioCameras, selectedCameraId);

            stopwatch.Stop();
            return new ComposerFrame(image, stopwatch.Elapsed.TotalMilliseconds, details);
        }
        catch (OutOfMemoryException ex) when (renderer is ComposerRendererKind.VulkanRaster or ComposerRendererKind.VulkanCompute)
        {
            VulkanSceneComputeRenderer.ReleasePreparedScene();
            VulkanRasterRenderer.ReleasePreparedScene();
            throw new InvalidOperationException(
                "Vulkan could not reserve enough memory for the complete scene. The scene cache was released.",
                ex);
        }
        finally
        {
            sceneGate.Release();
        }
    }


/// <summary>Renders the scene through the Vulkan compute backend using the given options.</summary>
private static RenderImage RenderVulkanCompute(
    Scene scene,
    CameraDefinition camera,
    int width,
    int height,
    bool interactive,
    ComposerRenderOptions options,
    CancellationToken cancellationToken,
    out string details)
{
    options.Validate();

    int samples = interactive ? 1 : options.Samples;
    int bounces = interactive ? 0 : options.Bounces;

    RenderSettings settings = new()
    {
        Width = width,
        Height = height,
        Backend = RenderBackend.VulkanGpu,
        PathBounceCount = bounces,
        Exposure = options.Exposure,
        AmbientStrength = options.AmbientStrength,
        BackgroundTop = options.BackgroundTop,
        BackgroundBottom = options.BackgroundBottom,
        Mode = options.Wireframe ? RenderMode.Wireframe : RenderMode.Lit,
        UseShadows = options.UseShadows
    };

    return VulkanSceneComputeRenderer.Render(
        scene,
        camera.Position,
        camera.ToBasis(),
        width,
        height,
        bounceCount: bounces,
        sampleIndex: 0,
        sampleCount: samples,
        cancellationToken: cancellationToken,
        details: out details,
        progressCallback: null,
        settings: settings,
        fieldOfViewDegrees: options.FieldOfViewDegrees);
}

    /// <summary>Records drag-start transforms so the Vulkan preview can express live deltas.</summary>
    public void BeginTransformPreview(IEnumerable<PendingTransformEdit> starts)
    {
        ArgumentNullException.ThrowIfNull(starts);
        sceneGate.Wait();
        try
        {
            Dictionary<int, (Vec3 Position, Vec3 Rotation, Vec3 Scale)> bases = new();
            foreach (PendingTransformEdit edit in starts)
                bases.TryAdd(edit.Id, (edit.StartPosition, edit.StartRotation, edit.StartScale));
            transformPreviewBases = bases;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Clears the drag-start transforms, disabling the Vulkan live preview.</summary>
    public void EndTransformPreview()
    {
        sceneGate.Wait();
        try
        {
            transformPreviewBases = null;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Returns a live-drag delta preview for the selected object, or null when no object drag is active.</summary>
    private VulkanRasterTransformPreview? CreateVulkanTransformPreview()
    {
        if (transformPreviewBases is not Dictionary<int, (Vec3 Position, Vec3 Rotation, Vec3 Scale)> bases ||
            selectedObjectId is not int selectedId ||
            scene.GroupById(selectedId) is not SceneObjectGroup target ||
            !bases.TryGetValue(selectedId, out (Vec3 Position, Vec3 Rotation, Vec3 Scale) start))
        {
            return null;
        }

        // Prepared buffers already hold the drag-start pose, so only the
        // movement since then may go into the uniform. Emitting full fields
        // here would apply the pose twice whenever fields rest non-identity.
        Vec3 position = target.Position - start.Position;
        Vec3 rotation = target.Rotation - start.Rotation;
        Vec3 scale = new(
            DivideOrOne(target.Scale.X, start.Scale.X),
            DivideOrOne(target.Scale.Y, start.Scale.Y),
            DivideOrOne(target.Scale.Z, start.Scale.Z));
        if (IsIdentityTransform(position, rotation, scale))
            return null;

        return new VulkanRasterTransformPreview(
            target.Id,
            target.SelfAndDescendants().Select(group => group.Id),
            target.Pivot,
            position,
            rotation,
            scale);
    }

    /// <summary>Divides scale components, returning one when the divisor is not positive.</summary>
    private static double DivideOrOne(double value, double divisor) =>
        divisor > 0.0 && double.IsFinite(value) && double.IsFinite(divisor) ? value / divisor : 1.0;

    /// <summary>Returns the live-drag Vulkan transform preview for tests, or null when none applies.</summary>
    internal VulkanRasterTransformPreview? CreateVulkanTransformPreviewForTests()
    {
        sceneGate.Wait();
        try
        {
            return CreateVulkanTransformPreview();
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Draws bounds boxes for non-active multi-selection members. The caller must hold the scene lock.</summary>
    private void DrawMultiSelectionMemberBounds(RenderImage image, CameraDefinition camera)
    {
        if (selectedObjectIds.Count <= 1)
            return;
        foreach (int id in selectedObjectIds)
        {
            if (id == selectedObjectId)
                continue;
            SceneObjectGroup? group = scene.GroupById(id);
            if (group == null)
                continue;
            // GetWorldBounds stops at the group itself; compose the ancestors
            // so the box lands in world space for nested posed parts.
            Aabb bounds = TransformMemberBoundsToWorld(group, group.GetWorldBounds(includeHidden: true));
            ComposerOverlayRenderer.DrawSelectionBounds(image, camera, bounds);
        }
    }

    /// <summary>Draws one dot per rig joint while their animate windows are open. The caller holds the scene gate.</summary>
    private void DrawRigJointDots(RenderImage image, CameraDefinition camera)
    {
        ComposerOverlayRenderer.DrawRigJointDots(image, camera, CollectRigJointDots());
    }

    /// <summary>Collects pickable joint dots for open animate rigs. The caller holds the scene gate.</summary>
    private List<RigJointGizmo> CollectRigJointDots()
    {
        List<RigJointGizmo> dots = new();
        foreach (int rigId in animateRigIds)
        {
            SceneObjectGroup? rig = scene.GroupById(rigId);
            if (rig == null || !MotionRig.IsRig(rig))
                continue;
            foreach (MotionRig.Joint joint in MotionRig.EnumerateJoints(rig))
            {
                if (!joint.Group.Visible || selectedObjectIds.Contains(joint.Group.Id))
                    continue;
                Aabb bounds = TransformMemberBoundsToWorld(
                    joint.Group, joint.Group.GetWorldBounds(includeHidden: true));
                dots.Add(new RigJointGizmo(joint.Group.Id, joint.JointPath == "root", bounds));
            }
        }
        return dots;
    }

    /// <summary>Gets the selection bounds and triangles for rendering, composing the live world chain over the parent-space cache.</summary>
    private bool TryGetSelectionOverlayForRender(
        out Aabb bounds,
        out IReadOnlyList<Triangle> triangles)
    {
        if (selectedOverlayParentBounds is not Aabb baseBounds)
        {
            bounds = default;
            triangles = Array.Empty<Triangle>();
            return false;
        }

        if (selectedObjectId is not int selectedId ||
            scene.GroupById(selectedId) is not SceneObjectGroup target)
        {
            bounds = default;
            triangles = Array.Empty<Triangle>();
            return false;
        }

        bounds = TransformParentBoundsToWorld(baseBounds, target);
        Triangle[] transformed = new Triangle[selectedOverlayParentTriangles.Count];
        for (int i = 0; i < transformed.Length; i++)
            transformed[i] = TransformParentTriangleToWorld(selectedOverlayParentTriangles[i], target);
        triangles = transformed;
        return true;
    }

    /// <summary>Returns the rendered selection overlay bounds for tests, or null when no selection overlay applies.</summary>
    internal Aabb? GetSelectionOverlayBoundsForTests()
    {
        sceneGate.Wait();
        try
        {
            return TryGetSelectionOverlayForRender(out Aabb bounds, out _) ? bounds : null;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Transforms parent-space selection bounds to world space through the live ancestor chain.</summary>
    private static Aabb TransformParentBoundsToWorld(Aabb source, SceneObjectGroup target)
    {
        Vec3[] corners =
        [
            new(source.Min.X, source.Min.Y, source.Min.Z),
            new(source.Max.X, source.Min.Y, source.Min.Z),
            new(source.Max.X, source.Max.Y, source.Min.Z),
            new(source.Min.X, source.Max.Y, source.Min.Z),
            new(source.Min.X, source.Min.Y, source.Max.Z),
            new(source.Max.X, source.Min.Y, source.Max.Z),
            new(source.Max.X, source.Max.Y, source.Max.Z),
            new(source.Min.X, source.Max.Y, source.Max.Z)
        ];

        Vec3 first = target.TransformPointToWorld(corners[0]);
        Vec3 min = first;
        Vec3 max = first;
        for (int i = 1; i < corners.Length; i++)
        {
            Vec3 point = target.TransformPointToWorld(corners[i]);
            min = new Vec3(Math.Min(min.X, point.X), Math.Min(min.Y, point.Y), Math.Min(min.Z, point.Z));
            max = new Vec3(Math.Max(max.X, point.X), Math.Max(max.Y, point.Y), Math.Max(max.Z, point.Z));
        }
        return new Aabb(min, max);
    }

    /// <summary>Transforms one parent-space overlay triangle to world space through the live ancestor chain.</summary>
    private static Triangle TransformParentTriangleToWorld(Triangle triangle, SceneObjectGroup target) => new(
        target.TransformPointToWorld(triangle.A),
        target.TransformPointToWorld(triangle.B),
        target.TransformPointToWorld(triangle.C),
        triangle.UvA,
        triangle.UvB,
        triangle.UvC,
        target.TransformDirectionToWorld(triangle.NormalA),
        target.TransformDirectionToWorld(triangle.NormalB),
        target.TransformDirectionToWorld(triangle.NormalC),
        triangle.Material,
        triangle.GroupId);

    /// <summary>Transforms member bounds, which already include the member transform, through the live ancestor chain.</summary>
    private static Aabb TransformMemberBoundsToWorld(SceneObjectGroup group, Aabb bounds)
    {
        if (group.Parent is not SceneObjectGroup parent)
            return bounds;
        Vec3[] corners =
        [
            new(bounds.Min.X, bounds.Min.Y, bounds.Min.Z),
            new(bounds.Max.X, bounds.Min.Y, bounds.Min.Z),
            new(bounds.Max.X, bounds.Max.Y, bounds.Min.Z),
            new(bounds.Min.X, bounds.Max.Y, bounds.Min.Z),
            new(bounds.Min.X, bounds.Min.Y, bounds.Max.Z),
            new(bounds.Max.X, bounds.Min.Y, bounds.Max.Z),
            new(bounds.Max.X, bounds.Max.Y, bounds.Max.Z),
            new(bounds.Min.X, bounds.Max.Y, bounds.Max.Z)
        ];

        Vec3 first = TransformPointToWorld(parent, corners[0]);
        Vec3 min = first;
        Vec3 max = first;
        for (int i = 1; i < corners.Length; i++)
        {
            Vec3 point = TransformPointToWorld(parent, corners[i]);
            min = new Vec3(Math.Min(min.X, point.X), Math.Min(min.Y, point.Y), Math.Min(min.Z, point.Z));
            max = new Vec3(Math.Max(max.X, point.X), Math.Max(max.Y, point.Y), Math.Max(max.Z, point.Z));
        }
        return new Aabb(min, max);
    }

    /// <summary>Releases the session caches, scene state, and synchronization gate.</summary>
    public void Dispose()
    {
        sceneGate.Wait();
        try
        {
            ReleaseRendererCaches();
            scene = CreateEmptyScene();
            document = new SceneDocument(scene);
            ClearSelectionState();
        }
        finally
        {
            sceneGate.Release();
            sceneGate.Dispose();
        }
    }

    /// <summary>Creates an empty scene with default key and fill lights.</summary>
    private static Scene CreateEmptyScene()
    {
        Scene result = new();
        result.Clear();
        result.SetDescription("Untitled Avalonia composition");
        result.Lights.Add(new SceneLight("key", new Vec3(3.0, 4.5, -2.5), new Vec3(1.0, 0.96, 0.88), 5.2, isDefault: true));
        result.Lights.Add(new SceneLight("fill", new Vec3(-3.0, 2.0, 1.5), new Vec3(0.62, 0.76, 1.0), 2.8, isDefault: true));
        return result;
    }

    /// <summary>Clears the object, light, triangle, and mesh selection state.</summary>
    private void ClearSelectionState()
    {
        selectedObjectId = null;
        selectedObjectIds.Clear();
        selectedLightIndex = null;
        lightMoveBefore = null;
        lightMoveIndex = null;
        selectedTriangleGroupId = null;
        selectedTriangleIndex = null;
        selectedMeshSelection = null;
        hoveredMeshSelection = null;
        meshHoverVisible = true;
        meshMovePreviewLocal = Vec3.Zero;
        meshMovePreviewWorld = Vec3.Zero;
        meshMoveAxisLock = ComposerGizmoAxis.None;
        selectionMode = ComposerSelectionMode.Object;
        selectedOverlayParentBounds = null;
        selectedOverlayParentTriangles = Array.Empty<Triangle>();
        transformPreviewBases = null;
        meshTopologyByGroup.Clear();
    }

    /// <summary>Rebuilds the cached parent-space selection bounds and reservoir-sampled overlay triangles.</summary>
    private void RebuildSelectionOverlayCache()
    {
        if (selectedObjectId is not int selectedId || scene.GroupById(selectedId) is not SceneObjectGroup group)
        {
            selectedOverlayParentBounds = null;
            selectedOverlayParentTriangles = Array.Empty<Triangle>();
            return;
        }

        if (selectedTriangleGroupId == selectedId &&
            selectedTriangleIndex is int triangleIndex &&
            triangleIndex >= 0 && triangleIndex < group.LocalTriangles.Count)
        {
            Triangle local = group.LocalTriangles[triangleIndex];
            Triangle parentTriangle = new(
                local.A, local.B, local.C,
                local.UvA, local.UvB, local.UvC,
                local.NormalA, local.NormalB, local.NormalC,
                group.PreviewColorOverride ?? group.ColorOverride ?? local.Material,
                group.Id);
            selectedOverlayParentTriangles = new[] { parentTriangle };
            selectedOverlayParentBounds = BoundsOf(parentTriangle);
            return;
        }

        List<Triangle> reservoir = new(MaximumCachedSelectionTriangles);
        Random random = new(0x51EC710);
        bool hasBounds = false;
        Vec3 min = Vec3.Zero;
        Vec3 max = Vec3.Zero;
        int seen = 0;

        foreach (Triangle triangle in BuildTargetSpaceTriangles(group))
        {
            ExpandBounds(triangle.A);
            ExpandBounds(triangle.B);
            ExpandBounds(triangle.C);

            seen++;
            if (reservoir.Count < MaximumCachedSelectionTriangles)
            {
                reservoir.Add(triangle);
            }
            else
            {
                int replacement = random.Next(seen);
                if (replacement < MaximumCachedSelectionTriangles)
                    reservoir[replacement] = triangle;
            }
        }

        selectedOverlayParentBounds = hasBounds ? new Aabb(min, max) : null;
        selectedOverlayParentTriangles = reservoir;
        return;

        /// <summary>Expands the running selection bounds to include the given point.</summary>
        void ExpandBounds(Vec3 point)
        {
            if (!hasBounds)
            {
                min = point;
                max = point;
                hasBounds = true;
                return;
            }

            min = new Vec3(Math.Min(min.X, point.X), Math.Min(min.Y, point.Y), Math.Min(min.Z, point.Z));
            max = new Vec3(Math.Max(max.X, point.X), Math.Max(max.Y, point.Y), Math.Max(max.Z, point.Z));
        }
    }

    /// <summary>Builds subtree triangles in the target frame: descendant chains are composed, while the target's own transform and its ancestors are left for live render composition.</summary>
    private static IEnumerable<Triangle> BuildTargetSpaceTriangles(SceneObjectGroup target)
    {
        foreach (Triangle tri in target.LocalTriangles)
        {
            yield return new Triangle(
                tri.A, tri.B, tri.C,
                tri.UvA, tri.UvB, tri.UvC,
                tri.NormalA, tri.NormalB, tri.NormalC,
                target.PreviewColorOverride ?? target.ColorOverride ?? tri.Material,
                target.Id);
        }

        foreach (SceneObjectGroup child in target.Children)
        {
            foreach (Triangle childTri in BuildTargetSpaceTriangles(child))
            {
                Material material = target.PreviewColorOverride ?? target.ColorOverride ?? childTri.Material;
                yield return new Triangle(
                    child.TransformPoint(childTri.A),
                    child.TransformPoint(childTri.B),
                    child.TransformPoint(childTri.C),
                    childTri.UvA,
                    childTri.UvB,
                    childTri.UvC,
                    child.TransformNormal(childTri.NormalA),
                    child.TransformNormal(childTri.NormalB),
                    child.TransformNormal(childTri.NormalC),
                    material,
                    childTri.GroupId >= 0 ? childTri.GroupId : target.Id);
            }
        }
    }

    /// <summary>Transforms one local triangle to world space and applies the group color override.</summary>
    private static Triangle TransformTriangleToWorld(SceneObjectGroup group, Triangle triangle)
    {
        Vec3 a = triangle.A;
        Vec3 b = triangle.B;
        Vec3 c = triangle.C;
        Vec3 normalA = triangle.NormalA;
        Vec3 normalB = triangle.NormalB;
        Vec3 normalC = triangle.NormalC;

        for (SceneObjectGroup? current = group; current != null; current = current.Parent)
        {
            a = current.TransformPoint(a);
            b = current.TransformPoint(b);
            c = current.TransformPoint(c);
            normalA = current.TransformNormal(normalA);
            normalB = current.TransformNormal(normalB);
            normalC = current.TransformNormal(normalC);
        }

        Material material = group.PreviewColorOverride ?? group.ColorOverride ?? triangle.Material;
        return new Triangle(
            a, b, c,
            triangle.UvA, triangle.UvB, triangle.UvC,
            normalA, normalB, normalC,
            material,
            group.Id);
    }

    /// <summary>Computes the axis-aligned bounds of one triangle.</summary>
    private static Aabb BoundsOf(Triangle triangle)
    {
        Vec3 min = new(
            Math.Min(triangle.A.X, Math.Min(triangle.B.X, triangle.C.X)),
            Math.Min(triangle.A.Y, Math.Min(triangle.B.Y, triangle.C.Y)),
            Math.Min(triangle.A.Z, Math.Min(triangle.B.Z, triangle.C.Z)));
        Vec3 max = new(
            Math.Max(triangle.A.X, Math.Max(triangle.B.X, triangle.C.X)),
            Math.Max(triangle.A.Y, Math.Max(triangle.B.Y, triangle.C.Y)),
            Math.Max(triangle.A.Z, Math.Max(triangle.B.Z, triangle.C.Z)));
        return new Aabb(min, max);
    }

    /// <summary>Clears the preview color override on every scene object.</summary>
    private void ClearSelectionHighlight()
    {
        foreach (SceneObjectGroup group in scene.ObjectGroups.SelectMany(root => root.SelfAndDescendants()))
            group.PreviewColorOverride = null;
    }

    /// <summary>Clears selection highlights as the shared undo and redo hook.</summary>
    private void ApplySelectionHighlightAndRebuild()
    {
        // Kept as a single history hook. Selection is rendered as a post-process
        // overlay, so no scene rebuild or renderer cache invalidation is required.
        ClearSelectionHighlight();
    }

    /// <summary>Refreshes the prepared renderer geometry after a transform bake.</summary>
    private void RefreshRendererCachesAfterGeometryBake(CancellationToken cancellationToken)
    {
        rasterCache = null;
        VulkanSceneComputeRenderer.ReleasePreparedScene();
        if (VulkanRasterRenderer.TryRefreshPreparedGeometry(scene, cancellationToken, out string details))
        {
            LastGeometryRefreshDetails = details;
            return;
        }

        VulkanRasterRenderer.ReleasePreparedScene();
        LastGeometryRefreshDetails = details;
    }

    /// <summary>Invalidates all renderer caches after topology or material changes.</summary>
    private void InvalidateRendererCaches()
    {
        rasterCache = null;
        VulkanSceneComputeRenderer.ReleasePreparedScene();
        VulkanRasterRenderer.ReleasePreparedScene();
        LastGeometryRefreshDetails = "Renderer scene caches were invalidated because topology or materials changed.";
    }

    /// <summary>Releases the raster cache and shared renderer devices.</summary>
    private void ReleaseRendererCaches()
    {
        rasterCache = null;
        VulkanSceneComputeRenderer.DisposeSharedDevice();
        VulkanRasterRenderer.DisposeSharedDevice();
    }

    /// <summary>Validates the given scene input path and returns its full path.</summary>
    private static string ResolveScenePath(string inputPath)
    {
        if (string.IsNullOrWhiteSpace(inputPath))
            throw new ArgumentException("Select a local scene or model file.", nameof(inputPath));

        string path = Path.GetFullPath(inputPath.Trim());
        if (!File.Exists(path))
            throw new FileNotFoundException("Scene input was not found.", path);
        if (!ComposerFileTypes.IsSupportedPath(path))
            throw new NotSupportedException($"Unsupported scene/model format: {Path.GetExtension(path)}");
        return path;
    }

    /// <summary>Validates the given model insert path and rejects scene files.</summary>
    private static string ResolveInsertPath(string inputPath)
    {
        string path = ResolveScenePath(inputPath);
        if (ComposerFileTypes.IsBinaryScenePath(path) ||
            path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
        {
            throw new NotSupportedException("Insert accepts standalone 3D model files. Open native or XML scenes instead.");
        }
        return path;
    }

    /// <summary>Computes a 64-bit hash over triangle positions and normals.</summary>
    private static ulong ComputeGeometryHash(IEnumerable<Triangle> triangles)
    {
        const ulong offset = 14695981039346656037UL;
        const ulong prime = 1099511628211UL;
        ulong hash = offset;

        foreach (Triangle triangle in triangles)
        {
            AddLong(triangle.GroupId);
            AddVec(triangle.A); AddVec(triangle.B); AddVec(triangle.C);
            AddVec(triangle.NormalA); AddVec(triangle.NormalB); AddVec(triangle.NormalC);
        }

        return hash;

        /// <summary>Mixes one vector into the running geometry hash.</summary>
        void AddVec(Vec3 value)
        {
            AddLong(BitConverter.DoubleToInt64Bits(value.X));
            AddLong(BitConverter.DoubleToInt64Bits(value.Y));
            AddLong(BitConverter.DoubleToInt64Bits(value.Z));
        }

        /// <summary>Mixes one long value into the running geometry hash.</summary>
        void AddLong(long value)
        {
            unchecked
            {
                hash ^= (ulong)value;
                hash *= prime;
            }
        }
    }

    /// <summary>Returns true when the given transform is effectively identity.</summary>
    private static bool IsIdentityTransform(Vec3 position, Vec3 rotation, Vec3 scale) =>
        position.Length() <= 1e-12 &&
        rotation.Length() <= 1e-12 &&
        Math.Abs(scale.X - 1.0) <= 1e-12 &&
        Math.Abs(scale.Y - 1.0) <= 1e-12 &&
        Math.Abs(scale.Z - 1.0) <= 1e-12;

    /// <summary>Tolerance for inspector round-trips: values display with six decimals, so re-applying shown text drifts by at most half a unit there.</summary>
    internal const double InspectorTextTolerance = 1e-6;

    /// <summary>Tolerance for drag commit comparisons, matching the identity policy above.</summary>
    private const double DragCommitTolerance = 1e-12;

    /// <summary>Returns true when every component of both vectors matches within the given tolerance.</summary>
    internal static bool NearlyEqualWithin(Vec3 left, Vec3 right, double tolerance) =>
        Math.Abs(left.X - right.X) <= tolerance &&
        Math.Abs(left.Y - right.Y) <= tolerance &&
        Math.Abs(left.Z - right.Z) <= tolerance;

    /// <summary>Returns true when the given object has a motion track, without creating one.</summary>
    public bool HasMotionTrack(int objectId)
    {
        sceneGate.Wait();
        try
        {
            return scene.MotionTracks.Any(track => track.ObjectId == objectId);
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Throws when the given vector contains a non-finite component.</summary>
    private static void ValidateFinite(Vec3 value, string name)
    {
        if (!double.IsFinite(value.X) || !double.IsFinite(value.Y) || !double.IsFinite(value.Z))
            throw new ArgumentException("Vector values must be finite.", name);
    }
}
