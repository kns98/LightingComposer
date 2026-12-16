// -----------------------------------------------------------------------------
// File: LightingShowcase.Composer.Avalonia/ComposerSceneSession.Studio.cs
// Purpose: Animation studio side of the scene session.
//
// Camera, shot, motion-track, and movie-settings edits. These mutate scene
// metadata directly without undo steps (keyframe capture and list edits are
// additive); callers mark the document modified through their own callback.
// -----------------------------------------------------------------------------
using System.Globalization;
using System.Text;
using LightingShowcase.CameraSystem;
using LightingShowcase.Math3D;
using LightingShowcase.SceneGraph;

namespace LightingShowcase.Composer;

internal sealed record StudioState(
    IReadOnlyList<SceneCamera> Cameras,
    IReadOnlyList<StudioShot> Shots,
    IReadOnlyList<MotionTrack> Tracks,
    MovieSettings Settings);

internal sealed partial class ComposerSceneSession
{
    private int? selectedCameraId;
    private bool showCameraMarkers = true;
    private SceneCamera[]? cameraMoveBeforeCameras;
    private StudioShot[]? cameraMoveBeforeShots;
    private int? cameraMoveId;

    /// <summary>Returns the selected studio camera id, if any.</summary>
    public int? SelectedCameraId
    {
        get
        {
            sceneGate.Wait();
            try { return selectedCameraId; }
            finally { sceneGate.Release(); }
        }
    }

    /// <summary>Selects a studio camera by id, or clears the selection.</summary>
    public void SetSelectedCamera(int? id)
    {
        sceneGate.Wait();
        try
        {
            selectedCameraId = id.HasValue && scene.StudioCameras.Any(camera => camera.Id == id.Value) ? id : null;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Returns true when camera markers are drawn in the viewport.</summary>
    public bool ShowCameraMarkers
    {
        get
        {
            sceneGate.Wait();
            try { return showCameraMarkers; }
            finally { sceneGate.Release(); }
        }
    }

    /// <summary>Shows or hides the viewport camera markers.</summary>
    public bool SetShowCameraMarkers(bool visible)
    {
        sceneGate.Wait();
        try
        {
            if (showCameraMarkers == visible)
                return false;
            showCameraMarkers = visible;
            return true;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Returns a snapshot copy of the studio cameras, shots, tracks, and settings.</summary>
    public StudioState GetStudioState()
    {
        sceneGate.Wait();
        try
        {
            scene.PruneMotionTracks();
            return new StudioState(
                scene.StudioCameras.Select(static camera => new SceneCamera(camera.Id, camera.Name, camera.Definition.Clone())).ToArray(),
                scene.StudioShots.Select(static shot => new StudioShot(shot.Name, shot.CameraId, shot.FrameCount, shot.Move, shot.MoveAmount)).ToArray(),
                scene.MotionTracks.Select(static track =>
                {
                    MotionTrack copy = new(track.ObjectId);
                    foreach (MotionKeyframe key in track.Keys)
                        copy.AddKey(key);
                    return copy;
                }).ToArray(),
                new MovieSettings
                {
                    Fps = scene.MovieSettings.Fps,
                    Width = scene.MovieSettings.Width,
                    Height = scene.MovieSettings.Height,
                    Backend = scene.MovieSettings.Backend,
                    Samples = scene.MovieSettings.Samples,
                    Bounces = scene.MovieSettings.Bounces,
                    Exposure = scene.MovieSettings.Exposure,
                    OutputName = scene.MovieSettings.OutputName
                });
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Adds a studio camera and returns its id.</summary>
    public int AddStudioCamera(string name, CameraDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        sceneGate.Wait();
        try
        {
            SceneCamera[] beforeCameras = CloneCameras();
            StudioShot[] beforeShots = CloneShots();
            int id = scene.AddStudioCamera(name, definition.Clone()).Id;
            CommitCameraCollectionEdit("Add camera", beforeCameras, beforeShots);
            return id;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Removes a studio camera and its shots. Returns true when one existed.</summary>
    public bool RemoveStudioCamera(int id)
    {
        sceneGate.Wait();
        try
        {
            SceneCamera[] beforeCameras = CloneCameras();
            StudioShot[] beforeShots = CloneShots();
            bool removed = scene.RemoveStudioCamera(id);
            if (removed)
                CommitCameraCollectionEdit("Delete camera", beforeCameras, beforeShots);
            return removed;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Renames a studio camera. Returns true when one existed.</summary>
    public bool RenameStudioCamera(int id, string name)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("A camera name is required.", nameof(name));
        sceneGate.Wait();
        try
        {
            SceneCamera? camera = scene.StudioCameras.FirstOrDefault(candidate => candidate.Id == id);
            if (camera == null)
                return false;
            SceneCamera[] beforeCameras = CloneCameras();
            StudioShot[] beforeShots = CloneShots();
            camera.Name = name.Trim();
            CommitCameraCollectionEdit("Rename camera", beforeCameras, beforeShots);
            return true;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Replaces a studio camera definition. Returns true when one existed.</summary>
    public bool SetStudioCameraDefinition(int id, CameraDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        sceneGate.Wait();
        try
        {
            SceneCamera? camera = scene.StudioCameras.FirstOrDefault(candidate => candidate.Id == id);
            if (camera == null)
                return false;
            SceneCamera[] beforeCameras = CloneCameras();
            StudioShot[] beforeShots = CloneShots();
            camera.Definition = definition.Clone();
            CommitCameraCollectionEdit("Update camera", beforeCameras, beforeShots);
            return true;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Adds a studio shot and returns its index.</summary>
    public int AddStudioShot(string name, int cameraId, int frameCount, StudioShotMove move, double moveAmount)
    {
        if (frameCount < 1) throw new ArgumentOutOfRangeException(nameof(frameCount), "Shots must have at least one frame.");
        sceneGate.Wait();
        try
        {
            SceneCamera[] beforeCameras = CloneCameras();
            StudioShot[] beforeShots = CloneShots();
            StudioShot shot = new(name, cameraId, frameCount, move, moveAmount);
            scene.StudioShots.Add(shot);
            CommitCameraCollectionEdit("Add shot", beforeCameras, beforeShots);
            return scene.StudioShots.Count - 1;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Replaces the shot at the given index. Returns true when one existed.</summary>
    public bool UpdateStudioShot(int index, string name, int cameraId, int frameCount, StudioShotMove move, double moveAmount)
    {
        if (frameCount < 1) throw new ArgumentOutOfRangeException(nameof(frameCount), "Shots must have at least one frame.");
        sceneGate.Wait();
        try
        {
            if ((uint)index >= (uint)scene.StudioShots.Count)
                return false;
            SceneCamera[] beforeCameras = CloneCameras();
            StudioShot[] beforeShots = CloneShots();
            scene.StudioShots[index] = new StudioShot(name, cameraId, frameCount, move, moveAmount);
            CommitCameraCollectionEdit("Update shot", beforeCameras, beforeShots);
            return true;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Removes the shot at the given index. Returns true when one existed.</summary>
    public bool RemoveStudioShot(int index)
    {
        sceneGate.Wait();
        try
        {
            if ((uint)index >= (uint)scene.StudioShots.Count)
                return false;
            SceneCamera[] beforeCameras = CloneCameras();
            StudioShot[] beforeShots = CloneShots();
            scene.StudioShots.RemoveAt(index);
            CommitCameraCollectionEdit("Delete shot", beforeCameras, beforeShots);
            return true;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Moves the shot at the given index by the signed offset, clamped into range.</summary>
    public bool MoveStudioShot(int index, int delta)
    {
        sceneGate.Wait();
        try
        {
            if ((uint)index >= (uint)scene.StudioShots.Count)
                return false;
            int target = Math.Clamp(index + delta, 0, scene.StudioShots.Count - 1);
            if (target == index)
                return true;
            SceneCamera[] beforeCameras = CloneCameras();
            StudioShot[] beforeShots = CloneShots();
            StudioShot shot = scene.StudioShots[index];
            scene.StudioShots.RemoveAt(index);
            scene.StudioShots.Insert(target, shot);
            CommitCameraCollectionEdit("Reorder shots", beforeCameras, beforeShots);
            return true;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Returns the embedded motion script source, or empty when no script is stored.</summary>
    public string GetMotionScript()
    {
        sceneGate.Wait();
        try
        {
            return scene.MotionScript;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Returns the action ranges annotated in the embedded script.</summary>
    public IReadOnlyList<PoseAction> GetScriptActions()
    {
        sceneGate.Wait();
        try
        {
            return PoseAction.ReadAll(scene.MotionScript);
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>
    /// Replaces the action annotations, splicing comment lines without touching
    /// statements. Works on any script; tracks are unchanged. Seeds a minimal
    /// skeleton when the scene has no script yet. Returns the new script text.
    /// </summary>
    public string SetScriptActions(IReadOnlyList<PoseAction> actions)
    {
        if (actions == null) throw new ArgumentNullException(nameof(actions));
        foreach (PoseAction action in actions)
        {
            if (string.IsNullOrWhiteSpace(action.Name))
                throw new ArgumentException("Action descriptions must not be blank.", nameof(actions));
            if (!double.IsFinite(action.FromSeconds) || !double.IsFinite(action.ToSeconds) ||
                action.FromSeconds < 0 || action.ToSeconds <= action.FromSeconds)
                throw new ArgumentException($"Action '{action.Name}' needs a range with end after start.", nameof(actions));
        }
        sceneGate.Wait();
        try
        {
            string current = scene.MotionScript ?? string.Empty;
            if (string.IsNullOrWhiteSpace(current) && actions.Count == 0)
                return current;
            if (string.IsNullOrWhiteSpace(current))
            {
                double duration = 2.0;
                foreach (PoseAction action in actions)
                    duration = Math.Max(duration, action.ToSeconds);
                StringBuilder fresh = new();
                fresh.AppendLine($"motion \"Studio\" duration {duration.ToString("R", CultureInfo.InvariantCulture)}s");
                fresh.AppendLine();
                fresh.AppendLine("cast");
                fresh.AppendLine("end");
                fresh.AppendLine();
                AppendActionBlock(fresh, actions);
                scene.MotionScript = fresh.ToString();
                return scene.MotionScript;
            }
            List<string> lines = current.Split('\n').ToList();
            lines.RemoveAll(static line => IsActionLine(line) || IsActionHeader(line));
            List<string> block = new();
            if (actions.Count > 0)
            {
                block.Add("# Named action ranges; the animate UI reads these back.");
                foreach (PoseAction action in actions.OrderBy(static action => action.FromSeconds))
                    block.Add(PoseAction.Emit(action.Name, action.FromSeconds, action.ToSeconds));
                block.Add(string.Empty);
            }
            int anchor = lines.FindIndex(static line => line.Trim().TrimEnd('\r') == "end");
            if (anchor < 0)
                anchor = lines.FindIndex(static line =>
                {
                    string trimmed = line.Trim().TrimEnd('\r');
                    return trimmed == "motion" || trimmed.StartsWith("motion ", StringComparison.Ordinal);
                });
            if (anchor < 0)
                lines.InsertRange(0, block);
            else
                lines.InsertRange(anchor + 1, block);
            scene.MotionScript = string.Join("\n", lines);
            return scene.MotionScript;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    private static void AppendActionBlock(StringBuilder text, IReadOnlyList<PoseAction> actions)
    {
        if (actions.Count == 0)
            return;
        text.AppendLine("# Named action ranges; the animate UI reads these back.");
        foreach (PoseAction action in actions.OrderBy(static action => action.FromSeconds))
            text.AppendLine(PoseAction.Emit(action.Name, action.FromSeconds, action.ToSeconds));
        text.AppendLine();
    }

    private static bool IsActionLine(string line)
    {
        string rest = CommentBody(line);
        return rest.StartsWith("@action", StringComparison.Ordinal) &&
            (rest.Length == "@action".Length || char.IsWhiteSpace(rest["@action".Length]));
    }

    private static bool IsActionHeader(string line) =>
        line.Trim().TrimEnd('\r') == "# Named action ranges; the animate UI reads these back.";

    private static string CommentBody(string line)
    {
        string trimmed = line.TrimStart();
        if (!trimmed.StartsWith("#", StringComparison.Ordinal))
            return string.Empty;
        return trimmed.Substring(1).TrimStart();
    }

    /// <summary>
    /// Atomically stores the script and expands it into motion tracks, replacing them.
    /// Empty text clears the script and keeps the current tracks. Returns track
    /// and key counts; throws MotionScriptException without touching the scene on failure.
    /// </summary>
    public (int TrackCount, int KeyCount, bool Cleared) ApplyMotionScript(string text) =>
        ApplyMotionScript(text, restPoses: null);

    /// <summary>
    /// Stores and expands the script against the given rest poses instead of the
    /// live transforms, restoring the live poses after. Pass the studio scrub
    /// snapshot when one exists so expansion never bakes the preview pose.
    /// </summary>
    public (int TrackCount, int KeyCount, bool Cleared) ApplyMotionScript(string text, IReadOnlyDictionary<int, MotionPose>? restPoses)
    {
        string script = text ?? string.Empty;
        if (string.IsNullOrWhiteSpace(script))
        {
            sceneGate.Wait();
            try
            {
                scene.MotionScript = string.Empty;
                return (scene.MotionTracks.Count, scene.MotionTracks.Sum(static track => track.Keys.Count), true);
            }
            finally
            {
                sceneGate.Release();
            }
        }
        MotionScriptProgram program = MotionScriptParser.Parse(script);
        sceneGate.Wait();
        try
        {
            if (restPoses == null)
            {
                List<MotionTrack> tracks = MotionScriptExpander.Expand(program, scene, scene.MovieSettings.Fps);
                scene.MotionScript = script;
                scene.MotionTracks.Clear();
                scene.MotionTracks.AddRange(tracks);
                return (tracks.Count, tracks.Sum(static track => track.Keys.Count), false);
            }
            Dictionary<int, MotionPose> live = StudioPosing.Capture(scene);
            StudioPosing.ApplyPoses(scene, restPoses);
            try
            {
                List<MotionTrack> tracks = MotionScriptExpander.Expand(program, scene, scene.MovieSettings.Fps);
                scene.MotionScript = script;
                scene.MotionTracks.Clear();
                scene.MotionTracks.AddRange(tracks);
                return (tracks.Count, tracks.Sum(static track => track.Keys.Count), false);
            }
            finally
            {
                StudioPosing.ApplyPoses(scene, live);
                scene.RebuildWorldGeometry();
                RebuildSelectionOverlayCache();
            }
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Returns every animatable object id and name, alphabetically.</summary>
    public IReadOnlyList<(int Id, string Name)> GetMotionObjects()
    {
        sceneGate.Wait();
        try
        {
            return scene.ObjectGroups.SelectMany(static group => group.SelfAndDescendants())
                .Select(static group => (group.Id, group.Name))
                .OrderBy(static entry => entry.Name, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(static entry => entry.Id)
                .ToArray();
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Returns the live pose of one object, or null when it is missing.</summary>
    public MotionPose? GetGroupPose(int objectId)
    {
        sceneGate.Wait();
        try
        {
            SceneObjectGroup? group = scene.GroupById(objectId);
            return group == null ? null : new MotionPose(group.Position, group.Rotation, group.Scale);
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Returns whether the embedded script holds flat manual keys, with a reason when not.</summary>
    public (bool IsFlat, string? Reason) GetMotionScriptFlatState()
    {
        sceneGate.Wait();
        try
        {
            if (string.IsNullOrWhiteSpace(scene.MotionScript))
                return (true, null);
            try
            {
                MotionScriptProgram program = MotionScriptParser.Parse(scene.MotionScript);
                bool flat = MotionScriptManual.IsFlat(program, out string? reason);
                return (flat, reason);
            }
            catch (MotionScriptException ex)
            {
                return (false, ex.Message);
            }
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Returns the flat manual keys for one object, or the reason they are unavailable.</summary>
    public (bool IsFlat, string? Reason, string? Alias, IReadOnlyList<ManualKeyInfo> Keys) GetManualKeys(int objectId)
    {
        sceneGate.Wait();
        try
        {
            SceneObjectGroup? group = scene.GroupById(objectId);
            if (group == null)
                return (true, null, null, Array.Empty<ManualKeyInfo>());
            if (string.IsNullOrWhiteSpace(scene.MotionScript))
                return (true, null, null, Array.Empty<ManualKeyInfo>());
            MotionScriptProgram program;
            try
            {
                program = MotionScriptParser.Parse(scene.MotionScript);
            }
            catch (MotionScriptException ex)
            {
                return (false, ex.Message, null, Array.Empty<ManualKeyInfo>());
            }
            if (!MotionScriptManual.IsFlat(program, out string? reason))
                return (false, reason, null, Array.Empty<ManualKeyInfo>());
            if (!MotionScriptManual.TryRead(scene, scene.MotionScript, out ManualFlatScript? flat, out _) || flat == null)
                return (false, "The script could not be read as flat keys.", null, Array.Empty<ManualKeyInfo>());
            ManualTargetKeys? target = flat.Targets.FirstOrDefault(candidate => candidate.SceneName == group.Name);
            if (target == null)
                return (true, null, null, Array.Empty<ManualKeyInfo>());
            return (true, null, target.Alias, MotionScriptManual.KeyInfos(target));
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>
    /// Captures the live pose of one object as flat keys at the given time,
    /// regenerating the script and expanding it. Throws MotionScriptException
    /// when the script is not flat (flatten first) or the edit is invalid.
    /// </summary>
    public (string Script, int TrackCount, int KeyCount, int PrunedCast) CaptureManualKey(
        int objectId,
        double timeSeconds,
        IReadOnlyDictionary<int, MotionPose>? restPoses)
    {
        if (timeSeconds < 0 || !double.IsFinite(timeSeconds))
            throw new ArgumentOutOfRangeException(nameof(timeSeconds));
        sceneGate.Wait();
        try
        {
            SceneObjectGroup? group = scene.GroupById(objectId)
                ?? throw new ArgumentException("The selected object no longer exists.", nameof(objectId));
            SceneObjectGroup? enclosingRig = MotionRig.EnclosingRig(group);
            if (enclosingRig != null)
                throw new MotionScriptException(0,
                    $"'{group.Name}' is part of the rig '{enclosingRig.Name}'; pose it in Animate… (right-click the rig).");
            ManualFlatScript flat = string.IsNullOrWhiteSpace(scene.MotionScript)
                ? MotionScriptManual.Empty("Studio")
                : MotionScriptManual.ReadFlat(scene, scene.MotionScript, restPoses);
            MotionPose live = new(group.Position, group.Rotation, group.Scale);
            MotionPose rest = restPoses != null && restPoses.TryGetValue(objectId, out MotionPose? snapshot) && snapshot != null
                ? snapshot
                : live;
            MotionScriptManual.Capture(flat, group, rest, timeSeconds, live, scene.MovieSettings.Fps);
            int pruned = MotionScriptManual.PruneMissingGroups(flat, scene);
            scene.MotionScript = MotionScriptManual.Emit(scene, flat, restPoses);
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
    /// Deletes the flat keys of one object at the given time, regenerating the
    /// script and expanding it. Throws MotionScriptException when no key exists there.
    /// </summary>
    public (string Script, int TrackCount, int KeyCount) DeleteManualKey(
        int objectId,
        double timeSeconds,
        IReadOnlyDictionary<int, MotionPose>? restPoses)
    {
        sceneGate.Wait();
        try
        {
            SceneObjectGroup? group = scene.GroupById(objectId)
                ?? throw new ArgumentException("The selected object no longer exists.", nameof(objectId));
            if (string.IsNullOrWhiteSpace(scene.MotionScript))
                throw new MotionScriptException(0, "There are no manual keys to delete.");
            ManualFlatScript flat = MotionScriptManual.ReadFlat(scene, scene.MotionScript, restPoses);
            ManualTargetKeys? target = flat.Targets.FirstOrDefault(candidate => candidate.SceneName == group.Name);
            if (target == null || !MotionScriptManual.Delete(flat, target.Alias, timeSeconds))
                throw new MotionScriptException(0, "There is no key at that time for the selected object.");
            scene.MotionScript = MotionScriptManual.Emit(scene, flat, restPoses);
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
    /// Flattens the current tracks into editable flat script text and expands it.
    /// Throws InvalidOperationException when no keyframes exist. Pass rest poses
    /// when the live scene is scrub-posed so rest elision stays correct.
    /// </summary>
    public (string Script, int TrackCount, int KeyCount) FlattenMotionScript(IReadOnlyDictionary<int, MotionPose>? restPoses = null)
    {
        sceneGate.Wait();
        try
        {
            scene.PruneMotionTracks();
            scene.MotionScript = MotionScriptManual.FlattenTracks(scene, scene.MovieSettings.Fps, restPoses);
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

    /// <summary>Captures every group transform for studio posing restore.</summary>
    public Dictionary<int, MotionPose> CaptureStudioPoses()
    {
        sceneGate.Wait();
        try
        {
            return StudioPosing.Capture(scene);
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Applies studio poses directly and rebuilds world geometry. No undo step.</summary>
    public void ApplyStudioPoses(IReadOnlyDictionary<int, MotionPose> poses)
    {
        ArgumentNullException.ThrowIfNull(poses);
        if (poses.Count == 0)
            return;
        sceneGate.Wait();
        try
        {
            StudioPosing.ApplyPoses(scene, poses);
            scene.RebuildWorldGeometry();
            RebuildSelectionOverlayCache();
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Runs work against the live scene under the scene gate (movie rendering).</summary>
    public T WithScene<T>(Func<Scene, T> action, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(action);
        sceneGate.Wait(cancellationToken);
        try
        {
            return action(scene);
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Picks the nearest visible camera marker under normalized viewport coordinates.</summary>
    public int? PickCameraMarker(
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
            if (!showCameraMarkers || width <= 0 || height <= 0)
                return null;
            double imageX = normalizedX * width;
            double imageY = normalizedY * height;
            return ComposerOverlayRenderer.TryPickCameraMarker(
                scene.StudioCameras,
                camera,
                width,
                height,
                imageX,
                imageY,
                out int cameraId)
                ? cameraId
                : null;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Returns a point bounding box at the selected camera position for gizmo hit testing.</summary>
    public Aabb? GetSelectedCameraGizmoBounds()
    {
        sceneGate.Wait();
        try
        {
            if (!showCameraMarkers || selectedCameraId is not int id)
                return null;
            SceneCamera? camera = scene.StudioCameras.FirstOrDefault(candidate => candidate.Id == id);
            if (camera == null)
                return null;
            return new Aabb(camera.Definition.Position, camera.Definition.Position);
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Begins a gizmo move of the selected camera, snapshotting for undo and cancel.</summary>
    public SceneCamera? BeginSelectedCameraMove()
    {
        sceneGate.Wait();
        try
        {
            if (!showCameraMarkers || selectedCameraId is not int id)
                return null;
            SceneCamera? camera = scene.StudioCameras.FirstOrDefault(candidate => candidate.Id == id);
            if (camera == null)
                return null;
            cameraMoveBeforeCameras = CloneCameras();
            cameraMoveBeforeShots = CloneShots();
            cameraMoveId = id;
            return CameraCollectionEditCommand.CloneCamera(camera);
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Moves the selected camera to the given position, translating its target with it.</summary>
    public bool PreviewSelectedCameraPosition(Vec3 position)
    {
        sceneGate.Wait();
        try
        {
            if (cameraMoveId is not int id)
                return false;
            SceneCamera? camera = scene.StudioCameras.FirstOrDefault(candidate => candidate.Id == id);
            SceneCamera? before = cameraMoveBeforeCameras?.FirstOrDefault(candidate => candidate.Id == id);
            if (camera == null || before == null)
                return false;
            Vec3 delta = position - before.Definition.Position;
            camera.Definition.Position = position;
            camera.Definition.Target = before.Definition.Target + delta;
            return true;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Commits the active camera move to the undo history. Returns true when anything changed.</summary>
    public bool CommitSelectedCameraMove()
    {
        sceneGate.Wait();
        try
        {
            if (cameraMoveBeforeCameras == null || cameraMoveBeforeShots == null || cameraMoveId is not int id)
                return false;
            SceneCamera[] beforeCameras = cameraMoveBeforeCameras;
            StudioShot[] beforeShots = cameraMoveBeforeShots;
            cameraMoveBeforeCameras = null;
            cameraMoveBeforeShots = null;
            cameraMoveId = null;
            if (scene.StudioCameras.All(candidate => candidate.Id != id))
                return false;
            if (SameCameras(beforeCameras, scene.StudioCameras) && SameShots(beforeShots, scene.StudioShots))
                return false;
            editHistory.PushApplied(new CameraCollectionEditCommand("Move camera", beforeCameras, beforeShots, scene.StudioCameras, scene.StudioShots));
            ScenePath = null;
            InvalidateRendererCaches();
            return true;
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Cancels the active camera move and restores the snapshot.</summary>
    public void CancelSelectedCameraMove()
    {
        sceneGate.Wait();
        try
        {
            if (cameraMoveBeforeCameras == null || cameraMoveBeforeShots == null)
                return;
            RestoreCameras(cameraMoveBeforeCameras, cameraMoveBeforeShots);
            cameraMoveBeforeCameras = null;
            cameraMoveBeforeShots = null;
            cameraMoveId = null;
            InvalidateRendererCaches();
        }
        finally
        {
            sceneGate.Release();
        }
    }

    /// <summary>Pushes a camera collection change onto the undo history when anything differs.</summary>
    private void CommitCameraCollectionEdit(string description, SceneCamera[] beforeCameras, StudioShot[] beforeShots)
    {
        if (SameCameras(beforeCameras, scene.StudioCameras) && SameShots(beforeShots, scene.StudioShots))
            return;
        editHistory.PushApplied(new CameraCollectionEditCommand(description, beforeCameras, beforeShots, scene.StudioCameras, scene.StudioShots));
        ScenePath = null;
        InvalidateRendererCaches();
    }

    /// <summary>Returns deep copies of the current studio cameras.</summary>
    private SceneCamera[] CloneCameras() => scene.StudioCameras.Select(CameraCollectionEditCommand.CloneCamera).ToArray();

    /// <summary>Returns deep copies of the current studio shots.</summary>
    private StudioShot[] CloneShots() => scene.StudioShots.Select(CameraCollectionEditCommand.CloneShot).ToArray();

    /// <summary>Replaces the studio cameras and shots with clones and repairs the selection.</summary>
    private void RestoreCameras(IEnumerable<SceneCamera> cameras, IEnumerable<StudioShot> shots)
    {
        scene.StudioCameras.Clear();
        foreach (SceneCamera camera in cameras)
            scene.StudioCameras.Add(CameraCollectionEditCommand.CloneCamera(camera));
        scene.StudioShots.Clear();
        foreach (StudioShot shot in shots)
            scene.StudioShots.Add(CameraCollectionEditCommand.CloneShot(shot));
        if (selectedCameraId.HasValue && scene.StudioCameras.All(camera => camera.Id != selectedCameraId.Value))
            selectedCameraId = null;
    }

    /// <summary>Returns true when both camera lists hold identical cameras in the same order.</summary>
    private static bool SameCameras(IReadOnlyList<SceneCamera> a, IReadOnlyList<SceneCamera> b)
    {
        if (a.Count != b.Count)
            return false;
        for (int i = 0; i < a.Count; i++)
        {
            if (a[i].Id != b[i].Id || a[i].Name != b[i].Name || !SameDefinition(a[i].Definition, b[i].Definition))
                return false;
        }
        return true;
    }

    /// <summary>Returns true when both camera definitions hold identical values.</summary>
    private static bool SameDefinition(CameraDefinition a, CameraDefinition b) =>
        EqualVec(a.Position, b.Position) && EqualVec(a.Target, b.Target) && EqualVec(a.Up, b.Up) &&
        a.FieldOfViewDegrees == b.FieldOfViewDegrees && a.NearPlane == b.NearPlane && a.FarPlane == b.FarPlane;

    /// <summary>Returns true when both shot lists hold identical shots in the same order.</summary>
    private static bool SameShots(IReadOnlyList<StudioShot> a, IReadOnlyList<StudioShot> b)
    {
        if (a.Count != b.Count)
            return false;
        for (int i = 0; i < a.Count; i++)
        {
            if (a[i].Name != b[i].Name || a[i].CameraId != b[i].CameraId || a[i].FrameCount != b[i].FrameCount ||
                a[i].Move != b[i].Move || a[i].MoveAmount != b[i].MoveAmount)
                return false;
        }
        return true;
    }

    /// <summary>Replaces the movie settings after validation.</summary>
    public void UpdateMovieSettings(MovieSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.Validate();
        sceneGate.Wait();
        try
        {
            if (scene.MovieSettings.Fps != settings.Fps)
                RetimeStudio(settings.Fps);
            scene.MovieSettings = settings.Clone();
        }
        finally
        {
            sceneGate.Release();
        }
    }

    private void RetimeStudio(int fps)
    {
        int previousFps = scene.MovieSettings.Fps;
        StudioShot[] oldShots = CloneShots();
        StudioShot[] newShots = CloneShots();
        long oldEnd = 0;
        long newEnd = 0;
        foreach (StudioShot shot in newShots)
        {
            oldEnd += shot.FrameCount;
            long boundary = Math.Max(newEnd + 1, (long)Math.Round((double)oldEnd * fps / previousFps));
            if (boundary > StudioTimeline.MaxTotalFrames)
                throw new ArgumentException($"At {fps} FPS the timeline exceeds {StudioTimeline.MaxTotalFrames} frames.");
            shot.FrameCount = (int)(boundary - newEnd);
            newEnd = boundary;
        }

        MotionTrack[] oldTracks = scene.MotionTracks.Select(StudioFrameRateEditCommand.CloneTrack).ToArray();
        MotionTrack[] newTracks = string.IsNullOrWhiteSpace(scene.MotionScript)
            ? oldTracks.Select(track => RetimeTrack(track, previousFps, fps)).ToArray()
            : MotionScriptExpander.Expand(MotionScriptParser.Parse(scene.MotionScript), scene, fps).ToArray();
        StudioFrameRateEditCommand edit = new(previousFps, fps, oldShots, newShots, oldTracks, newTracks, selectedObjectId);
        edit.Redo(scene);
        editHistory.PushApplied(edit);
    }

    private static MotionTrack RetimeTrack(MotionTrack track, int previousFps, int fps)
    {
        MotionTrack result = new(track.ObjectId);
        var absolute = track.AbsolutePoses().Select(key => new MotionKeyframe(
            (int)Math.Min(int.MaxValue, Math.Round((double)key.Frame * fps / previousFps)),
            key.Pose.Position, key.Pose.Rotation, key.Pose.Scale));
        result.Keys.AddRange(MotionTrack.ToRelative(absolute.GroupBy(key => key.Frame).Select(keys => keys.Last()).ToArray()));
        return result;
    }
}
