// -----------------------------------------------------------------------------
// File: LightingShowcase.Composer.Avalonia/RigActionDialog.cs
// Purpose: Modeless dialog keying a viewport drag as a named action range.
//
// After a rig drag, this dialog names the action and takes its start and end
// from draggable timeline handles. Confirming keys every dragged joint from
// its timeline pose at the start to its dragged pose at the end, and records
// the action, so the movement plays back and stays findable in the script.
// It stays modeless so every window remains movable while it is open.
// -----------------------------------------------------------------------------
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using LightingShowcase.Math3D;
using LightingShowcase.SceneGraph;

namespace LightingShowcase.Composer;

/// <summary>Accepted drag integration: the action range and resulting counts.</summary>
internal sealed record RigActionResult(string Name, double FromSeconds, double ToSeconds, int TrackCount, int KeyCount);

/// <summary>Everything the action dialog needs for one rig drag.</summary>
internal sealed record RigActionDialogModel(
    int RigId,
    string RigName,
    IReadOnlyList<string> JointNames,
    IReadOnlyList<int> TargetIds,
    IReadOnlyDictionary<int, MotionPose> LiveSnapshot,
    IReadOnlyDictionary<int, MotionPose>? RestBase,
    int Fps,
    double Duration,
    double Playhead,
    IReadOnlyList<double> KeyTimes,
    IReadOnlyList<PoseAction> Actions,
    double DefaultFrom,
    double DefaultTo);

internal sealed class RigActionDialog : Window
{
    private readonly ComposerSceneSession session;
    private readonly TaskCompletionSource<RigActionResult?> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool accepted;

    private int rigId;
    private string rigName;
    private IReadOnlyList<int> targetIds;
    private IReadOnlyDictionary<int, MotionPose> liveSnapshot;
    private IReadOnlyDictionary<int, MotionPose>? restBase;

    private readonly TextBox descBox;
    private readonly TextBlock infoText;
    private readonly PoseTimeline timeline;
    private readonly TextBlock rangeLabel;
    private readonly TextBlock errorText;
    private readonly Button keyButton;
    private readonly Button flattenButton;

    private double rangeFrom;
    private double rangeTo;
    private bool flattenArmed;
    private bool focused;

    /// <summary>Creates the action dialog for one rig drag.</summary>
    public RigActionDialog(ComposerSceneSession session, RigActionDialogModel model)
    {
        this.session = session ?? throw new ArgumentNullException(nameof(session));
        ArgumentNullException.ThrowIfNull(model);
        rigId = model.RigId;
        rigName = model.RigName;
        targetIds = model.TargetIds;
        liveSnapshot = model.LiveSnapshot;
        restBase = model.RestBase;

        Title = "Key drag as action";
        Width = 540;
        Height = 470;
        MinWidth = 440;
        MinHeight = 400;
        CanResize = true;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        descBox = new TextBox { MinWidth = 200 };
        descBox.Name = "RigActionDesc";
        timeline = new PoseTimeline { Name = "RigActionTimeline" };
        timeline.DurationSeconds = model.Duration;
        timeline.Fps = model.Fps;
        timeline.PlayheadSeconds = model.Playhead;
        timeline.KeyTimes = model.KeyTimes ?? Array.Empty<double>();
        timeline.Actions = model.Actions ?? Array.Empty<PoseAction>();
        rangeFrom = model.DefaultFrom;
        rangeTo = model.DefaultTo;
        timeline.RangeStartSeconds = rangeFrom;
        timeline.RangeEndSeconds = rangeTo;
        timeline.RangeChanged += (from, to) =>
        {
            rangeFrom = from;
            rangeTo = to;
            UpdateRangeLabel();
        };
        rangeLabel = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        infoText = new TextBlock { TextWrapping = TextWrapping.Wrap, Opacity = 0.78 };
        errorText = new TextBlock { TextWrapping = TextWrapping.Wrap, Opacity = 0.9, FontSize = 12 };
        keyButton = new Button { Content = "Key range", Padding = new Thickness(10, 6), MinWidth = 90 };
        keyButton.Name = "RigActionKey";
        flattenButton = new Button { Content = "Flatten", Padding = new Thickness(10, 6), MinWidth = 90, IsVisible = false };
        flattenButton.Name = "RigActionFlatten";
        Button cancelButton = new() { Content = "Cancel", Padding = new Thickness(10, 6), MinWidth = 90 };
        cancelButton.Name = "RigActionCancel";

        keyButton.Click += (_, _) => Accept();
        flattenButton.Click += (_, _) => FlattenFirst();
        cancelButton.Click += (_, _) => Close();

        StackPanel panel = new() { Spacing = 10 };
        panel.Children.Add(new TextBlock
        {
            Text = "Key drag as action",
            FontSize = 20,
            FontWeight = FontWeight.SemiBold
        });
        panel.Children.Add(infoText);
        Grid descRow = new() { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 8 };
        descRow.Children.Add(new TextBlock { Text = "Description", VerticalAlignment = VerticalAlignment.Center });
        descRow.Children.Add(descBox);
        Grid.SetColumn(descBox, 1);
        panel.Children.Add(descRow);
        panel.Children.Add(timeline);
        panel.Children.Add(rangeLabel);
        panel.Children.Add(errorText);
        Grid buttons = new() { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*"), ColumnSpacing = 8 };
        buttons.Children.Add(keyButton);
        buttons.Children.Add(flattenButton);
        Grid.SetColumn(flattenButton, 1);
        buttons.Children.Add(cancelButton);
        Grid.SetColumn(cancelButton, 2);
        panel.Children.Add(buttons);

        Content = new Border { Padding = new Thickness(16), Child = panel };
        UpdateInfoText(model.JointNames);
        UpdateRangeLabel();
        Closed += (_, _) =>
        {
            if (!accepted)
                completion.TrySetResult(null);
        };
        Activated += (_, _) =>
        {
            if (focused)
                return;
            focused = true;
            descBox.Focus();
        };
    }

    /// <summary>Shows the dialog modelessly and returns the accepted integration, or null.</summary>
    public Task<RigActionResult?> ShowForResultAsync(Window owner)
    {
        Show(owner);
        return completion.Task;
    }

    /// <summary>Retargets the open dialog to a newer drag of the same rig.</summary>
    public void RefreshDrag(IReadOnlyList<int> newTargetIds, IReadOnlyList<string> jointNames, IReadOnlyDictionary<int, MotionPose> snapshot)
    {
        targetIds = newTargetIds ?? throw new ArgumentNullException(nameof(newTargetIds));
        liveSnapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
        UpdateInfoText(jointNames ?? Array.Empty<string>());
    }

    private void UpdateInfoText(IReadOnlyList<string> jointNames)
    {
        infoText.Text = $"{rigName} — dragged: {string.Join(", ", jointNames)}. " +
            "Name the move and drag its range on the timeline; keys go from the timeline pose at the start to this pose at the end.";
    }

    private void UpdateRangeLabel()
    {
        rangeLabel.Text = $"Range: {rangeFrom:0.###}s to {rangeTo:0.###}s";
    }

    /// <summary>Validates and integrates the drag, or surfaces the flatten path.</summary>
    private void Accept()
    {
        string description = (descBox.Text ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(description))
        {
            errorText.Text = "Describe the action first so it can be found in the script.";
            return;
        }
        if (rangeTo <= rangeFrom)
        {
            errorText.Text = "Drag the range handles apart so the end falls after the start.";
            return;
        }
        (bool flat, _) = session.GetMotionScriptFlatState();
        if (!flat && !string.IsNullOrWhiteSpace(session.GetMotionScript()))
        {
            flattenArmed = false;
            flattenButton.IsVisible = true;
            errorText.Text = "The script uses subroutines; flatten it first to key plain anchors.";
            return;
        }
        try
        {
            (string _, int tracks, int keys) = session.IntegrateRigDrag(
                rigId, targetIds, description, rangeFrom, rangeTo, liveSnapshot, restBase);
            accepted = true;
            completion.TrySetResult(new RigActionResult(description, rangeFrom, rangeTo, tracks, keys));
            Close();
        }
        catch (Exception ex) when (ex is MotionScriptException or ArgumentException or ArgumentOutOfRangeException)
        {
            errorText.Text = ex.Message;
        }
    }

    /// <summary>Flattens scripted motion with confirmation, then returns to keying.</summary>
    private void FlattenFirst()
    {
        if (!flattenArmed)
        {
            flattenArmed = true;
            errorText.Text = "Flatten expands subroutines into plain keys and cannot be undone. Click Flatten again to confirm.";
            return;
        }
        flattenArmed = false;
        try
        {
            session.FlattenMotionScript(restBase);
            flattenButton.IsVisible = false;
            errorText.Text = "Flattened. Press Key range to integrate the drag.";
        }
        catch (Exception ex) when (ex is InvalidOperationException or MotionScriptException)
        {
            errorText.Text = ex.Message;
        }
    }
}
