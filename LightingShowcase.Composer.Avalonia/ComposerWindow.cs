// -----------------------------------------------------------------------------
// File: LightingShowcase.Composer.Avalonia/ComposerWindow.cs
// Purpose: Main composer window and controller wiring.
//
// Hosts the viewport, object tree, and inspector; wires every controller, handles input, and drives viewport rendering.
// -----------------------------------------------------------------------------

using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using LightingShowcase.CameraSystem;
using LightingShowcase.Math3D;
using LightingShowcase.Rendering;
using LightingShowcase.SceneGraph;

namespace LightingShowcase.Composer;

internal sealed class ComposerWindow : Window
{
    private sealed record RendererChoice(ComposerRendererKind Kind, string Label, string Description)
    {
        /// <summary>Returns the renderer display label.</summary>
        public override string ToString() => Label;
    }

    private sealed record GizmoModeChoice(ComposerGizmoMode Mode, string Label)
    {
        /// <summary>Returns the gizmo mode display label.</summary>
        public override string ToString() => Label;
    }

    private sealed record SelectionModeChoice(ComposerSelectionMode Mode, string Label)
    {
        /// <summary>Returns the selection mode display label.</summary>
        public override string ToString() => Label;
    }

    private sealed record MoveAxisChoice(ComposerGizmoAxis Axis, string Label)
    {
        /// <summary>Returns the move axis display label.</summary>
        public override string ToString() => Label;
    }

    private sealed class LightGizmoDragState
    {
        /// <summary>Initializes drag state with the light start position, pointer point, and gizmo hit.</summary>
        public LightGizmoDragState(Vec3 startPosition, Point lastImagePoint, ComposerGizmoHit hit)
        {
            StartPosition = startPosition;
            LastImagePoint = lastImagePoint;
            Hit = hit;
        }

        public Vec3 StartPosition { get; }
        public Point LastImagePoint { get; set; }
        public ComposerGizmoHit Hit { get; }
        public double AccumulatedGesture { get; set; }
    }


    private readonly RendererChoice[] rendererChoices =
    [
        new(ComposerRendererKind.Raster, "Raster", "Software z-buffer rasterizer; best for responsive composition."),
        new(ComposerRendererKind.VulkanRaster, "Vulkan raster", "Hardware rasterizer using the complete scene."),
        new(ComposerRendererKind.VulkanCompute, "Vulkan compute", "Compute ray preview using the complete scene."),
        new(ComposerRendererKind.Cpu, "CPU", "CPU ray preview; renders after camera movement finishes.")
    ];

    private readonly GizmoModeChoice[] gizmoModeChoices =
    [
        new(ComposerGizmoMode.Translate, "Move (G)"),
        new(ComposerGizmoMode.Rotate, "Rotate (R)"),
        new(ComposerGizmoMode.Scale, "Scale (S)")
    ];

    private readonly SelectionModeChoice[] selectionModeChoices =
    [
        new(ComposerSelectionMode.Object, "Object (4)"),
        new(ComposerSelectionMode.Vertex, "Vertex (1)"),
        new(ComposerSelectionMode.Edge, "Edge (2)"),
        new(ComposerSelectionMode.Face, "Face (3)")
    ];

    private readonly MoveAxisChoice[] moveAxisChoices =
    [
        new(ComposerGizmoAxis.None, "Axis: Auto (A)"),
        new(ComposerGizmoAxis.X, "Lock X"),
        new(ComposerGizmoAxis.Y, "Lock Y"),
        new(ComposerGizmoAxis.Z, "Lock Z")
    ];

    private readonly Dictionary<int, ComposerGizmoMode> gizmoBeforeAnimate = new();

    private readonly string[] primitiveChoices =
    [
        "Circle",
        "Cone",
        "Cube",
        "Cylinder",
        "Grid",
        "Icosphere",
        "Plane",
        "Torus",
        "UV Sphere"
    ];

    private readonly ComposerSceneSession session = new();

    internal ComposerSceneSession Session => session;

    internal ComposerDialogController Dialogs => dialogController;
    private readonly CancellationTokenSource lifetimeCancellation = new();
    private readonly ComposerRenderController renderController;
    private readonly ComposerDialogController dialogController;
    private readonly ComposerFileController fileController;
    private readonly ComposerSceneCommandController sceneCommandController;
    private readonly ViewportNavigationController navigationController;
    private readonly ComposerMenuController menuController;
    private readonly ComposerSelectionController selectionController;
    private readonly ComposerTransformController transformController;
    private readonly ComposerCommandCoordinator commandCoordinator;

    private readonly TextBlock pathText;
    private readonly TextBlock statusText;
    private readonly TextBlock detailsText;
    private readonly ComboBox rendererBox;
    private readonly ComboBox gizmoModeBox;
    private readonly ComboBox selectionModeBox;
    private readonly ComboBox moveAxisBox;
    private readonly ComboBox primitiveBox;
    private readonly ScrollViewer objectTree;
    private readonly StackPanel objectTreePanel;
    private readonly Border viewport;
    private readonly Border measurementPanel;
    private readonly TextBlock measurementText = new()
    {
        Name = "MeasurementReadout",
        Foreground = Brushes.White,
        FontSize = 14,
        TextWrapping = TextWrapping.Wrap
    };
    private long measurementPickVersion;
    private readonly Image image;
    private readonly Button newButton;
    private readonly Button openButton;
    private readonly Button insertButton;
    private readonly Button addPrimitiveButton;
    private readonly Button saveButton;
    private readonly Button exportButton;
    private readonly Button undoButton;
    private readonly Button redoButton;
    private readonly Button duplicateButton;
    private readonly Button groupButton;
    private readonly Button ungroupButton;
    private readonly Button deleteButton;
    private readonly Button parametersButton;
    private readonly Button materialButton;
    private readonly Button applyButton;
    private readonly Button frameButton;
    private readonly Button resetTransformButton;
    private readonly Button renderSettingsButton;


    private readonly TextBox nameBox;
    private readonly CheckBox visibleBox;
    private readonly TextBox positionX;
    private readonly TextBox positionY;
    private readonly TextBox positionZ;
    private readonly TextBox rotationX;
    private readonly TextBox rotationY;
    private readonly TextBox rotationZ;
    private readonly TextBox scaleX;
    private readonly TextBox scaleY;
    private readonly TextBox scaleZ;

    private bool leftPressed;
    private Point leftPressPoint;
    private LightGizmoDragState? lightGizmoDrag;

    private sealed class CameraGizmoDragState
    {
        /// <summary>Initializes drag state with the camera start position, pointer point, and gizmo hit.</summary>
        public CameraGizmoDragState(Vec3 startPosition, Point lastImagePoint, ComposerGizmoHit hit)
        {
            StartPosition = startPosition;
            LastImagePoint = lastImagePoint;
            Hit = hit;
        }

        public Vec3 StartPosition { get; }
        public Point LastImagePoint { get; set; }
        public ComposerGizmoHit Hit { get; }
        public double AccumulatedGesture { get; set; }
    }

    private CameraGizmoDragState? cameraGizmoDrag;
    private int? lastCameraClickId;
    private DateTime lastCameraClickTime = DateTime.MinValue;
    private readonly DispatcherTimer hoverPulseTimer;
    private long lastHoverProbeTimestamp;

    /// <summary>Builds the composer window, wires its controllers, and opens any startup scene.</summary>
    public ComposerWindow(string[] startupArguments)
    {
        Title = "LightingShowcase Avalonia Composer";
        Width = 1500;
        Height = 900;
        MinWidth = 980;
        MinHeight = 620;

        newButton = NewButton("New");
        openButton = NewButton("Open…");
        insertButton = NewButton("Insert model…");
        addPrimitiveButton = NewButton("Add primitive");
        saveButton = NewButton("Save scene…");
        exportButton = NewButton("Export package…");
        undoButton = NewButton("Undo");
        redoButton = NewButton("Redo");
        duplicateButton = NewButton("Duplicate");
        groupButton = NewButton("Group");
        ungroupButton = NewButton("Ungroup");
        deleteButton = NewButton("Delete");
        parametersButton = NewButton("Parameters…");
        materialButton = NewButton("Material…");
        applyButton = NewButton("Apply transform");
        frameButton = NewButton("Frame selected");
        resetTransformButton = NewButton("Reset transform");
        renderSettingsButton = NewButton("Settings…");

        pathText = new TextBlock
        {
            Text = "Untitled composition",
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        rendererBox = new ComboBox
        {
            ItemsSource = rendererChoices,
            SelectedIndex = DefaultRendererIndex(),
            MinWidth = 150
        };
        gizmoModeBox = new ComboBox
        {
            ItemsSource = gizmoModeChoices,
            SelectedIndex = 0,
            MinWidth = 112
        };
        selectionModeBox = new ComboBox
        {
            ItemsSource = selectionModeChoices,
            SelectedIndex = 0,
            MinWidth = 112
        };
        moveAxisBox = new ComboBox
        {
            ItemsSource = moveAxisChoices,
            SelectedIndex = 0,
            MinWidth = 108,
            IsEnabled = false
        };
        primitiveBox = new ComboBox
        {
            Name = "PrimitivePicker",
            ItemsSource = primitiveChoices,
            SelectedItem = "Plane",
            MinWidth = 96
        };
        statusText = new TextBlock
        {
            Text = "Insert or open a model to begin.",
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        detailsText = new TextBlock
        {
            Text = rendererChoices[0].Description,
            Opacity = 0.72,
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        objectTreePanel = new StackPanel
        {
            Spacing = 2
        };
        objectTree = new ScrollViewer
        {
            Content = objectTreePanel,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto
        };

        nameBox = NewTextBox();
        visibleBox = new CheckBox { Content = "Visible", IsChecked = true };
        positionX = NumberBox("0");
        positionX.Name = "PositionX";
        positionY = NumberBox("0");
        positionY.Name = "PositionY";
        positionZ = NumberBox("0");
        positionZ.Name = "PositionZ";
        rotationX = NumberBox("0");
        rotationX.Name = "RotationX";
        rotationY = NumberBox("0");
        rotationY.Name = "RotationY";
        rotationZ = NumberBox("0");
        rotationZ.Name = "RotationZ";
        scaleX = NumberBox("1");
        scaleX.Name = "ScaleX";
        scaleY = NumberBox("1");
        scaleY.Name = "ScaleY";
        scaleZ = NumberBox("1");
        scaleZ.Name = "ScaleZ";

        image = new Image
        {
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        measurementPanel = new Border
        {
            Name = "MeasurementPanel",
            Background = new SolidColorBrush(Color.FromRgb(23, 27, 33)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(64, 200, 255)),
            BorderThickness = new Thickness(2, 0, 0, 0),
            CornerRadius = new CornerRadius(4),
            Margin = new Thickness(12),
            Padding = new Thickness(12, 8),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            MaxWidth = 390,
            IsHitTestVisible = false,
            IsVisible = false,
            Child = measurementText
        };
        viewport = new Border
        {
            Name = "Viewport",
            Background = new SolidColorBrush(Color.FromRgb(15, 17, 22)),
            Child = new Grid { Children = { image, measurementPanel } },
            Focusable = true,
            ClipToBounds = true
        };



        hoverPulseTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(280)
        };
        hoverPulseTimer.Tick += (_, _) =>
        {
            if (renderController.IsMeasuring || SelectedSelectionMode == ComposerSelectionMode.Object ||
                SelectedRenderer.Kind is not (ComposerRendererKind.Raster or ComposerRendererKind.VulkanRaster))
            {
                return;
            }
            if (session.ToggleMeshHoverPulse())
                _ = renderController.RequestRenderAsync(interactive: true);
        };
        hoverPulseTimer.Start();

        renderController = new ComposerRenderController(
            session,
            image,
            statusText,
            detailsText,
            () => SelectedRenderer.Kind,
            () => SelectedRenderer.Label,
            () => SelectedGizmoMode,
            lifetimeCancellation.Token);

        dialogController = new ComposerDialogController(this, session);
        fileController = new ComposerFileController(this, session, lifetimeCancellation.Token);
        sceneCommandController = new ComposerSceneCommandController(session, lifetimeCancellation.Token);

        navigationController = new ViewportNavigationController(
            this,
            viewport,
            session,
            renderController,
            statusText,
            () => SelectedRenderer.Kind,
            () => SelectedRenderer.Label,
            requestRender => ClearMeshHoverOverlay(requestRender),
            ShowViewportContextMenuAsync,
            lifetimeCancellation.Token);

        menuController = new ComposerMenuController(
            rendererBox, selectionModeBox, gizmoModeBox, moveAxisBox,
            newButton, openButton, insertButton, addPrimitiveButton, saveButton, exportButton,
            undoButton, redoButton, duplicateButton, groupButton, ungroupButton, deleteButton,
            parametersButton, materialButton, applyButton, frameButton, resetTransformButton, renderSettingsButton,
            primitiveChoices,
            rendererChoices.Select(choice => choice.Label).ToArray(),
            selectionModeChoices.Select(choice => choice.Label).ToArray(),
            gizmoModeChoices.Select(choice => choice.Label).ToArray(),
            moveAxisChoices.Select(choice => choice.Label).ToArray(),
            () => SelectedSelectionMode == ComposerSelectionMode.Object,
            NewSceneAsync, BrowseAndOpenAsync, BrowseAndInsertAsync, SaveSceneAsync, ExportPackageAsync,
            UndoAsync, RedoAsync, DuplicateSelectedAsync, GroupSelectedAsync, UngroupSelectedAsync, DeleteSelectedAsync,
            () => { OpenPrimitiveParameters(); return Task.CompletedTask; },
            () => { OpenMaterialEditor(); return Task.CompletedTask; },
            RenameSelectedObjectAsync,
            () => nameBox.IsEnabled && selectionModeBox.IsEnabled,
            AnimateSelectedObjectAsync,
            () => nameBox.IsEnabled && selectionModeBox.IsEnabled && session.SelectedObjectId is int animateId && session.IsRigGroup(animateId),
            ApplyInspectorAsync, ResetSelectedTransformAsync,
            () => { FrameSelected(); return Task.CompletedTask; },
            async index => { primitiveBox.SelectedIndex = index; await AddPrimitiveAsync(); },
            index => rendererBox.SelectedIndex = index,
            index => selectionModeBox.SelectedIndex = index,
            () => SetMeasurementMode(!renderController.IsMeasuring),
            index => gizmoModeBox.SelectedIndex = index,
            index => moveAxisBox.SelectedIndex = index,
            () => { OpenLightEditor(session.SelectedLightIndex); return Task.CompletedTask; },
            OpenRenderSettingsAsync,
            () => { OpenAnimationStudio(); return Task.CompletedTask; },
            () => { OpenCameraManager(); return Task.CompletedTask; },
            () => { OpenMotionScript(); return Task.CompletedTask; },
            () => renderController.GetOptions(SelectedRenderer.Kind).Wireframe,
            ToggleWireframeAsync);

        selectionController = new ComposerSelectionController(
            session, renderController, dialogController, menuController,
            objectTreePanel, selectionModeBox, statusText,
            nameBox, visibleBox,
            positionX, positionY, positionZ,
            rotationX, rotationY, rotationZ,
            scaleX, scaleY, scaleZ,
            parametersButton, materialButton, applyButton, frameButton, resetTransformButton,
            duplicateButton, groupButton, ungroupButton, deleteButton,
            () => SelectedSelectionMode,
            SelectSelectionMode,
            UpdateHistoryButtons,
            RenameObjectAsync,
            AnimateObjectAsync);

        transformController = new ComposerTransformController(
            session, renderController, selectionController, dialogController, viewport, pathText, statusText,
            nameBox, visibleBox,
            positionX, positionY, positionZ, rotationX, rotationY, rotationZ, scaleX, scaleY, scaleZ,
            () => SelectedSelectionMode, () => SelectedGizmoMode, SelectGizmoMode, () => SelectedMoveAxisLock,
            () => SelectedRenderer.Kind, () => SelectedRenderer.Label,
            SetBusy, UpdateHistoryButtons, ReportOperationFailure, lifetimeCancellation.Token);
        renderController.ObjectGizmoOnlyProvider = () => transformController.ObjectGizmoOnly;

        commandCoordinator = new ComposerCommandCoordinator(
            session, fileController, sceneCommandController, renderController, dialogController, selectionController,
            pathText, statusText, detailsText, selectionModeBox, primitiveBox,
            () => SelectedRenderer.Description,
            SetBusy, UpdateHistoryButtons, transformController.ClearTransformTextBoxes, OpenPrimitiveParameters,
            ReportOperationFailure, lifetimeCancellation.Token);

        Content = ComposerWindowLayout.Build(new ComposerWindowLayout.Controls(
            menuController.Menu, viewport, objectTree,
            duplicateButton, groupButton, ungroupButton, deleteButton,
            nameBox, visibleBox, parametersButton, materialButton,
            positionX, positionY, positionZ,
            rotationX, rotationY, rotationZ,
            scaleX, scaleY, scaleZ,
            applyButton, frameButton, resetTransformButton,
            pathText, statusText, detailsText));
        WireEvents();
        selectionController.RefreshObjectTree();
        selectionController.SetInspectorEnabled(false);

        Opened += async (_, _) =>
        {
            navigationController.AttachWindowsTrackpadInput();
            string? startupPath = startupArguments.FirstOrDefault(argument => !argument.StartsWith("--", StringComparison.Ordinal));
            if (!string.IsNullOrWhiteSpace(startupPath))
                await LoadSceneAsync(startupPath);
        };
        Closed += (_, _) => DisposeWindowResources();
    }

    /// <summary>Toggles wireframe view for the current renderer and requests a fresh render.</summary>
    private async Task ToggleWireframeAsync()
    {
        ComposerRendererKind kind = SelectedRenderer.Kind;
        ComposerRenderOptions options = renderController.GetOptions(kind);
        ComposerRenderOptions updated = options with { Wireframe = !options.Wireframe };
        renderController.SetOptions(kind, updated);
        menuController.SetWireframeChecked(updated.Wireframe);
        detailsText.Text = $"{SelectedRenderer.Description} {updated.Describe(kind)}";
        statusText.Text = updated.Wireframe ? "Wireframe view enabled." : "Wireframe view disabled.";
        if (session.HasRenderableScene)
            await renderController.RequestRenderAsync(interactive: false);
    }

    /// <summary>Wires button clicks, combo boxes, and viewport input to their handlers.</summary>
    private void WireEvents()
    {
        KeyDown += (_, args) =>
        {
            if (args.Key == Key.LeftCtrl || args.Key == Key.RightCtrl)
                selectionController.SetControlHeld(true);
        };
        KeyUp += (_, args) =>
        {
            if (args.Key == Key.LeftCtrl || args.Key == Key.RightCtrl)
                selectionController.SetControlHeld(false);
        };
        Deactivated += (_, _) => selectionController.SetControlHeld(false);
        newButton.Click += async (_, _) => await NewSceneAsync();
        openButton.Click += async (_, _) => await BrowseAndOpenAsync();
        insertButton.Click += async (_, _) => await BrowseAndInsertAsync();
        addPrimitiveButton.Click += async (_, _) => await AddPrimitiveAsync();
        saveButton.Click += async (_, _) => await SaveSceneAsync();
        exportButton.Click += async (_, _) => await ExportPackageAsync();
        undoButton.Click += async (_, _) => await UndoAsync();
        redoButton.Click += async (_, _) => await RedoAsync();
        duplicateButton.Click += async (_, _) => await DuplicateSelectedAsync();
        groupButton.Click += async (_, _) => await GroupSelectedAsync();
        ungroupButton.Click += async (_, _) => await UngroupSelectedAsync();
        deleteButton.Click += async (_, _) => await DeleteSelectedAsync();
        parametersButton.Click += (_, _) => OpenPrimitiveParameters();
        materialButton.Click += (_, _) => OpenMaterialEditor();
        applyButton.Click += async (_, _) => await ApplyInspectorAsync();
        frameButton.Click += (_, _) => FrameSelected();
        resetTransformButton.Click += async (_, _) => await ResetSelectedTransformAsync();
        renderSettingsButton.Click += async (_, _) => await OpenRenderSettingsAsync();

        rendererBox.SelectionChanged += (_, _) =>
        {
            menuController.SyncChecks();
            menuController.SetWireframeChecked(renderController.GetOptions(SelectedRenderer.Kind).Wireframe);
            menuController.SyncEnabledState();
            ComposerRendererKind kind = SelectedRenderer.Kind;
            detailsText.Text = $"{SelectedRenderer.Description} {renderController.GetOptions(kind).Describe(kind)}";
            _ = renderController.RequestRenderAsync(interactive: false);
        };
        selectionModeBox.SelectionChanged += (_, _) =>
        {
            menuController.SyncChecks();
            ComposerSelectionMode mode = SelectedSelectionMode;
            if (renderController.IsMeasuring)
                ClearMeasurement();
            if (mode != ComposerSelectionMode.Object)
            {
                dialogController.ClosePrimitiveParameters();
                dialogController.CloseMaterialEditor();
            }
            session.SetSelectionMode(mode);
            if (mode != ComposerSelectionMode.Object)
            {
                // Component editing has one mesh owner. Collapse any Object-mode
                // Ctrl multi-selection to the active object before editing faces.
                if (selectionController.ActiveObjectId is int activeId &&
                    (selectionController.SelectedObjectIds.Count != 1 || !selectionController.SelectedObjectIds.Contains(activeId)))
                {
                    selectionController.SelectedObjectIds.Clear();
                    selectionController.SelectedObjectIds.Add(activeId);
                    selectionController.RefreshObjectTree(activeId, syncSessionSelection: false);
                }
                SelectGizmoMode(ComposerGizmoMode.Translate);
            }
            else
                SelectMoveAxisLock(ComposerGizmoAxis.None);
            gizmoModeBox.IsEnabled = mode == ComposerSelectionMode.Object;
            moveAxisBox.IsEnabled = mode != ComposerSelectionMode.Object;
            session.SetMeshMoveAxisLock(SelectedMoveAxisLock);
            menuController.SyncEnabledState();
            statusText.Text = mode == ComposerSelectionMode.Object
                ? "Object selection mode."
                : $"{mode} mode: move near a component to preview it, click to select, then drag an axis. X/Y/Z lock movement.";
            _ = renderController.RequestRenderAsync(interactive: false);
        };
        gizmoModeBox.SelectionChanged += (_, _) =>
        {
            menuController.SyncChecks();
            statusText.Text = $"{SelectedGizmoMode} gizmo selected.";
            _ = renderController.RequestRenderAsync(interactive: false);
        };
        moveAxisBox.SelectionChanged += (_, _) =>
        {
            menuController.SyncChecks();
            session.SetMeshMoveAxisLock(SelectedMoveAxisLock);
            if (SelectedSelectionMode != ComposerSelectionMode.Object)
            {
                statusText.Text = SelectedMoveAxisLock == ComposerGizmoAxis.None
                    ? "Move axis unlocked. Click the X, Y, or Z gizmo axis."
                    : $"Movement locked to {SelectedMoveAxisLock}. Only that gizmo axis is active.";
                _ = renderController.RequestRenderAsync(interactive: false);
            }
        };

        viewport.PointerPressed += OnViewportPointerPressed;
        viewport.PointerMoved += OnViewportPointerMoved;
        viewport.PointerReleased += OnViewportPointerReleased;
        viewport.PointerExited += (_, _) => ClearMeshHoverOverlay(requestRender: true);
        viewport.PointerCaptureLost += (_, _) =>
        {
            navigationController.HandleCaptureLost();
            leftPressed = false;
            CancelLightGizmoDrag();
            CancelCameraGizmoDrag();
            transformController.CancelActiveDrag();
            _ = renderController.RequestRenderAsync(interactive: false);
        };
        viewport.PointerWheelChanged += (_, e) => navigationController.HandleWheel(e);
        viewport.SizeChanged += (_, _) => renderController.ScheduleResizeRender();
        foreach (TextBox box in transformController.TransformTextBoxes())
            box.KeyDown += OnTransformBoxKeyDown;
        KeyDown += OnWindowKeyDown;
    }

    private RendererChoice SelectedRenderer => rendererBox.SelectedItem as RendererChoice ?? rendererChoices[0];

    /// <summary>Selects Vulkan raster when present, else software raster.</summary>
    internal static ComposerRendererKind DefaultKind(bool vulkanPresent) =>
        vulkanPresent ? ComposerRendererKind.VulkanRaster : ComposerRendererKind.Raster;

    /// <summary>Returns the renderer-box index for the detected default renderer.</summary>
    private int DefaultRendererIndex()
    {
        int index = Array.FindIndex(rendererChoices, choice => choice.Kind == DefaultKind(VulkanLoader.IsPresent()));
        return index >= 0 ? index : 0;
    }
    private ComposerGizmoMode SelectedGizmoMode =>
        (gizmoModeBox.SelectedItem as GizmoModeChoice)?.Mode ?? ComposerGizmoMode.Translate;
    private ComposerSelectionMode SelectedSelectionMode =>
        (selectionModeBox.SelectedItem as SelectionModeChoice)?.Mode ?? ComposerSelectionMode.Object;
    private ComposerGizmoAxis SelectedMoveAxisLock =>
        (moveAxisBox.SelectedItem as MoveAxisChoice)?.Axis ?? ComposerGizmoAxis.None;


/// <summary>Opens the render settings dialog for the selected renderer and applies any changes.</summary>
private async Task OpenRenderSettingsAsync()
{
    RendererChoice renderer = SelectedRenderer;
    ComposerRendererKind kind = renderer.Kind;
    renderSettingsButton.IsEnabled = false;
    menuController.SetRenderSettingsEnabled(false);
    try
    {
        ComposerRenderOptions? updated = await dialogController.ShowRenderSettingsAsync(
            kind, renderer.Label, renderController.GetOptions(kind));
        if (updated == null)
            return;

        renderController.SetOptions(kind, updated);
        menuController.SetWireframeChecked(updated.Wireframe);
        detailsText.Text = $"{renderer.Label} settings: {updated.Describe(kind)}";

        if (SelectedRenderer.Kind == kind && session.HasRenderableScene)
        {
            renderController.CancelCurrentRender();
            await renderController.RequestRenderAsync(interactive: false);
        }
    }
    finally
    {
        renderSettingsButton.IsEnabled = true;
        menuController.SetRenderSettingsEnabled(true);
    }
}

    /// <summary>Starts a new empty scene through the command coordinator.</summary>
    private async Task NewSceneAsync()
    {
        await commandCoordinator.NewSceneAsync();
        dialogController.RefreshLightEditor();
    }

    /// <summary>Opens a file picker and loads the chosen scene.</summary>
    private async Task BrowseAndOpenAsync()
    {
        await commandCoordinator.BrowseAndOpenAsync();
        dialogController.RefreshLightEditor();
    }

    /// <summary>Opens a file picker and inserts the chosen model into the scene.</summary>
    private async Task BrowseAndInsertAsync()
    {
        await commandCoordinator.BrowseAndInsertAsync();
        dialogController.RefreshLightEditor();
    }

    /// <summary>Loads the scene at the given path and refreshes the light editor.</summary>
    private async Task LoadSceneAsync(string path)
    {
        await commandCoordinator.LoadSceneAsync(path);
        dialogController.RefreshLightEditor();
    }

    /// <summary>Inserts the model at the given path and refreshes the light editor.</summary>
    private async Task InsertModelAsync(string path)
    {
        await commandCoordinator.InsertModelAsync(path);
        dialogController.RefreshLightEditor();
    }

    /// <summary>Adds the primitive selected in the primitive box to the scene.</summary>
    private Task AddPrimitiveAsync() => commandCoordinator.AddPrimitiveAsync();

    /// <summary>Saves the current scene through the command coordinator.</summary>
    private Task SaveSceneAsync() => commandCoordinator.SaveSceneAsync();

    /// <summary>Exports the current scene as a package through the command coordinator.</summary>
    private Task ExportPackageAsync() => commandCoordinator.ExportPackageAsync();

    /// <summary>Applies the inspector values when Enter is pressed in a transform box.</summary>
    private void OnTransformBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;

        _ = ApplyInspectorAsync();
        e.Handled = true;
    }

    /// <summary>Applies the inspector name, visibility, and transform values to the selection.</summary>
    private Task ApplyInspectorAsync() => transformController.ApplyInspectorAsync();

    /// <summary>Resets the selected object transform to its default values.</summary>
    private Task ResetSelectedTransformAsync() => transformController.ResetSelectedTransformAsync();

    /// <summary>Undoes the last edit and refreshes the light editor.</summary>
    private async Task UndoAsync()
    {
        await commandCoordinator.UndoAsync();
        dialogController.RefreshLightEditor();
        dialogController.RefreshCameraManager();
        dialogController.RefreshObjectPickers();
    }

    /// <summary>Redoes the last undone edit and refreshes the light editor.</summary>
    private async Task RedoAsync()
    {
        await commandCoordinator.RedoAsync();
        dialogController.RefreshLightEditor();
        dialogController.RefreshCameraManager();
        dialogController.RefreshObjectPickers();
    }

    /// <summary>Groups the selected objects into a new parent group.</summary>
    private Task GroupSelectedAsync() => commandCoordinator.GroupSelectedAsync();

    /// <summary>Ungroups the selected group back into separate objects.</summary>
    private Task UngroupSelectedAsync() => commandCoordinator.UngroupSelectedAsync();

    /// <summary>Duplicates the selected objects.</summary>
    private Task DuplicateSelectedAsync() => commandCoordinator.DuplicateSelectedAsync();

    /// <summary>Deletes the selected objects.</summary>
    private Task DeleteSelectedAsync() => commandCoordinator.DeleteSelectedAsync();

    private Task RenameSelectedObjectAsync() => nameBox.IsEnabled && selectionController.ActiveObjectId is int id
        ? RenameObjectAsync(id)
        : Task.CompletedTask;

    private Task AnimateSelectedObjectAsync() => nameBox.IsEnabled && selectionController.ActiveObjectId is int id
        ? AnimateObjectAsync(id)
        : Task.CompletedTask;

    private Task AnimateObjectAsync(int id)
    {
        if (!selectionModeBox.IsEnabled || session.GetObjectState(id) is not ComposerObjectState item)
            return Task.CompletedTask;
        if (!session.IsRigGroup(id))
        {
            statusText.Text = $"'{item.Name}' is not a rigged figure.";
            return Task.CompletedTask;
        }
        if (SelectedGizmoMode != ComposerGizmoMode.Rotate)
        {
            gizmoBeforeAnimate[id] = SelectedGizmoMode;
            SelectGizmoMode(ComposerGizmoMode.Rotate);
        }
        dialogController.OpenRigAnimateWindow(
            id,
            item.Name,
            () =>
            {
                pathText.Text = "Untitled composition (modified)";
                UpdateHistoryButtons();
            },
            () => _ = renderController.RequestRenderAsync(interactive: true),
            onClosed: () =>
            {
                if (gizmoBeforeAnimate.TryGetValue(id, out ComposerGizmoMode previous))
                {
                    gizmoBeforeAnimate.Remove(id);
                    if (SelectedGizmoMode == ComposerGizmoMode.Rotate)
                        SelectGizmoMode(previous);
                }
            });
        statusText.Text = $"Animating {item.Name}. Drag its joint gizmos, scrub the timeline, and set keys; play the movie in the Animation Studio.";
        _ = renderController.RequestRenderAsync(interactive: true);
        return Task.CompletedTask;
    }

    private async Task RenameObjectAsync(int id)
    {
        if (!selectionModeBox.IsEnabled || session.GetObjectState(id) is not ComposerObjectState item)
            return;

        string? name = await TextPromptDialog.AskAsync(this, "Rename object", "Object name", "Rename", item.Name);
        if (name == null || !session.RenameObject(id, name))
            return;

        pathText.Text = "Untitled composition (modified)";
        selectionController.RefreshObjectTree(syncSessionSelection: false);
        dialogController.RefreshObjectPickers();
        if (renderController.IsMeasuring)
        {
            ClearMeasurement();
            _ = renderController.RequestRenderAsync(interactive: false);
        }
        statusText.Text = $"Renamed '{item.Name}' to '{name.Trim()}'.";
    }

    /// <summary>Moves the camera to frame the current selection.</summary>
    private void FrameSelected() => selectionController.FrameSelected();

    /// <summary>Routes viewport presses to navigation, light gizmos, transform gizmos, or click selection.</summary>
    private void OnViewportPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!session.HasRenderableScene)
            return;

        Point position = e.GetPosition(viewport);
        viewport.Focus();

        if (navigationController.TryHandlePointerPressed(e))
            return;

        PointerPoint point = e.GetCurrentPoint(viewport);
        if (point.Properties.IsLeftButtonPressed)
        {
            if (!renderController.IsMeasuring && TryBeginLightGizmoDrag(position))
            {
                ClearMeshHoverOverlay(requestRender: false);
                e.Pointer.Capture(viewport);
                e.Handled = true;
                return;
            }

            if (!renderController.IsMeasuring && TryBeginCameraGizmoDrag(position))
            {
                ClearMeshHoverOverlay(requestRender: false);
                e.Pointer.Capture(viewport);
                e.Handled = true;
                return;
            }

            if (!renderController.IsMeasuring && transformController.TryBeginGizmoDrag(position))
            {
                ClearMeshHoverOverlay(requestRender: false);
                e.Pointer.Capture(viewport);
                e.Handled = true;
                return;
            }

            leftPressed = true;
            leftPressPoint = position;
            e.Pointer.Capture(viewport);
            e.Handled = true;
        }
    }

    /// <summary>Routes viewport pointer movement to navigation, active drags, or mesh hover preview.</summary>
    private void OnViewportPointerMoved(object? sender, PointerEventArgs e)
    {
        if (navigationController.TryHandlePointerMoved(e))
            return;

        Point current = e.GetPosition(viewport);
        if (lightGizmoDrag != null)
        {
            UpdateLightGizmoDrag(current, e.KeyModifiers);
            e.Handled = true;
            return;
        }

        if (cameraGizmoDrag != null)
        {
            UpdateCameraGizmoDrag(current, e.KeyModifiers);
            e.Handled = true;
            return;
        }

        if (transformController.HasActiveDrag)
        {
            transformController.UpdateGizmoDrag(current, e.KeyModifiers);
            e.Handled = true;
            return;
        }

        UpdateMeshHover(current);
    }

    /// <summary>Highlights the mesh component under the cursor in vertex, edge, or face mode.</summary>
    private void UpdateMeshHover(Point viewportPoint)
    {
        if (renderController.IsMeasuring || SelectedSelectionMode == ComposerSelectionMode.Object ||
            leftPressed ||
            lightGizmoDrag != null ||
            cameraGizmoDrag != null ||
            transformController.HasActiveDrag ||
            navigationController.IsNavigating)
        {
            ClearMeshHoverOverlay(requestRender: false);
            return;
        }

        long now = Stopwatch.GetTimestamp();
        long minimumInterval = Math.Max(1, Stopwatch.Frequency / 30);
        if (now - lastHoverProbeTimestamp < minimumInterval)
            return;
        lastHoverProbeTimestamp = now;

        if (!transformController.TryViewportToImagePoint(viewportPoint, out Point imagePoint))
        {
            ClearMeshHoverOverlay(requestRender: true);
            return;
        }

        double normalizedX = imagePoint.X / Math.Max(1, renderController.LastRenderWidth);
        double normalizedY = imagePoint.Y / Math.Max(1, renderController.LastRenderHeight);
        ComposerMeshPickResult? hover = session.UpdateMeshHover(
            renderController.ViewportCamera,
            normalizedX,
            normalizedY,
            renderController.LastRenderWidth,
            renderController.LastRenderHeight,
            SelectedSelectionMode,
            out bool changed);
        if (!changed)
            return;

        if (hover != null)
        {
            string axisHint = SelectedMoveAxisLock == ComposerGizmoAxis.None
                ? "X/Y/Z can lock movement after selection"
                : $"movement locked to {SelectedMoveAxisLock}";
            statusText.Text = $"Nearby {hover.Label} — click to select; {axisHint}.";
        }
        else
        {
            statusText.Text = $"{SelectedSelectionMode} mode: move near a component to preview it.";
        }
        _ = renderController.RequestRenderAsync(interactive: true);
    }

    /// <summary>Clears the mesh hover highlight and optionally requests a fresh render.</summary>
    private void ClearMeshHoverOverlay(bool requestRender)
    {
        if (!session.ClearMeshHover())
            return;
        if (requestRender && session.HasRenderableScene)
            _ = renderController.RequestRenderAsync(interactive: true);
    }

    /// <summary>Finishes navigation and gizmo drags or selects the object or mesh element under the cursor.</summary>
    private async void OnViewportPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (await navigationController.TryHandlePointerReleasedAsync(e))
            return;
        if (lifetimeCancellation.IsCancellationRequested)
            return;

        Point releasePoint = e.GetPosition(viewport);
        if (lightGizmoDrag != null)
        {
            await CommitLightGizmoDragAsync(releasePoint, e.KeyModifiers);
            if (lifetimeCancellation.IsCancellationRequested)
                return;
            e.Pointer.Capture(null);
            e.Handled = true;
            return;
        }

        if (cameraGizmoDrag != null)
        {
            await CommitCameraGizmoDragAsync(releasePoint, e.KeyModifiers);
            if (lifetimeCancellation.IsCancellationRequested)
                return;
            e.Pointer.Capture(null);
            e.Handled = true;
            return;
        }

        if (transformController.HasActiveDrag)
        {
            bool handledTransform = await transformController.CommitActiveDragAsync(releasePoint, e.KeyModifiers);
            if (lifetimeCancellation.IsCancellationRequested)
                return;
            e.Pointer.Capture(null);
            if (handledTransform)
            {
                e.Handled = true;
                return;
            }
        }

        if (leftPressed)
        {
            leftPressed = false;
            e.Pointer.Capture(null);
            Vector movement = releasePoint - leftPressPoint;
            if (movement.Length <= 5.0)
            {
                if (renderController.IsMeasuring)
                {
                    await MeasureAtAsync(releasePoint);
                    e.Handled = true;
                    return;
                }
                if (!transformController.TryViewportToImagePoint(releasePoint, out Point imagePoint))
                {
                    if (SelectedSelectionMode == ComposerSelectionMode.Object)
                    {
                        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
                        {
                            if (selectionController.SelectedObjectCount > 0)
                                statusText.Text = $"Selection preserved ({selectionController.SelectedObjectCount} objects).";
                        }
                        else
                        {
                            session.SetSelectedLight(null);
                            session.SetSelectedCamera(null);
                            selectionController.DeselectObjectFromViewport();
                            dialogController.RefreshLightEditor();
                            dialogController.RefreshCameraManager();
                            await renderController.RequestRenderAsync(interactive: false);
                        }
                    }
                }
                else
                {
                    int width = renderController.LastRenderWidth;
                    int height = renderController.LastRenderHeight;
                    double normalizedX = imagePoint.X / Math.Max(1, width);
                    double normalizedY = imagePoint.Y / Math.Max(1, height);
                    CameraDefinition camera = renderController.ViewportCamera;
                    if (SelectedSelectionMode == ComposerSelectionMode.Object)
                    {
                        int? lightHit = session.PickLightMarker(
                            camera,
                            normalizedX,
                            normalizedY,
                            width,
                            height);
                        int? cameraHit = session.PickCameraMarker(
                            camera,
                            normalizedX,
                            normalizedY,
                            width,
                            height);
                        if (lightHit.HasValue)
                        {
                            SelectLight(lightHit.Value);
                        }
                        else if (cameraHit.HasValue)
                        {
                            SelectCamera(cameraHit.Value);
                        }
                        else
                        {
                            bool preserve = e.KeyModifiers.HasFlag(KeyModifiers.Control);
                            int? hitId = await Task.Run(() => session.PickObject(
                                camera,
                                normalizedX,
                                normalizedY,
                                width,
                                height));
                            if (lifetimeCancellation.IsCancellationRequested)
                                return;
                            if (hitId.HasValue)
                            {
                                selectionController.SelectObject(hitId.Value, preserve);
                            }
                            else if (preserve)
                            {
                                // Ctrl-click on empty space preserves the selection so a
                                // multi-selection survives stray clicks; plain clicks clear.
                                if (selectionController.SelectedObjectCount > 0)
                                    statusText.Text = $"Selection preserved ({selectionController.SelectedObjectCount} objects).";
                            }
                            else
                            {
                                // A normal viewport click on empty space clears object/light/camera
                                // selection, matching common DCC viewport behavior.
                                session.SetSelectedLight(null);
                                session.SetSelectedCamera(null);
                                selectionController.DeselectObjectFromViewport();
                                dialogController.RefreshLightEditor();
                                dialogController.RefreshCameraManager();
                                await renderController.RequestRenderAsync(interactive: false);
                            }
                        }
                    }
                    else
                    {
                        ComposerSelectionMode mode = SelectedSelectionMode;
                        ComposerMeshPickResult? picked = await Task.Run(() => session.PickMeshElement(
                            camera,
                            normalizedX,
                            normalizedY,
                            width,
                            height,
                            mode));
                        if (lifetimeCancellation.IsCancellationRequested)
                            return;
                        if (picked != null)
                        {
                            selectionController.ActiveObjectId = picked.GroupId;
                            selectionController.SelectedObjectIds.Clear();
                            selectionController.SelectedObjectIds.Add(picked.GroupId);
                            // Viewport face selection now targets a polygon face group, not a
                            // raw render triangle. Keep the virtual triangle-tree selection clear.
                            selectionController.ClearVirtualTriangleSelection();
                            selectionController.RefreshObjectTree(picked.GroupId);
                            string axisHint = SelectedMoveAxisLock == ComposerGizmoAxis.None
                                ? "drag X, Y, or Z; press X/Y/Z to lock"
                                : $"movement is locked to {SelectedMoveAxisLock}";
                            statusText.Text = picked.Mode == ComposerSelectionMode.Face
                                ? $"Selected {picked.Label}; right-click for Extrude/Inset, or {axisHint}."
                                : $"Selected {picked.Label}; {axisHint}. Shift is precise and Ctrl snaps.";
                            await renderController.RequestRenderAsync(interactive: false);
                        }
                    }
                }
            }
            e.Handled = true;
        }
    }

    private void SetMeasurementMode(bool enabled)
    {
        renderController.IsMeasuring = enabled;
        menuController.SetMeasureChecked(enabled);
        measurementPanel.IsVisible = enabled;
        ClearMeasurement();
        if (enabled)
            ClearMeshHoverOverlay(requestRender: false);
        if (session.HasRenderableScene)
            _ = renderController.RequestRenderAsync(interactive: false);
    }

    private void ClearMeasurement()
    {
        measurementPickVersion++;
        renderController.Measurement = null;
        string target = SelectedSelectionMode.ToString().ToLowerInvariant();
        measurementText.Text = $"Measure {target} · Esc to exit\nClick to measure.";
    }

    private async Task MeasureAtAsync(Point viewportPoint)
    {
        if (!selectionModeBox.IsEnabled)
            return;

        long pickVersion = ++measurementPickVersion;
        ComposerMeasurement? measurement = null;
        if (transformController.TryViewportToImagePoint(viewportPoint, out Point imagePoint))
        {
            int width = renderController.LastRenderWidth;
            int height = renderController.LastRenderHeight;
            CameraDefinition camera = renderController.ViewportCamera;
            ComposerSelectionMode mode = SelectedSelectionMode;
            measurement = await Task.Run(() => session.MeasureAt(
                camera, imagePoint.X / width, imagePoint.Y / height, width, height, mode));
        }

        if (pickVersion != measurementPickVersion || lifetimeCancellation.IsCancellationRequested)
            return;

        renderController.Measurement = measurement;
        measurementText.Text = measurement == null
            ? $"Measure {SelectedSelectionMode.ToString().ToLowerInvariant()} · Esc to exit\nNothing measurable at that point."
            : FormatMeasurementReadout(measurement);
        await renderController.RequestRenderAsync(interactive: false);
    }

    private static string FormatMeasurementReadout(ComposerMeasurement measurement)
    {
        string title = measurement.ComponentLabel == null
            ? measurement.ObjectName
            : $"{measurement.ObjectName} · {measurement.ComponentLabel}";
        string location = FormatMeasurement(measurement.Center);
        string details = measurement.Component?.Mode switch
        {
            ComposerSelectionMode.Vertex => $"Position  {location}",
            ComposerSelectionMode.Edge => $"Length  {measurement.BoundaryLength:G6}\nMidpoint  {location}",
            ComposerSelectionMode.Face => $"Area  {measurement.FaceArea:G6} square units\n" +
                                          $"Perimeter  {measurement.BoundaryLength:G6}\nBounds center  {location}",
            _ => $"Location (center)  {location}\nSize (world axes)  {FormatMeasurement(measurement.Size)}"
        };
        return $"{title} · scene units\n{details}";
    }

    private static string FormatMeasurement(Vec3 value) => $"X {value.X:G6}   Y {value.Y:G6}   Z {value.Z:G6}";

    /// <summary>Opens the light or face context menu for the right-clicked viewport point.</summary>
    private async Task ShowViewportContextMenuAsync(Point viewportPoint)
    {
        if (renderController.IsMeasuring)
            return;

        if (session.ShowLightMarkers &&
            transformController.TryViewportToImagePoint(viewportPoint, out Point imagePoint))
        {
            double normalizedX = imagePoint.X / Math.Max(1, renderController.LastRenderWidth);
            double normalizedY = imagePoint.Y / Math.Max(1, renderController.LastRenderHeight);
            int? lightHit = session.PickLightMarker(
                renderController.ViewportCamera,
                normalizedX,
                normalizedY,
                renderController.LastRenderWidth,
                renderController.LastRenderHeight);
            if (lightHit.HasValue)
            {
                SelectLight(lightHit.Value);
                OpenLightEditor(lightHit.Value);
                return;
            }
        }

        await ShowFaceContextMenuAsync(viewportPoint);
    }

    /// <summary>Opens the light editor dialog for the preferred or currently selected light.</summary>
    private void OpenLightEditor(int? preferredIndex)
    {
        int? index = preferredIndex ?? session.SelectedLightIndex;
        if (!index.HasValue)
        {
            IReadOnlyList<ComposerLightModel> lights = session.GetLightInfos();
            if (lights.Count > 0)
                index = 0;
        }
        if (index.HasValue)
            SelectLight(index.Value);

        dialogController.OpenLightEditor(
            index,
            SelectLight,
            message => statusText.Text = message,
            () => pathText.Text = "Untitled composition (modified)",
            () => { if (session.HasRenderableScene) _ = renderController.RequestRenderAsync(interactive: false); },
            UpdateHistoryButtons);
    }

    /// <summary>Selects the light at the given index and updates the status text and overlays.</summary>
    private void SelectLight(int? index)
    {
        if (index.HasValue)
        {
            if (SelectedSelectionMode != ComposerSelectionMode.Object)
                SelectSelectionMode(ComposerSelectionMode.Object);
            selectionController.DeselectObjectFromViewport();
            session.SetSelectedLight(index);
            session.SetSelectedCamera(null);
            ComposerLightModel? light = session.GetLightInfo(index.Value);
            statusText.Text = light == null
                ? "The selected light no longer exists."
                : $"Selected {light.Id} ({light.Kind}) light. Drag the X/Y/Z gizmo to move it; right-click its marker to edit properties.";
        }
        else
        {
            session.SetSelectedLight(null);
        }

        dialogController.RefreshLightEditor();
        if (session.HasRenderableScene)
            _ = renderController.RequestRenderAsync(interactive: true);
    }

    /// <summary>Selects a studio camera from its viewport marker, switching views on double-click.</summary>
    private void SelectCamera(int? id, bool fromViewport = true)
    {
        if (id.HasValue)
        {
            if (SelectedSelectionMode != ComposerSelectionMode.Object)
                SelectSelectionMode(ComposerSelectionMode.Object);
            selectionController.DeselectObjectFromViewport();
            session.SetSelectedLight(null);
            session.SetSelectedCamera(id);
            if (fromViewport)
            {
                DateTime now = DateTime.UtcNow;
                if (lastCameraClickId == id && (now - lastCameraClickTime).TotalMilliseconds < 500)
                {
                    lastCameraClickId = null;
                    SwitchToCameraView(id.Value);
                    return;
                }
                lastCameraClickId = id;
                lastCameraClickTime = now;
            }

            SceneCamera? camera = session.GetStudioState().Cameras.FirstOrDefault(candidate => candidate.Id == id.Value);
            statusText.Text = camera == null
                ? "The selected camera no longer exists."
                : $"Selected camera '{camera.Name}'. Drag the X/Y/Z gizmo to move it; double-click its marker to switch to its view.";
        }
        else
        {
            session.SetSelectedCamera(null);
        }

        if (fromViewport)
            dialogController.RefreshCameraManager();
        if (session.HasRenderableScene)
            _ = renderController.RequestRenderAsync(interactive: true);
    }

    /// <summary>Moves the viewport to the given studio camera.</summary>
    private void SwitchToCameraView(int id)
    {
        SceneCamera? camera = session.GetStudioState().Cameras.FirstOrDefault(candidate => candidate.Id == id);
        if (camera == null)
        {
            statusText.Text = "That camera no longer exists.";
            return;
        }
        session.Camera.ApplyView(camera.Definition);
        dialogController.RefreshCameraManager();
        statusText.Text = $"Switched to view '{camera.Name}'.";
        if (session.HasRenderableScene)
            _ = renderController.RequestRenderAsync(interactive: false);
    }

    /// <summary>Starts a light gizmo drag when the pointer hits a translation axis, returning true on success.</summary>
    private bool TryBeginLightGizmoDrag(Point viewportPoint)
    {
        if (SelectedSelectionMode != ComposerSelectionMode.Object ||
            session.SelectedLightIndex is not int lightIndex ||
            !transformController.TryViewportToImagePoint(viewportPoint, out Point imagePoint) ||
            session.GetSelectedLightGizmoBounds() is not Aabb bounds)
        {
            return false;
        }

        CameraDefinition camera = renderController.ViewportCamera;
        if (!ComposerOverlayRenderer.TryHitTranslationAxis(
                camera,
                bounds,
                renderController.LastRenderWidth,
                renderController.LastRenderHeight,
                imagePoint.X,
                imagePoint.Y,
                out ComposerGizmoHit hit))
        {
            return false;
        }

        ComposerLightModel? light = session.BeginSelectedLightMove();
        if (light == null)
            return false;

        lightGizmoDrag = new LightGizmoDragState(light.Position, imagePoint, hit);
        statusText.Text = $"Moving light {light.Id} on {hit.Axis}. Shift = precision; Ctrl = snap.";
        return true;
    }

    /// <summary>Moves the selected light along its gizmo axis following the pointer.</summary>
    private void UpdateLightGizmoDrag(Point viewportPoint, KeyModifiers modifiers)
    {
        LightGizmoDragState? current = lightGizmoDrag;
        if (current == null || !transformController.TryViewportToImagePoint(viewportPoint, out Point imagePoint))
            return;

        double deltaX = imagePoint.X - current.LastImagePoint.X;
        double deltaY = imagePoint.Y - current.LastImagePoint.Y;
        double pixelStep = deltaX * current.Hit.ScreenDirectionX + deltaY * current.Hit.ScreenDirectionY;
        double precision = modifiers.HasFlag(KeyModifiers.Shift) ? 0.20 : 1.0;
        current.AccumulatedGesture += pixelStep * precision;
        current.LastImagePoint = imagePoint;

        double worldDistance = current.AccumulatedGesture * current.Hit.WorldUnitsPerPixel;
        if (modifiers.HasFlag(KeyModifiers.Control))
        {
            double increment = Math.Max(0.01, current.Hit.WorldUnitsPerPixel * 10.0);
            worldDistance = Math.Round(worldDistance / increment) * increment;
        }

        Vec3 updatedPosition = current.StartPosition + GizmoAxisVector(current.Hit.Axis) * worldDistance;
        if (!session.PreviewSelectedLightPosition(updatedPosition))
        {
            lightGizmoDrag = null;
            statusText.Text = "The selected light no longer exists.";
            return;
        }

        pathText.Text = "Untitled composition (modified)";
        dialogController.RefreshLightEditor();
        if (renderController.CanRenderContinuously(SelectedRenderer.Kind))
            _ = renderController.RequestRenderAsync(interactive: true);
    }

    /// <summary>Commits the light gizmo drag and requests a final render.</summary>
    private async Task CommitLightGizmoDragAsync(Point viewportPoint, KeyModifiers modifiers)
    {
        if (lightGizmoDrag == null)
            return;

        UpdateLightGizmoDrag(viewportPoint, modifiers);
        bool changed = session.CommitSelectedLightMove();
        lightGizmoDrag = null;
        dialogController.RefreshLightEditor();
        if (changed)
        {
            pathText.Text = "Untitled composition (modified)";
            UpdateHistoryButtons();
            statusText.Text = "Light position updated.";
        }
        await renderController.RequestRenderAsync(interactive: false);
    }

    /// <summary>Cancels the active light gizmo drag and restores the light position.</summary>
    private void CancelLightGizmoDrag()
    {
        if (lightGizmoDrag == null)
            return;
        session.CancelSelectedLightMove();
        lightGizmoDrag = null;
        dialogController.RefreshLightEditor();
    }

    /// <summary>Starts a camera gizmo drag when the pointer hits a translation axis, returning true on success.</summary>
    private bool TryBeginCameraGizmoDrag(Point viewportPoint)
    {
        if (SelectedSelectionMode != ComposerSelectionMode.Object ||
            session.SelectedCameraId is not int cameraId ||
            !transformController.TryViewportToImagePoint(viewportPoint, out Point imagePoint) ||
            session.GetSelectedCameraGizmoBounds() is not Aabb bounds)
        {
            return false;
        }

        CameraDefinition camera = renderController.ViewportCamera;
        if (!ComposerOverlayRenderer.TryHitTranslationAxis(
                camera,
                bounds,
                renderController.LastRenderWidth,
                renderController.LastRenderHeight,
                imagePoint.X,
                imagePoint.Y,
                out ComposerGizmoHit hit))
        {
            return false;
        }

        SceneCamera? selected = session.BeginSelectedCameraMove();
        if (selected == null)
            return false;

        cameraGizmoDrag = new CameraGizmoDragState(selected.Definition.Position, imagePoint, hit);
        statusText.Text = $"Moving camera '{selected.Name}' on {hit.Axis}. Shift = precision; Ctrl = snap.";
        return true;
    }

    /// <summary>Moves the selected camera along its gizmo axis following the pointer.</summary>
    private void UpdateCameraGizmoDrag(Point viewportPoint, KeyModifiers modifiers)
    {
        CameraGizmoDragState? current = cameraGizmoDrag;
        if (current == null || !transformController.TryViewportToImagePoint(viewportPoint, out Point imagePoint))
            return;

        double deltaX = imagePoint.X - current.LastImagePoint.X;
        double deltaY = imagePoint.Y - current.LastImagePoint.Y;
        double pixelStep = deltaX * current.Hit.ScreenDirectionX + deltaY * current.Hit.ScreenDirectionY;
        double precision = modifiers.HasFlag(KeyModifiers.Shift) ? 0.20 : 1.0;
        current.AccumulatedGesture += pixelStep * precision;
        current.LastImagePoint = imagePoint;

        double worldDistance = current.AccumulatedGesture * current.Hit.WorldUnitsPerPixel;
        if (modifiers.HasFlag(KeyModifiers.Control))
        {
            double increment = Math.Max(0.01, current.Hit.WorldUnitsPerPixel * 10.0);
            worldDistance = Math.Round(worldDistance / increment) * increment;
        }

        Vec3 updatedPosition = current.StartPosition + GizmoAxisVector(current.Hit.Axis) * worldDistance;
        if (!session.PreviewSelectedCameraPosition(updatedPosition))
        {
            cameraGizmoDrag = null;
            statusText.Text = "The selected camera no longer exists.";
            return;
        }

        pathText.Text = "Untitled composition (modified)";
        dialogController.RefreshCameraManager();
        if (renderController.CanRenderContinuously(SelectedRenderer.Kind))
            _ = renderController.RequestRenderAsync(interactive: true);
    }

    /// <summary>Commits the camera gizmo drag and requests a final render.</summary>
    private async Task CommitCameraGizmoDragAsync(Point viewportPoint, KeyModifiers modifiers)
    {
        if (cameraGizmoDrag == null)
            return;

        UpdateCameraGizmoDrag(viewportPoint, modifiers);
        bool changed = session.CommitSelectedCameraMove();
        cameraGizmoDrag = null;
        dialogController.RefreshCameraManager();
        if (changed)
        {
            pathText.Text = "Untitled composition (modified)";
            UpdateHistoryButtons();
            statusText.Text = "Camera position updated.";
        }
        await renderController.RequestRenderAsync(interactive: false);
    }

    /// <summary>Cancels the active camera gizmo drag and restores the camera position.</summary>
    private void CancelCameraGizmoDrag()
    {
        if (cameraGizmoDrag == null)
            return;
        session.CancelSelectedCameraMove();
        cameraGizmoDrag = null;
        dialogController.RefreshCameraManager();
    }

    /// <summary>Returns the unit vector for the given gizmo axis.</summary>
    private static Vec3 GizmoAxisVector(ComposerGizmoAxis axis) => axis switch
    {
        ComposerGizmoAxis.X => new Vec3(1, 0, 0),
        ComposerGizmoAxis.Y => new Vec3(0, 1, 0),
        ComposerGizmoAxis.Z => new Vec3(0, 0, 1),
        _ => Vec3.Zero
    };

    /// <summary>Selects the face under the cursor and opens its extrude and inset menu.</summary>
    private async Task ShowFaceContextMenuAsync(Point viewportPoint)
    {
        if (SelectedSelectionMode != ComposerSelectionMode.Face ||
            !transformController.TryViewportToImagePoint(viewportPoint, out Point imagePoint))
        {
            return;
        }

        int width = renderController.LastRenderWidth;
        int height = renderController.LastRenderHeight;
        CameraDefinition camera = renderController.ViewportCamera;
        double normalizedX = imagePoint.X / Math.Max(1, width);
        double normalizedY = imagePoint.Y / Math.Max(1, height);
        ComposerMeshPickResult? picked = await Task.Run(() => session.PickMeshElement(
            camera,
            normalizedX,
            normalizedY,
            width,
            height,
            ComposerSelectionMode.Face));
        if (picked == null)
            return;

        selectionController.ActiveObjectId = picked.GroupId;
        selectionController.SelectedObjectIds.Clear();
        selectionController.SelectedObjectIds.Add(picked.GroupId);
        selectionController.ClearVirtualTriangleSelection();
        selectionController.RefreshObjectTree(picked.GroupId);
        _ = renderController.RequestRenderAsync(interactive: true);

        MenuItem extrude = new() { Header = "Extrude Face…" };
        MenuItem inset = new() { Header = "Inset Face…" };
        extrude.Click += async (_, _) => await RunFaceOperationAsync(insetOperation: false);
        inset.Click += async (_, _) => await RunFaceOperationAsync(insetOperation: true);
        ContextMenu menu = new()
        {
            ItemsSource = new object[] { extrude, inset }
        };
        bool enabled = session.CanEditSelectedFace(picked.GroupId);
        extrude.IsEnabled = enabled;
        inset.IsEnabled = enabled;
        menu.Open(viewport);
    }

    /// <summary>Prompts for a distance and extrudes or insets the selected face.</summary>
    private async Task RunFaceOperationAsync(bool insetOperation)
    {
        if (selectionController.ActiveObjectId is not int id || !session.CanEditSelectedFace(id))
            return;

        FaceOperationDialog dialog = insetOperation
            ? new FaceOperationDialog(
                "Inset Face",
                "Inset distance (m)",
                0.05,
                allowNegative: false,
                secondaryLabel: "Signed depth (m) — + inward, - outward, 0 planar",
                secondaryDefaultMeters: 0.02,
                allowSecondaryNegative: true,
                allowSecondaryZero: true,
                showInsetProfile: true)
            : new FaceOperationDialog("Extrude Face", "Signed extrusion distance (m) — + outward, - inward", 0.25, allowNegative: true);
        FaceOperationValues? operation = await dialog.ShowForResultAsync(this);
        if (!operation.HasValue)
            return;

        double amount = operation.Value.AmountMeters;
        double recessDepth = operation.Value.SecondaryMeters;
        ComposerInsetProfile insetProfile = operation.Value.InsetProfile;
        await renderController.StopCurrentRenderAsync();
        SetBusy(true, insetOperation ? "Insetting face…" : "Extruding face…");
        try
        {
            bool changed = await Task.Run(() => insetOperation
                ? session.InsetSelectedFace(id, amount, recessDepth, insetProfile)
                : session.ExtrudeSelectedFace(id, amount), lifetimeCancellation.Token);
            if (!changed)
            {
                statusText.Text = "The selected face could not be edited with that amount.";
                return;
            }

            selectionController.ClearVirtualTriangleSelection();
            selectionController.SelectedObjectIds.Clear();
            selectionController.SelectedObjectIds.Add(id);
            selectionController.ActiveObjectId = id;
            pathText.Text = "Untitled composition (modified)";
            selectionController.RefreshObjectTree(id);
            UpdateHistoryButtons();
            string profileLabel = insetProfile == ComposerInsetProfile.Sloped
                ? "sloped Blender-style profile"
                : "square 90° reveal";
            statusText.Text = insetOperation
                ? recessDepth > 1e-9
                    ? $"Inset face by {amount:0.###} m with {recessDepth:0.###} m inward depth ({profileLabel}). The object is now an editable mesh."
                    : recessDepth < -1e-9
                        ? $"Inset face by {amount:0.###} m with {Math.Abs(recessDepth):0.###} m outward depth ({profileLabel}). The object is now an editable mesh."
                        : $"Inset face by {amount:0.###} m (planar; profile has no effect at zero depth). The object is now an editable mesh."
                : amount > 1e-9
                    ? $"Extruded face outward by {amount:0.###} m. The object is now an editable mesh."
                    : $"Extruded face inward by {Math.Abs(amount):0.###} m. The object is now an editable mesh.";
            await renderController.RequestRenderAsync(interactive: false);
        }
        catch (Exception ex)
        {
            statusText.Text = $"Face edit failed: {ex.Message}";
        }
        finally
        {
            SetBusy(false);
        }
    }

    /// <summary>Opens the primitive parameters dialog for the active object.</summary>
    private void OpenPrimitiveParameters()
    {
        if (selectionController.ActiveObjectId is not int id)
            return;

        dialogController.OpenPrimitiveParameters(
            id,
            () => selectionModeBox.SelectedIndex = 0,
            message => statusText.Text = message,
            () => pathText.Text = "Untitled composition (modified)",
            () => _ = renderController.RequestRenderAsync(interactive: true),
            () => _ = renderController.RequestRenderAsync(interactive: false),
            selectionController.LoadInspectorFromSelection,
            UpdateHistoryButtons,
            objectId => selectionController.RefreshObjectTree(objectId));
    }

    /// <summary>Opens the material editor dialog for the active object or the whole multi-selection.</summary>
    private void OpenMaterialEditor()
    {
        if (selectionController.ActiveObjectId is not int id)
            return;

        List<int> targets = new() { id };
        foreach (int selected in selectionController.SelectedObjectIds)
        {
            if (selected != id)
                targets.Add(selected);
        }

        dialogController.OpenMaterialEditor(
            targets,
            () => selectionModeBox.SelectedIndex = 0,
            message => statusText.Text = message,
            () => pathText.Text = "Untitled composition (modified)",
            () => _ = renderController.RequestRenderAsync(interactive: false),
            selectionController.LoadInspectorFromSelection,
            UpdateHistoryButtons,
            objectId => selectionController.RefreshObjectTree(objectId));
    }

    /// <summary>Opens the animation studio window.</summary>
    private void OpenAnimationStudio()
    {
        dialogController.OpenStudioWindow(
            () =>
            {
                pathText.Text = "Untitled composition (modified)";
                UpdateHistoryButtons();
            },
            () => _ = renderController.RequestRenderAsync(interactive: true),
            busy => SetBusy(busy, busy ? "Rendering movie…" : null),
            () => renderController.GetOptions(SelectedRenderer.Kind),
            () => OpenCameraManager(),
            () => OpenMotionScript());
    }

    /// <summary>Opens the camera manager window.</summary>
    private void OpenCameraManager()
    {
        dialogController.OpenCameraManagerWindow(
            () =>
            {
                pathText.Text = "Untitled composition (modified)";
                UpdateHistoryButtons();
            },
            () => _ = renderController.RequestRenderAsync(interactive: true),
            () => renderController.ViewportCamera,
            id => SelectCamera(id, fromViewport: false));
    }

    /// <summary>Opens the motion script editor.</summary>
    private void OpenMotionScript()
    {
        dialogController.OpenMotionScriptWindow(
            () => pathText.Text = "Untitled composition (modified)");
    }

    /// <summary>Handles keyboard shortcuts for history, editing, selection modes, gizmos, and camera navigation.</summary>
    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && renderController.IsMeasuring)
        {
            SetMeasurementMode(false);
            e.Handled = true;
            return;
        }

        if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key == Key.Z)
        {
            _ = UndoAsync();
            e.Handled = true;
            return;
        }
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key == Key.Y)
        {
            _ = RedoAsync();
            e.Handled = true;
            return;
        }
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key == Key.D)
        {
            _ = DuplicateSelectedAsync();
            e.Handled = true;
            return;
        }
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key == Key.G)
        {
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                _ = UngroupSelectedAsync();
            else
                _ = GroupSelectedAsync();
            e.Handled = true;
            return;
        }
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key == Key.S)
        {
            _ = SaveSceneAsync();
            e.Handled = true;
            return;
        }
        if (e.Source is not TextBox)
        {
            if (e.Key == Key.F2)
            {
                _ = RenameSelectedObjectAsync();
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Delete)
            {
                _ = DeleteSelectedAsync();
                e.Handled = true;
                return;
            }
            if (e.Key == Key.F)
            {
                FrameSelected();
                e.Handled = true;
                return;
            }
        }

        if (e.Source is not TextBox && e.KeyModifiers == KeyModifiers.None)
        {
            ComposerSelectionMode? selectionMode = e.Key switch
            {
                Key.D1 or Key.NumPad1 => ComposerSelectionMode.Vertex,
                Key.D2 or Key.NumPad2 => ComposerSelectionMode.Edge,
                Key.D3 or Key.NumPad3 => ComposerSelectionMode.Face,
                Key.D4 or Key.NumPad4 => ComposerSelectionMode.Object,
                _ => null
            };
            if (selectionMode.HasValue)
            {
                SelectSelectionMode(selectionMode.Value);
                e.Handled = true;
                return;
            }

            if (SelectedSelectionMode != ComposerSelectionMode.Object)
            {
                ComposerGizmoAxis? moveAxis = e.Key switch
                {
                    Key.X => ComposerGizmoAxis.X,
                    Key.Y => ComposerGizmoAxis.Y,
                    Key.Z => ComposerGizmoAxis.Z,
                    Key.A => ComposerGizmoAxis.None,
                    _ => null
                };
                if (moveAxis.HasValue)
                {
                    SelectMoveAxisLock(moveAxis.Value);
                    e.Handled = true;
                    return;
                }
            }

            ComposerGizmoMode? mode = e.Key switch
            {
                Key.G => ComposerGizmoMode.Translate,
                Key.R => ComposerGizmoMode.Rotate,
                Key.S => ComposerGizmoMode.Scale,
                _ => null
            };
            if (mode.HasValue)
            {
                SelectGizmoMode(mode.Value);
                e.Handled = true;
                return;
            }
        }

        if (e.Source is TextBox)
            return;

        if (!session.HasRenderableScene)
            return;

        const double keyStep = 18.0;
        bool pan = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        bool changed = true;
        switch (e.Key)
        {
            case Key.Left:
                if (pan) session.Camera.Pan(-keyStep, 0, viewport.Bounds.Height);
                else session.Camera.Orbit(-keyStep, 0);
                break;
            case Key.Right:
                if (pan) session.Camera.Pan(keyStep, 0, viewport.Bounds.Height);
                else session.Camera.Orbit(keyStep, 0);
                break;
            case Key.Up:
                if (pan) session.Camera.Pan(0, -keyStep, viewport.Bounds.Height);
                else session.Camera.Orbit(0, -keyStep);
                break;
            case Key.Down:
                if (pan) session.Camera.Pan(0, keyStep, viewport.Bounds.Height);
                else session.Camera.Orbit(0, keyStep);
                break;
            case Key.Add:
            case Key.OemPlus: session.Camera.Zoom(1); break;
            case Key.Subtract:
            case Key.OemMinus: session.Camera.Zoom(-1); break;
            default: changed = false; break;
        }

        if (changed)
        {
            _ = renderController.RequestRenderAsync(interactive: false);
            e.Handled = true;
        }
    }

    /// <summary>Selects the given selection mode in the selection mode box.</summary>
    private void SelectSelectionMode(ComposerSelectionMode mode)
    {
        int index = Array.FindIndex(selectionModeChoices, choice => choice.Mode == mode);
        if (index >= 0)
            selectionModeBox.SelectedIndex = index;
    }

    /// <summary>Selects the given move axis lock in the move axis box.</summary>
    private void SelectMoveAxisLock(ComposerGizmoAxis axis)
    {
        int index = Array.FindIndex(moveAxisChoices, choice => choice.Axis == axis);
        if (index >= 0)
            moveAxisBox.SelectedIndex = index;
    }

    /// <summary>Selects the given gizmo mode, forcing move mode outside object selection.</summary>
    private void SelectGizmoMode(ComposerGizmoMode mode)
    {
        if (SelectedSelectionMode != ComposerSelectionMode.Object && mode != ComposerGizmoMode.Translate)
        {
            statusText.Text = "Vertex, edge, and face editing currently support move only.";
            mode = ComposerGizmoMode.Translate;
        }

        int index = Array.FindIndex(gizmoModeChoices, choice => choice.Mode == mode);
        if (index >= 0)
            gizmoModeBox.SelectedIndex = index;
    }



    /// <summary>Refreshes the undo and redo buttons from the session history state.</summary>
    private void UpdateHistoryButtons()
    {
        undoButton.IsEnabled = session.CanUndo;
        redoButton.IsEnabled = session.CanRedo;
        undoButton.Content = session.UndoDescription is string undoDescription
            ? $"Undo {undoDescription}"
            : "Undo";
        redoButton.Content = session.RedoDescription is string redoDescription
            ? $"Redo {redoDescription}"
            : "Redo";

        menuController.UpdateHistory(
            undoButton.Content?.ToString() ?? "Undo",
            undoButton.IsEnabled,
            redoButton.Content?.ToString() ?? "Redo",
            redoButton.IsEnabled);
    }


    /// <summary>Enables or disables window controls while a long operation runs.</summary>
    private void SetBusy(bool busy, string? message = null)
    {
        if (busy && renderController.IsMeasuring)
            ClearMeasurement();
        newButton.IsEnabled = !busy;
        openButton.IsEnabled = !busy;
        insertButton.IsEnabled = !busy;
        addPrimitiveButton.IsEnabled = !busy;
        primitiveBox.IsEnabled = !busy;
        saveButton.IsEnabled = !busy;
        exportButton.IsEnabled = !busy;
        rendererBox.IsEnabled = !busy;
        renderSettingsButton.IsEnabled = !busy;
        selectionModeBox.IsEnabled = !busy;
        gizmoModeBox.IsEnabled = !busy && SelectedSelectionMode == ComposerSelectionMode.Object;
        moveAxisBox.IsEnabled = !busy && SelectedSelectionMode != ComposerSelectionMode.Object;
        objectTree.IsEnabled = !busy;
        if (busy)
            parametersButton.IsEnabled = false;
        if (selectionController.ActiveObjectId.HasValue)
            selectionController.SetInspectorEnabled(!busy);
        if (busy)
        {
            undoButton.IsEnabled = false;
            redoButton.IsEnabled = false;
        }
        else
        {
            UpdateHistoryButtons();
        }
        if (!string.IsNullOrWhiteSpace(message))
            statusText.Text = message;
        menuController.SyncEnabledState();
    }

    /// <summary>Shows an operation error in the status bar and writes the full details to diagnostics.</summary>
    private void ReportOperationFailure(string operation, Exception exception)
    {
        string message = $"{operation}: {exception.Message}";
        statusText.Text = message;
        Trace.WriteLine($"{message}{Environment.NewLine}{exception}");
        Console.Error.WriteLine($"{message}{Environment.NewLine}{exception}");
    }

    /// <summary>Stops timers and disposes controllers, the session, and render resources.</summary>
    private void DisposeWindowResources()
    {
        hoverPulseTimer.Stop();
        dialogController.Dispose();
        navigationController.Dispose();
        lifetimeCancellation.Cancel();
        renderController.Dispose();
        session.Dispose();
        lifetimeCancellation.Dispose();
    }

    /// <summary>Creates a toolbar button with the given label.</summary>
    private static Button NewButton(string content) => new() { Content = content, MinHeight = 32 };
    /// <summary>Creates a standard inspector text box.</summary>
    private static TextBox NewTextBox() => new() { MinHeight = 30 };
    /// <summary>Creates a right-aligned numeric text box with the given initial value.</summary>
    private static TextBox NumberBox(string value) => new()
    {
        Text = value,
        TextAlignment = TextAlignment.Right,
        MinWidth = 65
    };

}
