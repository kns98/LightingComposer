// -----------------------------------------------------------------------------
// File: Scene/MotionScript/MotionScriptModel.cs
// Purpose: AST model for the typed motion script language.
//
// Motion scripts author object motion as reusable, parameterized subroutines
// built from move/rotate/scale primitives. The parser produces this model;
// the expander samples it into MotionTrack keys. See docs/MOTION_SCRIPT.md.
// -----------------------------------------------------------------------------

using LightingShowcase.Math3D;

namespace LightingShowcase.SceneGraph;

/// <summary>Value types of the motion script language.</summary>
public enum MotionScriptType
{
    Time,
    Angle,
    Dist,
    Num,
    Pos,
    Rot,
    Scl,
    Rig,
    Prop,
    Joint
}

/// <summary>Primitive verbs of the motion script language.</summary>
public enum MotionPrimitiveKind
{
    Move,
    Rotate,
    Scale
}

/// <summary>Relative delta (ramps and holds, or returns with back) or absolute anchor (stays).</summary>
public enum MotionMoveMode
{
    To,
    By
}

/// <summary>Parse or expansion failure carrying a script line number.</summary>
public sealed class MotionScriptException : Exception
{
    public int Line { get; }

    public MotionScriptException(int line, string message)
        : base(line > 0 ? $"Line {line}: {message}" : message)
    {
        Line = line;
    }
}

/// <summary>One parsed motion script: cast, subroutines, and top-level statements.</summary>
public sealed record MotionScriptProgram(
    string Name,
    double DurationSeconds,
    IReadOnlyList<MotionScriptCastEntry> Cast,
    IReadOnlyList<MotionScriptSub> Subs,
    IReadOnlyList<MotionScriptStatement> Body);

/// <summary>Cast entry binding an alias to a scene group name.</summary>
public sealed record MotionScriptCastEntry(bool IsRig, string Alias, string SceneName, int Line);

/// <summary>Reusable parameterized subroutine.</summary>
public sealed record MotionScriptSub(string Name, IReadOnlyList<MotionScriptParam> Params, IReadOnlyList<MotionScriptStatement> Body, int Line);

/// <summary>Typed subroutine parameter with an optional literal default.</summary>
public sealed record MotionScriptParam(string Name, MotionScriptType Type, MotionScriptValue? Default, int Line);

/// <summary>Base type of statements: primitives and sub calls.</summary>
public abstract record MotionScriptStatement(int Line);

/// <summary>One move/rotate/scale primitive statement.</summary>
public sealed record MotionPrimitiveStatement(
    MotionPrimitiveKind Kind,
    MotionScriptTarget Target,
    MotionMoveMode Mode,
    MotionScriptValue Value,
    MotionScriptWindow Window,
    bool Linear,
    bool Back,
    int Line) : MotionScriptStatement(Line);

/// <summary>One sub invocation with positional and named arguments.</summary>
public sealed record MotionCallStatement(
    string Sub,
    IReadOnlyList<MotionScriptValue> Positional,
    IReadOnlyList<KeyValuePair<string, MotionScriptValue>> Named,
    int Line) : MotionScriptStatement(Line);

/// <summary>Dotted target path such as ball or passer.near.thigh.</summary>
public sealed record MotionScriptTarget(IReadOnlyList<string> Path, int Line)
{
    public override string ToString() => string.Join(".", Path);
}

/// <summary>Time window of a primitive: a range or an instant snap.</summary>
public sealed record MotionScriptWindow(MotionScriptValue Start, MotionScriptValue? End, int Line)
{
    public bool IsSnap => End == null;
}

/// <summary>Base type of typed script values.</summary>
public abstract record MotionScriptValue(MotionScriptType Type, int Line);

/// <summary>Timestamp in seconds.</summary>
public sealed record MotionTimeValue(double Seconds, int Line) : MotionScriptValue(MotionScriptType.Time, Line);

/// <summary>Rotation amount in radians (source unit is always degrees).</summary>
public sealed record MotionAngleValue(double Radians, int Line) : MotionScriptValue(MotionScriptType.Angle, Line);

/// <summary>Scene-unit distance.</summary>
public sealed record MotionDistValue(double Value, int Line) : MotionScriptValue(MotionScriptType.Dist, Line);

/// <summary>Unitless scalar.</summary>
public sealed record MotionNumValue(double Value, int Line) : MotionScriptValue(MotionScriptType.Num, Line);

/// <summary>Triple of scalar components forming a pos, rot, or scl value.</summary>
public sealed record MotionTupleValue(
    MotionScriptType TupleType,
    MotionScriptValue X,
    MotionScriptValue Y,
    MotionScriptValue Z,
    int Line) : MotionScriptValue(TupleType, Line);

/// <summary>Reference to a subroutine parameter, optionally negated.</summary>
public sealed record MotionParamRef(string Name, bool Negated, int Line)
    : MotionScriptValue(MotionScriptType.Num, Line)
{
    /// <summary>Resolves the referenced value from the given arguments, applying negation.</summary>
    public MotionScriptValue Resolve(IReadOnlyDictionary<string, MotionScriptValue> args)
    {
        if (!args.TryGetValue(Name, out MotionScriptValue? value) || value == null)
            throw new MotionScriptException(Line, $"Unknown parameter '{Name}'.");
        if (!Negated)
            return value;
        return value switch
        {
            MotionAngleValue angle => angle with { Radians = -angle.Radians },
            MotionDistValue dist => dist with { Value = -dist.Value },
            MotionNumValue num => num with { Value = -num.Value },
            _ => throw new MotionScriptException(Line, $"Only angle, dist, and num parameters can be negated ('{Name}').")
        };
    }
}

/// <summary>Reference to a cast alias or a target-typed parameter.</summary>
public sealed record MotionTargetValue(MotionScriptTarget Target, int Line)
    : MotionScriptValue(MotionScriptType.Prop, Line);

/// <summary>Small helpers shared by the parser and the expander.</summary>
internal static class MotionScriptModel
{
    /// <summary>Converts script degrees to engine radians.</summary>
    public const double DegreesToRadians = Math.PI / 180.0;

    /// <summary>Parses a type name, or returns null when it is not a type.</summary>
    public static MotionScriptType? ParseTypeName(string name) => name switch
    {
        "time" => MotionScriptType.Time,
        "angle" => MotionScriptType.Angle,
        "dist" => MotionScriptType.Dist,
        "num" => MotionScriptType.Num,
        "pos" => MotionScriptType.Pos,
        "rot" => MotionScriptType.Rot,
        "scl" => MotionScriptType.Scl,
        "rig" => MotionScriptType.Rig,
        "prop" => MotionScriptType.Prop,
        "joint" => MotionScriptType.Joint,
        _ => null
    };

    /// <summary>Returns the scalar component type of a tuple type.</summary>
    public static MotionScriptType ComponentType(MotionScriptType tupleType) => tupleType switch
    {
        MotionScriptType.Pos => MotionScriptType.Dist,
        MotionScriptType.Rot => MotionScriptType.Angle,
        MotionScriptType.Scl => MotionScriptType.Num,
        _ => throw new ArgumentException($"'{tupleType}' is not a tuple type.", nameof(tupleType))
    };

    /// <summary>Returns the tuple type a primitive kind operates on.</summary>
    public static MotionScriptType TupleTypeFor(MotionPrimitiveKind kind) => kind switch
    {
        MotionPrimitiveKind.Move => MotionScriptType.Pos,
        MotionPrimitiveKind.Rotate => MotionScriptType.Rot,
        MotionPrimitiveKind.Scale => MotionScriptType.Scl,
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    /// <summary>Reads a resolved tuple value as a vector.</summary>
    public static Vec3 ToVec3(MotionScriptValue value) => value switch
    {
        MotionTupleValue tuple => new Vec3(ToDouble(tuple.X), ToDouble(tuple.Y), ToDouble(tuple.Z)),
        _ => throw new ArgumentException("Expected a tuple value.", nameof(value))
    };

    /// <summary>Reads a resolved scalar value as a double.</summary>
    public static double ToDouble(MotionScriptValue value) => value switch
    {
        MotionTimeValue time => time.Seconds,
        MotionAngleValue angle => angle.Radians,
        MotionDistValue dist => dist.Value,
        MotionNumValue num => num.Value,
        _ => throw new ArgumentException("Expected a scalar value.", nameof(value))
    };
}
