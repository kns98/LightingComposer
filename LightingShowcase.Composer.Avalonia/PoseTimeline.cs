// -----------------------------------------------------------------------------
// File: LightingShowcase.Composer.Avalonia/PoseTimeline.cs
// Purpose: Shared key timeline: ticks, keys, actions, playhead, range handles.
//
// Clickable, draggable strip used by the rig animate window and the action
// dialog. Decorations stay hit-test invisible so input lands on the canvas.
// -----------------------------------------------------------------------------
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using LightingShowcase.SceneGraph;
using CanvasPath = Avalonia.Controls.Shapes.Path;
using ShapeLine = Avalonia.Controls.Shapes.Line;
using ShapeRectangle = Avalonia.Controls.Shapes.Rectangle;

namespace LightingShowcase.Composer;

/// <summary>Clickable key timeline with second ticks, a playhead, and range handles.</summary>
internal sealed class PoseTimeline : Canvas
{
    private static readonly IBrush TrackBrush = new SolidColorBrush(Color.FromArgb(255, 42, 42, 46));
    private static readonly IBrush TrackStroke = new SolidColorBrush(Color.FromArgb(255, 90, 90, 96));
    private static readonly IBrush TickBrush = new SolidColorBrush(Color.FromArgb(255, 120, 120, 128));
    private static readonly IBrush LabelBrush = new SolidColorBrush(Color.FromArgb(255, 150, 150, 158));
    private static readonly IBrush KeyBrush = new SolidColorBrush(Color.FromArgb(255, 255, 125, 40));
    private static readonly IBrush ActionBrush = new SolidColorBrush(Color.FromArgb(72, 70, 180, 220));
    private static readonly IBrush ActionLabelBrush = new SolidColorBrush(Color.FromArgb(255, 170, 220, 245));
    private static readonly IBrush RangeBrush = new SolidColorBrush(Color.FromArgb(255, 70, 180, 220));
    private static readonly IBrush RangeLineBrush = new SolidColorBrush(Color.FromArgb(110, 70, 180, 220));

    private static readonly Cursor HandCursor = new(StandardCursorType.Hand);
    private static readonly Cursor ResizeCursor = new(StandardCursorType.SizeWestEast);

    private const double Pad = 10.0;
    private const double HandleGrab = 9.0;

    private double durationSeconds = 2.0;
    private int fps = 12;
    private double playheadSeconds;
    private IReadOnlyList<double> keyTimes = Array.Empty<double>();
    private IReadOnlyList<PoseAction> actions = Array.Empty<PoseAction>();
    private double rangeStartSeconds;
    private double rangeEndSeconds = 1.0;
    private bool draggingRange;
    private bool draggingRangeStart;

    public double DurationSeconds
    {
        get => durationSeconds;
        set { durationSeconds = value; Rebuild(); }
    }

    public int Fps
    {
        get => fps;
        set { fps = value; Rebuild(); }
    }

    public double PlayheadSeconds
    {
        get => playheadSeconds;
        set { playheadSeconds = value; Rebuild(); }
    }

    public IReadOnlyList<double> KeyTimes
    {
        get => keyTimes;
        set { keyTimes = value; Rebuild(); }
    }

    public IReadOnlyList<PoseAction> Actions
    {
        get => actions;
        set { actions = value; Rebuild(); }
    }

    public double RangeStartSeconds
    {
        get => rangeStartSeconds;
        set { rangeStartSeconds = value; Rebuild(); }
    }

    public double RangeEndSeconds
    {
        get => rangeEndSeconds;
        set { rangeEndSeconds = value; Rebuild(); }
    }

    public event Action<double>? Scrubbed;
    public event Action<double, double>? RangeChanged;

    public PoseTimeline()
    {
        Height = 64;
        MinWidth = 200;
        HorizontalAlignment = HorizontalAlignment.Stretch;
        Background = Brushes.Transparent;
        Cursor = HandCursor;
        SizeChanged += (_, _) => Rebuild();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Rebuild();
    }

    /// <summary>Rebuilds ticks, key diamonds, and the playhead shapes.</summary>
    private void Rebuild()
    {
        Children.Clear();
        double width = Bounds.Width;
        if (width <= 0)
            return;
        double span = Math.Max(width - 2 * Pad, 1.0);
        double duration = Math.Max(durationSeconds, 1e-9);
        double X(double time) => Pad + Math.Clamp(time / duration, 0.0, 1.0) * span;

        // Decorations stay hit-test invisible so every press lands on this
        // canvas directly instead of routing through child shapes.
        void Add(Control child)
        {
            child.IsHitTestVisible = false;
            Children.Add(child);
        }

        ShapeRectangle track = new()
        {
            Width = span,
            Height = 14,
            Fill = TrackBrush,
            Stroke = TrackStroke,
            StrokeThickness = 1.0,
            RadiusX = 3.0,
            RadiusY = 3.0
        };
        SetLeft(track, Pad);
        SetTop(track, 22);
        Add(track);
        foreach (PoseAction action in actions)
        {
            double fromX = X(action.FromSeconds);
            double toX = X(action.ToSeconds);
            if (toX <= Pad || fromX >= Pad + span)
                continue;
            ShapeRectangle band = new()
            {
                Width = Math.Max(2.0, toX - fromX),
                Height = 14,
                Fill = ActionBrush
            };
            SetLeft(band, Math.Max(Pad, fromX));
            SetTop(band, 22);
            Add(band);
            if (toX - fromX > 34)
            {
                TextBlock actionLabel = new() { Text = action.Name, FontSize = 9, Foreground = ActionLabelBrush };
                SetLeft(actionLabel, Math.Max(Pad, fromX) + 3);
                SetTop(actionLabel, 23);
                Add(actionLabel);
            }
        }
        int wholeSeconds = (int)Math.Floor(duration);
        for (int second = 0; second <= wholeSeconds; second++)
        {
            double x = X(second);
            Add(new ShapeLine
            {
                StartPoint = new Point(x, 22),
                EndPoint = new Point(x, 36),
                Stroke = TickBrush,
                StrokeThickness = 1.0
            });
            TextBlock label = new() { Text = $"{second}s", FontSize = 10, Foreground = LabelBrush };
            SetLeft(label, x + 3);
            SetTop(label, 40);
            Add(label);
        }
        foreach (double key in keyTimes)
            Add(Diamond(X(key), 10.0, 5.0));
        double head = X(playheadSeconds);
        Add(new ShapeLine
        {
            StartPoint = new Point(head, 2),
            EndPoint = new Point(head, 56),
            Stroke = Brushes.White,
            StrokeThickness = 2.0
        });
        ShapeRectangle handle = new() { Width = 8, Height = 5, Fill = Brushes.White };
        SetLeft(handle, head - 4);
        SetTop(handle, 0);
        Add(handle);
        double rangeFromX = X(rangeStartSeconds);
        double rangeToX = X(rangeEndSeconds);
        Add(new ShapeLine
        {
            StartPoint = new Point(rangeFromX, 0),
            EndPoint = new Point(rangeFromX, 56),
            Stroke = RangeLineBrush,
            StrokeThickness = 1.0
        });
        Add(new ShapeLine
        {
            StartPoint = new Point(rangeToX, 0),
            EndPoint = new Point(rangeToX, 56),
            Stroke = RangeLineBrush,
            StrokeThickness = 1.0
        });
        Add(RangeTriangle(rangeFromX, pointsRight: true));
        Add(RangeTriangle(rangeToX, pointsRight: false));
    }

    private static CanvasPath RangeTriangle(double x, bool pointsRight)
    {
        double tip = pointsRight ? x + 7 : x - 7;
        StreamGeometry triangle = new();
        using (StreamGeometryContext figure = triangle.Open())
        {
            figure.BeginFigure(new Point(x, 1), true);
            figure.LineTo(new Point(tip, 5.5));
            figure.LineTo(new Point(x, 10));
            figure.EndFigure(true);
        }
        return new CanvasPath { Data = triangle, Fill = RangeBrush };
    }

    private static CanvasPath Diamond(double x, double y, double radius)
    {
        StreamGeometry diamond = new();
        using (StreamGeometryContext figure = diamond.Open())
        {
            figure.BeginFigure(new Point(x, y - radius), true);
            figure.LineTo(new Point(x + radius, y));
            figure.LineTo(new Point(x, y + radius));
            figure.LineTo(new Point(x - radius, y));
            figure.EndFigure(true);
        }
        return new CanvasPath { Data = diamond, Fill = KeyBrush };
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        e.Pointer.Capture(this);
        Point position = e.GetPosition(this);
        if (HitRangeHandle(position.X, position.Y, out bool isStart))
        {
            draggingRange = true;
            draggingRangeStart = isStart;
            DragRangeTo(position.X);
        }
        else
        {
            ScrubTo(position.X);
        }
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        Point position = e.GetPosition(this);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            // Defensive: a missed release must never wedge the gesture.
            draggingRange = false;
            if (e.Pointer.Captured == this)
                e.Pointer.Capture(null);
            Cursor = HitRangeHandle(position.X, position.Y, out _)
                ? ResizeCursor
                : HandCursor;
            return;
        }
        if (e.Pointer.Captured == this)
        {
            if (draggingRange)
                DragRangeTo(position.X);
            else
                ScrubTo(position.X);
            e.Handled = true;
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        draggingRange = false;
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        draggingRange = false;
        e.Handled = true;
    }

    private bool HitRangeHandle(double x, double y, out bool isStart)
    {
        isStart = true;
        if (y > 24)
            return false;
        double span = Math.Max(Bounds.Width - 2 * Pad, 1.0);
        double duration = Math.Max(durationSeconds, 1e-9);
        double fromX = Pad + Math.Clamp(rangeStartSeconds / duration, 0.0, 1.0) * span;
        double toX = Pad + Math.Clamp(rangeEndSeconds / duration, 0.0, 1.0) * span;
        bool nearFrom = Math.Abs(x - fromX) <= HandleGrab;
        bool nearTo = Math.Abs(x - toX) <= HandleGrab;
        if (!nearFrom && !nearTo)
            return false;
        isStart = nearFrom && (!nearTo || x <= (fromX + toX) / 2.0);
        return true;
    }

    private void DragRangeTo(double x)
    {
        double span = Math.Max(Bounds.Width - 2 * Pad, 1.0);
        double duration = Math.Max(durationSeconds, 0.0);
        double time = Math.Clamp((x - Pad) / span, 0.0, 1.0) * duration;
        double snapped = Math.Clamp(Math.Round(time * fps) / fps, 0.0, duration);
        if (draggingRangeStart)
            rangeStartSeconds = Math.Min(snapped, rangeEndSeconds);
        else
            rangeEndSeconds = Math.Max(snapped, rangeStartSeconds);
        Rebuild();
        RangeChanged?.Invoke(rangeStartSeconds, rangeEndSeconds);
    }

    private void ScrubTo(double x)
    {
        double span = Math.Max(Bounds.Width - 2 * Pad, 1.0);
        double time = Math.Clamp((x - Pad) / span, 0.0, 1.0) * Math.Max(DurationSeconds, 0.0);
        double snapped = Math.Round(time * Fps) / Fps;
        Scrubbed?.Invoke(Math.Clamp(snapped, 0.0, Math.Max(DurationSeconds, 0.0)));
    }
}
