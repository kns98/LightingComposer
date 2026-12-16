// -----------------------------------------------------------------------------
// File: LightingShowcase.Composer.Avalonia/MotionScriptWindow.cs
// Purpose: Modeless editor for the embedded typed motion script.
//
// Keyframes edited here drive the Animation Studio timeline: Apply parses the
// script and expands it into motion tracks at the movie frame rate. Edits apply
// immediately without undo steps and mark the document modified.
// -----------------------------------------------------------------------------
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using LightingShowcase.SceneGraph;

namespace LightingShowcase.Composer;

internal sealed class MotionScriptWindow : Window
{
    private readonly ComposerSceneSession session;
    private readonly Action markModified;
    private readonly TextBox scriptBox;
    private readonly TextBlock statusText;
    private string loadedText;

    /// <summary>Creates a modeless motion script editor bound to the session.</summary>
    public MotionScriptWindow(
        ComposerSceneSession session,
        Action markModified,
        Action onClosed)
    {
        this.session = session ?? throw new ArgumentNullException(nameof(session));
        this.markModified = markModified ?? (() => { });
        ArgumentNullException.ThrowIfNull(onClosed);

        Title = "Motion Script";
        Width = 780;
        Height = 680;
        MinWidth = 480;
        MinHeight = 420;
        CanResize = true;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        scriptBox = new TextBox
        {
            AcceptsReturn = true,
            AcceptsTab = true,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = new FontFamily("Cascadia Code,Consolas,Menlo,monospace"),
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        ScrollViewer.SetVerticalScrollBarVisibility(scriptBox, Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(scriptBox, Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
        statusText = new TextBlock { TextWrapping = TextWrapping.Wrap, Opacity = 0.85, FontSize = 12 };

        Content = BuildContent();
        scriptBox.Text = session.GetMotionScript();
        loadedText = scriptBox.Text;
        UpdateStatus();
        Activated += (_, _) =>
        {
            if (scriptBox.Text == loadedText)
            {
                scriptBox.Text = session.GetMotionScript();
                loadedText = scriptBox.Text;
                UpdateStatus();
            }
        };
        Closed += (_, _) => onClosed();
    }

    /// <summary>Builds the editor content with its script box and actions.</summary>
    private Control BuildContent()
    {
        DockPanel dock = new() { LastChildFill = true };

        StackPanel header = new() { Spacing = 8, Margin = new Thickness(0, 0, 0, 8) };
        header.Children.Add(new TextBlock
        {
            Text = "Motion Script",
            FontSize = 20,
            FontWeight = FontWeight.SemiBold
        });
        header.Children.Add(new TextBlock
        {
            Text = "Typed subroutines (move/rotate/scale) expanded into motion tracks at the movie frame rate. Apply replaces every track; Clear drops the script and keeps the current tracks.",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.78
        });
        DockPanel.SetDock(header, Dock.Top);
        dock.Children.Add(header);

        StackPanel footer = new() { Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };
        Grid buttonRow = new() { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto"), ColumnSpacing = 8 };
        Button apply = NewButton("Apply");
        apply.Click += (_, _) => ApplyScript();
        buttonRow.Children.Add(apply);
        Button clear = NewButton("Clear");
        clear.Click += (_, _) => ClearScript();
        buttonRow.Children.Add(clear);
        Grid.SetColumn(clear, 1);
        Button close = NewButton("Close");
        close.Click += (_, _) => Close();
        buttonRow.Children.Add(close);
        Grid.SetColumn(close, 3);
        footer.Children.Add(buttonRow);
        footer.Children.Add(statusText);
        DockPanel.SetDock(footer, Dock.Bottom);
        dock.Children.Add(footer);

        dock.Children.Add(scriptBox);
        return new Border { Padding = new Thickness(16), Child = dock };
    }

    /// <summary>Creates a button with the given text.</summary>
    private static Button NewButton(string text) => new()
    {
        Content = text,
        Padding = new Thickness(10, 6),
        MinWidth = 78
    };

    /// <summary>Parses and expands the script text into motion tracks.</summary>
    private void ApplyScript()
    {
        try
        {
            (int tracks, int keys, _) = session.ApplyMotionScript(scriptBox.Text ?? string.Empty);
            loadedText = scriptBox.Text ?? string.Empty;
            markModified();
            ShowStatus($"Applied: {tracks} tracks, {keys:N0} keys.", failed: false);
        }
        catch (MotionScriptException ex)
        {
            ShowStatus(ex.Message, failed: true);
        }
    }

    /// <summary>Clears the script, keeping the current tracks.</summary>
    private void ClearScript()
    {
        try
        {
            (int tracks, _, _) = session.ApplyMotionScript(string.Empty);
            scriptBox.Text = string.Empty;
            loadedText = string.Empty;
            markModified();
            ShowStatus($"Script cleared; {tracks} tracks kept.", failed: false);
        }
        catch (MotionScriptException ex)
        {
            ShowStatus(ex.Message, failed: true);
        }
    }

    /// <summary>Refreshes the status line from the current scene state.</summary>
    private void UpdateStatus()
    {
        if (string.IsNullOrWhiteSpace(scriptBox.Text))
            ShowStatus("No script embedded.", failed: false);
        else
            ShowStatus("Script loaded from the scene; Apply re-expands it.", failed: false);
    }

    /// <summary>Shows the given status message, red on failure.</summary>
    private void ShowStatus(string message, bool failed)
    {
        statusText.Text = message;
        statusText.Foreground = failed ? Brushes.IndianRed : Brushes.ForestGreen;
    }
}
