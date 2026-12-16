// -----------------------------------------------------------------------------
// File: LightingShowcase.Composer.Avalonia/RigAnimateWindow.cs
// Purpose: Modeless rig pose editor: drag joints, scrub the timeline, set keys.
//
// Joints are posed by dragging them in the viewport with the rotate gizmo
// (limbs stay connected through FK follow); the timeline below scrubs and
// plays the motion. Set key captures the live pose at the playhead into a
// named pose key, regenerating the script with `# @pose` markers, which the
// window reads back, so UI editing round-trips through the script text.
// -----------------------------------------------------------------------------
using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using LightingShowcase.Math3D;
using LightingShowcase.SceneGraph;

namespace LightingShowcase.Composer;

internal sealed class RigAnimateWindow : Window
{
    private sealed record PoseKeyChoice(RigPoseKey Key, string? Action)
    {
        /// <summary>Returns the key time, name, and action for list display.</summary>
        public override string ToString()
        {
            string label = string.IsNullOrWhiteSpace(Key.Name)
                ? $"{Key.TimeSeconds:0.###}s"
                : $"{Key.TimeSeconds:0.###}s — {Key.Name}";
            return string.IsNullOrWhiteSpace(Action) ? label : $"{label} [{Action}]";
        }
    }

    private sealed record PoseActionChoice(PoseAction Action)
    {
        /// <summary>Returns the action description and range for list display.</summary>
        public override string ToString() =>
            $"{Action.Name} — {Action.FromSeconds:0.###}s to {Action.ToSeconds:0.###}s";
    }


    private readonly ComposerSceneSession session;
    private readonly int rigId;
    private readonly Action markModified;
    private readonly Action requestPreview;
    private readonly IReadOnlyDictionary<int, MotionPose> restBase;
    private readonly Dictionary<int, MotionPose> liveSnapshot;
    private readonly IReadOnlyList<RigJointInfo> joints;

    private readonly Dictionary<string, TextBlock> readoutLines = new(StringComparer.Ordinal);
    private readonly PoseTimeline timeline;
    private readonly TextBlock timeLabel;
    private readonly Button playButton;
    private readonly TextBox nameBox;
    private readonly ListBox keyList;
    private readonly TextBlock keyDetail;
    private readonly Button setKeyButton;
    private readonly Button deleteKeyButton;
    private readonly Button flattenButton;
    private readonly ListBox actionList;
    private readonly TextBox actionDescBox;
    private readonly TextBlock actionStartLabel;
    private readonly TextBlock actionEndLabel;
    private readonly Button actionNewButton;
    private readonly Button actionUpdateButton;
    private readonly Button actionDeleteButton;
    private readonly TextBox scriptPreview;
    private readonly TextBlock statusText;
    private readonly DispatcherTimer playTimer;
    private readonly DispatcherTimer readoutTimer;
    private readonly Stopwatch playbackClock = new();

    private string lastSceneScript;
    private bool flattenArmed;
    private double playheadTime;
    private double timelineDuration = 2.0;
    private int fps = 12;
    private double playbackStartTime;
    private IReadOnlyList<PoseAction> actions = Array.Empty<PoseAction>();
    private double actionDraftStart;
    private double actionDraftEnd = 1.0;
    private bool syncingActionDraft;

    /// <summary>Creates a modeless rig animate window bound to the session.</summary>
    public RigAnimateWindow(
        ComposerSceneSession session,
        int rigId,
        string rigName,
        Action markModified,
        Action requestPreview,
        IReadOnlyDictionary<int, MotionPose>? studioRest,
        Action onClosed)
    {
        this.session = session ?? throw new ArgumentNullException(nameof(session));
        this.rigId = rigId;
        this.markModified = markModified ?? (() => { });
        this.requestPreview = requestPreview ?? (() => { });
        ArgumentNullException.ThrowIfNull(onClosed);

        liveSnapshot = session.CaptureStudioPoses();
        restBase = studioRest ?? liveSnapshot;
        joints = session.GetRigJoints(rigId);
        lastSceneScript = session.GetMotionScript();

        Title = $"Animate {rigName}";
        Width = 660;
        Height = 820;
        MinWidth = 520;
        MinHeight = 560;
        CanResize = true;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        timeline = new PoseTimeline { Name = "RigAnimateTimeline" };
        timeLabel = new TextBlock { Name = "RigAnimateTime", VerticalAlignment = VerticalAlignment.Center };
        playButton = NewButton("Play");
        nameBox = new TextBox { MinWidth = 160 };
        nameBox.Name = "RigAnimateKeyName";
        keyList = new ListBox { Name = "RigAnimateKeys", MinHeight = 80, MaxHeight = 150 };
        keyDetail = new TextBlock { TextWrapping = TextWrapping.Wrap, Opacity = 0.72, FontSize = 12 };
        setKeyButton = Tip(NewButton("Set key"), "Captures the live viewport pose as a key at the playhead.");
        deleteKeyButton = Tip(NewButton("Delete key"), "Deletes the selected key.");
        flattenButton = Tip(NewButton("Flatten"), "Converts scripted motion into editable pose keys.");
        actionList = new ListBox { Name = "RigAnimateActions", MinHeight = 60, MaxHeight = 120 };
        actionDescBox = new TextBox { MinWidth = 160 };
        actionDescBox.Name = "RigAnimateActionDescription";
        actionStartLabel = new TextBlock { VerticalAlignment = VerticalAlignment.Center, MinWidth = 70 };
        actionEndLabel = new TextBlock { VerticalAlignment = VerticalAlignment.Center, MinWidth = 70 };
        actionNewButton = Tip(NewButton("New"), "Adds the described action over the chosen range.");
        actionNewButton.Name = "RigAnimateActionNew";
        actionUpdateButton = Tip(NewButton("Update"), "Writes the fields into the selected action.");
        actionUpdateButton.Name = "RigAnimateActionUpdate";
        actionDeleteButton = Tip(NewButton("Delete"), "Deletes the selected action.");
        actionDeleteButton.Name = "RigAnimateActionDelete";
        scriptPreview = new TextBox
        {
            Name = "RigAnimateScript",
            IsReadOnly = true,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = new FontFamily("Cascadia Code,Consolas,Menlo,monospace"),
            FontSize = 12,
            Height = 200
        };
        ScrollViewer.SetVerticalScrollBarVisibility(scriptPreview, Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(scriptPreview, Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
        statusText = new TextBlock { Name = "RigAnimateStatus", TextWrapping = TextWrapping.Wrap, Opacity = 0.76, FontSize = 12 };

        playTimer = new DispatcherTimer();
        playTimer.Tick += (_, _) => AdvancePlayback();
        readoutTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        readoutTimer.Tick += (_, _) => RefreshReadout();
        readoutTimer.Start();

        Content = BuildContent();
        RefreshReadout();
        RefreshActions();
        RefreshKeys();
        RefreshTimeline();
        SyncScriptPreview();
        Activated += (_, _) => SyncFromScene();
        Closing += (_, _) =>
        {
            playTimer.Stop();
            readoutTimer.Stop();
            session.ApplyStudioPoses(liveSnapshot);
            requestPreview();
            onClosed();
        };
    }

    /// <summary>Returns the rig id this window animates.</summary>
    public int RigId => rigId;

    /// <summary>Returns the authored rest poses FK pinning is based on.</summary>
    internal IReadOnlyDictionary<int, MotionPose> RestBase => restBase;

    /// <summary>Returns the current playhead time in seconds.</summary>
    internal double PlayheadTime => playheadTime;

    /// <summary>Stops playback without touching the playhead.</summary>
    internal void StopPlaybackExternal() => StopPlayback();

    /// <summary>Jumps the playhead to the given time and poses it.</summary>
    public void JumpToTime(double timeSeconds)
    {
        StopPlayback();
        playheadTime = Math.Clamp(timeSeconds, 0.0, timelineDuration);
        PosePlayhead();
    }

    /// <summary>Builds the readout, timeline, keys, actions, and script preview.</summary>
    private Control BuildContent()
    {
        StackPanel panel = new() { Spacing = 10 };
        panel.Children.Add(new TextBlock
        {
            Text = "Animate",
            FontSize = 20,
            FontWeight = FontWeight.SemiBold
        });
        panel.Children.Add(new TextBlock
        {
            Text = "Click a joint dot to show its rings, then drag them; limbs stay connected and follow the root. Scrub the timeline, pose, then Set key.",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.78
        });
        panel.Children.Add(BuildReadout());
        panel.Children.Add(Heading("Timeline"));
        timeline.Scrubbed += OnScrubbed;
        timeline.RangeChanged += OnRangeChanged;
        panel.Children.Add(timeline);
        panel.Children.Add(timeLabel);
        playButton.Click += (_, _) => TogglePlayback();
        Button stepBack = Tip(NewButton("◀"), "Steps one frame back.");
        stepBack.Click += (_, _) => StepFrames(-1);
        Button stepForward = Tip(NewButton("▶"), "Steps one frame forward.");
        stepForward.Click += (_, _) => StepFrames(1);
        Grid transportRow = ButtonRow();
        AddRowButtons(transportRow, playButton, stepBack, stepForward);
        panel.Children.Add(transportRow);
        panel.Children.Add(new TextBlock
        {
            Text = "Scrubbing replaces unkeyed viewport poses — Set key first to keep one.",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.68,
            FontSize = 12
        });

        panel.Children.Add(Heading("Pose keys"));
        Grid keyFields = new() { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 8 };
        AddField(keyFields, "Name", nameBox, 0, 0);
        panel.Children.Add(keyFields);
        keyList.SelectionChanged += (_, _) => UpdateKeyDetail();
        keyList.DoubleTapped += (_, _) => JumpToSelectedKey();
        panel.Children.Add(keyList);
        panel.Children.Add(keyDetail);
        setKeyButton.Click += (_, _) => SetKey();
        deleteKeyButton.Click += (_, _) => DeleteKey();
        flattenButton.Click += (_, _) => FlattenScript();
        Grid keyRow = ButtonRow();
        AddRowButtons(keyRow, setKeyButton, deleteKeyButton, flattenButton);
        panel.Children.Add(keyRow);

        panel.Children.Add(Heading("Actions"));
        panel.Children.Add(new TextBlock
        {
            Text = "Name a range so it can be found in the script. Drag its handles on the timeline, then key poses inside it.",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.72,
            FontSize = 12
        });
        Grid actionFields = new() { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"), ColumnSpacing = 8, RowSpacing = 6 };
        AddField(actionFields, "Description", actionDescBox, 0, 0);
        Grid.SetColumnSpan(actionDescBox, 3);
        Grid rangeRow = new() { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,Auto"), ColumnSpacing = 8 };
        rangeRow.Children.Add(new TextBlock { Text = "Start", VerticalAlignment = VerticalAlignment.Center });
        rangeRow.Children.Add(actionStartLabel);
        Grid.SetColumn(actionStartLabel, 1);
        rangeRow.Children.Add(new TextBlock { Text = "End", VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(rangeRow.Children[^1], 2);
        rangeRow.Children.Add(actionEndLabel);
        Grid.SetColumn(actionEndLabel, 3);
        panel.Children.Add(actionFields);
        panel.Children.Add(rangeRow);
        actionList.SelectionChanged += (_, _) => LoadActionDraft();
        actionList.DoubleTapped += (_, _) => JumpToSelectedAction();
        panel.Children.Add(actionList);
        actionNewButton.Click += (_, _) => AddAction();
        actionUpdateButton.Click += (_, _) => UpdateAction();
        actionDeleteButton.Click += (_, _) => DeleteAction();
        Grid actionRow = ButtonRow();
        AddRowButtons(actionRow, actionNewButton, actionUpdateButton, actionDeleteButton);
        panel.Children.Add(actionRow);

        panel.Children.Add(Heading("Generated script"));
        panel.Children.Add(scriptPreview);
        panel.Children.Add(statusText);

        ScrollViewer scroll = new()
        {
            Content = panel,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto
        };
        return new Border { Padding = new Thickness(16), Child = scroll };
    }

    /// <summary>Builds the read-only joint readout grid.</summary>
    private Control BuildReadout()
    {
        Grid grid = new() { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 8, RowSpacing = 2 };
        int row = 0;
        foreach (RigJointInfo joint in joints)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            TextBlock name = new()
            {
                Text = joint.JointPath == "root" ? "Root" : joint.DisplayName,
                VerticalAlignment = VerticalAlignment.Center,
                Opacity = 0.78,
                FontSize = 12
            };
            grid.Children.Add(name);
            Grid.SetRow(name, row);
            Grid.SetColumn(name, 0);
            TextBlock values = new()
            {
                FontFamily = new FontFamily("Cascadia Code,Consolas,Menlo,monospace"),
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center
            };
            grid.Children.Add(values);
            Grid.SetRow(values, row);
            Grid.SetColumn(values, 1);
            readoutLines[joint.JointPath] = values;
            row++;
        }
        return grid;
    }

    private static Button NewButton(string text) => new()
    {
        Content = text,
        Padding = new Thickness(10, 6),
        MinWidth = 78
    };

    private static T Tip<T>(T control, string text) where T : Control
    {
        ToolTip.SetTip(control, text);
        return control;
    }

    private static TextBlock Heading(string text) => new()
    {
        Text = text,
        FontWeight = FontWeight.SemiBold,
        Margin = new Thickness(0, 6, 0, 0)
    };

    private static Grid ButtonRow() => new() { ColumnSpacing = 8, RowSpacing = 6 };

    private static void AddRowButtons(Grid row, params Button[] buttons)
    {
        row.ColumnDefinitions = new ColumnDefinitions(string.Join(",", Enumerable.Repeat("Auto", buttons.Length)));
        for (int i = 0; i < buttons.Length; i++)
        {
            row.Children.Add(buttons[i]);
            Grid.SetColumn(buttons[i], i);
        }
    }

    private static void AddField(Grid grid, string label, Control editor, int row, int column)
    {
        while (grid.RowDefinitions.Count < row + 1)
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        TextBlock text = new() { Text = label, VerticalAlignment = VerticalAlignment.Center };
        grid.Children.Add(text);
        Grid.SetRow(text, row);
        Grid.SetColumn(text, column);
        grid.Children.Add(editor);
        Grid.SetRow(editor, row);
        Grid.SetColumn(editor, column + 1);
    }

    /// <summary>Refreshes the read-only joint readout from live poses.</summary>
    private void RefreshReadout()
    {
        foreach (RigJointInfo joint in joints)
        {
            if (!readoutLines.TryGetValue(joint.JointPath, out TextBlock? line) || line == null)
                continue;
            MotionPose? pose = session.GetGroupPose(joint.GroupId);
            if (pose == null)
            {
                line.Text = "—";
                continue;
            }
            line.Text = joint.JointPath == "root"
                ? $"pos {FormatVec(pose.Position)} · rot {FormatVec(pose.Rotation * (180.0 / Math.PI))}°"
                : $"{FormatVec(pose.Rotation * (180.0 / Math.PI))}°";
        }
    }

    private static string FormatVec(Vec3 value) =>
        $"({value.X:0.0},{value.Y:0.0},{value.Z:0.0})";

    /// <summary>Handles timeline scrubbing by posing the playhead frame.</summary>
    private void OnScrubbed(double time)
    {
        playheadTime = time;
        if (playTimer.IsEnabled)
        {
            playbackStartTime = playheadTime;
            playbackClock.Restart();
        }
        PosePlayhead();
    }

    /// <summary>Poses the live scene from the tracks at the playhead.</summary>
    private void PosePlayhead()
    {
        int frame = (int)Math.Round(playheadTime * fps);
        Dictionary<int, MotionPose> effective = new(liveSnapshot);
        foreach ((int id, MotionPose pose) in StudioTimeline.SamplePoses(session.GetStudioState().Tracks, frame))
            effective[id] = pose;
        session.ApplyStudioPoses(effective);
        requestPreview();
        UpdateTimeLabel();
        RefreshReadout();
    }

    /// <summary>Updates the time label and timeline playhead.</summary>
    private void UpdateTimeLabel()
    {
        int frame = (int)Math.Round(playheadTime * fps);
        timeLabel.Text = $"{playheadTime:0.###}s · f{frame} · {fps} FPS";
        timeline.PlayheadSeconds = playheadTime;
        timeline.InvalidateVisual();
    }

    /// <summary>Toggles timeline playback.</summary>
    private void TogglePlayback()
    {
        if (playTimer.IsEnabled)
        {
            StopPlayback();
            return;
        }
        if (playheadTime >= timelineDuration)
            playheadTime = 0.0;
        PosePlayhead();
        playbackStartTime = playheadTime;
        playbackClock.Restart();
        playTimer.Interval = TimeSpan.FromSeconds(1.0 / fps);
        playTimer.Start();
        playButton.Content = "Stop";
    }

    /// <summary>Stops timeline playback.</summary>
    private void StopPlayback()
    {
        playTimer.Stop();
        playbackClock.Stop();
        playButton.Content = "Play";
    }

    /// <summary>Advances one playback tick along the wall clock.</summary>
    private void AdvancePlayback()
    {
        double next = playbackStartTime + playbackClock.Elapsed.TotalSeconds;
        if (next >= timelineDuration)
        {
            playheadTime = timelineDuration;
            PosePlayhead();
            StopPlayback();
            return;
        }
        double snapped = Math.Round(next * fps) / fps;
        if (Math.Abs(snapped - playheadTime) > 1e-9)
        {
            playheadTime = snapped;
            PosePlayhead();
        }
    }

    /// <summary>Steps the playhead by whole frames.</summary>
    private void StepFrames(int delta)
    {
        StopPlayback();
        playheadTime = Math.Clamp(Math.Round(playheadTime * fps + delta) / fps, 0.0, timelineDuration);
        PosePlayhead();
    }

    /// <summary>Sets a pose key from the live viewport pose at the playhead.</summary>
    private void SetKey()
    {
        StopPlayback();
        Dictionary<string, MotionPose> poseInputs = new(StringComparer.Ordinal);
        foreach (RigJointInfo joint in joints)
        {
            MotionPose? live = session.GetGroupPose(joint.GroupId);
            if (live == null)
            {
                statusText.Text = $"The joint '{joint.DisplayName}' no longer exists.";
                return;
            }
            poseInputs[joint.JointPath] = live;
        }
        try
        {
            (string script, int tracks, _, int pruned) = session.SetRigPoseKey(rigId, playheadTime, nameBox.Text, poseInputs, restBase);
            string? action = PoseAction.Find(actions, playheadTime)?.Name;
            string where = string.IsNullOrWhiteSpace(action) ? string.Empty : $" in action '{action}'";
            AfterScriptChanged(script, $"Set key at {playheadTime:0.###}s{where} ({tracks} tracks).");
            if (pruned > 0)
                statusText.Text += $" Pruned {pruned} stale cast entries.";
        }
        catch (Exception ex) when (ex is MotionScriptException or ArgumentException or ArgumentOutOfRangeException)
        {
            statusText.Text = ex.Message;
        }
    }

    /// <summary>Deletes the selected pose key.</summary>
    private void DeleteKey()
    {
        StopPlayback();
        if (keyList.SelectedItem is not PoseKeyChoice choice)
        {
            statusText.Text = "Select a key first.";
            return;
        }
        try
        {
            (string script, int tracks, _) = session.DeleteRigPoseKey(rigId, choice.Key.TimeSeconds, restBase);
            AfterScriptChanged(script, $"Deleted the {choice.Key.TimeSeconds:0.###}s key ({tracks} tracks).");
        }
        catch (Exception ex) when (ex is MotionScriptException or ArgumentException)
        {
            statusText.Text = ex.Message;
        }
    }

    /// <summary>Flattens scripted motion into editable pose keys, with confirmation.</summary>
    private void FlattenScript()
    {
        StopPlayback();
        (bool flat, _) = session.GetMotionScriptFlatState();
        if (!flat && !string.IsNullOrWhiteSpace(session.GetMotionScript()) && !flattenArmed)
        {
            flattenArmed = true;
            statusText.Text = "Flatten expands subroutines into plain keys and cannot be undone. Click Flatten again to confirm.";
            return;
        }
        flattenArmed = false;
        try
        {
            (string script, int tracks, int keys) = session.FlattenMotionScript(restBase);
            AfterScriptChanged(script, $"Flattened to editable keys ({tracks} tracks, {keys:N0} keys).");
        }
        catch (Exception ex) when (ex is InvalidOperationException or MotionScriptException)
        {
            statusText.Text = ex.Message;
        }
    }

    /// <summary>Reloads the action list and timeline bands from the script.</summary>
    private void RefreshActions()
    {
        actions = session.GetScriptActions();
        PoseAction? keep = (actionList.SelectedItem as PoseActionChoice)?.Action;
        PoseActionChoice[] items = actions.Select(action => new PoseActionChoice(action)).ToArray();
        actionList.ItemsSource = items;
        actionList.SelectedItem = keep == null
            ? null
            : items.FirstOrDefault(item => item.Action.Equals(keep));
        timeline.Actions = actions;
        UpdateActionDraftLabels();
        actionUpdateButton.IsEnabled = actionList.SelectedItem != null;
        actionDeleteButton.IsEnabled = actionList.SelectedItem != null;
    }

    /// <summary>Loads the selected action into the draft fields.</summary>
    private void LoadActionDraft()
    {
        actionUpdateButton.IsEnabled = actionList.SelectedItem != null;
        actionDeleteButton.IsEnabled = actionList.SelectedItem != null;
        if (syncingActionDraft || actionList.SelectedItem is not PoseActionChoice choice)
            return;
        syncingActionDraft = true;
        try
        {
            actionDescBox.Text = choice.Action.Name;
            SetActionDraft(choice.Action.FromSeconds, choice.Action.ToSeconds);
        }
        finally
        {
            syncingActionDraft = false;
        }
    }

    private void UpdateActionDraftLabels()
    {
        actionStartLabel.Text = $"{actionDraftStart:0.###}s";
        actionEndLabel.Text = $"{actionDraftEnd:0.###}s";
    }

    /// <summary>Sets the draft range everywhere it shows.</summary>
    private void SetActionDraft(double start, double end)
    {
        actionDraftStart = start;
        actionDraftEnd = end;
        timeline.RangeStartSeconds = start;
        timeline.RangeEndSeconds = end;
        UpdateActionDraftLabels();
    }

    /// <summary>Applies a range dragged on the timeline to the draft fields.</summary>
    private void OnRangeChanged(double from, double to)
    {
        actionDraftStart = from;
        actionDraftEnd = to;
        UpdateActionDraftLabels();
    }

    /// <summary>Jumps the playhead to the selected action start.</summary>
    private void JumpToSelectedAction()
    {
        if (actionList.SelectedItem is not PoseActionChoice choice)
            return;
        StopPlayback();
        playheadTime = Math.Clamp(choice.Action.FromSeconds, 0.0, timelineDuration);
        PosePlayhead();
    }

    /// <summary>Adds the drafted action to the script.</summary>
    private void AddAction()
    {
        string description = (actionDescBox.Text ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(description))
        {
            statusText.Text = "Describe the action first so it can be found in the script.";
            return;
        }
        if (actionDraftEnd <= actionDraftStart)
        {
            statusText.Text = "Drag the range end past the start on the timeline.";
            return;
        }
        List<PoseAction> updated = new(actions) { new PoseAction(description, actionDraftStart, actionDraftEnd) };
        try
        {
            AfterActionsChanged(session.SetScriptActions(updated), $"Action '{description}' marked {actionDraftStart:0.###}s to {actionDraftEnd:0.###}s.");
            playheadTime = Math.Clamp(actionDraftStart, 0.0, timelineDuration);
            PosePlayhead();
        }
        catch (ArgumentException ex)
        {
            statusText.Text = ex.Message;
        }
    }

    /// <summary>Writes the draft fields into the selected action.</summary>
    private void UpdateAction()
    {
        if (actionList.SelectedIndex < 0 || actionList.SelectedIndex >= actions.Count)
        {
            statusText.Text = "Select an action first.";
            return;
        }
        string description = (actionDescBox.Text ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(description))
        {
            statusText.Text = "Describe the action first so it can be found in the script.";
            return;
        }
        if (actionDraftEnd <= actionDraftStart)
        {
            statusText.Text = "Drag the range end past the start on the timeline.";
            return;
        }
        List<PoseAction> updated = actions.ToList();
        updated[actionList.SelectedIndex] = new PoseAction(description, actionDraftStart, actionDraftEnd);
        try
        {
            AfterActionsChanged(session.SetScriptActions(updated), $"Action '{description}' updated.");
        }
        catch (ArgumentException ex)
        {
            statusText.Text = ex.Message;
        }
    }

    /// <summary>Deletes the selected action from the script.</summary>
    private void DeleteAction()
    {
        if (actionList.SelectedIndex < 0 || actionList.SelectedIndex >= actions.Count)
        {
            statusText.Text = "Select an action first.";
            return;
        }
        List<PoseAction> updated = actions.ToList();
        updated.RemoveAt(actionList.SelectedIndex);
        AfterActionsChanged(session.SetScriptActions(updated), "Action deleted.");
    }

    /// <summary>Refreshes action views after the script annotations changed.</summary>
    private void AfterActionsChanged(string script, string message)
    {
        lastSceneScript = script;
        markModified();
        RefreshActions();
        RefreshKeys();
        SyncScriptPreview();
        statusText.Text = message;
    }

    /// <summary>Reloads the key list for the rig.</summary>
    private void RefreshKeys()
    {
        (RigPoseTrack? track, string? error) = session.GetRigPoseTrack(rigId);
        if (track == null)
        {
            keyList.ItemsSource = Array.Empty<PoseKeyChoice>();
            keyDetail.Text = string.Empty;
            setKeyButton.IsEnabled = false;
            deleteKeyButton.IsEnabled = false;
            timeline.KeyTimes = Array.Empty<double>();
            timeline.InvalidateVisual();
            statusText.Text = error;
            return;
        }
        double? keepTime = (keyList.SelectedItem as PoseKeyChoice)?.Key.TimeSeconds;
        PoseKeyChoice[] items = track.Keys
            .Select(key => new PoseKeyChoice(key, PoseAction.Find(actions, key.TimeSeconds)?.Name))
            .ToArray();
        keyList.ItemsSource = items;
        keyList.SelectedItem = keepTime.HasValue
            ? items.FirstOrDefault(item => Math.Abs(item.Key.TimeSeconds - keepTime.Value) < 1e-9)
            : null;
        timeline.KeyTimes = track.Keys.Select(key => key.TimeSeconds).ToArray();
        timeline.InvalidateVisual();
        setKeyButton.IsEnabled = true;
        if (items.Length == 0)
            statusText.Text = "No pose keys yet — drag the rig, scrub the timeline, and set one.";
        UpdateKeyDetail();
    }

    /// <summary>Refreshes the timeline span from the script, shots, and frame rate.</summary>
    private void RefreshTimeline()
    {
        StudioState state = session.GetStudioState();
        fps = state.Settings.Fps;
        (RigPoseTrack? track, _) = session.GetRigPoseTrack(rigId);
        double scriptDuration = track?.DurationSeconds ?? 0.0;
        double shotsDuration = state.Shots.Sum(static shot => Math.Max(0, shot.FrameCount)) / (double)fps;
        timelineDuration = Math.Max(Math.Max(scriptDuration, shotsDuration), 2.0);
        timeline.DurationSeconds = timelineDuration;
        timeline.Fps = fps;
        playheadTime = Math.Clamp(playheadTime, 0.0, timelineDuration);
        SetActionDraft(
            Math.Clamp(actionDraftStart, 0.0, timelineDuration),
            Math.Clamp(actionDraftEnd, 0.0, timelineDuration));
        UpdateTimeLabel();
    }

    /// <summary>Shows the selected key summary and enables deletion.</summary>
    private void UpdateKeyDetail()
    {
        deleteKeyButton.IsEnabled = setKeyButton.IsEnabled && keyList.SelectedItem is PoseKeyChoice;
        if (keyList.SelectedItem is not PoseKeyChoice choice)
        {
            keyDetail.Text = keyList.Items.Count == 0 ? string.Empty : "Double-click a key to jump the playhead to it.";
            return;
        }
        int joints = choice.Key.Joints.Count(joint => joint.Value.Position != null || joint.Value.RotationRadians != null);
        keyDetail.Text = $"{joints} joints keyed. Double-click to jump the playhead to it.";
    }

    /// <summary>Jumps the playhead to the selected key.</summary>
    private void JumpToSelectedKey()
    {
        if (keyList.SelectedItem is not PoseKeyChoice choice)
            return;
        StopPlayback();
        playheadTime = Math.Clamp(choice.Key.TimeSeconds, 0.0, timelineDuration);
        PosePlayhead();
    }

    /// <summary>Reloads keys and preview when the scene script changed elsewhere.</summary>
    private void SyncFromScene()
    {
        string current = session.GetMotionScript();
        if (current == lastSceneScript)
            return;
        StopPlayback();
        lastSceneScript = current;
        flattenArmed = false;
        RefreshActions();
        RefreshKeys();
        RefreshTimeline();
        SyncScriptPreview();
    }

    private void SyncScriptPreview()
    {
        scriptPreview.Text = lastSceneScript;
    }

    /// <summary>Refreshes keys and preview after the scene script changed here.</summary>
    private void AfterScriptChanged(string script, string message)
    {
        lastSceneScript = script;
        flattenArmed = false;
        markModified();
        RefreshActions();
        RefreshKeys();
        RefreshTimeline();
        SyncScriptPreview();
        PosePlayhead();
        RefreshReadout();
        statusText.Text = message;
    }
}
