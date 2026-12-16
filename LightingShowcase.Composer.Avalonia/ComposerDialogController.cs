// -----------------------------------------------------------------------------
// File: LightingShowcase.Composer.Avalonia/ComposerDialogController.cs
// Purpose: Modal dialog flow for the composer window.
//
// Opens file pickers and settings dialogs and returns the user choices to the main window controllers.
// -----------------------------------------------------------------------------

using Avalonia.Controls;
using LightingShowcase.CameraSystem;

namespace LightingShowcase.Composer;

/// <summary>
/// Owns modeless editor-window lifetime and the renderer settings dialog.
/// </summary>
internal sealed class ComposerDialogController : IDisposable
{
    private readonly Window owner;
    private readonly ComposerSceneSession session;
    private PrimitiveParametersWindow? primitiveParametersWindow;
    private MaterialEditorWindow? materialEditorWindow;
    private LightEditorWindow? lightEditorWindow;
    private AnimationStudioWindow? studioWindow;
    private CameraManagerWindow? cameraManagerWindow;
    private MotionScriptWindow? motionScriptWindow;
    private readonly Dictionary<int, RigAnimateWindow> rigAnimateWindows = new();

    /// <summary>Creates a controller that owns the composer editor windows and the render settings dialog.</summary>
    public ComposerDialogController(Window owner, ComposerSceneSession session)
    {
        this.owner = owner;
        this.session = session;
    }

    /// <summary>Returns the currently open editor dialog, if any.</summary>
    internal Window? ActiveDialog() =>
        (Window?)primitiveParametersWindow ?? (Window?)materialEditorWindow ?? (Window?)lightEditorWindow ?? (Window?)studioWindow ?? (Window?)cameraManagerWindow ?? (Window?)motionScriptWindow ?? rigAnimateWindows.Values.FirstOrDefault();

    /// <summary>Returns true when the primitive parameters window is open for the given object.</summary>
    public bool HasPrimitiveEditorFor(int objectId) => primitiveParametersWindow?.ObjectId == objectId;
    /// <summary>Returns true when the material editor window targets exactly the given object ids.</summary>
    public bool HasMaterialEditorForTargets(IEnumerable<int> ids) => materialEditorWindow?.TargetsMatch(ids) == true;

    /// <summary>Rebases the open primitive parameters window after an external transform.</summary>
    public void RebasePrimitiveAfterExternalTransform(int objectId)
    {
        if (primitiveParametersWindow?.ObjectId == objectId)
            primitiveParametersWindow.RebaseAfterExternalTransform();
    }

    /// <summary>Rebases the open primitive parameters window after a material change.</summary>
    public void RebasePrimitiveAfterMaterialChange(int objectId)
    {
        if (primitiveParametersWindow?.ObjectId == objectId)
            primitiveParametersWindow.RebaseAfterExternalEdit("Material changed. Procedural geometry parameters remain editable.");
    }

    /// <summary>Shows the render settings dialog and returns the chosen options.</summary>
    public async Task<ComposerRenderOptions?> ShowRenderSettingsAsync(
        ComposerRendererKind kind,
        string rendererLabel,
        ComposerRenderOptions current)
    {
        RenderSettingsDialog dialog = new(kind, rendererLabel, current);
        return await dialog.ShowForResultAsync(owner);
    }

    /// <summary>Opens the primitive parameters window for the given object, reusing the open window when it already targets that object.</summary>
    public void OpenPrimitiveParameters(
        int objectId,
        Action forceObjectMode,
        Action<string> setStatus,
        Action markModified,
        Action requestInteractiveRender,
        Action requestFinalRender,
        Action refreshSelection,
        Action refreshHistory,
        Action<int> refreshTree)
    {
        if (primitiveParametersWindow != null)
        {
            if (primitiveParametersWindow.ObjectId == objectId)
            {
                primitiveParametersWindow.Activate();
                return;
            }
            ClosePrimitiveParameters();
        }

        forceObjectMode();
        ComposerPrimitiveParameterModel? model = session.BeginPrimitiveParameterEdit(objectId);
        if (model == null)
        {
            setStatus("The selected object is an ordinary mesh and has no procedural parameters.");
            refreshSelection();
            return;
        }

        PrimitiveParametersWindow? dialog = null;
        dialog = new PrimitiveParametersWindow(
            session,
            model,
            onPreviewChanged: () =>
            {
                markModified();
                requestInteractiveRender();
            },
            onCommittedOrConverted: () =>
            {
                refreshTree(objectId);
                refreshSelection();
                refreshHistory();
                markModified();
                requestFinalRender();
            },
            onClosed: () =>
            {
                if (ReferenceEquals(primitiveParametersWindow, dialog))
                    primitiveParametersWindow = null;
                refreshSelection();
            });
        primitiveParametersWindow = dialog;
        dialog.Show(owner);
        setStatus($"Editing {model.PrimitiveName} parameters. All length values are meters (m).");
    }

    /// <summary>Opens the material editor window for the given target objects, reusing the open window when it already targets them.</summary>
    public void OpenMaterialEditor(
        IReadOnlyList<int> targetIds,
        Action forceObjectMode,
        Action<string> setStatus,
        Action markModified,
        Action requestFinalRender,
        Action refreshSelection,
        Action refreshHistory,
        Action<int> refreshTree)
    {
        int[] ordered = targetIds?.Distinct().ToArray() ?? Array.Empty<int>();
        if (ordered.Length == 0)
            return;
        int objectId = ordered[0];
        if (materialEditorWindow != null)
        {
            if (materialEditorWindow.TargetsMatch(ordered))
            {
                materialEditorWindow.Activate();
                return;
            }
            CloseMaterialEditor();
        }

        forceObjectMode();
        ComposerMaterialModel? model = session.GetMaterialModel(objectId);
        if (model == null)
        {
            setStatus("The selected object has no material-bearing mesh geometry.");
            return;
        }

        MaterialEditorWindow? dialog = null;
        dialog = new MaterialEditorWindow(
            session,
            model,
            onMaterialChanged: () =>
            {
                RebasePrimitiveAfterMaterialChange(objectId);
                refreshTree(objectId);
                refreshSelection();
                refreshHistory();
                markModified();
                setStatus("Material updated. Procedural geometry, when present, was preserved.");
                requestFinalRender();
            },
            onClosed: () =>
            {
                if (ReferenceEquals(materialEditorWindow, dialog))
                    materialEditorWindow = null;
            },
            targetIds: ordered);
        materialEditorWindow = dialog;
        dialog.Show(owner);
        setStatus(ordered.Length > 1
            ? $"Material editor opened for {ordered.Length} objects. Presets, direct PBR properties, exact RGB/hex color, and image textures apply to every selected object."
            : "Material editor opened. Presets, direct PBR properties, exact RGB/hex color, and image textures apply to the selected object.");
    }


    /// <summary>Opens the light editor window and selects the given light when one is provided.</summary>
    public void OpenLightEditor(
        int? selectedLightIndex,
        Action<int?> selectLight,
        Action<string> setStatus,
        Action markModified,
        Action requestFinalRender,
        Action refreshHistory)
    {
        if (lightEditorWindow != null)
        {
            lightEditorWindow.SelectLight(selectedLightIndex ?? session.SelectedLightIndex);
            return;
        }

        LightEditorWindow? dialog = null;
        dialog = new LightEditorWindow(
            session,
            selectLight,
            onLightChanged: () =>
            {
                refreshHistory();
                markModified();
                setStatus("Lighting updated.");
                requestFinalRender();
            },
            onPreviewChanged: requestFinalRender,
            onClosed: () =>
            {
                if (ReferenceEquals(lightEditorWindow, dialog))
                    lightEditorWindow = null;
            });
        lightEditorWindow = dialog;
        dialog.Show(owner);
        if (selectedLightIndex.HasValue)
            dialog.SelectLight(selectedLightIndex);
        setStatus("Lighting editor opened. Viewport light markers are editor-only overlays and can be hidden without disabling illumination.");
    }

    /// <summary>Refreshes the open light editor from the currently selected light.</summary>
    public void RefreshLightEditor()
    {
        lightEditorWindow?.RefreshFromScene(session.SelectedLightIndex);
    }

    public void RefreshObjectPickers()
    {
        lightEditorWindow?.RefreshAimTargets();
    }

    /// <summary>Closes the open light editor window.</summary>
    public void CloseLightEditor()
    {
        LightEditorWindow? dialog = lightEditorWindow;
        if (dialog == null)
            return;
        lightEditorWindow = null;
        try { dialog.Close(); } catch { }
    }

    /// <summary>Closes the open primitive parameters window.</summary>
    public void ClosePrimitiveParameters()
    {
        PrimitiveParametersWindow? dialog = primitiveParametersWindow;
        if (dialog == null)
            return;
        primitiveParametersWindow = null;
        try { dialog.Close(); } catch { }
    }

    /// <summary>Closes the open material editor window.</summary>
    public void CloseMaterialEditor()
    {
        MaterialEditorWindow? dialog = materialEditorWindow;
        if (dialog == null)
            return;
        materialEditorWindow = null;
        try { dialog.Close(); } catch { }
    }

    /// <summary>Opens the camera manager window, activating the open window when present.</summary>
    public void OpenCameraManagerWindow(
        Action markModified,
        Action requestPreview,
        Func<CameraDefinition> captureView,
        Action<int?> selectCamera)
    {
        if (cameraManagerWindow != null)
        {
            cameraManagerWindow.Activate();
            return;
        }

        CameraManagerWindow? dialog = null;
        dialog = new CameraManagerWindow(
            session,
            markModified,
            requestPreview,
            captureView,
            selectCamera,
            onClosed: () =>
            {
                if (ReferenceEquals(cameraManagerWindow, dialog))
                    cameraManagerWindow = null;
            });
        cameraManagerWindow = dialog;
        dialog.Show(owner);
    }

    /// <summary>Refreshes the open camera manager from the current selection.</summary>
    public void RefreshCameraManager()
    {
        cameraManagerWindow?.RefreshFromSelection(session.SelectedCameraId);
    }

    /// <summary>Closes the open camera manager window.</summary>
    public void CloseCameraManagerWindow()
    {
        CameraManagerWindow? dialog = cameraManagerWindow;
        if (dialog == null)
            return;
        cameraManagerWindow = null;
        try { dialog.Close(); } catch { }
    }

    /// <summary>Opens the motion script editor, activating the open window when present.</summary>
    public void OpenMotionScriptWindow(Action markModified)
    {
        if (motionScriptWindow != null)
        {
            motionScriptWindow.Activate();
            return;
        }

        MotionScriptWindow? dialog = null;
        dialog = new MotionScriptWindow(
            session,
            markModified,
            onClosed: () =>
            {
                if (ReferenceEquals(motionScriptWindow, dialog))
                    motionScriptWindow = null;
            });
        motionScriptWindow = dialog;
        dialog.Show(owner);
    }

    /// <summary>Closes the open motion script editor.</summary>
    public void CloseMotionScriptWindow()
    {
        MotionScriptWindow? dialog = motionScriptWindow;
        if (dialog == null)
            return;
        motionScriptWindow = null;
        try { dialog.Close(); } catch { }
    }

    /// <summary>Opens the animation studio window, activating the open window when present.</summary>
    public void OpenStudioWindow(
        Action markModified,
        Action requestPreview,
        Action<bool> setBusy,
        Func<ComposerRenderOptions> currentOptions,
        Action openCameras,
        Action openMotion)
    {
        if (studioWindow != null)
        {
            studioWindow.Activate();
            return;
        }

        AnimationStudioWindow? dialog = null;
        dialog = new AnimationStudioWindow(
            session,
            markModified,
            requestPreview,
            setBusy,
            currentOptions,
            openCameras,
            openMotion,
            onClosed: () =>
            {
                if (ReferenceEquals(studioWindow, dialog))
                    studioWindow = null;
            });
        studioWindow = dialog;
        dialog.Show(owner);
    }

    /// <summary>Closes the open animation studio window.</summary>
    public void CloseStudioWindow()
    {
        AnimationStudioWindow? dialog = studioWindow;
        if (dialog == null)
            return;
        studioWindow = null;
        try { dialog.Close(); } catch { }
    }

    /// <summary>Drops the studio scrub pose snapshot without restoring it.</summary>
    public void InvalidateStudioPose()
    {
        studioWindow?.DropPoseSnapshot();
    }

    /// <summary>Returns the studio pre-scrub rest snapshot, if the timeline is posed.</summary>
    public IReadOnlyDictionary<int, LightingShowcase.SceneGraph.MotionPose>? GetStudioRestPoses() =>
        studioWindow?.GetRestSnapshot();

    /// <summary>Opens the rig animate window for a rig, activating the open window when present.</summary>
    public void OpenRigAnimateWindow(
        int rigId,
        string rigName,
        Action markModified,
        Action requestPreview,
        Action? onClosed = null)
    {
        if (rigAnimateWindows.TryGetValue(rigId, out RigAnimateWindow? existing) && existing != null)
        {
            existing.Activate();
            return;
        }

        RigAnimateWindow? dialog = null;
        dialog = new RigAnimateWindow(
            session,
            rigId,
            rigName,
            markModified,
            requestPreview,
            GetStudioRestPoses(),
            onClosed: () =>
            {
                if (dialog != null)
                    rigAnimateWindows.Remove(rigId, out _);
                session.SetRigAnimateOpen(rigId, false);
                onClosed?.Invoke();
            });
        rigAnimateWindows[rigId] = dialog;
        dialog.Show(owner);
        session.SetRigAnimateOpen(rigId, true);
    }

    /// <summary>Returns true when the rig animate window is open for the given rig.</summary>
    public bool IsRigAnimateOpenFor(int rigId) => rigAnimateWindows.ContainsKey(rigId);

    /// <summary>Returns the rest poses of the open rig animate window, if any.</summary>
    public IReadOnlyDictionary<int, LightingShowcase.SceneGraph.MotionPose>? GetRigAnimateRest(int rigId) =>
        rigAnimateWindows.TryGetValue(rigId, out RigAnimateWindow? dialog) ? dialog.RestBase : null;

    /// <summary>Returns the open rig animate window for a rig, if any.</summary>
    internal RigAnimateWindow? GetRigAnimateWindow(int rigId) =>
        rigAnimateWindows.TryGetValue(rigId, out RigAnimateWindow? dialog) ? dialog : null;

    private readonly Dictionary<int, RigActionDialog> rigActionDialogs = new();

    /// <summary>
    /// Shows the action dialog for a rig drag. When the user drags again while
    /// one is open, the open dialog refreshes to the latest drag and the newer
    /// waiter is released with null; the earlier waiter stays pending.
    /// Returns the accepted integration, or null.
    /// </summary>
    public Task<RigActionResult?> ShowRigActionDialog(RigActionDialogModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (rigActionDialogs.TryGetValue(model.RigId, out RigActionDialog? existing) && existing != null)
        {
            existing.RefreshDrag(model.TargetIds, model.JointNames, model.LiveSnapshot);
            existing.Activate();
            return Task.FromResult<RigActionResult?>(null);
        }
        RigActionDialog dialog = new(session, model);
        rigActionDialogs[model.RigId] = dialog;
        dialog.Closed += (_, _) => rigActionDialogs.Remove(model.RigId);
        return dialog.ShowForResultAsync(owner);
    }

    /// <summary>Closes every open rig action dialog.</summary>
    public void CloseRigActionDialogs()
    {
        RigActionDialog[] open = rigActionDialogs.Values.ToArray();
        rigActionDialogs.Clear();
        foreach (RigActionDialog dialog in open)
        {
            try { dialog.Close(); } catch { }
        }
    }

    /// <summary>Closes every open rig animate window.</summary>
    public void CloseRigAnimateWindows()
    {
        RigAnimateWindow[] open = rigAnimateWindows.Values.ToArray();
        rigAnimateWindows.Clear();
        foreach (RigAnimateWindow dialog in open)
        {
            session.SetRigAnimateOpen(dialog.RigId, false);
            try { dialog.Close(); } catch { }
        }
    }

    /// <summary>Closes the primitive parameters and material editor windows.</summary>
    public void CloseEditors()
    {
        ClosePrimitiveParameters();
        CloseMaterialEditor();
    }

    /// <summary>Closes the animation studio family windows.</summary>
    public void CloseStudioWindows()
    {
        CloseStudioWindow();
        CloseCameraManagerWindow();
        CloseMotionScriptWindow();
    }

    /// <summary>Closes all editor windows owned by this controller.</summary>
    public void Dispose()
    {
        CloseEditors();
        CloseLightEditor();
    }
}
