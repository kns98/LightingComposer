// -----------------------------------------------------------------------------
// File: Scene/MotionScript/MotionScriptPoseTrack.cs
// Purpose: Rig pose keys with motion-script comment round-tripping.
//
// The rig animate UI writes one `# @pose` marker per key time above the flat
// statements that end there. Markers carry the human key name; anchors carry
// the values, so keys survive even when markers are edited away.
// -----------------------------------------------------------------------------
using System.Globalization;
using System.Text;
using LightingShowcase.Math3D;

namespace LightingShowcase.SceneGraph;

/// <summary>Shared quote-aware parsing for `# @...` comment markers.</summary>
internal static class PoseMarkerTokens
{
    /// <summary>Splits a marker body on whitespace outside double quotes.</summary>
    public static IReadOnlyList<string> Split(string rest)
    {
        List<string> tokens = new();
        StringBuilder current = new();
        bool quoted = false;
        for (int i = 0; i < rest.Length; i++)
        {
            char c = rest[i];
            if (c == '\\' && quoted && i + 1 < rest.Length && (rest[i + 1] == '"' || rest[i + 1] == '\\'))
            {
                current.Append(c);
                current.Append(rest[i + 1]);
                i++;
            }
            else if (c == '"')
            {
                quoted = !quoted;
                current.Append(c);
            }
            else if (char.IsWhiteSpace(c) && !quoted)
            {
                if (current.Length > 0)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                }
            }
            else
            {
                current.Append(c);
            }
        }
        if (current.Length > 0)
            tokens.Add(current.ToString());
        return tokens;
    }

    /// <summary>Reads a double token value, tolerating a trailing 's'.</summary>
    public static double? ReadNumber(string token)
    {
        string value = token.TrimEnd('s', 'S');
        return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds) &&
            double.IsFinite(seconds)
            ? seconds
            : null;
    }

    /// <summary>Unescapes a double-quoted token value, or null when unterminated.</summary>
    public static string? ReadQuoted(string token)
    {
        if (token.Length < 2 || !token.StartsWith("\"", StringComparison.Ordinal) || !token.EndsWith("\"", StringComparison.Ordinal))
            return null;
        StringBuilder value = new();
        for (int i = 1; i < token.Length - 1; i++)
        {
            char c = token[i];
            if (c == '\\' && i + 1 < token.Length - 1 && (token[i + 1] == '"' || token[i + 1] == '\\'))
            {
                value.Append(token[i + 1]);
                i++;
            }
            else
            {
                value.Append(c);
            }
        }
        return value.ToString();
    }
}

/// <summary>One `# @pose` comment marker: a key time with an optional name.</summary>
public sealed record PoseMarker(double TimeSeconds, string? Name)
{
    /// <summary>Reads every well-formed pose marker in file order.</summary>
    public static IReadOnlyList<PoseMarker> ReadAll(string text)
    {
        List<PoseMarker> markers = new();
        if (string.IsNullOrEmpty(text))
            return markers;
        foreach (string rawLine in text.Split('\n'))
        {
            string line = rawLine.Trim();
            if (!line.StartsWith("#", StringComparison.Ordinal))
                continue;
            string rest = line.Substring(1).TrimStart();
            if (!rest.StartsWith("@pose", StringComparison.Ordinal))
                continue;
            rest = rest.Substring("@pose".Length);
            if (rest.Length > 0 && !char.IsWhiteSpace(rest[0]))
                continue;
            double? time = null;
            string? name = null;
            foreach (string token in PoseMarkerTokens.Split(rest))
            {
                if (token.StartsWith("t=", StringComparison.Ordinal))
                    time = PoseMarkerTokens.ReadNumber(token.Substring("t=".Length));
                else if (token.StartsWith("name=", StringComparison.Ordinal))
                    name = PoseMarkerTokens.ReadQuoted(token.Substring("name=".Length));
            }
            if (!time.HasValue || time.Value < 0.0)
                continue;
            markers.Add(new PoseMarker(time.Value, string.IsNullOrWhiteSpace(name) ? null : name));
        }
        return markers;
    }

    /// <summary>Emits one marker line for the given time and optional name.</summary>
    public static string Emit(double timeSeconds, string? name)
    {
        string marker = $"# @pose t={timeSeconds.ToString("R", CultureInfo.InvariantCulture)}";
        if (!string.IsNullOrWhiteSpace(name))
            marker += $" name=\"{name.Replace("\\", "\\\\").Replace("\"", "\\\"")}\"";
        return marker;
    }

}

/// <summary>One named action range annotating the timeline.</summary>
public sealed record PoseAction(string Name, double FromSeconds, double ToSeconds)
{
    private const double TimeEpsilon = 1e-9;

    /// <summary>Reads every well-formed action marker, skipping malformed ones.</summary>
    public static IReadOnlyList<PoseAction> ReadAll(string text)
    {
        List<PoseAction> actions = new();
        if (string.IsNullOrEmpty(text))
            return actions;
        foreach (string rawLine in text.Split('\n'))
        {
            string line = rawLine.Trim();
            if (!line.StartsWith("#", StringComparison.Ordinal))
                continue;
            string rest = line.Substring(1).TrimStart();
            if (!rest.StartsWith("@action", StringComparison.Ordinal))
                continue;
            rest = rest.Substring("@action".Length);
            if (rest.Length > 0 && !char.IsWhiteSpace(rest[0]))
                continue;
            string? name = null;
            double? from = null;
            double? to = null;
            foreach (string token in PoseMarkerTokens.Split(rest))
            {
                if (token.StartsWith("name=", StringComparison.Ordinal))
                    name = PoseMarkerTokens.ReadQuoted(token.Substring("name=".Length));
                else if (token.StartsWith("from=", StringComparison.Ordinal))
                    from = PoseMarkerTokens.ReadNumber(token.Substring("from=".Length));
                else if (token.StartsWith("to=", StringComparison.Ordinal))
                    to = PoseMarkerTokens.ReadNumber(token.Substring("to=".Length));
            }
            if (string.IsNullOrWhiteSpace(name) || !from.HasValue || !to.HasValue)
                continue;
            if (from.Value < 0.0 || to.Value <= from.Value)
                continue;
            actions.Add(new PoseAction(name, from.Value, to.Value));
        }
        return actions;
    }

    /// <summary>Emits one action marker line.</summary>
    public static string Emit(string name, double fromSeconds, double toSeconds) =>
        $"# @action name=\"{name.Replace("\\", "\\\\").Replace("\"", "\\\"")}\" " +
        $"from={fromSeconds.ToString("R", CultureInfo.InvariantCulture)} " +
        $"to={toSeconds.ToString("R", CultureInfo.InvariantCulture)}";

    /// <summary>Returns the first action containing the given time, if any.</summary>
    public static PoseAction? Find(IReadOnlyList<PoseAction> actions, double timeSeconds)
    {
        if (actions == null) throw new ArgumentNullException(nameof(actions));
        foreach (PoseAction action in actions)
        {
            if (timeSeconds + TimeEpsilon >= action.FromSeconds && timeSeconds - TimeEpsilon <= action.ToSeconds)
                return action;
        }
        return null;
    }

}

/// <summary>One joint's anchors at one key time, in engine units.</summary>
public sealed record RigJointKey(Vec3? Position, Vec3? RotationRadians);

/// <summary>One named pose key: joint values by joint path.</summary>
public sealed record RigPoseKey(double TimeSeconds, string? Name, IReadOnlyDictionary<string, RigJointKey> Joints);

/// <summary>Editable pose track for one rig, read back from flat script text.</summary>
public sealed record RigPoseTrack(string Alias, string SceneName, double DurationSeconds, IReadOnlyList<RigPoseKey> Keys)
{
    private const double TimeEpsilon = 1e-9;

    /// <summary>
    /// Reads the pose track for one rig root. Syntax errors and non-flat
    /// scripts return false with a reason; an empty script reads as empty.
    /// </summary>
    public static bool TryRead(Scene scene, string text, string rigRootName, out RigPoseTrack? track, out string error)
    {
        if (scene == null) throw new ArgumentNullException(nameof(scene));
        track = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            track = new RigPoseTrack(string.Empty, rigRootName, 0.0, Array.Empty<RigPoseKey>());
            error = string.Empty;
            return true;
        }
        MotionScriptProgram program;
        try
        {
            program = MotionScriptParser.Parse(text);
        }
        catch (MotionScriptException ex)
        {
            error = ex.Message;
            return false;
        }
        if (!MotionScriptManual.IsFlat(program, out string? flatReason))
        {
            error = (flatReason ?? "The script is not flat.") + " Flatten the script first.";
            return false;
        }
        ManualFlatScript flat;
        try
        {
            flat = MotionScriptManual.ReadFlat(scene, text);
        }
        catch (MotionScriptException ex)
        {
            error = ex.Message;
            return false;
        }
        ManualCastEntry? cast = flat.Cast.FirstOrDefault(entry => entry.IsRig && entry.SceneName == rigRootName);
        if (cast == null)
        {
            error = flat.Cast.Any(entry => entry.SceneName == rigRootName)
                ? $"'{rigRootName}' is driven as plain props; Flatten to bind it as a rig."
                : $"The script has no rig cast for '{rigRootName}'.";
            return false;
        }
        List<ManualTargetKeys> targets = flat.Targets.Where(target => target.Alias == cast.Alias).ToList();
        List<double> times = targets
            .SelectMany(static target => target.Position.Select(static a => a.TimeSeconds)
                .Concat(target.RotationRadians.Select(static a => a.TimeSeconds))
                .Concat(target.Scale.Select(static a => a.TimeSeconds)))
            .OrderBy(static time => time)
            .ToList();
        List<RigPoseKey> keys = new();
        foreach (double time in times)
        {
            if (keys.Count > 0 && Math.Abs(keys[^1].TimeSeconds - time) <= TimeEpsilon)
                continue;
            Dictionary<string, RigJointKey> joints = new(StringComparer.Ordinal);
            foreach (ManualTargetKeys target in targets)
            {
                if (target.JointPath == null)
                    continue;
                joints[target.JointPath] = new RigJointKey(
                    At(target.Position, time),
                    At(target.RotationRadians, time));
            }
            keys.Add(new RigPoseKey(time, MotionScriptManual.KeyNameFor(flat, time), joints));
        }
        track = new RigPoseTrack(cast.Alias, cast.SceneName, flat.DurationSeconds, keys);
        error = string.Empty;
        return true;
    }

    private static Vec3? At(List<ManualAnchor> anchors, double time)
    {
        foreach (ManualAnchor anchor in anchors)
        {
            if (Math.Abs(anchor.TimeSeconds - time) <= TimeEpsilon)
                return anchor.Value;
        }
        return null;
    }
}
