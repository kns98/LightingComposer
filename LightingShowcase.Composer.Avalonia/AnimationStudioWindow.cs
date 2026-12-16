// -----------------------------------------------------------------------------
// File: LightingShowcase.Composer.Avalonia/AnimationStudioWindow.cs
// Purpose: Modeless animation studio: cameras, shots, motion tracks, movie rendering.
//
// Edits scene studio state through the session (no undo steps; changes mark the
// document modified). Scrubbing and playback pose the live scene transiently and
// restore it on close; movie renders pose per frame and always restore after.
// -----------------------------------------------------------------------------
using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using LightingShowcase.CameraSystem;
using LightingShowcase.CommandLine;
using LightingShowcase.Math3D;
using LightingShowcase.Rendering;
using LightingShowcase.SceneGraph;

namespace LightingShowcase.Composer;

internal sealed class AnimationStudioWindow : Window
{
    private sealed record BackendChoice(RenderBackend Backend)
    {
        /// <summary>Returns the command-line backend name for display.</summary>
        public override string ToString() => RenderRequest.BackendName(Backend);
    }

    private sealed record ExportChoice(string Label, MovieOutput Output, bool CurrentFrame = false)
    {
        public override string ToString() => Label;
    }

    private sealed record MotionObjectChoice(int Id, string Name)
    {
        /// <summary>Returns the object name for list display.</summary>
        public override string ToString() => Name;
    }

    private sealed record ManualKeyChoice(ManualKeyInfo Key, int Fps)
    {
        /// <summary>Returns the key time and frame for list display.</summary>
        public override string ToString() => $"{Key.TimeSeconds:0.###}s (f{(int)Math.Round(Key.TimeSeconds * Fps)})";
    }

    private readonly ComposerSceneSession session;
    private readonly Action markModified;
    private readonly Action requestPreview;
    private readonly Action<bool> setBusy;
    private readonly Func<ComposerRenderOptions> currentOptions;
    private readonly Action openCameras;
    private readonly Action openMotion;
    private readonly Action onClosed;

    private readonly ListBox shotList;
    private readonly TextBox shotNameBox;
    private readonly ComboBox shotCameraBox;
    private readonly TextBox shotDurationBox;
    private readonly ComboBox shotMoveBox;
    private readonly TextBox shotAmountBox;
    private readonly Slider scrubSlider;
    private readonly TextBlock frameLabel;
    private readonly Button playButton;
    private readonly TextBox fpsBox;
    private readonly TextBlock renderSizeLabel;
    private readonly ComboBox exportBox;
    private readonly ComboBox backendBox;
    private readonly TextBox samplesBox;
    private readonly TextBox bouncesBox;
    private readonly TextBox exposureBox;
    private readonly TextBox outputNameBox;
    private readonly TextBlock outputDirLabel;
    private readonly Button renderButton;
    private readonly Button cancelButton;
    private readonly ProgressBar progressBar;
    private readonly TextBlock statusText;
    private readonly StackPanel mainPanel;
    private readonly ComboBox motionObjectBox;
    private readonly ListBox motionKeyList;
    private readonly TextBlock motionKeyDetail;
    private readonly Button captureKeyButton;
    private readonly Button deleteKeyButton;
    private readonly Button flattenButton;
    private readonly TextBlock motionStatus;
    private readonly TextBox scriptBox;
    private readonly Button applyScriptButton;
    private readonly Button reloadScriptButton;
    private readonly TextBlock scriptStatus;

    private StudioState state;
    private int scrubFrame;
    private bool syncingScrub;
    private bool settingsLoaded;
    private string lastSceneScript = string.Empty;
    private bool flattenArmed;
    private readonly DispatcherTimer playTimer;
    private readonly Stopwatch playbackClock = new();
    private int playbackStartFrame;
    private CancellationTokenSource? renderCts;
    private bool rendering;
    private bool closed;
    private string? outputDirectory;
    private Dictionary<int, MotionPose>? poseSnapshot;

    /// <summary>Creates a modeless animation studio window bound to the session.</summary>
    public AnimationStudioWindow(
        ComposerSceneSession session,
        Action markModified,
        Action requestPreview,
        Action<bool> setBusy,
        Func<ComposerRenderOptions> currentOptions,
        Action openCameras,
        Action openMotion,
        Action onClosed)
    {
        this.session = session ?? throw new ArgumentNullException(nameof(session));
        this.markModified = markModified ?? (() => { });
        this.requestPreview = requestPreview ?? (() => { });
        this.setBusy = setBusy ?? (_ => { });
        this.currentOptions = currentOptions ?? throw new ArgumentNullException(nameof(currentOptions));
        this.openCameras = openCameras ?? (() => { });
        this.openMotion = openMotion ?? (() => { });
        this.onClosed = onClosed ?? (() => { });

        Title = "Animation Studio";
        Width = 560;
        Height = 940;
        MinWidth = 460;
        MinHeight = 640;
        CanResize = true;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        shotList = new ListBox { MinHeight = 90, MaxHeight = 140 };
        shotNameBox = new TextBox { MinWidth = 140 };
        shotCameraBox = new ComboBox { MinWidth = 160 };
        shotDurationBox = new TextBox { Name = "ShotDuration", MinWidth = 64, TextAlignment = TextAlignment.Right, Text = "1" };
        shotMoveBox = new ComboBox { ItemsSource = Enum.GetValues<StudioShotMove>(), SelectedIndex = 0, MinWidth = 110 };
        shotAmountBox = new TextBox { MinWidth = 80, TextAlignment = TextAlignment.Right, Text = "0" };
        scrubSlider = new Slider { Name = "StudioPlayhead", Minimum = 0, Maximum = 0, MinWidth = 200 };
        frameLabel = new TextBlock { Name = "StudioTime", VerticalAlignment = VerticalAlignment.Center, MinWidth = 150 };
        playButton = NewButton("Play");
        fpsBox = SmallNumberBox();
        fpsBox.Name = "StudioFps";
        renderSizeLabel = new TextBlock { Name = "StudioRenderSize", VerticalAlignment = VerticalAlignment.Center };
        exportBox = new ComboBox
        {
            Name = "StudioExportFormat",
            ItemsSource = new ExportChoice[]
            {
                new("Current frame (PNG)", MovieOutput.Png, CurrentFrame: true),
                new("PNG sequence", MovieOutput.Png),
                new("Animated GIF", MovieOutput.Gif),
                new("PNG sequence + GIF", MovieOutput.PngAndGif)
            },
            SelectedIndex = 3
        };
        backendBox = new ComboBox
        {
            ItemsSource = new[]
            {
                new BackendChoice(RenderBackend.ShadowRasterPreview),
                new BackendChoice(RenderBackend.VulkanRasterPreview),
                new BackendChoice(RenderBackend.VulkanGpu),
                new BackendChoice(RenderBackend.Cpu),
            },
            SelectedIndex = 0,
            MinWidth = 150
        };
        samplesBox = SmallNumberBox();
        bouncesBox = SmallNumberBox();
        exposureBox = SmallNumberBox();
        outputNameBox = new TextBox { MinWidth = 140 };
        outputDirLabel = new TextBlock { TextWrapping = TextWrapping.Wrap, Opacity = 0.76, FontSize = 12 };
        renderButton = NewButton("Export");
        renderButton.Name = "StudioExport";
        cancelButton = NewButton("Cancel");
        cancelButton.IsEnabled = false;
        progressBar = new ProgressBar { Minimum = 0, Maximum = 100, Height = 14, HorizontalAlignment = HorizontalAlignment.Stretch };
        statusText = new TextBlock { Name = "StudioExportStatus", TextWrapping = TextWrapping.Wrap, Opacity = 0.76, FontSize = 12 };
        mainPanel = new StackPanel { Spacing = 12 };
        motionObjectBox = new ComboBox { Name = "StudioMotionObject", MinWidth = 200 };
        motionKeyList = new ListBox { Name = "StudioMotionKeys", MinHeight = 60, MaxHeight = 120 };
        motionKeyDetail = new TextBlock { TextWrapping = TextWrapping.Wrap, Opacity = 0.72, FontSize = 12 };
        captureKeyButton = Tip(NewButton("Capture key"), "Captures the live viewport pose as keys at the playhead.");
        deleteKeyButton = Tip(NewButton("Delete key"), "Deletes the selected key.");
        flattenButton = Tip(NewButton("Flatten"), "Converts scripted motion into editable plain keys.");
        motionStatus = new TextBlock { Name = "StudioMotionStatus", TextWrapping = TextWrapping.Wrap, Opacity = 0.76, FontSize = 12 };
        scriptBox = new TextBox
        {
            Name = "StudioMotionScript",
            AcceptsReturn = true,
            AcceptsTab = true,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = new FontFamily("Cascadia Code,Consolas,Menlo,monospace"),
            FontSize = 12,
            Height = 200
        };
        ScrollViewer.SetVerticalScrollBarVisibility(scriptBox, Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(scriptBox, Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
        applyScriptButton = Tip(NewButton("Apply"), "Parses the script above and expands it into motion tracks.");
        reloadScriptButton = Tip(NewButton("Reload"), "Reloads the script from the scene, discarding edits above.");
        scriptStatus = new TextBlock { Name = "StudioScriptStatus", TextWrapping = TextWrapping.Wrap, Opacity = 0.76, FontSize = 12 };

        playTimer = new DispatcherTimer();
        playTimer.Tick += (_, _) => AdvancePlayback();

        Content = BuildContent();
        state = session.GetStudioState();
        RefreshAll();
        Activated += (_, _) => { if (!rendering) RefreshAll(); };
        Closing += (_, args) =>
        {
            if (rendering)
            {
                args.Cancel = true;
                statusText.Text = "Rendering… press Cancel first.";
                return;
            }
            closed = true;
            playTimer.Stop();
            RestorePoseSnapshot();
            setBusy(false);
            onClosed();
        };
    }

    /// <summary>Builds the studio window content with its camera, shot, track, and render sections.</summary>
    private Control BuildContent()
    {
        mainPanel.Children.Add(new TextBlock
        {
            Text = "Animation Studio",
            FontSize = 20,
            FontWeight = FontWeight.SemiBold
        });
        mainPanel.Children.Add(new TextBlock
        {
            Text = "Arrange camera shots, keyframe object motion, and export stills or an animation.",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.78
        });

        mainPanel.Children.Add(Heading("Shots"));
        Grid cameraRow = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        cameraRow.Children.Add(new TextBlock
        {
            Text = "Shots use the scene cameras.",
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = 0.72,
            FontSize = 12
        });
        Button manageCameras = Tip(NewButton("Manage cameras…"), "Opens the camera manager.");
        manageCameras.Click += (_, _) => openCameras();
        cameraRow.Children.Add(manageCameras);
        Grid.SetColumn(manageCameras, 1);
        mainPanel.Children.Add(cameraRow);
        mainPanel.Children.Add(shotList);
        shotList.SelectionChanged += (_, _) => LoadSelectedShot();
        Grid shotFields = new() { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,*"), ColumnSpacing = 8, RowSpacing = 6 };
        AddField(shotFields, "Name", shotNameBox, 0, 0);
        AddField(shotFields, "Camera", shotCameraBox, 0, 2);
        AddField(shotFields, "Duration (s)", shotDurationBox, 1, 0);
        AddField(shotFields, "Move", shotMoveBox, 1, 2);
        AddField(shotFields, "Amount", shotAmountBox, 2, 0);
        mainPanel.Children.Add(shotFields);
        mainPanel.Children.Add(new TextBlock
        {
            Text = "Amount is total orbit degrees, or the end-radius fraction for a push (0.6 pushes to 60%).",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.68,
            FontSize = 12
        });
        Grid shotRow = ButtonRow();
        Button addShot = Tip(NewButton("Add"), "Appends the shot described above.");
        addShot.Click += (_, _) => AddShot();
        Button updateShot = Tip(NewButton("Update"), "Writes the fields into the selected shot.");
        updateShot.Click += (_, _) => UpdateShot();
        Button deleteShot = Tip(NewButton("Delete"), "Deletes the selected shot.");
        deleteShot.Click += (_, _) => DeleteShot();
        Button shotUp = Tip(NewButton("Up"), "Moves the selected shot earlier.");
        shotUp.Click += (_, _) => MoveShot(-1);
        Button shotDown = Tip(NewButton("Down"), "Moves the selected shot later.");
        shotDown.Click += (_, _) => MoveShot(1);
        AddRowButtons(shotRow, addShot, updateShot, deleteShot, shotUp, shotDown);
        mainPanel.Children.Add(shotRow);

        mainPanel.Children.Add(Heading("Timeline"));
        StackPanel rateRow = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
        Button applyFps = NewButton("Apply FPS");
        applyFps.Click += (_, _) => ApplyFps();
        rateRow.Children.Add(new TextBlock { Text = "FPS", VerticalAlignment = VerticalAlignment.Center });
        rateRow.Children.Add(fpsBox);
        rateRow.Children.Add(applyFps);
        mainPanel.Children.Add(rateRow);
        Grid scrubRow = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 8 };
        scrubSlider.ValueChanged += (_, _) => OnScrubChanged();
        scrubRow.Children.Add(scrubSlider);
        playButton.Click += (_, _) => TogglePlayback();
        scrubRow.Children.Add(playButton);
        Grid.SetColumn(playButton, 1);
        Button resetPose = Tip(NewButton("Reset pose"), "Restores the pre-scrub object transforms.");
        resetPose.Click += (_, _) => { RestorePoseSnapshot(); requestPreview(); };
        scrubRow.Children.Add(resetPose);
        Grid.SetColumn(resetPose, 2);
        mainPanel.Children.Add(frameLabel);
        mainPanel.Children.Add(scrubRow);
        mainPanel.Children.Add(new TextBlock
        {
            Text = "Scrub or play in seconds. FPS controls how many frames are sampled per second.",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.68,
            FontSize = 12
        });

        mainPanel.Children.Add(Heading("Object motion"));
        mainPanel.Children.Add(new TextBlock
        {
            Text = "Scrub to a time, pose the object in the viewport, then capture. Keys regenerate the script below.",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.72,
            FontSize = 12
        });
        Grid motionObjectRow = new() { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 8 };
        motionObjectRow.Children.Add(new TextBlock { Text = "Object", VerticalAlignment = VerticalAlignment.Center });
        motionObjectBox.SelectionChanged += (_, _) => RefreshMotionKeys();
        motionObjectRow.Children.Add(motionObjectBox);
        Grid.SetColumn(motionObjectBox, 1);
        mainPanel.Children.Add(motionObjectRow);
        motionKeyList.SelectionChanged += (_, _) => UpdateKeyDetail();
        mainPanel.Children.Add(motionKeyList);
        mainPanel.Children.Add(motionKeyDetail);
        captureKeyButton.Click += (_, _) => CaptureManualKey();
        deleteKeyButton.Click += (_, _) => DeleteManualKey();
        flattenButton.Click += (_, _) => FlattenMotion();
        Grid motionButtonRow = ButtonRow();
        AddRowButtons(motionButtonRow, captureKeyButton, deleteKeyButton, flattenButton);
        mainPanel.Children.Add(motionButtonRow);
        mainPanel.Children.Add(motionStatus);

        mainPanel.Children.Add(Heading("Motion script"));
        Grid scriptHeaderRow = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        scriptHeaderRow.Children.Add(new TextBlock
        {
            Text = "Generated from manual keys. Edit and Apply, or open the full editor.",
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = 0.72,
            FontSize = 12
        });
        Button separateEditor = Tip(NewButton("Full editor…"), "Opens the motion script in a separate window.");
        separateEditor.Click += (_, _) => openMotion();
        scriptHeaderRow.Children.Add(separateEditor);
        Grid.SetColumn(separateEditor, 1);
        mainPanel.Children.Add(scriptHeaderRow);
        mainPanel.Children.Add(scriptBox);
        applyScriptButton.Click += (_, _) => ApplyScriptText();
        reloadScriptButton.Click += (_, _) => ReloadScriptText();
        Grid scriptButtonRow = ButtonRow();
        AddRowButtons(scriptButtonRow, applyScriptButton, reloadScriptButton);
        mainPanel.Children.Add(scriptButtonRow);
        mainPanel.Children.Add(scriptStatus);

        mainPanel.Children.Add(Heading("Export settings"));
        Grid settings = new() { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,*"), ColumnSpacing = 8, RowSpacing = 6 };
        AddField(settings, "Output", outputNameBox, 0, 0);
        AddField(settings, "Render size", renderSizeLabel, 0, 2);
        AddField(settings, "Format", exportBox, 1, 0);
        ToolTip.SetTip(renderSizeLabel, "Width and height from Render → Settings for the active viewport renderer.");
        AddField(settings, "Backend", backendBox, 2, 0);
        AddField(settings, "Samples", samplesBox, 2, 2);
        AddField(settings, "Bounces", bouncesBox, 3, 0);
        AddField(settings, "Exposure", exposureBox, 3, 2);
        mainPanel.Children.Add(settings);
        Grid dirRow = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        dirRow.Children.Add(outputDirLabel);
        Button changeDir = Tip(NewButton("Change…"), "Chooses the export folder.");
        changeDir.Click += async (_, _) => await ChangeOutputDirectoryAsync();
        dirRow.Children.Add(changeDir);
        Grid.SetColumn(changeDir, 1);
        mainPanel.Children.Add(dirRow);

        StackPanel footer = new() { Spacing = 6 };
        Grid renderRow = new() { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*"), ColumnSpacing = 8 };
        renderButton.Click += async (_, _) => await ExportAsync();
        renderRow.Children.Add(renderButton);
        cancelButton.Click += (_, _) => renderCts?.Cancel();
        renderRow.Children.Add(cancelButton);
        Grid.SetColumn(cancelButton, 1);
        renderRow.Children.Add(progressBar);
        Grid.SetColumn(progressBar, 2);
        footer.Children.Add(renderRow);
        footer.Children.Add(statusText);

        ScrollViewer scroll = new()
        {
            Content = mainPanel,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto
        };
        Grid layout = new() { RowDefinitions = new RowDefinitions("*,Auto"), RowSpacing = 8 };
        layout.Children.Add(scroll);
        layout.Children.Add(footer);
        Grid.SetRow(footer, 1);
        return new Border { Padding = new Thickness(16), Child = layout };
    }

    /// <summary>Creates a right-aligned numeric text box.</summary>
    private static TextBox SmallNumberBox() => new() { MinWidth = 70, TextAlignment = TextAlignment.Right };

    /// <summary>Creates a button with the given text.</summary>
    private static Button NewButton(string text) => new()
    {
        Content = text,
        Padding = new Thickness(10, 6),
        MinWidth = 78
    };

    /// <summary>Sets a tooltip on the given control and returns it for inline use.</summary>
    private static T Tip<T>(T control, string text) where T : Control
    {
        ToolTip.SetTip(control, text);
        return control;
    }

    /// <summary>Creates a section heading with the given text.</summary>
    private static TextBlock Heading(string text) => new()
    {
        Text = text,
        FontWeight = FontWeight.SemiBold,
        Margin = new Thickness(0, 6, 0, 0)
    };

    /// <summary>Creates a wrapping row panel for action buttons.</summary>
    private static Grid ButtonRow() => new() { ColumnSpacing = 8, RowSpacing = 6 };

    /// <summary>Adds buttons as auto-sized columns of the given row grid.</summary>
    private static void AddRowButtons(Grid row, params Button[] buttons)
    {
        row.ColumnDefinitions = new ColumnDefinitions(string.Join(",", Enumerable.Repeat("Auto", buttons.Length)));
        for (int i = 0; i < buttons.Length; i++)
        {
            row.Children.Add(buttons[i]);
            Grid.SetColumn(buttons[i], i);
        }
    }

    /// <summary>Adds a label and editor pair to the given grid at the given cell.</summary>
    private static void AddField(Grid grid, string label, Control editor, int row, int column)
    {
        int rows = row + 1;
        while (grid.RowDefinitions.Count < rows)
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        TextBlock text = new() { Text = label, VerticalAlignment = VerticalAlignment.Center };
        grid.Children.Add(text);
        Grid.SetRow(text, row);
        Grid.SetColumn(text, column);
        grid.Children.Add(editor);
        Grid.SetRow(editor, row);
        Grid.SetColumn(editor, column + 1);
    }

    /// <summary>Reloads every list from the session, preserving selections where possible.</summary>
    private void RefreshAll()
    {
        int previousFps = state.Settings.Fps;
        state = session.GetStudioState();
        if (previousFps != state.Settings.Fps)
        {
            scrubFrame = (int)Math.Round((double)scrubFrame * state.Settings.Fps / previousFps);
            fpsBox.Text = state.Settings.Fps.ToString(CultureInfo.InvariantCulture);
        }
        RefreshShotCameraPicker();
        RefreshShotList();
        RefreshScrubRange();
        RefreshOutputLabel();
        RefreshRenderSize(currentOptions());
        RefreshMotionObjects();
        RefreshMotionKeys();
        SyncScriptBoxFromScene();
        if (!settingsLoaded)
        {
            LoadSettingsEditors();
            settingsLoaded = true;
        }
    }

    /// <summary>Reloads the shot camera picker.</summary>
    private void RefreshShotCameraPicker()
    {
        int? keep = (shotCameraBox.SelectedItem as SceneCamera)?.Id;
        shotCameraBox.ItemsSource = state.Cameras.ToArray();
        shotCameraBox.SelectedItem = state.Cameras.FirstOrDefault(camera => camera.Id == keep)
            ?? state.Cameras.FirstOrDefault();
    }

    /// <summary>Reloads the shot list and the duration label.</summary>
    private void RefreshShotList()
    {
        int keep = shotList.SelectedIndex;
        shotList.ItemsSource = state.Shots.ToArray();
        shotList.SelectedIndex = state.Shots.Count == 0 ? -1 : Math.Clamp(keep, -1, state.Shots.Count - 1);
        if (shotList.SelectedIndex < 0 && state.Shots.Count > 0)
            shotList.SelectedIndex = 0;
    }

    /// <summary>Updates the scrub range and frame label.</summary>
    private void RefreshScrubRange()
    {
        int total = state.Shots.Sum(static shot => Math.Max(0, shot.FrameCount));
        scrubFrame = Math.Clamp(scrubFrame, 0, Math.Max(0, total - 1));
        syncingScrub = true;
        int fps = state.Settings.Fps;
        scrubSlider.Maximum = (double)Math.Max(0, total - 1) / fps;
        scrubSlider.SmallChange = 1.0 / fps;
        scrubSlider.LargeChange = 1;
        scrubSlider.Value = (double)scrubFrame / fps;
        syncingScrub = false;
        frameLabel.Text = total == 0
            ? "No shots"
            : $"{(double)scrubFrame / fps:0.###} s / {(double)total / fps:0.###} s · {fps} FPS";
    }

    /// <summary>Updates the output folder label.</summary>
    private void RefreshOutputLabel()
    {
        outputDirLabel.Text = "Folder: " + (outputDirectory ?? DefaultOutputDirectory());
    }

    /// <summary>Reloads the motion object picker, preserving the selection.</summary>
    private void RefreshMotionObjects()
    {
        IReadOnlyList<(int Id, string Name)> objects = session.GetMotionObjects();
        int? keep = (motionObjectBox.SelectedItem as MotionObjectChoice)?.Id ?? session.SelectedObjectId;
        MotionObjectChoice[] items = objects.Select(entry => new MotionObjectChoice(entry.Id, entry.Name)).ToArray();
        motionObjectBox.ItemsSource = items;
        motionObjectBox.SelectedItem = items.FirstOrDefault(item => item.Id == keep) ?? items.FirstOrDefault();
        motionObjectBox.IsEnabled = items.Length > 0;
    }

    /// <summary>Reloads the manual key list for the selected object.</summary>
    private void RefreshMotionKeys()
    {
        if (motionObjectBox.SelectedItem is not MotionObjectChoice choice)
        {
            motionKeyList.ItemsSource = Array.Empty<ManualKeyChoice>();
            motionKeyDetail.Text = session.GetMotionObjects().Count == 0
                ? "The scene has no objects to animate."
                : "Select an object to see its keys.";
            captureKeyButton.IsEnabled = false;
            deleteKeyButton.IsEnabled = false;
            return;
        }
        (bool flat, string? reason, _, IReadOnlyList<ManualKeyInfo> keys) = session.GetManualKeys(choice.Id);
        double? keepTime = (motionKeyList.SelectedItem as ManualKeyChoice)?.Key.TimeSeconds;
        ManualKeyChoice[] items = keys.Select(key => new ManualKeyChoice(key, state.Settings.Fps)).ToArray();
        motionKeyList.ItemsSource = items;
        motionKeyList.SelectedItem = keepTime.HasValue
            ? items.FirstOrDefault(item => Math.Abs(item.Key.TimeSeconds - keepTime.Value) < 1e-9)
            : null;
        captureKeyButton.IsEnabled = flat;
        if (!flat)
            motionStatus.Text = reason + " Flatten the script to edit keys manually.";
        else if (items.Length == 0)
            motionStatus.Text = $"No keys for {choice.Name} yet — pose it in the viewport and capture.";
        else
            motionStatus.Text = $"{items.Length} keys for {choice.Name}.";
        UpdateKeyDetail();
    }

    /// <summary>Shows the selected key values and enables deletion.</summary>
    private void UpdateKeyDetail()
    {
        deleteKeyButton.IsEnabled = captureKeyButton.IsEnabled && motionKeyList.SelectedItem is ManualKeyChoice;
        if (motionKeyList.SelectedItem is not ManualKeyChoice choice)
        {
            motionKeyDetail.Text = motionKeyList.Items.Count == 0 ? string.Empty : "Select a key to see its values.";
            return;
        }
        ManualKeyInfo key = choice.Key;
        motionKeyDetail.Text = $"move {FormatOpt(key.Position)} · rotate {FormatOpt(key.RotationDegrees)}° · scale {FormatOpt(key.Scale)}";
    }

    private static string FormatOpt(Vec3? value) =>
        value is Vec3 v ? $"({v.X:0.###},{v.Y:0.###},{v.Z:0.###})" : "—";

    /// <summary>Reloads the script box when the scene script changed elsewhere.</summary>
    private void SyncScriptBoxFromScene()
    {
        string current = session.GetMotionScript();
        if (current == lastSceneScript)
            return;
        lastSceneScript = current;
        scriptBox.Text = current;
        scriptStatus.Text = string.IsNullOrWhiteSpace(current) ? "No script embedded." : "Script reloaded from the scene.";
        flattenArmed = false;
        if (poseSnapshot != null)
            PoseScrubFrame();
    }

    /// <summary>Captures the live viewport pose as keys at the playhead.</summary>
    private void CaptureManualKey()
    {
        if (motionObjectBox.SelectedItem is not MotionObjectChoice choice)
        {
            motionStatus.Text = "Select an object first.";
            return;
        }
        StopPlayback();
        double time = (double)scrubFrame / state.Settings.Fps;
        try
        {
            (string script, int tracks, _, int pruned) = session.CaptureManualKey(choice.Id, time, poseSnapshot);
            AfterScriptChanged(script, $"Captured {choice.Name} at {time:0.###}s ({tracks} tracks, {state.Settings.Fps} FPS).");
            if (pruned > 0)
                motionStatus.Text += $" Pruned {pruned} stale cast entries.";
        }
        catch (Exception ex) when (ex is MotionScriptException or ArgumentException or ArgumentOutOfRangeException)
        {
            motionStatus.Text = ex.Message;
        }
    }

    /// <summary>Deletes the selected manual key.</summary>
    private void DeleteManualKey()
    {
        if (motionObjectBox.SelectedItem is not MotionObjectChoice choice ||
            motionKeyList.SelectedItem is not ManualKeyChoice keyChoice)
        {
            motionStatus.Text = "Select a key first.";
            return;
        }
        StopPlayback();
        try
        {
            (string script, int tracks, _) = session.DeleteManualKey(choice.Id, keyChoice.Key.TimeSeconds, poseSnapshot);
            AfterScriptChanged(script, $"Deleted the {keyChoice.Key.TimeSeconds:0.###}s key ({tracks} tracks).");
        }
        catch (Exception ex) when (ex is MotionScriptException or ArgumentException)
        {
            motionStatus.Text = ex.Message;
        }
    }

    /// <summary>Flattens scripted motion into editable plain keys, with confirmation.</summary>
    private void FlattenMotion()
    {
        StopPlayback();
        (bool flat, _) = session.GetMotionScriptFlatState();
        if (!flat && !string.IsNullOrWhiteSpace(session.GetMotionScript()) && !flattenArmed)
        {
            flattenArmed = true;
            motionStatus.Text = "Flatten expands subroutines into plain keys and cannot be undone. Click Flatten again to confirm.";
            return;
        }
        flattenArmed = false;
        try
        {
            (string script, int tracks, int keys) = session.FlattenMotionScript(poseSnapshot);
            AfterScriptChanged(script, $"Flattened to editable keys ({tracks} tracks, {keys:N0} keys).");
        }
        catch (Exception ex) when (ex is InvalidOperationException or MotionScriptException)
        {
            motionStatus.Text = ex.Message;
        }
    }

    /// <summary>Applies the edited script text to the timeline.</summary>
    private void ApplyScriptText()
    {
        StopPlayback();
        try
        {
            (int tracks, int keys, bool cleared) = session.ApplyMotionScript(scriptBox.Text ?? string.Empty, poseSnapshot);
            lastSceneScript = session.GetMotionScript();
            flattenArmed = false;
            markModified();
            RefreshAll();
            PoseScrubFrame();
            scriptStatus.Text = cleared
                ? $"Script cleared; {tracks} tracks kept."
                : $"Applied: {tracks} tracks, {keys:N0} keys.";
        }
        catch (MotionScriptException ex)
        {
            scriptStatus.Text = ex.Message;
        }
    }

    /// <summary>Reloads the script box from the scene, discarding edits.</summary>
    private void ReloadScriptText()
    {
        lastSceneScript = session.GetMotionScript();
        scriptBox.Text = lastSceneScript;
        flattenArmed = false;
        scriptStatus.Text = string.IsNullOrWhiteSpace(lastSceneScript) ? "No script embedded." : "Script reloaded.";
        RefreshMotionKeys();
    }

    /// <summary>Refreshes every motion view after the scene script changed.</summary>
    private void AfterScriptChanged(string script, string message)
    {
        lastSceneScript = script;
        scriptBox.Text = script;
        flattenArmed = false;
        markModified();
        RefreshAll();
        PoseScrubFrame();
        motionStatus.Text = message;
        scriptStatus.Text = "Script updated from manual keys.";
    }

    /// <summary>Loads the settings editors from the scene settings.</summary>
    private void LoadSettingsEditors()
    {
        fpsBox.Text = state.Settings.Fps.ToString(CultureInfo.InvariantCulture);
        samplesBox.Text = state.Settings.Samples.ToString(CultureInfo.InvariantCulture);
        bouncesBox.Text = state.Settings.Bounces.ToString(CultureInfo.InvariantCulture);
        exposureBox.Text = state.Settings.Exposure.ToString("0.######", CultureInfo.InvariantCulture);
        outputNameBox.Text = state.Settings.OutputName;
        if (backendBox.ItemsSource is System.Collections.IEnumerable items)
        {
            foreach (object? item in items)
            {
                if (item is BackendChoice choice && choice.Backend == state.Settings.Backend)
                {
                    backendBox.SelectedItem = item;
                    break;
                }
            }
        }
    }

    /// <summary>Loads the selected shot into the editor fields.</summary>
    private void LoadSelectedShot()
    {
        if (shotList.SelectedItem is not StudioShot shot)
            return;
        shotNameBox.Text = shot.Name;
        if (shotCameraBox.ItemsSource is System.Collections.IEnumerable items)
        {
            foreach (object? item in items)
            {
                if (item is SceneCamera camera && camera.Id == shot.CameraId)
                {
                    shotCameraBox.SelectedItem = item;
                    break;
                }
            }
        }
        shotDurationBox.Text = ((double)shot.FrameCount / state.Settings.Fps).ToString("0.######", CultureInfo.InvariantCulture);
        shotMoveBox.SelectedItem = shot.Move;
        shotAmountBox.Text = shot.MoveAmount.ToString("0.######", CultureInfo.InvariantCulture);
    }

    /// <summary>Reads and validates the shot editor fields.</summary>
    private bool TryReadShot(out string name, out int cameraId, out int frames, out StudioShotMove move, out double amount)
    {
        name = (shotNameBox.Text ?? string.Empty).Trim();
        cameraId = (shotCameraBox.SelectedItem as SceneCamera)?.Id ?? -1;
        frames = 0;
        move = shotMoveBox.SelectedItem as StudioShotMove? ?? StudioShotMove.Static;
        amount = 0.0;
        if (string.IsNullOrWhiteSpace(name))
        {
            statusText.Text = "Give the shot a name.";
            return false;
        }
        if (cameraId < 0)
        {
            statusText.Text = "Add a camera first.";
            return false;
        }
        if (!TryDouble(shotDurationBox.Text, out double seconds) || seconds <= 0 ||
            seconds > (double)StudioTimeline.MaxTotalFrames / state.Settings.Fps)
        {
            statusText.Text = $"Enter a duration above zero and up to {(double)StudioTimeline.MaxTotalFrames / state.Settings.Fps:0.######} seconds.";
            return false;
        }
        frames = Math.Max(1, (int)Math.Round(seconds * state.Settings.Fps));
        if (!TryDouble(shotAmountBox.Text, out amount) || (move == StudioShotMove.Push && amount <= 0.0))
        {
            statusText.Text = move == StudioShotMove.Push
                ? "Push amount must be a number greater than zero."
                : "Amount must be a number.";
            return false;
        }
        return true;
    }

    /// <summary>Appends the described shot.</summary>
    private void AddShot()
    {
        if (!TryReadShot(out string name, out int cameraId, out int frames, out StudioShotMove move, out double amount))
            return;
        if (!FitsTimeline(frames))
            return;
        int index = session.AddStudioShot(name, cameraId, frames, move, amount);
        markModified();
        RefreshAll();
        shotList.SelectedIndex = index;
    }

    /// <summary>Writes the fields into the selected shot.</summary>
    private void UpdateShot()
    {
        if (shotList.SelectedIndex < 0)
        {
            statusText.Text = "Select a shot first.";
            return;
        }
        if (!TryReadShot(out string name, out int cameraId, out int frames, out StudioShotMove move, out double amount))
            return;
        if (!FitsTimeline(frames - state.Shots[shotList.SelectedIndex].FrameCount))
            return;
        session.UpdateStudioShot(shotList.SelectedIndex, name, cameraId, frames, move, amount);
        markModified();
        RefreshAll();
    }

    private bool FitsTimeline(int addedFrames)
    {
        if (state.Shots.Sum(shot => (long)shot.FrameCount) + addedFrames <= StudioTimeline.MaxTotalFrames)
            return true;
        statusText.Text = $"The timeline can be up to {(double)StudioTimeline.MaxTotalFrames / state.Settings.Fps:0.###} seconds at {state.Settings.Fps} FPS.";
        return false;
    }

    /// <summary>Deletes the selected shot.</summary>
    private void DeleteShot()
    {
        if (shotList.SelectedIndex < 0)
        {
            statusText.Text = "Select a shot first.";
            return;
        }
        session.RemoveStudioShot(shotList.SelectedIndex);
        markModified();
        RefreshAll();
    }

    /// <summary>Moves the selected shot by the signed offset.</summary>
    private void MoveShot(int delta)
    {
        if (shotList.SelectedIndex < 0)
        {
            statusText.Text = "Select a shot first.";
            return;
        }
        int index = shotList.SelectedIndex;
        session.MoveStudioShot(index, delta);
        markModified();
        RefreshAll();
        shotList.SelectedIndex = Math.Clamp(index + delta, 0, state.Shots.Count - 1);
    }

    /// <summary>Handles scrub slider movement.</summary>
    private void OnScrubChanged()
    {
        if (syncingScrub || rendering)
            return;
        scrubFrame = (int)Math.Round(scrubSlider.Value * state.Settings.Fps);
        if (playTimer.IsEnabled)
        {
            playbackStartFrame = scrubFrame;
            playbackClock.Restart();
        }
        PoseScrubFrame();
        RefreshScrubRange();
    }

    /// <summary>Applies the scrub frame camera and poses, then requests a preview.</summary>
    private void PoseScrubFrame()
    {
        poseSnapshot ??= session.CaptureStudioPoses();
        try
        {
            StudioFrame? frame = StudioTimeline.ResolveFrame(state.Cameras, state.Shots, scrubFrame);
            if (frame != null)
                session.Camera.ApplyView(frame.Camera);
        }
        catch (ArgumentException)
        {
        }
        catch (InvalidOperationException)
        {
        }
        Dictionary<int, MotionPose> effective = new(poseSnapshot);
        foreach ((int id, MotionPose pose) in StudioTimeline.SamplePoses(state.Tracks, scrubFrame))
            effective[id] = pose;
        session.ApplyStudioPoses(effective);
        requestPreview();
    }

    /// <summary>Restores pre-scrub transforms when posed.</summary>
    private void RestorePoseSnapshot()
    {
        if (poseSnapshot == null)
            return;
        session.ApplyStudioPoses(poseSnapshot);
        poseSnapshot = null;
    }

    /// <summary>Drops the scrub pose snapshot so a stale pose is never restored.</summary>
    public void DropPoseSnapshot()
    {
        poseSnapshot = null;
    }

    /// <summary>Returns the pre-scrub rest snapshot, if the timeline is posed.</summary>
    internal IReadOnlyDictionary<int, MotionPose>? GetRestSnapshot() => poseSnapshot;

    /// <summary>Toggles timeline playback.</summary>
    private void TogglePlayback()
    {
        if (playTimer.IsEnabled)
        {
            StopPlayback();
            return;
        }
        int total = state.Shots.Sum(static shot => Math.Max(0, shot.FrameCount));
        if (total == 0)
        {
            statusText.Text = "Add a shot first.";
            return;
        }
        if (scrubFrame >= total - 1)
            scrubFrame = 0;
        PoseScrubFrame();
        RefreshScrubRange();
        playbackStartFrame = scrubFrame;
        playbackClock.Restart();
        playTimer.Interval = TimeSpan.FromSeconds(1.0 / state.Settings.Fps);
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

    /// <summary>Advances one playback frame.</summary>
    private void AdvancePlayback()
    {
        int total = state.Shots.Sum(static shot => Math.Max(0, shot.FrameCount));
        if (total == 0)
        {
            StopPlayback();
            return;
        }
        double elapsedFrames = playbackClock.Elapsed.TotalSeconds * state.Settings.Fps;
        int next = (int)Math.Min(total - 1, playbackStartFrame + Math.Floor(elapsedFrames));
        if (next != scrubFrame)
        {
            scrubFrame = next;
            PoseScrubFrame();
            RefreshScrubRange();
        }
        if (playbackStartFrame + elapsedFrames >= total)
            StopPlayback();
    }

    /// <summary>Reads and validates the movie settings editors.</summary>
    private void RefreshRenderSize(ComposerRenderOptions options) =>
        renderSizeLabel.Text = $"{options.Width} × {options.Height}";

    private void ApplyFps()
    {
        if (!TryInt(fpsBox.Text, 1, 50, out int fps))
        {
            statusText.Text = "Enter an FPS value from 1 to 50.";
            return;
        }
        MovieSettings settings = session.GetStudioState().Settings;
        if (settings.Fps != fps)
        {
            settings.Fps = fps;
            if (!ApplyMovieSettings(settings))
                return;
        }
        statusText.Text = $"Timeline set to {fps} FPS.";
    }

    private bool ApplyMovieSettings(MovieSettings settings)
    {
        StopPlayback();
        bool retiming = settings.Fps != state.Settings.Fps;
        bool wasScrubbed = retiming && poseSnapshot != null;
        if (wasScrubbed)
            RestorePoseSnapshot();
        try
        {
            session.UpdateMovieSettings(settings);
        }
        catch (Exception ex) when (ex is ArgumentException or MotionScriptException)
        {
            if (wasScrubbed)
                PoseScrubFrame();
            statusText.Text = ex.Message;
            return false;
        }
        markModified();
        RefreshAll();
        if (wasScrubbed)
            PoseScrubFrame();
        return true;
    }

    private bool TryReadSettings(ComposerRenderOptions options, out MovieSettings settings)
    {
        settings = new MovieSettings();
        if (backendBox.SelectedItem is BackendChoice backend)
            settings.Backend = backend.Backend;
        if (!TryInt(fpsBox.Text, 1, 50, out int fps)
            || !TryInt(samplesBox.Text, 1, 4096, out int samples)
            || !TryInt(bouncesBox.Text, 0, 8, out int bounces)
            || !TryDouble(exposureBox.Text, out double exposure))
        {
            statusText.Text = "Settings must be valid numbers within their ranges.";
            return false;
        }
        settings.Fps = fps;
        settings.Width = options.Width;
        settings.Height = options.Height;
        settings.Samples = samples;
        settings.Bounces = bounces;
        settings.Exposure = exposure;
        settings.OutputName = (outputNameBox.Text ?? string.Empty).Trim();
        try
        {
            settings.Validate();
            return true;
        }
        catch (ArgumentException ex)
        {
            statusText.Text = ex.Message;
            return false;
        }
    }

    /// <summary>Returns the output folder, defaulting to the scene folder or videos.</summary>
    private string DefaultOutputDirectory()
    {
        string? scenePath = session.ScenePath;
        if (!string.IsNullOrWhiteSpace(scenePath))
        {
            string? sceneDirectory = Path.GetDirectoryName(Path.GetFullPath(scenePath));
            if (!string.IsNullOrWhiteSpace(sceneDirectory))
                return sceneDirectory;
        }
        string videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        if (!string.IsNullOrWhiteSpace(videos))
            return videos;
        string homeDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return string.IsNullOrWhiteSpace(homeDirectory) ? Environment.CurrentDirectory : homeDirectory;
    }

    /// <summary>Lets the user pick the output folder.</summary>
    private async Task ChangeOutputDirectoryAsync()
    {
        if (!StorageProvider.CanOpen)
        {
            statusText.Text = "The desktop folder picker is unavailable.";
            return;
        }
        IReadOnlyList<IStorageFolder> folders;
        try
        {
            folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "Choose the export folder",
                AllowMultiple = false
            });
        }
        catch (Exception ex)
        {
            statusText.Text = $"Folder picker failed: {ex.Message}";
            return;
        }
        string? path = folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
        if (string.IsNullOrWhiteSpace(path))
            return;
        outputDirectory = path;
        RefreshOutputLabel();
    }

    /// <summary>Exports the current frame or the full timeline using the selected format.</summary>
    private async Task ExportAsync()
    {
        if (rendering)
            return;
        if (exportBox.SelectedItem is not ExportChoice export)
            return;
        ComposerRenderOptions options = currentOptions();
        if (!TryReadSettings(options, out MovieSettings settings))
            return;
        RefreshAll();
        if (!session.HasRenderableScene)
        {
            statusText.Text = "Add or open a model before exporting.";
            return;
        }
        if (!export.CurrentFrame && state.Shots.Count == 0)
        {
            statusText.Text = "Add a shot to the timeline first.";
            return;
        }
        if (!ApplyMovieSettings(settings))
            return;
        StudioState exportState = state;
        IReadOnlyList<StudioFrame> frames;
        try
        {
            frames = StudioTimeline.ResolveFrames(exportState.Cameras, exportState.Shots);
        }
        catch (Exception ex)
        {
            statusText.Text = ex.Message;
            return;
        }
        IReadOnlyList<MotionTrack> tracks = exportState.Tracks;
        if (export.CurrentFrame)
        {
            if (frames.Count > 0)
                frames = [frames[Math.Clamp(scrubFrame, 0, frames.Count - 1)]];
            else
            {
                CameraDefinition view = session.Camera.Snapshot();
                if (!session.Camera.UsesViewFieldOfView)
                    view.FieldOfViewDegrees = options.FieldOfViewDegrees;
                frames = [new StudioFrame(0, 0, view)];
                tracks = Array.Empty<MotionTrack>();
            }
        }
        rendering = true;
        mainPanel.IsEnabled = false;
        renderButton.IsEnabled = false;
        cancelButton.IsEnabled = true;
        setBusy(true);
        renderCts = new CancellationTokenSource();
        progressBar.Minimum = 0;
        progressBar.Maximum = frames.Count;
        progressBar.Value = 0;
        statusText.Text = $"Rendering {frames.Count} frames…";
        string directory = outputDirectory ?? DefaultOutputDirectory();
        RenderRequest request = new()
        {
            Width = settings.Width,
            Height = settings.Height,
            Samples = settings.Samples,
            Bounces = settings.Bounces,
            Exposure = settings.Exposure,
            Backend = settings.Backend,
            AmbientStrength = options.AmbientStrength,
            BackgroundTop = FormatRenderColor(options.BackgroundTop),
            BackgroundBottom = FormatRenderColor(options.BackgroundBottom),
            UseShadows = options.UseShadows
        };
        try
        {
            CancellationToken token = renderCts.Token;
            RenderSettings renderSettings = request.ToRenderSettings();
            MovieRenderResult result = await Task.Run(() => session.WithScene(scene =>
                MovieRenderer.RenderTimeline(
                    scene,
                    frames,
                    tracks,
                    settings,
                    directory,
                    view => MovieFrameRenderer.RenderStill(
                        scene,
                        view,
                        WithFieldOfView(request, view.FieldOfViewDegrees),
                        renderSettings,
                        token,
                        out _),
                    (done, total, _) =>
                    {
                        if (!closed)
                            Dispatcher.UIThread.Post(() => UpdateRenderProgress(done, total));
                    },
                    token, export.Output), token), token);
            string pngOutput = result.PngPaths.Count switch
            {
                0 => string.Empty,
                1 => $"PNG saved: {result.PngPaths[0]}\n",
                _ => $"{result.PngPaths.Count} PNG frames saved in {directory}\n"
            };
            string gifOutput = result.GifPath == null ? string.Empty : $"GIF saved: {result.GifPath}\n";
            progressBar.Value = result.FrameCount;
            statusText.Text = pngOutput + gifOutput + result.Details;
        }
        catch (OperationCanceledException)
        {
            statusText.Text = "Render cancelled.";
        }
        catch (Exception ex)
        {
            statusText.Text = $"Render failed: {ex.Message}";
        }
        finally
        {
            renderCts?.Dispose();
            renderCts = null;
            rendering = false;
            mainPanel.IsEnabled = true;
            renderButton.IsEnabled = true;
            cancelButton.IsEnabled = false;
            setBusy(false);
            requestPreview();
        }
    }

    /// <summary>Returns the request with the field of view the CPU backend reads from it.</summary>
    private static RenderRequest WithFieldOfView(RenderRequest request, double fieldOfViewDegrees)
    {
        request.FieldOfViewDegrees = fieldOfViewDegrees;
        return request;
    }

    /// <summary>Updates the render progress bar.</summary>
    private void UpdateRenderProgress(int done, int total)
    {
        if (!rendering)
            return;
        progressBar.Maximum = total;
        progressBar.Value = done;
        statusText.Text = $"Rendering frame {done}/{total}…";
    }

    /// <summary>Parses an integer within the given range.</summary>
    private static bool TryInt(string? text, int min, int max, out int value) =>
        int.TryParse(text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value) && value >= min && value <= max;

    /// <summary>Parses a finite number.</summary>
    private static bool TryDouble(string? text, out double value)
    {
        string trimmed = text?.Trim() ?? string.Empty;
        bool ok = double.TryParse(trimmed, NumberStyles.Float, CultureInfo.CurrentCulture, out value) ||
                  double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        return ok && double.IsFinite(value);
    }

    /// <summary>Formats a color for the render request's RGB parser.</summary>
    private static string FormatRenderColor(Vec3 color) => FormattableString.Invariant($"{color.X:R},{color.Y:R},{color.Z:R}");
}


