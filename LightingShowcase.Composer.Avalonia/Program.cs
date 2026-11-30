// -----------------------------------------------------------------------------
// File: LightingShowcase.Composer.Avalonia/Program.cs
// Purpose: Application entry point for GUI and headless CLI.
//
// Dispatches render, export, formats, and help commands to the CLI pipeline; otherwise starts the Avalonia desktop UI.
// -----------------------------------------------------------------------------

using Avalonia;
using LightingShowcase.CommandLine;
using LightingShowcase.SceneGraph;

namespace LightingShowcase.Composer;

internal static class Program
{
    internal static string[] StartupArguments { get; private set; } = Array.Empty<string>();

    /// <summary>Dispatches CLI commands or starts the Avalonia desktop UI.</summary>
    [STAThread]
    public static int Main(string[] args)
    {
        if (RenderJobRunner.TryHandleRendererProcessArgument(args, out int infrastructureExitCode))
            return infrastructureExitCode;

        if (args.Length > 0)
        {
            string command = args[0].ToLowerInvariant();
            if (command is "render" or "headless" or "export" or "formats" or "export-formats" or "convert-motion" or "help" or "--help" or "-h")
                return RunCommandLineAsync(args).GetAwaiter().GetResult();

            if (command == "compose")
                args = args.Skip(1).ToArray();
        }

        StartupArguments = args;
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        return 0;
    }

    /// <summary>Builds the Avalonia app with platform detection and optional Wayland support.</summary>
    public static AppBuilder BuildAvaloniaApp()
    {
        AppBuilder builder = AppBuilder.Configure<App>()
            .UsePlatformDetect();

        // Avalonia 12.1 native Wayland is opt-in. Keep Win32/macOS/X11 platform
        // detection unchanged, but use the native Wayland backend when the
        // process is actually running in a Wayland session.
        if (OperatingSystem.IsLinux() &&
            !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")))
        {
            builder = builder.UseWayland();
        }

        return builder.LogToTrace();
    }

    /// <summary>Runs the formats, export, help, or render command from the given arguments.</summary>
    private static async Task<int> RunCommandLineAsync(string[] args)
    {
        using CancellationTokenSource cancellation = new();
        ConsoleCancelEventHandler handler = (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            cancellation.Cancel();
        };
        Console.CancelKeyPress += handler;

        try
        {
            string command = args[0].ToLowerInvariant();
            if (command == "formats")
            {
                foreach (string extension in SupportedSceneFormats.Extensions)
                    Console.WriteLine(extension);
                return 0;
            }

            if (command == "export-formats")
            {
                foreach (SceneExportFormat format in SceneExportFormats.All)
                    Console.WriteLine($"{format.Id}	{format.DisplayName}");
                return 0;
            }

            if (command == "export")
                return RunExport(args.Skip(1).ToArray(), cancellation.Token);

            if (command == "convert-motion")
                return RunConvertMotion(args.Skip(1).ToArray(), cancellation.Token);


            if (command is "help" or "--help" or "-h" ||
                args.Length == 1 ||
                args.Skip(1).Any(argument => argument is "--help" or "-h"))
            {
                return PrintHelp();
            }

            CommandLineArguments values = CommandLineArguments.Parse(args.Skip(1).ToArray());
            RenderRequest request = RenderRequest.FromCommandLine(values);
            RenderJobResult result = await new RenderJobRunner().RunAsync(request, cancellation.Token).ConfigureAwait(false);
            Console.WriteLine(JsonSerializer.Serialize(result, new JsonSerializerOptions(JsonSerializerDefaults.Web)
            {
                WriteIndented = true
            }));
            return 0;
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("Cancelled.");
            return 130;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            if (Environment.GetEnvironmentVariable("LIGHTINGSHOWCASE_VERBOSE_ERRORS") == "1")
                Console.Error.WriteLine(ex);
            return 1;
        }
        finally
        {
            Console.CancelKeyPress -= handler;
            RenderJobRunner.DisposeSharedResources();
        }
    }

    /// <summary>Exports the given scene to a portable package and prints the result as JSON.</summary>
    private static int RunExport(string[] args, CancellationToken cancellationToken)
    {
        CommandLineArguments values = CommandLineArguments.Parse(args);
        values.ValidateKnownOptions(["format", "output-dir"]);
        string scenePath = values.Positionals.FirstOrDefault()
            ?? throw new ArgumentException("The export command requires a scene or model path.");
        string formatId = values.Get("format") ?? "glb";
        string outputDirectory = values.Get("output-dir") ?? Environment.CurrentDirectory;
        SceneExportFormat format = SceneExportFormats.Find(formatId);

        using ComposerSceneSession session = new();
        session.Load(scenePath, cancellationToken);
        SceneExportPackageResult result = session.ExportPackage(outputDirectory, format, cancellationToken);
        Console.WriteLine(JsonSerializer.Serialize(result, new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            WriteIndented = true
        }));
        return 0;
    }

    /// <summary>Converts hand-keyed tracks to an embedded motion script in place.</summary>
    private static int RunConvertMotion(string[] args, CancellationToken cancellationToken)
    {
        CommandLineArguments values = CommandLineArguments.Parse(args);
        values.ValidateKnownOptions([]);
        string scenePath = values.Positionals.FirstOrDefault()
            ?? throw new ArgumentException("The convert-motion command requires a scene path.");

        using ComposerSceneSession session = new();
        session.Load(scenePath, cancellationToken);
        if (!string.IsNullOrWhiteSpace(session.GetMotionScript()))
            throw new InvalidOperationException("Scene already contains a motion script; clear it in Render → Motion script… before converting.");
        if (session.GetStudioState().Tracks.Count == 0)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { scene = scenePath, converted = false, reason = "no motion tracks" },
                new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));
            return 0;
        }

        string name = Path.GetFileNameWithoutExtension(scenePath);
        string script = session.WithScene(
            scene => MotionScriptConverter.ConvertTracksToScript(scene, scene.MovieSettings.Fps, name),
            cancellationToken);
        (int tracks, int keys, _) = session.ApplyMotionScript(script);
        string scriptPath = Path.ChangeExtension(scenePath, ".motion");
        File.WriteAllText(scriptPath, script);
        session.WithScene(scene =>
        {
            BinarySceneFile.Save(scene, scenePath);
            return 0;
        }, cancellationToken);
        Console.WriteLine(JsonSerializer.Serialize(new { scene = scenePath, script = scriptPath, converted = true, tracks, keys },
            new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));
        return 0;
    }

    /// <summary>Prints CLI usage and returns a success exit code.</summary>
    private static int PrintHelp()
    {
        Console.WriteLine("""
LightingShowcase Avalonia Composer

GUI:
  LightingShowcase.Composer
  LightingShowcase.Composer compose [scene-or-model]
  LightingShowcase.Composer [scene-or-model]

Headless render:
  LightingShowcase.Composer render <scene> [options]
  LightingShowcase.Composer headless <scene> [options]

Common render options:
  --output <path>
  --renderer raster|raster-vulkan|vulkan|cpu
  --width <pixels> --height <pixels>
  --samples <count> --bounces <count>
  --fov <degrees> --exposure <value>
  --zoom <factor> (0.2-10, tighter auto-framing)
  --light "kind=point;position=3,4,-2;color=1,1,1;intensity=5" (repeatable, replaces scene lights)
  --frames <count> --fps <rate> (360-degree turntable GIF, any backend)
  --timeline (render the saved Animation Studio timeline: PNG sequence + GIF, .lscene only)
  --view auto|front|left|right|top (named auto-framing angle)
  --variant <name> (glTF material variant)

Portable export package:
  LightingShowcase.Composer export <scene> --format <id> --output-dir <folder>
  LightingShowcase.Composer export-formats

Motion script conversion:
  LightingShowcase.Composer convert-motion <scene.lscene>
  (converts hand-keyed tracks to an embedded script plus a .motion sidecar, in place)

Other:
  LightingShowcase.Composer formats
""");
        return 0;
    }
}
