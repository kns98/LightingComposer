// -----------------------------------------------------------------------------
// File: Scene/MotionScript/MotionScriptConverter.cs
// Purpose: Converts hand-keyed motion tracks into an equivalent motion script.
//
// Used once per legacy scene by the convert-motion command. The generated
// script uses smooth default easing so its sampled motion matches the source
// tracks; numbers print with round-trip precision for exactness.
// -----------------------------------------------------------------------------

using System.Globalization;
using System.Text;
using LightingShowcase.Math3D;

namespace LightingShowcase.SceneGraph;

/// <summary>Converts hand-keyed motion tracks into motion script text.</summary>
public static class MotionScriptConverter
{
    /// <summary>Converts the scene's motion tracks into an equivalent script.</summary>
    public static string ConvertTracksToScript(Scene scene, int fps, string name)
    {
        if (scene == null) throw new ArgumentNullException(nameof(scene));
        if (fps < 1) throw new ArgumentOutOfRangeException(nameof(fps), "Fps must be positive.");
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("A script name is required.", nameof(name));

        List<MotionTrack> tracks = scene.MotionTracks
            .Where(track => track.Keys.Count > 0)
            .OrderBy(track => track.ObjectId)
            .ToList();
        if (tracks.Count == 0)
            throw new InvalidOperationException("Scene has no motion keyframes to convert.");

        Dictionary<int, string> aliases = new();
        HashSet<string> used = new(StringComparer.Ordinal);
        foreach (MotionTrack track in tracks)
        {
            SceneObjectGroup? group = scene.GroupById(track.ObjectId);
            if (group == null)
                throw new InvalidOperationException($"Motion track targets missing object id {track.ObjectId}.");
            string alias = SanitizeAlias(group.Name, used);
            used.Add(alias);
            aliases[track.ObjectId] = alias;
        }

        double duration = (tracks.Max(track => track.Keys.Max(key => key.Frame)) + 1.0) / fps;
        StringBuilder text = new();
        text.AppendLine($"# {name}.motion - converted from {tracks.Count} hand-keyed motion track(s).");
        text.AppendLine("# Timing is in seconds; the engine samples at the movie fps.");
        text.AppendLine("# Full language spec: docs/MOTION_SCRIPT.md.");
        text.AppendLine();
        text.AppendLine($"motion \"{name}\" duration {FormatDouble(duration)}s");
        text.AppendLine();
        text.AppendLine("cast");
        foreach (MotionTrack track in tracks)
        {
            SceneObjectGroup group = scene.GroupById(track.ObjectId)!;
            text.AppendLine($"  prop {aliases[track.ObjectId]} \"{Escape(group.Name)}\"");
        }
        text.AppendLine("end");
        text.AppendLine();

        foreach (MotionTrack track in tracks)
        {
            SceneObjectGroup group = scene.GroupById(track.ObjectId)!;
            string alias = aliases[track.ObjectId];
            List<(int Frame, MotionPose Pose)> keys = track.AbsolutePoses();
            EmitChannel(text, "move", alias, keys, group.Position, pose => pose.Position, v => v, fps);
            EmitChannel(text, "rotate", alias, keys, group.Rotation, pose => pose.Rotation, RadiansToDegrees, fps);
            EmitChannel(text, "scale", alias, keys, group.Scale, pose => pose.Scale, v => v, fps);
        }
        return text.ToString();
    }

    private static void EmitChannel(
        StringBuilder text,
        string verb,
        string alias,
        List<(int Frame, MotionPose Pose)> keys,
        Vec3 rest,
        Func<MotionPose, Vec3> select,
        Func<Vec3, Vec3> convert,
        int fps)
    {
        List<(int Frame, Vec3 Value)> series = keys
            .Select(key => (key.Frame, convert(select(key.Pose))))
            .ToList();
        Vec3 restConverted = convert(rest);
        if (series.All(entry => entry.Value.Equals(restConverted)))
            return;
        if (!series[0].Value.Equals(restConverted))
            text.AppendLine($"{verb} {alias} to {FormatVec(series[0].Value)} at 0s");
        for (int i = 1; i < series.Count; i++)
        {
            text.AppendLine($"{verb} {alias} to {FormatVec(series[i].Value)} " +
                $"from {FormatDouble((double)series[i - 1].Frame / fps)}s " +
                $"to {FormatDouble((double)series[i].Frame / fps)}s");
        }
        text.AppendLine();
    }

    private static Vec3 RadiansToDegrees(Vec3 radians) =>
        new(radians.X * 180.0 / Math.PI, radians.Y * 180.0 / Math.PI, radians.Z * 180.0 / Math.PI);

    private static string FormatVec(Vec3 value) =>
        $"({FormatDouble(value.X)},{FormatDouble(value.Y)},{FormatDouble(value.Z)})";

    private static string FormatDouble(double value) =>
        value.ToString("R", CultureInfo.InvariantCulture);

    private static string Escape(string name) =>
        name.Replace("\\", "\\\\").Replace("\"", "\\\"");

    private static string SanitizeAlias(string name, HashSet<string> used)
    {
        StringBuilder alias = new();
        foreach (char c in name)
            alias.Append(char.IsLetterOrDigit(c) || c == '_' ? c : '_');
        if (alias.Length == 0 || char.IsDigit(alias[0]))
            alias.Insert(0, '_');
        string candidate = alias.ToString();
        if (candidate is "end" or "sub" or "call")
            candidate += "_";
        string unique = candidate;
        for (int suffix = 2; used.Contains(unique); suffix++)
            unique = $"{candidate}_{suffix}";
        return unique;
    }
}
